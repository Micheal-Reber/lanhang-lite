package com.lanhang.lite.net

import java.io.IOException
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.Request

/**
 * 统一身份网关（`go.nchu.edu.cn`）带 `Token` 头的握手请求，**手动跟随重定向**。
 *
 * 为什么不直接用 OkHttp 默认的自动跟随：
 * 1. OkHttp 跨域重定向只剥离 `Authorization` 头，**不剥离自定义 `Token` 头**。
 *    一旦网关返回 302（或被篡改），`ldapToken` 会被原样发给 `miniapp` / `lib-zw` 等
 *    明文 http 落地页，甚至被引到非校内服务器。
 * 2. `Token`（ldapToken）本来就是**网关鉴权专用**的：落地子系统靠 302 URL 里的
 *    `signtext`/`uid` 和自己的会话 Cookie 鉴权，根本不需要也不应该收到 `Token` 头。
 *
 * 这里的规则：
 * - 只有第一跳（`https://go.nchu.edu.cn`）携带 `Token` / `Version` / `DeviceID`；
 * - 后续每一跳只带 `User-Agent`，Cookie 由 [ApiClient.http] 的 CookieJar 自动维护；
 * - 跳转目标必须仍在 `*.nchu.edu.cn` 内（防 open redirect 泄露 URL 里的 `signtext`）；
 * - 对 `http://go.nchu.edu.cn` 的跳转向自动升级为 `https`。
 */
internal object GatewayAuth {
    private const val MAX_REDIRECTS = 8

    class Result(val code: Int, val body: String, val finalUrl: HttpUrl)

    fun get(
        startUrl: String,
        token: String,
        version: String,
        deviceId: String,
        ua: String,
    ): Result {
        val client = ApiClient.http.newBuilder()
            .followRedirects(false)
            .followSslRedirects(false)
            .build()

        var current = startUrl.toHttpUrl()
        current = upgradeGoScheme(current)
        var isFirstHop = true

        repeat(MAX_REDIRECTS + 1) {
            val builder = Request.Builder()
                .url(current)
                .header("User-Agent", ua)
                .get()
            if (isFirstHop) {
                builder.header("Token", token)
                    .header("Version", version)
                    .header("DeviceID", deviceId)
            }
            client.newCall(builder.build()).execute().use { resp ->
                val body = resp.body?.string().orEmpty()
                val location = resp.header("Location")
                if (resp.code in 300..399 && !location.isNullOrBlank()) {
                    val next = current.resolve(location)
                        ?: throw IOException("无法解析网关跳转地址: $location")
                    if (!isCampusHost(next.host)) {
                        throw IOException("拒绝跳转到非校内域: ${next.host}")
                    }
                    current = upgradeGoScheme(next)
                    isFirstHop = false
                    return@repeat
                }
                return Result(resp.code, body, resp.request.url)
            }
        }
        throw IOException("网关重定向次数超过上限 ($MAX_REDIRECTS)")
    }

    private fun isCampusHost(host: String): Boolean =
        host.equals("nchu.edu.cn", ignoreCase = true) ||
            host.endsWith(".nchu.edu.cn", ignoreCase = true)

    private fun upgradeGoScheme(url: HttpUrl): HttpUrl =
        if (url.scheme == "http" && url.host.equals("go.nchu.edu.cn", ignoreCase = true)) {
            url.newBuilder().scheme("https").build()
        } else {
            url
        }
}
