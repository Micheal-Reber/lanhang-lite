package com.lanhang.lite.core

import android.app.Activity
import android.content.Context
import android.os.Build
import com.google.android.material.color.DynamicColors
import com.lanhang.lite.R

/**
 * Material You 动态取色（2026-12-01）。
 *
 * 这套界面本来就全走 M3 语义 token（`?attr/colorOnSurface` 等 470+ 处，
 * 硬编码 `@color` 常量只有 6 处），所以只要在 Activity 创建前套一层动态色 overlay，
 * 整站的颜色就会跟着系统壁纸走 —— 不需要逐个组件改。
 *
 * 三个必须守住的点：
 * ① **只在 Android 12+ 且系统真的产出调色板时生效**（[DynamicColors.isDynamicColorAvailable]）；
 * ② 在 `onActivityPreCreated` 里 applyStyle —— 再晚视图已经充气，改了也不生效；
 * ③ 用 `DayNight` 版 overlay，让浅/深两套由 Activity 的 uiMode 决定。
 *    App 自己用 `AppCompatDelegate` 控制深浅，Activity 的 uiMode 已经被它覆盖，
 *    所以「App 设浅色 + 系统深色」也能取到浅色那套动态色。
 */
object MaterialYou {

    private const val PREF = "material_you"
    private const val KEY_ENABLED = "enabled"

    /**
     * 配色「代数」。开关切换时 +1，各 Activity 在 onResume 对比自己创建时的值。
     *
     * 为什么不用「切换时一次性 recreate 所有 Activity」：那样会连当前页一起重建，
     * 用户看到的是整片闪烁 + 卡顿（2026-12-01 反馈「这个按钮点了会卡一下」）。
     * 改成谁被切回前台谁自己重建，用户感知不到。
     */
    @Volatile
    var generation: Int = 0
        private set

    fun bumpGeneration() {
        generation++
    }

    /** 系统支不支持（Android 12 以下一律没有动态调色板） */
    fun isSupported(context: Context): Boolean =
        Build.VERSION.SDK_INT >= Build.VERSION_CODES.S && DynamicColors.isDynamicColorAvailable()

    /**
     * 用户是否开启。**默认开启**：支持动态色的机器上，Material 3 不跟壁纸取色才是反常的
     * —— 用户 2026-12-01 反馈「明明是 M3 却没有 Material You」。
     */
    fun isEnabled(context: Context): Boolean =
        prefs(context).getBoolean(KEY_ENABLED, true)

    fun setEnabled(context: Context, enabled: Boolean) {
        prefs(context).edit().putBoolean(KEY_ENABLED, enabled).apply()
    }

    /**
     * 给一个即将创建的 Activity 套上动态色。必须在 `onActivityPreCreated` 调用。
     */
    fun applyTo(activity: Activity) {
        if (!isSupported(activity) || !isEnabled(activity)) return
        runCatching {
            activity.theme.applyStyle(R.style.ThemeOverlay_Lanhang_DynamicColors, true)
        }
    }

    private fun prefs(context: Context) =
        context.applicationContext.getSharedPreferences(PREF, Context.MODE_PRIVATE)
}
