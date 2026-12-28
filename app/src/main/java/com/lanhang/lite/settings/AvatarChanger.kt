package com.lanhang.lite.settings

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Matrix
import android.media.ExifInterface
import android.net.Uri
import com.google.gson.JsonObject
import com.google.gson.JsonParser
import com.lanhang.lite.R
import com.lanhang.lite.core.ApiException
import com.lanhang.lite.core.TextRef
import com.lanhang.lite.net.ApiClient
import com.lanhang.lite.net.RceApi
import com.lanhang.lite.session.Session
import java.io.ByteArrayOutputStream
import java.io.File
import java.util.concurrent.TimeUnit
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.MultipartBody
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.asRequestBody
import okhttp3.RequestBody.Companion.toRequestBody

/**
 * 修改蓝航账号头像（官方 App 没有入口，服务端接口对本人开放）。
 *
 * 顺序与接口约束来自实测文档：
 * 1. `GET /api/staffs/{uid}` 记录原 `portrait_url` / `portrait_big_url`（回滚依据）
 * 2. `GET /api/user/get_image_token` 拿临时上传令牌（复用工作圈上传同一接口）
 * 3. `POST <媒体服务上传地址>` multipart：`token` + `file`，两档分别 512×512 与 1024×1024 居中方形
 * 4. `PUT /api/staffs/{uid}/portrait` body 同时带 `portrait_url` 与 `portrait_big_url`（两个字段独立，必须一起写）
 * 5. 回读 `GET /api/staffs/{uid}` 确认生效；若 PUT 超时/报错也先回读，避免「其实已经写成功却报失败」
 *
 * 注意：学校组织架构定时同步可能把 staff 头像覆盖回原值。
 * 上传确认成功后交给 [MyAvatarGuard] 把图片落盘并锁定本地显示、检测到服务端被改回时自动写回。
 */
object AvatarChanger {
    private val JSON_MEDIA_TYPE = "application/json; charset=utf-8".toMediaType()

    private val uploadHttp = OkHttpClient.Builder()
        .connectTimeout(20, TimeUnit.SECONDS)
        .readTimeout(40, TimeUnit.SECONDS)
        .writeTimeout(60, TimeUnit.SECONDS)
        .build()

    data class Result(
        val thumbUrl: String,
        val bigUrl: String,
    ) {
        val displayUrl: String get() = bigUrl.ifBlank { thumbUrl }
    }

    private class UploadOutcome(
        val result: Result,
        val thumbJpg: ByteArray,
        val bigJpg: ByteArray,
        val prevThumbUrl: String,
        val prevBigUrl: String,
    )

    /** 给确认弹窗生成预览：已按 EXIF 转正并居中裁成正方形（最长 [size] 像素） */
    fun previewSquare(context: Context, uri: Uri, size: Int = 512): Bitmap {
        val src = decodeOrientedSquare(context, uri, targetHint = size)
        if (src.width == size && src.height == size) return src
        val scaled = Bitmap.createScaledBitmap(src, size, size, true)
        src.recycle()
        return scaled
    }

    /** 同步执行完整上传链路；必须在 IO 线程调用 */
    fun change(context: Context, uri: Uri): Result {
        val outcome = changeInternal(context, uri)
        runCatching {
            MyAvatarGuard.onAvatarUploaded(
                context,
                outcome.result.thumbUrl,
                outcome.result.bigUrl,
                outcome.thumbJpg,
                outcome.bigJpg,
                outcome.prevThumbUrl,
                outcome.prevBigUrl,
            )
        }
        return outcome.result
    }

    /**
     * 用已上传好的两档 URL 重新 PUT 一次头像字段（学校组织架构同步把头像覆盖回去时调用），
     * 不需要重新上传图片字节。必须在 IO 线程调用。
     */
    fun reapplyPortrait(thumbUrl: String, bigUrl: String): Boolean {
        val uid = Session.userId.takeIf { it.isNotBlank() } ?: return false
        val t = thumbUrl.ifBlank { bigUrl }
        val b = bigUrl.ifBlank { thumbUrl }
        if (t.isBlank() || b.isBlank()) return false
        val payload = JsonObject().apply {
            addProperty("portrait_url", t)
            addProperty("portrait_big_url", b)
        }.toString()
        runCatching { putPortrait(uid, payload) }
        // PUT 可能超时但实际已写入，统一以回读结果为准（与 change 的回读策略一致）
        val after = runCatching { readStaff(uid) }.getOrNull() ?: return false
        val rt = after.get("portrait_url")?.asStringOrNull().orEmpty()
        val rb = after.get("portrait_big_url")?.asStringOrNull().orEmpty()
        return rt == t && rb == b
    }

    private fun changeInternal(context: Context, uri: Uri): UploadOutcome {
        val uid = Session.userId.takeIf { it.isNotBlank() }
            ?: throw ApiException(-3, TextRef.Res(R.string.user_profile_not_found))

        // 先解码一次，同时产出两档字节，避免重复读相册 URI
        val square = decodeOrientedSquare(context, uri, targetHint = 1024)
        val thumbJpg = try {
            squareToJpeg(square, 512, quality = 90)
        } catch (t: Throwable) {
            square.recycle()
            throw t
        }
        val bigJpg = try {
            squareToJpeg(square, 1024, quality = 90)
        } finally {
            square.recycle()
        }

        // 4.1 读取本人资料，留旧地址做回滚依据
        val before = readStaff(uid)
        val oldThumb = before?.get("portrait_url")?.asStringOrNull().orEmpty()
        val oldBig = before?.get("portrait_big_url")?.asStringOrNull().orEmpty()

        // 4.2 + 4.3 每个尺寸单独取一次上传令牌，避免一次性令牌被第二次上传拒绝
        val thumbUrl = uploadOne(context, thumbJpg, 512)
        val bigUrl = uploadOne(context, bigJpg, 1024)

        // 4.4 写入头像字段（两个一起写）
        val payload = JsonObject().apply {
            addProperty("portrait_url", thumbUrl)
            addProperty("portrait_big_url", bigUrl)
        }.toString()

        try {
            putPortrait(uid, payload)
        } catch (e: Exception) {
            // PUT 超时/断连不代表服务端没写进去：先回读确认，确未生效才考虑回滚
            val afterError = runCatching { readStaff(uid) }.getOrNull()
            val t = afterError?.get("portrait_url")?.asStringOrNull().orEmpty()
            val b = afterError?.get("portrait_big_url")?.asStringOrNull().orEmpty()
            if (t == thumbUrl && b == bigUrl) {
                return UploadOutcome(Result(t, b), thumbJpg, bigJpg, oldThumb, oldBig)
            }
            if ((t.isNotBlank() && t != oldThumb) || (b.isNotBlank() && b != oldBig)) {
                // 只写进去了一半或字段异常：拿旧值回滚（旧值为空则不写空串，保留现状交给用户重试）
                if (oldThumb.isNotBlank() && oldBig.isNotBlank()) {
                    runCatching {
                        val rollback = JsonObject().apply {
                            addProperty("portrait_url", oldThumb)
                            addProperty("portrait_big_url", oldBig)
                        }.toString()
                        putPortrait(uid, rollback)
                    }
                }
            }
            throw e
        }

        // 4.5 回读确认
        var lastT = thumbUrl
        var lastB = bigUrl
        repeat(4) { attempt ->
            if (attempt > 0) Thread.sleep(600)
            val after = runCatching { readStaff(uid) }.getOrNull()
            val t = after?.get("portrait_url")?.asStringOrNull().orEmpty()
            val b = after?.get("portrait_big_url")?.asStringOrNull().orEmpty()
            if (t.isNotBlank()) lastT = t
            if (b.isNotBlank()) lastB = b
            val matches = (t == thumbUrl && b == bigUrl) ||
                (t.isNotBlank() && b.isNotBlank() && t != oldThumb && b != oldBig)
            if (matches) {
                return UploadOutcome(
                    Result(t.ifBlank { thumbUrl }, b.ifBlank { bigUrl }), thumbJpg, bigJpg, oldThumb, oldBig,
                )
            }
        }
        // 回读仍不一致：字段已非空就按新上传地址展示，但交给下次刷新对齐
        return UploadOutcome(Result(thumbUrl, bigUrl), thumbJpg, bigJpg, oldThumb, oldBig)
    }

    /** 读服务端当前保存的两档头像 URL（IO 线程调用）；读不到返回 null */
    fun currentServerPortrait(): Pair<String, String>? {
        val uid = Session.userId.takeIf { it.isNotBlank() } ?: return null
        val obj = runCatching { readStaff(uid) }.getOrNull() ?: return null
        val t = obj.get("portrait_url")?.asStringOrNull().orEmpty()
        val b = obj.get("portrait_big_url")?.asStringOrNull().orEmpty()
        return t to b
    }

    private fun readStaff(uid: String): JsonObject? {
        val req = gatewayBuilder("/staffs/$uid").get().build()
        ApiClient.http.newCall(req).execute().use { resp ->
            val text = resp.body?.string().orEmpty()
            if (!resp.isSuccessful) return null
            val obj = runCatching { JsonParser.parseString(text).asJsonObject }.getOrNull()
                ?: return null
            if (obj.get("code")?.let { it.isJsonPrimitive && it.asInt == 10000 } != true) return null
            return obj.getAsJsonObject("result")
        }
    }

    private fun putPortrait(uid: String, body: String) {
        val req = gatewayBuilder("/staffs/$uid/portrait")
            .put(body.toRequestBody(JSON_MEDIA_TYPE))
            .build()
        ApiClient.http.newCall(req).execute().use { resp ->
            val text = resp.body?.string().orEmpty()
            val obj = runCatching { JsonParser.parseString(text).asJsonObject }.getOrNull()
            val code = obj?.get("code")?.let { p -> runCatching { p.asInt }.getOrNull() }
            if (!resp.isSuccessful || code != 10000) {
                val msg = obj?.get("msg")?.asStringOrNull()
                    ?: obj?.get("message")?.asStringOrNull()
                    ?: text.take(120)
                throw ApiException(code ?: resp.code, TextRef.Raw(msg.ifBlank { resp.code.toString() }))
            }
        }
    }

    private fun gatewayBuilder(path: String): Request.Builder {
        val builder = Request.Builder()
            .url(ApiClient.BASE_URL + ApiClient.API_PREFIX + path)
            .header("User-Agent", "okhttp/3.6.0")
        ApiClient.cookieHeader()?.let { builder.header("Cookie", it) }
        Session.token.takeIf { it.isNotBlank() }?.let { builder.header("authorization", it) }
        return builder
    }

    private fun uploadOne(context: Context, bytes: ByteArray, size: Int): String {
        val config = RceApi.configurationAll().features?.mediaServer
        val token = RceApi.getImageUploadToken()
        val tokenValue = token.token?.takeIf { it.isNotBlank() }
            ?: throw ApiException(-3, TextRef.Res(R.string.error_image_token_empty))
        val uploadUrl = config?.uploadUrls?.firstOrNull { it.isNotBlank() }
            ?: token.server?.let { "http://$it" }
            ?: throw ApiException(-3, TextRef.Res(R.string.error_image_upload_url))
        val downloadBase = config?.downloadUrls?.firstOrNull { it.isNotBlank() }
            ?: token.domain?.let { "http://$it" }
            ?: throw ApiException(-3, TextRef.Res(R.string.error_image_access_url))

        val fileName = "portrait_${size}_${System.currentTimeMillis()}_${(1000..9999).random()}.jpg"
        val temp = File(context.cacheDir, fileName)
        try {
            temp.writeBytes(bytes)
            val form = MultipartBody.Builder()
                .setType(MultipartBody.FORM)
                .addFormDataPart("token", tokenValue)
                .addFormDataPart("key", fileName)
                .addFormDataPart("file", fileName, temp.asRequestBody("image/jpeg".toMediaType()))
                .build()
            val request = Request.Builder().url(uploadUrl).post(form).build()
            uploadHttp.newCall(request).execute().use { response ->
                val body = response.body?.string().orEmpty()
                if (!response.isSuccessful) {
                    throw ApiException(
                        -3,
                        TextRef.Res(R.string.error_image_upload_failed, response.code, body.take(120)),
                    )
                }
                val root = runCatching { JsonParser.parseString(body).asJsonObject }.getOrNull()
                    ?: throw ApiException(-3, TextRef.Res(R.string.error_image_invalid))
                val node = root.getAsJsonObject("rc_url")
                    ?: root.getAsJsonObject("re_url")
                    ?: root
                val path = node.get("path")?.asStringOrNull()?.takeIf { it.isNotBlank() }
                    ?: root.get("url")?.asStringOrNull()?.takeIf { it.isNotBlank() }
                    ?: throw ApiException(-3, TextRef.Res(R.string.error_image_access_url))
                return when {
                    path.startsWith("http://", true) || path.startsWith("https://", true) -> path
                    node.get("type")?.let { runCatching { it.asInt }.getOrNull() } == 1 -> path
                    else -> "${downloadBase.trimEnd('/')}/${path.trimStart('/')}"
                }
            }
        } finally {
            temp.delete()
        }
    }

    /** 解码（按目标尺寸采样防 OOM）→ 按 EXIF 转正 → 居中裁剪正方形 */
    private fun decodeOrientedSquare(context: Context, uri: Uri, targetHint: Int): Bitmap {
        val temp = File(context.cacheDir, "avatar_src_${System.currentTimeMillis()}.img")
        try {
            context.contentResolver.openInputStream(uri)?.use { input ->
                temp.outputStream().use { output -> input.copyTo(output) }
            } ?: throw ApiException(-3, TextRef.Res(R.string.error_image_read))

            val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            BitmapFactory.decodeFile(temp.absolutePath, bounds)
            if (bounds.outWidth <= 0 || bounds.outHeight <= 0) {
                throw ApiException(-3, TextRef.Res(R.string.error_image_invalid))
            }
            var sample = 1
            while (maxOf(bounds.outWidth, bounds.outHeight) / (sample * 2) >= targetHint) {
                sample *= 2
            }
            val raw = BitmapFactory.decodeFile(
                temp.absolutePath,
                BitmapFactory.Options().apply {
                    inSampleSize = sample
                    inPreferredConfig = Bitmap.Config.ARGB_8888
                },
            ) ?: throw ApiException(-3, TextRef.Res(R.string.error_image_decode))

            val orientation = ExifInterface(temp.absolutePath)
                .getAttributeInt(ExifInterface.TAG_ORIENTATION, ExifInterface.ORIENTATION_NORMAL)
            val rotation = when (orientation) {
                ExifInterface.ORIENTATION_ROTATE_90 -> 90f
                ExifInterface.ORIENTATION_ROTATE_180 -> 180f
                ExifInterface.ORIENTATION_ROTATE_270 -> 270f
                else -> 0f
            }
            val oriented = if (rotation == 0f) raw else {
                val m = Matrix().apply { postRotate(rotation) }
                Bitmap.createBitmap(raw, 0, 0, raw.width, raw.height, m, true).also { raw.recycle() }
            }
            val side = minOf(oriented.width, oriented.height)
            if (side <= 0) {
                oriented.recycle()
                throw ApiException(-3, TextRef.Res(R.string.error_image_invalid))
            }
            val x = (oriented.width - side) / 2
            val y = (oriented.height - side) / 2
            // 原图已是正方形时 createBitmap 直接返回原实例，不能 recycle
            val out = Bitmap.createBitmap(oriented, x, y, side, side)
            if (out !== oriented) oriented.recycle()
            return out
        } finally {
            temp.delete()
        }
    }

    private fun squareToJpeg(square: Bitmap, size: Int, quality: Int): ByteArray {
        val scaled = Bitmap.createScaledBitmap(square, size, size, true)
        try {
            val out = ByteArrayOutputStream()
            scaled.compress(Bitmap.CompressFormat.JPEG, quality, out)
            return out.toByteArray()
        } finally {
            scaled.recycle()
        }
    }

    private fun com.google.gson.JsonElement?.asStringOrNull(): String? =
        this?.takeIf { it.isJsonPrimitive }?.let { runCatching { it.asString }.getOrNull() }
}
