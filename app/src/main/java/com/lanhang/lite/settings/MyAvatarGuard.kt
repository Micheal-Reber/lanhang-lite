package com.lanhang.lite.settings

import android.content.Context
import android.net.Uri
import com.lanhang.lite.core.isCancellation
import com.lanhang.lite.net.StaffBrief
import com.lanhang.lite.schedule.AppContext
import com.lanhang.lite.session.Session
import java.io.File
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.util.concurrent.atomic.AtomicBoolean
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch

/**
 * 本人头像「本地锁定 + 被同步覆盖后自动写回」保护（2026-12-28）。
 *
 * 背景：通过 `PUT /staffs/{uid}/portrait` 改头像当时生效，但学校组织架构定时同步会把
 * `portrait_url` 改回人事库原值，导致过一阵子头像自己变回旧图。
 *
 * 对策分两层：
 * 1. **本地显示锁定**：上传确认成功后把 512/1024 两档 JPEG 原子写入 `filesDir/my_avatar/`，
 *    所有展示「我」头像的地方优先用本地文件 Uri（`file://`）。不依赖远端 URL 是否被改回，
 *    顺带绕开内网 `userphoto…:5080` 在移动数据下加载不出来的问题。
 * 2. **服务端自动写回**：任何接口（`/staffs/batch`、`/staffs/{uid}`）拉到本人资料时发现
 *    `portrait_url` 不再是本次上传的 URL，后台用已上传的 URL 重新 `PUT` 一次（无需重传图片）；
 *    若旧 URL 已被媒体服务清理，则用本地 JPEG 重新走完整上传。写回有冷却时间，不与学校同步死磕。
 */
object MyAvatarGuard {
    private const val PREFS = "my_avatar_guard"
    private const val KEY_ENABLED = "enabled"
    private const val KEY_UID = "uid"
    private const val KEY_THUMB = "thumb_url"
    private const val KEY_BIG = "big_url"
    private const val KEY_ORIG_THUMB = "orig_thumb_url"
    private const val KEY_ORIG_BIG = "orig_big_url"
    private const val KEY_LAST_PUSH_AT = "last_push_at"

    /** 自动写回最小间隔：20 分钟，避免学校每次同步都和客户端互相覆盖 */
    private const val PUSH_COOLDOWN_MS = 20 * 60 * 1000L

    private val ioScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val pushing = AtomicBoolean(false)

    /** 撤回时递增，使已在后台排队/飞行中的写回任务在发请求前主动放弃 */
    @Volatile
    private var generation: Int = 0

    private fun sp(context: Context) =
        context.applicationContext.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    private fun dir(context: Context): File =
        File(context.applicationContext.filesDir, "my_avatar")

    private fun thumbFile(context: Context) = File(dir(context), "thumb.jpg")
    private fun bigFile(context: Context) = File(dir(context), "big.jpg")

    private fun isActive(context: Context): Boolean {
        val s = sp(context)
        val ownerUid = s.getString(KEY_UID, "").orEmpty()
        return s.getBoolean(KEY_ENABLED, false) &&
            ownerUid.isNotBlank() &&
            ownerUid == Session.userId
    }

    /** 上传成功后落盘本地图并开启保护（必须在 IO 线程调用） */
    fun onAvatarUploaded(
        context: Context,
        thumbUrl: String,
        bigUrl: String,
        thumbJpg: ByteArray,
        bigJpg: ByteArray,
        prevThumbUrl: String = "",
        prevBigUrl: String = "",
    ) {
        val ctx = context.applicationContext
        writeAtomic(thumbFile(ctx), thumbJpg)
        writeAtomic(bigFile(ctx), bigJpg)
        val editor = sp(ctx).edit()
            .putBoolean(KEY_ENABLED, true)
            .putString(KEY_UID, Session.userId)
            .putString(KEY_THUMB, thumbUrl)
            .putString(KEY_BIG, bigUrl)
            .putLong(KEY_LAST_PUSH_AT, 0L)
        // 学校原版地址只在还没记录过时保存一次，避免第二次换头像把上一张自定义图误当原版
        val savedOrig = sp(ctx).getString(KEY_ORIG_THUMB, "").orEmpty()
        if (savedOrig.isBlank()) {
            val candidate = when {
                isSchoolPhotoUrl(prevThumbUrl) -> prevThumbUrl
                else -> ""
            }
            if (candidate.isNotBlank()) {
                editor.putString(KEY_ORIG_THUMB, candidate)
                editor.putString(
                    KEY_ORIG_BIG,
                    prevBigUrl.takeIf { isSchoolPhotoUrl(it) }.orEmpty().ifBlank { candidate },
                )
            }
        }
        editor.apply()
    }

    fun hasPinnedAvatar(): Boolean = isActive(AppContext.instance)

    data class RestoreOutcome(
        val serverOk: Boolean,
        val thumbUrl: String,
        val bigUrl: String,
    )

    /**
     * 撤回自定义头像并恢复学校原版（必须在 IO 线程调用）：
     * 1. 尽力把服务端 `portrait` 写回学校原图（优先用首次改头像前记录的原版地址；
     *    若服务端本身已是 `userphoto` 学校照片，则视为已是原版，无需写入）；
     * 2. 无论服务端写入成功与否，都关闭本地锁定与自动写回、删除本地自定义头像文件，
     *    让本机立刻回到跟随服务端学校头像的状态。
     */
    fun restoreSchoolOriginal(context: Context): RestoreOutcome {
        val ctx = context.applicationContext
        generation++
        val s = sp(ctx)
        val origT = s.getString(KEY_ORIG_THUMB, "").orEmpty()
        val origB = s.getString(KEY_ORIG_BIG, "").orEmpty()

        val server = runCatching { AvatarChanger.currentServerPortrait() }.getOrNull()
        val serverT = server?.first.orEmpty()
        val serverB = server?.second.orEmpty()

        // 目标原版地址：优先历史记录的原版；没有记录时若服务端已是学校照片则用服务端当前值
        var targetT = origT
        var targetB = origB.ifBlank { origT }
        if (targetT.isBlank() && isSchoolPhotoUrl(serverT)) {
            targetT = serverT
            targetB = serverB.ifBlank { serverT }
        }

        val serverOk: Boolean = try {
            when {
                server != null && targetT.isBlank() -> true // 服务端已是学校照片（同步已刷回）
                server != null && serverT == targetT -> true // 服务端本来就还是这个原版地址
                targetT.isNotBlank() ->
                    runCatching { AvatarChanger.reapplyPortrait(targetT, targetB) }.getOrDefault(false)
                else -> false
            }
        } catch (e: Throwable) {
            if (e is kotlinx.coroutines.CancellationException) throw e
            false
        }

        val finalThumb = targetT.ifBlank { serverT }
        val finalBig = (targetB.ifBlank { targetT }).ifBlank { serverB.ifBlank { serverT } }

        // 清掉保护开关、原版/自定义 URL 记录与本地图片文件
        s.edit().clear().apply()
        runCatching { dir(ctx).deleteRecursively() }
        Session.avatarUrl = finalBig.ifBlank { finalThumb }
        Session.avatarFetchedAt = System.currentTimeMillis()
        generation++
        pushing.set(false)
        return RestoreOutcome(serverOk = serverOk, thumbUrl = finalThumb, bigUrl = finalBig)
    }

    private fun isSchoolPhotoUrl(url: String): Boolean =
        url.contains("userphoto", ignoreCase = true)

    /** 自己头像的展示地址：优先本地持久化文件（离线/校外也能秒出），没有本地文件才退回 pinned URL */
    fun selfDisplayUrl(): String? {
        val ctx = AppContext.instance
        if (!isActive(ctx)) return null
        localBigUri(ctx)?.let { return it }
        val s = sp(ctx)
        return s.getString(KEY_BIG, "").orEmpty().ifBlank { s.getString(KEY_THUMB, "").orEmpty() }
            .takeIf { it.isNotBlank() }
    }

    /** 把「我」的资料里头像字段替换为本地锁定头像（供 UserInfoCache / UI 层统一使用） */
    fun applyToBrief(brief: StaffBrief): StaffBrief {
        val ctx = AppContext.instance
        if (!isActive(ctx) || brief.id != Session.userId) return brief
        val big = localBigUri(ctx)
        val thumb = run {
            val f = thumbFile(ctx)
            if (f.exists() && f.length() > 0L) Uri.fromFile(f).toString() else null
        } ?: big
        val fallbackBig = sp(ctx).getString(KEY_BIG, "").orEmpty()
        return brief.copy(
            portrait_url = thumb ?: brief.portrait_url,
            portrait_big_url = (big ?: fallbackBig.takeIf { it.isNotBlank() }) ?: brief.portrait_big_url,
        )
    }

    /**
     * 网络拉到一条本人资料时调用：若服务端头像已被组织架构同步覆盖，后台自动写回。
     * 非本人、未开启保护、服务端仍为新头像或处于冷却期内都直接返回。
     */
    fun onServerBrief(brief: StaffBrief?) {
        if (brief == null || brief.id != Session.userId || brief.id.isNullOrBlank()) return
        val ctx = AppContext.instance
        if (!isActive(ctx)) return
        val serverThumb = brief.portrait_url.orEmpty()
        val serverBig = brief.portrait_big_url.orEmpty()
        if (serverMatches(ctx, serverThumb, serverBig)) return

        val now = System.currentTimeMillis()
        val s = sp(ctx)
        val lastPush = s.getLong(KEY_LAST_PUSH_AT, 0L)
        if (now - lastPush < PUSH_COOLDOWN_MS) return
        if (!pushing.compareAndSet(false, true)) return
        // 先记时间再进协程：避免连续几批响应同时触发多次 PUT
        s.edit().putLong(KEY_LAST_PUSH_AT, now).apply()

        val pinnedThumb = s.getString(KEY_THUMB, "").orEmpty()
        val pinnedBig = s.getString(KEY_BIG, "").orEmpty()
        val gen = generation
        ioScope.launch {
            try {
                if (generation != gen || !isActive(ctx) || Session.userId.isBlank()) return@launch
                val ok = runCatching {
                    AvatarChanger.reapplyPortrait(pinnedThumb, pinnedBig)
                }.getOrDefault(false)
                if (ok || generation != gen) return@launch

                // URL 可能已被媒体服务回收：用本地持久化的 JPEG 重新上传一次
                val local = bigFile(ctx)
                if (local.exists() && local.length() > 0L) {
                    runCatching { AvatarChanger.change(ctx, Uri.fromFile(local)) }
                        .onFailure { e ->
                            if (e.isCancellation) return@launch
                            Diagnostics.record(ctx, "MyAvatarGuard", e)
                        }
                }
            } finally {
                pushing.set(false)
            }
        }
    }

    private fun serverMatches(context: Context, serverThumb: String, serverBig: String): Boolean {
        val s = sp(context)
        val pT = s.getString(KEY_THUMB, "").orEmpty()
        val pB = s.getString(KEY_BIG, "").orEmpty()
        val candidates = setOf(pT, pB).filter { it.isNotBlank() }
        if (candidates.isEmpty()) return true
        if (serverThumb.isNotBlank()) return serverThumb in candidates
        if (serverBig.isNotBlank()) return serverBig in candidates
        return false
    }

    private fun localBigUri(context: Context): String? {
        val f = bigFile(context)
        return if (f.exists() && f.length() > 0L) Uri.fromFile(f).toString() else null
    }

    /** 先写临时文件再原子替换，避免 UI 线程读到写了一半的图片 */
    private fun writeAtomic(target: File, bytes: ByteArray) {
        target.parentFile?.mkdirs()
        val tmp = File(target.parentFile, target.name + ".tmp")
        tmp.writeBytes(bytes)
        try {
            Files.move(
                tmp.toPath(),
                target.toPath(),
                StandardCopyOption.REPLACE_EXISTING,
                StandardCopyOption.ATOMIC_MOVE,
            )
        } catch (_: Exception) {
            Files.move(tmp.toPath(), target.toPath(), StandardCopyOption.REPLACE_EXISTING)
        }
    }
}
