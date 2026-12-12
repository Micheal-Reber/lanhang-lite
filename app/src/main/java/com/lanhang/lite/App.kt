package com.lanhang.lite

import android.app.Application
import com.lanhang.lite.grades.GradesRepository
import com.lanhang.lite.net.ApiClient
import com.lanhang.lite.net.MiniappApi
import com.lanhang.lite.net.MomentsApi
import com.lanhang.lite.schedule.AppContext
import com.lanhang.lite.schedule.ScheduleRepository
import com.lanhang.lite.session.AppLanguage
import com.lanhang.lite.session.Session

class App : Application(), coil.ImageLoaderFactory {

    /** 存活的 Activity：Material You 开关切换后要整体重建，否则只有新页面拿到新配色 */
    private val liveActivities = java.util.WeakHashMap<android.app.Activity, Boolean>()

    /** 每个 Activity 创建时对应的配色代数（见 MaterialYou.generation） */
    private val activityGeneration = java.util.WeakHashMap<android.app.Activity, Int>()

    override fun onCreate() {
        super.onCreate()
        ApiClient.init(this)
        MiniappApi.init(this)
        MomentsApi.init(this)
        Session.init(this)
        // 旧版用 AppCompat 的 per-app language 会把语言写进系统设置，
        // 它的优先级高于我们 wrap 的语言，所以这里清一次，避免「跟随系统」被系统记录盖掉。
        // 注意：不能拿 AppCompatDelegate.getApplicationLocales() 当判据 —— 它在部分机型/进程
        // 状态下返回的是「本进程请求过的语言」而不是系统里真实记录的值，判断会漏清（实测残留 [en]，
        // 未包 LocaleHelper.wrap 的页面就整页英文）。33+ 直接读框架 LocaleManager。
        clearLeftoverAppLocale()
        // 语言必须在任何 Activity 创建前 prime（见 LocaleHelper：不用系统的 per-app locale）
        AppLanguage.apply(Session.language)
        applyTheme()
        AppContext.init(this)
        ScheduleRepository.init(this)
        com.lanhang.lite.schedule.LocalCourseStore.init(this)
        com.lanhang.lite.schedule.LocalExamStore.init(this)
        GradesRepository.init(this)
        // 校园网账号（密码用 Keystore 加密存）——只读 SP，不走网络
        com.lanhang.lite.campusnet.CampusNetStore.init(this)
        // 工作圈互动消息的本地状态（已读集合 / 已通知基线）：只读 SP
        com.lanhang.lite.moments.MomentMessageStore.init(this)
        // 工作圈关键词过滤规则 / 搜索历史：只读 SP，首次运行会写入默认档位
        com.lanhang.lite.moments.MomentsFilterStore.init(this)
        // 工作圈「不看某个人的动态」名单：只读 SP
        com.lanhang.lite.moments.BlockedUserStore.init(this)
        // 工作圈第一页的离线快照：断网时唯一能看到内容的路径
        com.lanhang.lite.moments.MomentsCache.init(this)
        // 办事大厅应用宫格的离线快照
        com.lanhang.lite.oa.OaCache.init(this)
        // 清老版本遗留的重复文件（score_*.json 与 grades_*.json 内容相同）与过期的崩溃快照。
        // 只删文件、不碰用户数据，放后台线程，不占冷启动
        Thread { com.lanhang.lite.core.StorageJanitor.run(this) }.start()
        com.lanhang.lite.moments.MomentSearchStore.init(this)
        // 桌面小组件的状态可能已经过时（比如在别的设备/网页上把网线下了），
        // App 启动时同步一次（内部走协程查网络，不阻塞启动）
        com.lanhang.lite.widget.CampusNetWidgetProvider.refreshAll(this)
        // 电量小组件：闹钟不跨进程重启，冷启动仅在已添加小组件时补排每天 8 点的那一次；
        // 缓存超过一天就顺手后台拉一次（用户平时不看桌面也能保鲜）
        runCatching { com.lanhang.lite.electricity.ElectricityWidgetProvider.armDailyIfAdded(this) }
        com.lanhang.lite.electricity.ElectricityWidgetProvider.refreshIfStale(this)
        // 课表小组件的倒计时靠「分钟心跳」，息屏期间那颗非精确闹钟可能被 ROM 丢掉，
        // 亮屏时补一次重算，抬眼看屏幕时数字才准（2026-12-04）
        com.lanhang.lite.widget.ScheduleWidgetUpdater.registerScreenOn(this)
        // 应用内更新：距上次检查超过一天就静默查一次（相当于 Hoshi 的每日周期任务，
        // 但我们不引 WorkManager，改成「App 启动时查」；debug 包内部直接跳过）
        com.lanhang.lite.update.UpdateScheduler.checkOnStart(this)

        // 撤掉 2026-11-07 删除的旧版「上课提醒」还留在系统里的闹钟：旧类已不存在，
        // 触发只会空唤醒。只跑一次（SP 标记）。
        com.lanhang.lite.reminder.ReminderLegacyCleanup.runOnce(this)

        // 课程提醒：渠道必须先建（通知渠道一旦创建就不能改重要性），随后按当前偏好
        // 全量重排一次。闹钟不跨进程重启，冷启动是唯一能保证「开关关着也撤掉旧闹钟」的时机。
        com.lanhang.lite.reminder.ReminderNotify.ensureChannels(this)
        com.lanhang.lite.reminder.ReminderScheduler.scheduleAll()
        // 上课自动勿扰：同样按偏好校准（内部只排下一次上/下课两颗边界闹钟）
        com.lanhang.lite.reminder.ClassDndScheduler(this).syncFromPrefs()

        // Material You 动态取色：在**视图充气之前**套 overlay（onActivityPreCreated），
        // 晚了不生效。开关关着或系统 < 12 时 applyTo 内部直接返回，不影响原主题。
        registerActivityLifecycleCallbacks(object : ActivityLifecycleCallbacks {
            override fun onActivityPreCreated(
                activity: android.app.Activity,
                savedInstanceState: android.os.Bundle?
            ) {
                com.lanhang.lite.core.MaterialYou.applyTo(activity)
            }

            override fun onActivityCreated(
                activity: android.app.Activity,
                savedInstanceState: android.os.Bundle?
            ) {
                liveActivities[activity] = true
                activityGeneration[activity] = com.lanhang.lite.core.MaterialYou.generation
            }

            override fun onActivityDestroyed(activity: android.app.Activity) {
                liveActivities.remove(activity)
                activityGeneration.remove(activity)
            }

            override fun onActivityStarted(activity: android.app.Activity) = Unit

            // 切回前台时如果配色代数变了（用户刚开关了 Material You）就重建自己 ——
            // 比重建全部页面平滑，也不会在切换那一刻闪一下
            override fun onActivityResumed(activity: android.app.Activity) {
                val created = activityGeneration[activity] ?: return
                if (created != com.lanhang.lite.core.MaterialYou.generation) {
                    activityGeneration[activity] = com.lanhang.lite.core.MaterialYou.generation
                    runCatching { activity.recreate() }
                }
            }
            override fun onActivityPaused(activity: android.app.Activity) = Unit
            override fun onActivityStopped(activity: android.app.Activity) = Unit
            override fun onActivitySaveInstanceState(
                activity: android.app.Activity,
                outState: android.os.Bundle
            ) = Unit
        })

    }

    /**
     * 清掉旧版本写进系统的 per-app locale（AppCompat `setApplicationLocales` 的残留）。
     *
     * 残留值会盖过默认资源：系统是中文、App 内也选中文时，没包 [com.lanhang.lite.core.LocaleHelper.wrap]
     * 的页面仍会按系统记录的 `en` 解析资源。33+ 用框架 [android.app.LocaleManager] 读写才是
     * 系统里真实生效的那份；低版本才回退 AppCompat 自己的存储。
     */
    private fun clearLeftoverAppLocale() {
        if (android.os.Build.VERSION.SDK_INT >= android.os.Build.VERSION_CODES.TIRAMISU) {
            val lm = getSystemService(android.app.LocaleManager::class.java) ?: return
            if (!lm.applicationLocales.isEmpty) {
                lm.applicationLocales = android.os.LocaleList.getEmptyLocaleList()
            }
        } else if (!androidx.appcompat.app.AppCompatDelegate.getApplicationLocales().isEmpty) {
            androidx.appcompat.app.AppCompatDelegate.setApplicationLocales(
                androidx.core.os.LocaleListCompat.getEmptyLocaleList()
            )
        }
    }

    /**
     * 重建所有存活的 Activity（Material You 开关切换后调用）。
     *
     * 主题/overlay 只在 Activity 创建时生效，不重建的话只有新打开的页面是新配色，
     * 已打开的页面还是旧的 —— 那种半新半旧比不切换更难看。
     */
    fun recreateActivities() {
        liveActivities.keys.toList().forEach { activity ->
            runCatching { activity.recreate() }
        }
    }

    /** 只重建当前这一个 Activity（切换配色时用，见 MaterialYou.generation 注释） */
    fun recreateCurrent(activity: android.app.Activity) {
        com.lanhang.lite.core.MaterialYou.bumpGeneration()
        activityGeneration[activity] = com.lanhang.lite.core.MaterialYou.generation
        runCatching { activity.recreate() }
    }

    private fun applyTheme() {
        androidx.appcompat.app.AppCompatDelegate.setDefaultNightMode(
            when (Session.themeMode) {
                "light" -> androidx.appcompat.app.AppCompatDelegate.MODE_NIGHT_NO
                "dark" -> androidx.appcompat.app.AppCompatDelegate.MODE_NIGHT_YES
                else -> androidx.appcompat.app.AppCompatDelegate.MODE_NIGHT_FOLLOW_SYSTEM
            }
        )
    }

    /**
     * Coil 磁盘缓存必须封顶。
     *
     * 默认策略是「可用空间的 2%」且没有硬上限 —— 实测这台机器已经长到 **74MB**
     * （单张最大 11.9MB），而工作圈图片服务端只给原图（`thumbnail` 与 `url` 完全相同），
     * 不封顶就会一直涨下去。
     *
     * 目录故意用和 Coil 默认一致的 `image_cache`：换了目录等于把已有缓存全扔掉，
     * 用户下次刷工作圈要重新下载几十 MB。设了上限后 DiskCache 会按 LRU 自己淘汰到 150MB 以下。
     */
    override fun newImageLoader(): coil.ImageLoader =
        coil.ImageLoader.Builder(this)
            .diskCache {
                coil.disk.DiskCache.Builder()
                    .directory(cacheDir.resolve("image_cache"))
                    .maxSizeBytes(IMAGE_CACHE_MAX_BYTES)
                    .build()
            }
            .build()

    private companion object {
        /** 图片磁盘缓存上限：够存几百张动态图，又不至于把用户的存储吃光 */
        const val IMAGE_CACHE_MAX_BYTES = 150L * 1024 * 1024
    }
}
