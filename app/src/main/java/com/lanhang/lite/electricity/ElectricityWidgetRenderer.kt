package com.lanhang.lite.electricity

import android.content.Context
import android.content.res.Configuration
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Path
import android.graphics.RectF
import android.graphics.Typeface
import android.view.ContextThemeWrapper
import androidx.core.content.ContextCompat
import com.google.android.material.color.MaterialColors
import com.lanhang.lite.R
import com.lanhang.lite.core.LocaleHelper

/**
 * 电量小组件的位图绘制（2026-12-09）。
 *
 * 与校园网小组件同一思路：**文字全部画进位图，布局只放一个 ImageView + 刷新按钮**。
 * 位图由应用进程按自己的 density 画，布局由桌面进程 inflate，两者 density 不一致时
 * （OriginOS 会给桌面套独立缩放）只有位图里的东西可能错位 —— 所以对位敏感的元素
 * 要么全在位图里、要么全在布局里。
 *
 * 配色跟随 App 主题（含 Material You 动态取色）：用 [ContextThemeWrapper] 套一层
 * 应用主题再取 `colorPrimary`，否则 App context 没有 theme，取到的是 Material 默认紫。
 */
object ElectricityWidgetRenderer {

    private const val RADIUS_DP = 18f
    private const val PAD_DP = 15f

    fun render(
        appContext: Context,
        cached: ElectricityData.Cached?,
        widthDp: Int,
        heightDp: Int,
    ): Bitmap {
        val ctx = LocaleHelper.wrap(appContext)
        val density = ctx.resources.displayMetrics.density
        val w = (widthDp * density).toInt().coerceAtLeast(1)
        val h = (heightDp * density).toInt().coerceAtLeast(1)
        val bmp = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888)
        val canvas = Canvas(bmp)

        val dark = (ctx.resources.configuration.uiMode and
            Configuration.UI_MODE_NIGHT_MASK) == Configuration.UI_MODE_NIGHT_YES
        val themed = ContextThemeWrapper(ctx, R.style.Theme_LanhangLite)
        val primary = runCatching {
            MaterialColors.getColor(themed, com.google.android.material.R.attr.colorPrimary, 0)
        }.getOrDefault(if (dark) 0xFF8ED8F8.toInt() else 0xFF084168.toInt())

        val bg = if (dark) 0xFF1C1F22.toInt() else 0xFFFFFFFF.toInt()
        val onBg = if (dark) 0xFFE6E8EA.toInt() else 0xFF1A1C1E.toInt()
        val onBgVar = if (dark) 0xFFA8ADB3.toInt() else 0xFF6B7075.toInt()

        // 卡片底
        val pad = PAD_DP * density
        val radius = RADIUS_DP * density
        val path = Path().apply {
            addRoundRect(RectF(0f, 0f, w.toFloat(), h.toFloat()), radius, radius, Path.Direction.CW)
        }
        canvas.drawPath(path, Paint(Paint.ANTI_ALIAS_FLAG).apply { color = bg })

        val x = pad
        var y = pad

        // 寝室名
        val roomPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
            color = onBgVar
            textSize = 13f * density
            typeface = Typeface.create(Typeface.DEFAULT, Typeface.BOLD)
        }
        val room = cached?.room?.takeIf { it.isNotBlank() }
            ?: ctx.getString(R.string.widget_electricity_empty)
        canvas.drawText(room, x, y + roomPaint.textSize, roomPaint)
        y += roomPaint.textSize + 12f * density

        // 剩余电量（大字）
        val remainText = cached?.remain?.takeIf { it.isNotBlank() } ?: "--"
        val remainNum = remainText.toDoubleOrNull()
        val accent = when {
            remainNum == null -> primary
            remainNum < 20 -> 0xFFE53935.toInt()
            remainNum < 50 -> 0xFFFB8C00.toInt()
            else -> primary
        }
        val numPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
            color = accent
            textSize = 36f * density
            typeface = Typeface.create(Typeface.DEFAULT, Typeface.BOLD)
        }
        canvas.drawText(remainText, x, y + numPaint.textSize, numPaint)
        val numWidth = numPaint.measureText(remainText)

        // 「度」跟在数字右下
        val unitPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
            color = onBgVar
            textSize = 13f * density
        }
        canvas.drawText(
            ctx.getString(R.string.widget_electricity_unit),
            x + numWidth + 4f * density,
            y + numPaint.textSize,
            unitPaint
        )
        y += numPaint.textSize + 4f * density

        // 「剩余电量」标签
        val labelPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
            color = onBgVar
            textSize = 12f * density
        }
        canvas.drawText(ctx.getString(R.string.widget_electricity_remain_label), x, y + labelPaint.textSize, labelPaint)
        y += labelPaint.textSize + 8f * density

        // 底部**两行**（2026-12-09 用户反馈 2×2 上「已用…·数据更新…」一行显示不全）：
        // 第一行「已用 3588 度」，第二行「数据更新 12-08 13:40」。两行都以底部为基准往上排，
        // 小组件被拉高时多出来的空间留在中间，不会把文字挤散。
        val footPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
            color = onBgVar
            textSize = 10.5f * density
        }
        val lineGap = 3f * density
        val lineH = footPaint.textSize + lineGap
        val usedLine = cached?.used?.takeIf { it.isNotBlank() }
            ?.let { ctx.getString(R.string.widget_electricity_used, it) }
        val updatedLine = cached?.updatedAt?.takeIf { it.isNotBlank() }
            ?.let { ctx.getString(R.string.widget_electricity_updated, shortStamp(it)) }

        if (usedLine != null || updatedLine != null) {
            val avatars = listOfNotNull(usedLine, updatedLine)
            // 空间只够一行时优先留「数据更新」（用来判断新鲜度）；否则两行都画
            val twoLines = (h - y - pad) > lineH * 1.8f
            canvas.save()
            canvas.clipRect(x, 0f, w - pad, h.toFloat())
            if (twoLines) {
                var baseline = h - pad - footPaint.textSize
                canvas.drawText(avatars.last(), x, baseline, footPaint)
                baseline -= lineH
                if (avatars.size > 1) canvas.drawText(avatars.first(), x, baseline, footPaint)
            } else {
                canvas.drawText(avatars.last(), x, h - pad - footPaint.textSize, footPaint)
            }
            canvas.restore()
        }

        return bmp
    }

    /**
     * 服务端更新时间 → 小组件上的短格式。
     *
     * 🔴 不能只取时分（2026-12-09 用户实测）：服务端给的是「2026-12-08 13:40」，
     * 只留 `13:40` 会让人以为「刚刚更新、而且比现在还晚」—— 那其实是**昨天的数据**。
     * 规则：今天的只显示时分，非今天带上「月-日」。
     */
    private fun shortStamp(raw: String): String {
        // 形如 "2026-12-08 13:40"；格式不认识就原样给，宁可长一点也别显示错的
        if (raw.length < 16) return raw
        val date = raw.substring(0, 10)
        val time = raw.substring(11, 16)
        val today = java.time.LocalDate.now().toString()
        return if (date == today) time else date.substring(5) + " " + time
    }

    /** 给 RemoteViews 用的纯色（品牌色圆点等） */
    fun accentColor(context: Context): Int = runCatching {
        MaterialColors.getColor(
            ContextThemeWrapper(context, R.style.Theme_LanhangLite),
            com.google.android.material.R.attr.colorPrimary,
            0
        )
    }.getOrDefault(ContextCompat.getColor(context, R.color.primary))
}
