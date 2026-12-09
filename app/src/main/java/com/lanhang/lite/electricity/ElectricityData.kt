package com.lanhang.lite.electricity

import android.content.Context

/**
 * 电量小组件的状态缓存（2026-12-09）。
 *
 * 与校园网小组件同一套原则：**存结构化字段，不存成品文案** ——
 * 否则切换语言后小组件还挂着旧语言；**渲染只读缓存**，联网一律在协程里。
 */
object ElectricityData {

    /**
     * @param room 寝室（如「26栋709」）
     * @param remain 剩余电量（服务端原始字符串，可能是 `--`）
     * @param used 已用电量
     * @param updatedAt 服务端给的更新时间（如 `2026-12-08 13:40`）
     * @param memo 状态文案（如「剩余电量充足~更新时间…」）
     * @param fetchedAt 本机抓取时刻（判断缓存是否过期）
     */
    data class Cached(
        val room: String,
        val remain: String,
        val used: String,
        val updatedAt: String,
        val memo: String,
        val fetchedAt: Long,
    )

    private const val FILE = "lanhang_electricity_widget"

    private fun sp(context: Context) =
        context.applicationContext.getSharedPreferences(FILE, Context.MODE_PRIVATE)

    fun save(context: Context, status: ElectricityApi.Status) {
        sp(context).edit()
            .putString("room", status.room)
            .putString("remain", status.remain)
            .putString("used", status.used)
            .putString("updated_at", status.updatedAt)
            .putString("memo", status.memo)
            .putLong("fetched_at", System.currentTimeMillis())
            .apply()
    }

    fun load(context: Context): Cached? {
        val sp = sp(context)
        val room = sp.getString("room", null) ?: return null
        return Cached(
            room = room,
            remain = sp.getString("remain", "--").orEmpty(),
            used = sp.getString("used", "--").orEmpty(),
            updatedAt = sp.getString("updated_at", "").orEmpty(),
            memo = sp.getString("memo", "").orEmpty(),
            fetchedAt = sp.getLong("fetched_at", 0L),
        )
    }

    /** 距上次抓取超过一天（每天刷新一次即可，电费变化慢） */
    fun isStale(context: Context): Boolean {
        val last = load(context)?.fetchedAt ?: 0L
        return System.currentTimeMillis() - last > 24L * 60 * 60 * 1000
    }

    fun clear(context: Context) {
        sp(context).edit().clear().apply()
    }
}
