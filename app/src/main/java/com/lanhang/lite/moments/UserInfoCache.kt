package com.lanhang.lite.moments

import android.content.Context
import com.lanhang.lite.R
import com.lanhang.lite.core.isCancellation
import com.lanhang.lite.net.RceApi
import com.lanhang.lite.net.StaffBrief
import com.lanhang.lite.schedule.AppContext
import com.lanhang.lite.session.Session
import com.lanhang.lite.settings.Diagnostics
import java.util.concurrent.ConcurrentHashMap
import androidx.lifecycle.LifecycleOwner
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * 工作圈用户信息缓存：userId → 姓名/头像，批量解析走主 API `POST /staffs/batch`（code 10000）。
 *
 * 注意这里的 `userId` 是**融云 id**（如 `06thVqILTGApfXUX5xECeo`），不是学号；
 * 实测 `staffs/batch` 能直接按它解析，含无效 id 时只跳过不整体报错。
 */
object UserInfoCache {
    private val cache = ConcurrentHashMap<String, StaffBrief>()

    /** 已经为「缓存里没有头像」的记录补过一次的 id，避免列表每次刷新都重打网络 */
    private val retried = ConcurrentHashMap.newKeySet<String>()

    /** `/staffs/batch` 单次最多带多少个 id（超出就分片，见 [resolve]） */
    private const val BATCH_SIZE = 100

    private val mainHandler = android.os.Handler(android.os.Looper.getMainLooper())
    private val listeners = java.util.concurrent.CopyOnWriteArraySet<(Set<String>) -> Unit>()
    private val appScope = kotlinx.coroutines.CoroutineScope(
        kotlinx.coroutines.SupervisorJob() + kotlinx.coroutines.Dispatchers.Main
    )

    /** 刚通过 remember 写入的新头像时间戳：60 秒内的批量接口校准不得把它盖回旧图（组织架构库同步有延迟） */
    private val localAvatarAt = ConcurrentHashMap<String, Long>()

    fun addListener(listener: (Set<String>) -> Unit) {
        listeners.add(listener)
    }

    fun removeListener(listener: (Set<String>) -> Unit) {
        listeners.remove(listener)
    }

    private fun notifyChanged(ids: Set<String>) {
        if (ids.isEmpty() || listeners.isEmpty()) return
        mainHandler.post {
            listeners.forEach { l ->
                runCatching { l(ids) }
            }
        }
    }

    /**
     * 延迟强制拉一次 `/staffs/batch` 校准头像缓存。
     * 刚改完头像时立刻拉 batch 可能因组织架构同步延迟拿到旧值，所以延迟 [delayMs] 再拉，
     * 且 60 秒内若 batch 头像与刚写入的新头像不同，保留本地新头像。
     */
    fun scheduleRefresh(ids: Collection<String>, delayMs: Long = 5000L) {
        val targets = ids.filter { it.isNotBlank() }.distinct()
        if (targets.isEmpty()) return
        appScope.launch {
            kotlinx.coroutines.delay(delayMs)
            withContext(Dispatchers.IO) {
                targets.chunked(BATCH_SIZE).forEach { chunk ->
                    val rows = runCatching { RceApi.staffsBatch(chunk)?.data.orEmpty() }.getOrDefault(emptyList())
                    rows.forEach { brief ->
                        val id = brief.id ?: return@forEach
                        if (id == Session.userId) com.lanhang.lite.settings.MyAvatarGuard.onServerBrief(brief)
                        val cached = cache[id]
                        val stampedAt = localAvatarAt[id] ?: 0L
                        val withinProtectWindow = System.currentTimeMillis() - stampedAt < 60_000L
                        if (withinProtectWindow && cached != null &&
                            cached.bestPortrait.isNotBlank() && brief.bestPortrait != cached.bestPortrait
                        ) {
                            return@forEach
                        }
                        put(brief)
                    }
                }
            }
        }
    }

    fun get(id: String?): StaffBrief? {
        val key = id?.takeIf { it.isNotBlank() } ?: return null
        cache[key]?.let { return com.lanhang.lite.settings.MyAvatarGuard.applyToBrief(it) }
        // 兜底：自己的姓名登录时就有（`Session.name`），不必等网络。
        // 刻意**不写进 cache**——留着让 [resolve] 去取含头像的完整记录。
        return selfBrief(key)
    }

    /**
     * 姓名；解析不到时返回 `null`。
     *
     * 不返回占位文案是有意的：Application context 不受 `LocaleHelper` 影响，
     * 在这里 `getString` 会取到**系统语言**（App 内设成中文、系统是英文时就会出现
     * 中文界面里冒出 "User"）。占位词由 UI 层用 View 的 context 决定。
     */
    fun nameOf(id: String?): String? = get(id)?.name?.takeIf { it.isNotBlank() }

    /** UI 层拿不到名字时的统一兜底文案 */
    fun fallbackName(context: Context): String =
        context.getString(R.string.moments_anonymous)

    /**
     * 回填一条已知的完整资料（个人主页用 `GET /staffs/{id}` 拿到的那份）。
     * 这样工作圈列表再展示同一个人时不必为它单独 batch 一次。
     */
    fun remember(brief: StaffBrief) {
        if (brief.name.isNullOrBlank() && brief.bestPortrait.isBlank()) return
        if (brief.bestPortrait.isNotBlank()) {
            brief.id?.let { localAvatarAt[it] = System.currentTimeMillis() }
        }
        put(brief)
    }

    /**
     * 写入缓存，**不允许「没头像」的记录顶掉「有头像」的记录**。
     *
     * `GET /staffs/{id}` 对部分账号两档画像字段都是空串（2026-10-26 真机实测 `某同学`：
     * `portrait_url=""`、`portrait_big_url=""`），而同一时刻 `/staffs/batch` 对同一个人
     * 两档都有。资料页把这份空的记录 `remember` 进来后，工作圈列表、设置页账号卡会跟着
     * 一起变成空白头像——覆盖时保留已有的地址，只更新其它字段。
     */
    private fun put(brief: StaffBrief) {
        val id = brief.id?.takeIf { it.isNotBlank() } ?: return
        val old = cache[id]
        val guarded = com.lanhang.lite.settings.MyAvatarGuard.applyToBrief(brief)
        cache[id] = if (old != null && old.bestPortrait.isNotBlank() && guarded.bestPortrait.isBlank()) {
            guarded.copy(portrait_url = old.portrait_url, portrait_big_url = old.portrait_big_url)
        } else {
            guarded
        }
        // 只在「已有记录的头像地址发生变化」时广播：初次批量填充由各列表自己的 submit 负责，不用额外刷
        if (old != null && old.bestPortrait != cache[id]?.bestPortrait) {
            notifyChanged(setOf(id))
        }
    }

    suspend fun resolve(ids: Collection<String>) {
        val missing = ids.filter { id ->
            if (id.isEmpty()) return@filter false
            val hit = cache[id] ?: return@filter true
            // 缓存里有记录但没头像（典型是 `/staffs/{id}` 那份空串版本）→ 允许补一次；
            // 用 [retried] 兜住，避免每次刷新列表都为同一个没照片的人重打一次网络
            hit.bestPortrait.isBlank() && retried.add(id)
        }.distinct()
        if (missing.isEmpty()) return
        try {
            withContext(Dispatchers.IO) {
                // 分片请求：搜索页一屏可能捎带上百个从没出现过的人（点赞 + 评论 + 回复），
                // 一次性全塞给 /staffs/batch 容易被服务端截断，截断后界面就是一片「用户」
                missing.chunked(BATCH_SIZE).forEach { chunk ->
                    val rows = RceApi.staffsBatch(chunk)?.data.orEmpty()
                    rows.forEach { brief ->
                        if (brief.id == Session.userId) com.lanhang.lite.settings.MyAvatarGuard.onServerBrief(brief)
                        put(brief)
                    }
                    // 批量接口没把人解析全（含返回空 data）必须留痕：以前这里静默，
                    // 表现是整屏头像空白却一条日志都没有，只能靠翻 coil 缓存反推
                    if (rows.size < chunk.size) {
                        Diagnostics.record(
                            AppContext.instance,
                            "UserInfoCache",
                            IllegalStateException(
                                "batch 不完整 请求=${chunk.size} 返回=${rows.size} " +
                                    "带头像=${rows.count { it.bestPortrait.isNotBlank() }}"
                            ),
                        )
                    }
                }
            }
        } catch (e: Exception) {
            // 以前这里静默吞掉，一旦失败整屏都是占位名且无从排查
            if (e.isCancellation) throw e
            Diagnostics.record(AppContext.instance, "UserInfoCache", e)
        }
    }

    fun clear() {
        cache.clear()
        retried.clear()
    }

    /**
     * 立即把缓存里某人的头像改为指定地址并广播（撤回自定义头像时先本地对齐，不等网络），
     * 随后延迟拉一次 `/staffs/batch` 与服务端最终状态对齐。
     */
    fun updatePortraitNow(id: String, thumb: String, big: String) {
        if (id.isBlank()) return
        val t = thumb.ifBlank { big }
        if (t.isBlank()) return
        localAvatarAt.remove(id)
        val b = big.ifBlank { t }
        val old = cache[id]
        if (old != null) put(old.copy(portrait_url = t, portrait_big_url = b))
        scheduleRefresh(listOf(id), delayMs = 1000L)
    }

    /**
     * 自己的兜底资料：姓名登录时就有，头像用登录/设置页缓存的地址（`Session.avatarUrl`）。
     *
     * 有了头像就不用等 `/staffs/batch`：工作圈自己的那条动态、个人动态列表头一格
     * 都能立刻出图。先不动 cache，留给 [resolve] 去补完整字段。
     */
    private fun selfBrief(key: String): StaffBrief? {
        if (key != Session.userId) return null
        val name = Session.name
        val avatar = Session.avatarUrl.takeIf { it.isNotBlank() }
        if (name.isBlank() && avatar == null) return null
        return StaffBrief(
            id = key,
            name = name.takeIf { it.isNotBlank() },
            portrait_url = avatar,
            portrait_big_url = avatar,
        )
    }
}

/**
 * 一批动态里**所有会显示名字的人**：作者 + 点赞的人 + 评论的人 + 被回复的人。
 *
 * 🔴 只解析作者是不够的（2026-11-24 用户截图）：搜索工作圈时作者能出名字，
 * 点赞区和评论区却整屏「用户，用户，用户…」—— 因为那些人从没在时间线里出现过，
 * 缓存里没有记录，而渲染时只读缓存、不主动补拉。
 *
 * 去重交给 [UserInfoCache.resolve]（它内部会 `distinct()` 且对已缓存的直接跳过），
 * 调用方不用担心同一批里有重复 id。
 */
/**
 * 在 Activity / Fragment 生命周期内订阅 [UserInfoCache] 的头像变更（START 订阅、STOP/DESTROY 退订）。
 * Fragment 传 `viewLifecycleOwner` 时回调里不会碰到已销毁的 binding。
 */
fun LifecycleOwner.observeAvatarChanges(onChanged: (Set<String>) -> Unit) {
    val listener: (Set<String>) -> Unit = { ids -> onChanged(ids) }
    val observer = object : androidx.lifecycle.DefaultLifecycleObserver {
        override fun onStart(owner: LifecycleOwner) = UserInfoCache.addListener(listener)
        override fun onStop(owner: LifecycleOwner) = UserInfoCache.removeListener(listener)
        override fun onDestroy(owner: LifecycleOwner) = UserInfoCache.removeListener(listener)
    }
    lifecycle.addObserver(observer)
}

fun momentParticipants(feeds: Collection<MomentFeed>): List<String> {
    val ids = LinkedHashSet<String>()
    feeds.forEach { feed ->
        feed.user_id?.takeIf { it.isNotBlank() }?.let(ids::add)
        feed.likes?.forEach { like ->
            like.user_id?.takeIf { it.isNotBlank() }?.let(ids::add)
        }
        feed.comments?.forEach { comment ->
            comment.user_id?.takeIf { it.isNotBlank() }?.let(ids::add)
            // 「A 回复 B」里的 B 也要解析，否则回复链上那半句永远是「回复 用户」
            comment.reply_to?.takeIf { it.isNotBlank() }?.let(ids::add)
        }
    }
    return ids.toList()
}
