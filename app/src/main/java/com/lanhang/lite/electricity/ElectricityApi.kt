package com.lanhang.lite.electricity

import android.content.Context
import android.provider.Settings
import com.lanhang.lite.net.ApiClient
import com.lanhang.lite.oa.OaApi
import okhttp3.Request
import java.util.concurrent.TimeUnit

/**
 * 宿舍剩余电量（2026-12-09）。
 *
 * 数据链（已实测，见 AGENTS「查用电」一节）：
 * ```
 * GET https://go.nchu.edu.cn/?id=18     （带 Token: ldapToken，HTTPS，**不跟随重定向**）
 *   → 302 http://m.app.nchu.edu.cn/hq/RemainEle.aspx?uid=...&time=...&signtext=...
 *   → 该页是服务端渲染的 HTML（m.app 不支持 443），三个 <h3 class="info-txt"> 依次是 寝室 / 剩余 / 已用
 * ```
 * `signtext` 由网关生成，客户端不需要自己签名 —— 这也是为什么必须先拿 ldapToken
 * 再请求入口，而不能直接拼 RemainEle.aspx。
 *
 * 解析**不认颜色**（服务端给三个 h3 写了 `color:#ff9900/#6ac20b/#ff5f3e`，
 * 那是他们随手调的主题色，会变），只按 `info-txt` 的出现顺序取。
 */
object ElectricityApi {

    private const val ENTRY = "https://go.nchu.edu.cn/?id=18"
    private const val UA = "Mozilla/5.0 (Linux; Android 16) NchuApp/1.0.14"

    /** 解析结果（字段保留服务端原始字符串，`--` 之类的占位原样透传） */
    data class Status(
        val room: String,
        val remain: String,
        val used: String,
        val updatedAt: String,
        val memo: String,
    )

    /**
     * 拉一次电量。**必须在 IO 线程调用**（内部同步网络请求）。
     *
     * @return null = 拿不到（未登录 / 网关不给跳转 / 页面结构变了）
     */
    fun fetch(context: Context): Status? = runCatching {
        val token = OaApi.freshLdapToken() ?: return null
        val deviceId = Settings.Secure.getString(
            context.contentResolver, Settings.Secure.ANDROID_ID
        ).orEmpty()

        // 入口请求：需要拿到 302 的 Location，所以派生一个不跟随重定向的 client
        val noRedirect = ApiClient.http.newBuilder()
            .followRedirects(false)
            .followSslRedirects(false)
            .connectTimeout(8, TimeUnit.SECONDS)
            .readTimeout(8, TimeUnit.SECONDS)
            .build()
        val entryReq = Request.Builder()
            .url(ENTRY)
            .header("Token", token)
            .header("Version", "1.0.14")
            .header("DeviceID", deviceId)
            .header("User-Agent", UA)
            .get()
            .build()
        val location = noRedirect.newCall(entryReq).execute().use { resp ->
            resp.header("Location")
        } ?: return null

        // location 含 uid/signtext，必须确认仍指向校内域，防被引到外部服务器
        val targetHost = runCatching { java.net.URI(location).host }.getOrNull()
            ?: return null
        if (targetHost != "nchu.edu.cn" && !targetHost.endsWith(".nchu.edu.cn")) return null

        val pageReq = Request.Builder()
            .url(location)
            .header("User-Agent", UA)
            .get()
            .build()
        val html = ApiClient.http.newCall(pageReq).execute().use { resp ->
            if (!resp.isSuccessful) null else resp.body?.string()
        } ?: return null

        parse(html)
    }.getOrNull()

    private val h3Regex = Regex("""<h3[^>]*class="info-txt"[^>]*>\s*([^<]+)""")
    private val memoRegex = Regex("""<p[^>]*id="Memo"[^>]*>([^<]*)</p>""")
    private val timeRegex = Regex("""更新时间\s*(\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2})""")

    /** 三个 h3 依次：寝室名 / 剩余电量 / 已用电量 */
    fun parse(html: String): Status? {
        val cells = h3Regex.findAll(html).map { it.groupValues[1].trim() }.toList()
        if (cells.size < 3) return null
        val memo = memoRegex.find(html)?.groupValues?.get(1)?.trim().orEmpty()
        return Status(
            room = cells[0],
            remain = cells[1],
            used = cells[2],
            updatedAt = timeRegex.find(memo)?.groupValues?.get(1)?.replace(Regex("\\s+"), " ")
                ?: "",
            memo = memo,
        )
    }
}
