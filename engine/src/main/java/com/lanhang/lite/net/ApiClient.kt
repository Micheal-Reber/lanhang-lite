package com.lanhang.lite.net

import android.content.Context
import com.google.gson.Gson
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.TimeUnit
import okhttp3.Cookie
import okhttp3.CookieJar
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.OkHttpClient

object ApiClient {
    const val BASE_URL = "https://nginx-1.app.nchu.edu.cn"
    const val API_PREFIX = "/api"

    lateinit var http: OkHttpClient
        private set
    val gson: Gson = Gson()

    private val cookies = ConcurrentHashMap<String, Cookie>()
    private var debugContext: Context? = null
    private var cookieSp: android.content.SharedPreferences? = null

    /**
     * 本模块内部取 Context 的唯一入口（由 [init] 注入）。
     *
     * 模块不能反向依赖 app 的 `AppContext`，否则 aar 会绕回公开仓的代码。
     * 未初始化就调用属于启动顺序错误，直接抛比静默拿默认值更容易定位。
     */
    internal fun requireContext(): Context =
        debugContext ?: error("ApiClient.init(context) 尚未调用")

    private data class StoredCookie(
        val domain: String? = null,
        val name: String? = null,
        val value: String? = null,
        val path: String? = null,
        val expiresAt: Long = 0,
        val secure: Boolean = false,
        val httpOnly: Boolean = false
    )

    private fun cookieKey(domain: String, name: String, path: String): String =
        "$domain|$name|$path"

    fun init(context: Context) {
        debugContext = context.applicationContext
        cookieSp = context.getSharedPreferences("lanhang_cookies", Context.MODE_PRIVATE)
        loadCookies()
        http = OkHttpClient.Builder()
            .connectTimeout(20, TimeUnit.SECONDS)
            .readTimeout(30, TimeUnit.SECONDS)
            .writeTimeout(30, TimeUnit.SECONDS)
            .cookieJar(object : CookieJar {
                override fun saveFromResponse(url: HttpUrl, list: List<Cookie>) {
                    for (cookie in list) {
                        val key = cookieKey(cookie.domain, cookie.name, cookie.path)
                        val legacyKey = "${cookie.domain}|${cookie.name}"
                        if (cookie.expiresAt > System.currentTimeMillis()) {
                            cookies[key] = cookie
                            persist(cookie, key, legacyKey)
                        } else {
                            cookies.remove(key)
                            cookies.remove(legacyKey)
                            cookieSp?.edit()?.remove(key)?.remove(legacyKey)?.apply()
                        }
                        appendDebug("SET $url -> ${cookie.name} (domain=${cookie.domain}, path=${cookie.path}, expiresAt=${cookie.expiresAt})")
                    }
                }

                override fun loadForRequest(url: HttpUrl): List<Cookie> {
                    return cookies.values.filter { it.matches(url) }
                }
            })
            .build()
    }

    private fun loadCookies() {
        val sp = cookieSp ?: return
        for ((_, raw) in sp.all) {
            try {
                val stored = gson.fromJson(raw as? String ?: continue, StoredCookie::class.java)
                if (stored?.name == null || stored.domain == null) continue
                if (stored.expiresAt in 1 until System.currentTimeMillis()) continue
                val path = stored.path ?: "/"
                val builder = Cookie.Builder()
                    .name(stored.name)
                    .value(stored.value.orEmpty())
                    .path(path)
                    .domain(stored.domain)
                if (stored.secure) builder.secure()
                if (stored.httpOnly) builder.httpOnly()
                if (stored.expiresAt > 0) builder.expiresAt(stored.expiresAt)
                cookies[cookieKey(stored.domain, stored.name, path)] = builder.build()
            } catch (_: Exception) {
            }
        }
    }

    private fun persist(cookie: Cookie, key: String, legacyKey: String) {
        val stored = StoredCookie(
            domain = cookie.domain,
            name = cookie.name,
            value = cookie.value,
            path = cookie.path,
            expiresAt = cookie.expiresAt,
            secure = cookie.secure,
            httpOnly = cookie.httpOnly
        )
        cookieSp?.edit()
            ?.remove(legacyKey)
            ?.putString(key, gson.toJson(stored))
            ?.apply()
    }

    /**
     * Cookie 变更的调试日志。
     *
     * 两个约束：
     * 1. **release 不写**。这个文件里是完整的 Cookie 明文（含会话凭据），
     *    留在用户的存储里没好处 —— 排查问题靠的是可复现的日志，不是落盘的凭证。
     * 2. **有上限**。原来是无脑 append，每次 Cookie 变化都追加一行，
     *    实测长到 91KB 还在涨。超过上限就整个重写（保留头部信息即可）。
     */
    private fun appendDebug(line: String) {
        try {
            val ctx = debugContext ?: return
            if (!isDebuggable(ctx)) return
            val file = java.io.File(ctx.filesDir, "cookies_debug.txt")
            if (file.exists() && file.length() > DEBUG_LOG_MAX_BYTES) {
                file.writeText("(truncated)\n")
            }
            file.appendText(line + "\n")
        } catch (_: Exception) {
        }
    }

    /** 只在可调试的安装包（debug / 带 debuggable 标记）里生效 */
    internal fun isDebuggable(context: Context): Boolean =
        (context.applicationInfo.flags and
            android.content.pm.ApplicationInfo.FLAG_DEBUGGABLE) != 0

    private const val DEBUG_LOG_MAX_BYTES = 64L * 1024

    fun cookieHeader(): String? {
        if (cookies.isEmpty()) return null
        return cookies.values.joinToString("; ") { "${it.name}=${it.value}" }
    }

    fun allCookies(): Map<String, String> {
        return cookies.values.groupBy { it.domain }
            .mapValues { (_, list) -> list.joinToString("; ") { "${it.name}=${it.value}" } }
    }

    /**
     * 是否已经拿到小程序侧的会话 Cookie。
     *
     * 判断依赖具体域名，所以留在本模块内 —— 放在业务层就要把域名写回公开代码，
     * 前面做的一切就白费了。
     */
    fun hasMiniappSession(): Boolean =
        cookies.values.any { it.domain.contains("miniapp", ignoreCase = true) }

    fun clearCookies() {
        cookies.clear()
        cookieSp?.edit()?.clear()?.apply()
    }

    /** 只清 miniapp 会话 Cookie，保留 RCE 等其他域会话 */
    fun clearMiniappCookies() {
        clearCookiesMatching("miniapp")
    }

    /**
     * 按域关键词清 Cookie，用于单个子系统的会话失效重登。
     *
     * 例：图书馆座位系统在 `lib-zw.lib.nchu.edu.cn`，会话 Cookie（`AppClient/uid/auth`）
     * 与蓝航 OA 完全独立，失效时只清它、不影响统一身份。
     */
    fun clearCookiesMatching(domainPart: String) {
        val it = cookies.entries.iterator()
        while (it.hasNext()) {
            val e = it.next()
            if (e.key.contains(domainPart)) {
                it.remove()
                cookieSp?.edit()?.remove(e.key)?.apply()
            }
        }
    }

    // 融云圈鉴权需要登录会话 cookie 的“值部分”（官方 MainActivity:252-257 取 = 后面的值）
    // 官方 HttpClientHelper.getCookie(): cookieStore.get(URI("https://nginx-1.app.nchu.edu.cn/api/"))
    // 登录下发的 RCESESSIONID path=/api，必须用 /api/ 探测 URL 才能匹配到（用根路径会漏掉）
    fun firstSessionCookieValue(): String? {
        val probe = (BASE_URL + "/api/").toHttpUrl()
        val list = cookies.values.filter { it.matches(probe) }
        try {
            // 同 appendDebug：这份文件也是 Cookie 明文，release 不写
            val ctx = debugContext
            if (ctx != null && isDebuggable(ctx)) {
                val dir = ctx.filesDir
                java.io.File(dir, "cookies_candidates.txt").writeText(
                    buildString {
                        appendLine("=== candidates for $probe ===")
                        list.forEach { appendLine("${it.name}=${it.value} (domain=${it.domain}, path=${it.path})") }
                    }
                )
            }
        } catch (_: Exception) {
        }
        return list.firstOrNull { it.name.equals("RCESESSIONID", ignoreCase = true) }?.value
            ?: list.firstOrNull { it.name.equals("JSESSIONID", ignoreCase = true) }?.value
            ?: list.firstOrNull()?.value
    }
}
