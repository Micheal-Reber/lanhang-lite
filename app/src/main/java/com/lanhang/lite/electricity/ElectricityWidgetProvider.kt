package com.lanhang.lite.electricity

import android.app.AlarmManager
import android.app.PendingIntent
import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProvider
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.util.Log
import android.widget.RemoteViews
import com.lanhang.lite.R
import com.lanhang.lite.ui.OaWebViewActivity
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.util.Calendar

/**
 * 剩余电量小组件（2026-12-09）。
 *
 * 数据链见 [ElectricityApi]：网关 `?id=18` → 302 到 `RemainEle.aspx` → 解析 HTML。
 *
 * 🔴 **渲染绝不做网络请求**：`updateAppWidget` 在主线程调用，同步网络会抛
 * `NetworkOnMainThreadException` 并被 `runCatching` 吞掉 → 小组件永远显示上次缓存。
 * 这里渲染只读 [ElectricityData] 的本地缓存，联网一律放协程（[refreshAsync]）。
 *
 * 刷新节奏（用户拍板 2026-12-09）：**每天一次**。电费一天变化不多，分钟级心跳纯耗电。
 * 另加两个触发点：点右上角小圆钮手动刷新、打开 App 时如果缓存超过一天则后台补一次。
 */
class ElectricityWidgetProvider : AppWidgetProvider() {

    override fun onUpdate(
        context: Context,
        appWidgetManager: AppWidgetManager,
        appWidgetIds: IntArray
    ) {
        appWidgetIds.forEach { render(context, it) }
    }

    override fun onEnabled(context: Context) {
        super.onEnabled(context)
        armDaily(context)
        // 刚添加到桌面：缓存是空的，立刻拉一次
        refreshAsync(context)
    }

    override fun onDisabled(context: Context) {
        super.onDisabled(context)
        cancelDaily(context)
    }

    override fun onReceive(context: Context, intent: Intent) {
        super.onReceive(context, intent)
        when (intent.action) {
            ACTION_REFRESH -> refreshAsync(context)
            ACTION_OPEN -> openPage(context)
            ACTION_DAILY -> {
                refreshAsync(context)
                armDaily(context)
            }
        }
    }

    /** 只读缓存 + 重绘（主线程安全） */
    private fun render(context: Context, appWidgetId: Int) {
        if (appWidgetId == AppWidgetManager.INVALID_APPWIDGET_ID) return
        runCatching {
            val app = context.applicationContext
            val manager = AppWidgetManager.getInstance(app)
            val (wDp, hDp) = sizeDp(manager.getAppWidgetOptions(appWidgetId))
            val views = RemoteViews(app.packageName, R.layout.widget_electricity)
            views.setImageViewBitmap(
                R.id.widget_bitmap,
                ElectricityWidgetRenderer.render(app, ElectricityData.load(app), wDp, hDp)
            )
            // 整卡点击 → 打开 App 内的查用电页（能看到购电明细），同时顺手刷一次缓存
            views.setOnClickPendingIntent(R.id.widget_bitmap, openPendingIntent(app))
            manager.updateAppWidget(appWidgetId, views)
        }.onFailure { Log.e(TAG, "render failed id=$appWidgetId", it) }
    }

    private fun renderAll(context: Context) {
        val app = context.applicationContext
        val manager = AppWidgetManager.getInstance(app)
        val ids = manager.getAppWidgetIds(
            ComponentName(app, ElectricityWidgetProvider::class.java)
        ) ?: return
        ids.forEach { render(app, it) }
    }

    /**
     * 拉一次数据并重绘。必须在协程里跑（`fetch` 是同步网络请求）。
     *
     * 用 `goAsync()` 持有进程：广播接收器方法返回后进程随时可能被回收，
     * 不 hold 住的话请求会半路断掉。
     */
    private fun refreshAsync(context: Context) {
        val app = context.applicationContext
        val pending = goAsync()
        CoroutineScope(SupervisorJob() + Dispatchers.IO).launch {
            try {
                val status = ElectricityApi.fetch(app)
                if (status != null) {
                    ElectricityData.save(app, status)
                    withContext(Dispatchers.Main) { renderAll(app) }
                } else {
                    Log.w(TAG, "refresh: 没拿到数据，保留旧缓存")
                }
            } catch (e: Throwable) {
                Log.e(TAG, "refresh failed", e)
            } finally {
                pending.finish()
            }
        }
    }

    /**
     * 打开 App 的查用电页（走网关，带一次性令牌）。
     *
     * 顺手触发一次刷新：用户点开就是想看最新的，看完回到桌面小组件也应该是新的 ——
     * 这比原来那个「点了没反应」的刷新小圆钮更符合直觉（2026-12-09 删掉圆钮后接上）。
     */
    private fun openPage(context: Context) {
        val app = context.applicationContext
        refreshAsync(app)
        CoroutineScope(SupervisorJob() + Dispatchers.IO).launch {
            val token = runCatching { com.lanhang.lite.oa.OaApi.appToken(APP_ID) }.getOrNull()
                ?: runCatching { com.lanhang.lite.oa.OaApi.freshLdapToken() }.getOrNull()
            withContext(Dispatchers.Main) {
                OaWebViewActivity.open(
                    app,
                    "http://go.nchu.edu.cn/?id=18",
                    token,
                    app.getString(R.string.widget_electricity_page_title)
                )
            }
        }
    }

    private fun sizeDp(options: android.os.Bundle): Pair<Int, Int> {
        val w = options.getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_WIDTH, 110)
        val h = options.getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_HEIGHT, 110)
        return w to h
    }

    // ---------------------------------------------------------------- 每日刷新

    /** 排明天早上 8 点的那一次（每天一次，用户 2026-12-09 拍板） */
    fun armDaily(context: Context) {
        val app = context.applicationContext
        val alarmManager = app.getSystemService(Context.ALARM_SERVICE) as AlarmManager
        val trigger = Calendar.getInstance().apply {
            add(Calendar.DAY_OF_YEAR, 1)
            set(Calendar.HOUR_OF_DAY, 8)
            set(Calendar.MINUTE, 0)
            set(Calendar.SECOND, 0)
            set(Calendar.MILLISECOND, 0)
        }.timeInMillis
        runCatching {
            // allowWhileIdle：Doze 下也能投递；一天一次，唤醒代价可忽略
            alarmManager.setAndAllowWhileIdle(
                AlarmManager.RTC,
                trigger,
                dailyPendingIntent(app)
            )
        }.onFailure { Log.w(TAG, "armDaily failed", it) }
    }

    private fun cancelDaily(context: Context) {
        val app = context.applicationContext
        val alarmManager = app.getSystemService(Context.ALARM_SERVICE) as AlarmManager
        runCatching { alarmManager.cancel(dailyPendingIntent(app)) }
    }

    private fun dailyPendingIntent(context: Context): PendingIntent {
        val intent = Intent(context, ElectricityWidgetProvider::class.java).apply {
            action = ACTION_DAILY
        }
        return PendingIntent.getBroadcast(
            context,
            RC_DAILY,
            intent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )
    }

    private fun openPendingIntent(context: Context): PendingIntent {
        val intent = Intent(context, ElectricityWidgetProvider::class.java).apply {
            action = ACTION_OPEN
        }
        return PendingIntent.getBroadcast(
            context,
            RC_OPEN,
            intent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )
    }

    companion object {
        private const val TAG = "ElecWidget"

        /** 网关应用「查用电」的 appId（`/apps/all` 下发，用途：取应用级令牌） */
        private const val APP_ID = "iFhV-7jCRjUgY8UZzdO0wE"

        const val ACTION_REFRESH = "com.lanhang.lite.widget.ELEC_REFRESH"
        const val ACTION_OPEN = "com.lanhang.lite.widget.ELEC_OPEN"
        const val ACTION_DAILY = "com.lanhang.lite.widget.ELEC_DAILY"

        private const val RC_DAILY = 4101
        private const val RC_OPEN = 4103

        /** App 启动时调用：缓存超过一天就后台补一次（用户平时不看桌面也能保鲜） */
        fun refreshIfStale(context: Context) {
            val app = context.applicationContext
            if (!ElectricityData.isStale(app)) return
            val ids = AppWidgetManager.getInstance(app)
                .getAppWidgetIds(ComponentName(app, ElectricityWidgetProvider::class.java))
            if (ids == null || ids.isEmpty()) return
            val intent = Intent(app, ElectricityWidgetProvider::class.java).apply {
                action = ACTION_REFRESH
            }
            runCatching { app.sendBroadcast(intent) }
        }
    }
}
