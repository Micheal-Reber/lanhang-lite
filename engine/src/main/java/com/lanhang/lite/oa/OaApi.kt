package com.lanhang.lite.oa

import com.google.gson.reflect.TypeToken
import com.lanhang.lite.engine.R
import com.lanhang.lite.core.ApiException
import com.lanhang.lite.core.TextRef
import com.lanhang.lite.net.ApiClient
import com.lanhang.lite.net.ApiResponse
import com.lanhang.lite.net.RceApi
import com.lanhang.lite.net.isJwtFresh
import com.lanhang.lite.session.Session
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody

/**
 * 网上办事大厅（工作台）的接口。
 *
 * 契约（实测 + 工作台 H5 源码，见 `docs/oa-hall-and-campus-network-research.md`）：
 *
 * - 列表 `POST /api/apps/all` body `{"state":[0,1]}` —— **必须带 RCE 会话 Cookie**，
 *   无会话时返回 `{"code":10108,"msg":"no login"}`，不是公开接口；
 * - 单应用 `GET /api/apps/{id}` —— 下架的应用会返回非 10000；
 * - 打开令牌 `GET /api/apps/getAppToken/{id}` —— **一次性**，退出再进必须重新取，
 *   复用会导致应用页 401（见 [RceApi.getAppToken]）。
 *
 * 全是阻塞调用，调用方必须放在 `Dispatchers.IO`。
 */
object OaApi {
    private val JSON = "application/json;charset=utf-8".toMediaType()

    /** 工作台应用列表（基础应用 + 其他应用 + 分类） */
    fun apps(): OaAppsAll =
        execute(
            Request.Builder()
                .url(ApiClient.BASE_URL + ApiClient.API_PREFIX + "/apps/all")
                .post("""{"state":[0,1]}""".toRequestBody(JSON))
                .withCookie()
                .build()
        )

    /** 单个应用的详情（宫格已带 `home_page_url`，这里只用于兜底） */
    fun appInfo(appId: String): OaApp =
        execute(
            Request.Builder()
                .url(ApiClient.BASE_URL + ApiClient.API_PREFIX + "/apps/$appId")
                .get()
                .withCookie()
                .build()
        )

    /**
     * 收藏的应用 id。服务端只读（写入接口未逆向），失败时返回空表：
     * 宫格把收藏当成「置顶」的加分项，拿不到就按原始顺序排，不影响主流程。
     */
    fun favorites(): List<String> = try {
        execute<OaFavorites>(
            Request.Builder()
                .url(ApiClient.BASE_URL + ApiClient.API_PREFIX + "/apps/favorites")
                .get()
                .withCookie()
                .build()
        ).apps.orEmpty()
    } catch (e: ApiException) {
        emptyList()
    }

    /** 打开应用用的一次性令牌；拿不到就返回 null（上层不带 Token 打开） */
    fun appToken(appId: String): String? =
        runCatching { RceApi.getAppToken(appId) }.getOrNull()?.takeIf { it.isNotBlank() }

    /**
     * [appToken] 拿不到时的退路：改用（必要时先刷新的）ldapToken。
     *
     * **必须判有效期**：`ldapToken` 约 2 小时过期，过期的拿去做 Token 头，
     * 网关一律回 `Error.aspx?code=4000`（客户端身份鉴权失败），界面上只是一张错误页，
     * 完全看不出是令牌过期（2026-10-26 实测）。
     */
    fun freshLdapToken(): String? = runCatching {
        Session.ldapToken.takeIf { isJwtFresh(it) }
            ?: RceApi.getLdapToken()?.takeIf { it.isNotBlank() }?.also { Session.ldapToken = it }
    }.getOrNull()

    private fun Request.Builder.withCookie(): Request.Builder = apply {
        ApiClient.cookieHeader()?.let { header("Cookie", it) }
    }

    private inline fun <reified T> execute(request: Request): T {
        ApiClient.http.newCall(request).execute().use { resp ->
            val text = resp.body?.string().orEmpty()
            val parsed: ApiResponse<T> = try {
                ApiClient.gson.fromJson(text, object : TypeToken<ApiResponse<T>>() {}.type)
            } catch (e: Exception) {
                throw ApiException(-1, TextRef.Res(R.string.error_payload_invalid, text.take(200)))
            }
            if (!parsed.isSuccess) throw apiError(parsed.code, parsed.msg, resp.code)
            @Suppress("UNCHECKED_CAST")
            return parsed.result as T
        }
    }

    /**
     * 业务错误码翻译。
     *
     * `10108` = 没有有效会话（实测未登录时就是这个码）。这里给一句人能看懂的提示，
     * 而不是把 "no login" 直接抛给用户——失败原因通常是退出登录后会话失效，重登即可。
     */
    private fun apiError(code: Int?, msg: String?, httpCode: Int): ApiException = when {
        code == 10108 -> ApiException(10108, TextRef.Res(R.string.oa_hall_no_login))
        code != null -> ApiException(
            code,
            msg?.takeIf { it.isNotBlank() }?.let { TextRef.Raw(it) }
                ?: TextRef.Res(R.string.error_request_failed_code, code)
        )

        else -> ApiException(httpCode, TextRef.Res(R.string.error_request_failed_code, httpCode))
    }
}
