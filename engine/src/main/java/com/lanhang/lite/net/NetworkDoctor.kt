package com.lanhang.lite.net

import android.content.Context
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import com.lanhang.lite.engine.R
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.withContext
import okhttp3.OkHttpClient
import okhttp3.Request
import java.net.InetAddress
import java.net.UnknownHostException

/**
 * 网络自检：登录前/失败后告诉用户「到底哪里不通」。
 *
 * 为什么需要：登录失败只有一个笼统的「网络异常：UnknownHostException: Unable to
 * resolve host ...」，用户看不出是 DNS 不通、链路超时、还是 TLS 被运营商打断 ——
 * 三者的解法完全不同（换 DNS / 连校园网 / 换网络）。
 *
 * 探测项与它们能区分的故障：
 * - **DNS 解析**：解析不出域名 → DNS 问题（运营商 DNS 没这个记录、或 DNS 污染）
 * - **主 API（HTTPS）**：登录真正用的那条链路，失败就是登录不上的直接原因
 * - **统一身份 / miniapp（HTTP）**：这两条是明文 80，移动数据下最容易被运营商劫持，
 *   它们不通会导致「登录成功但课表空白」
 *
 * 每项都记异常类型，因为**异常类型就是根因**：
 * - [UnknownHostException] → 域名解析不到
 * - [java.net.SocketTimeoutException] / ConnectException → 链路不通（超时/被拒）
 * - [javax.net.ssl.SSLHandshakeException] → 加密握手被打断（DPI 干扰）
 * - 其它 IOException → 看 detail 里的原文
 */
object NetworkDoctor {

    /** 一次探测的结果 */
    data class Probe(
        /** 展示名，如「学校主接口」 */
        val label: String,
        val ok: Boolean,
        /** 失败时给用户看的一句话（不含堆栈） */
        val detail: String,
        val elapsedMs: Long
    )

    data class Report(
        /** WiFi / 移动数据 / 无网络 */
        val networkLabel: String,
        val isMetered: Boolean,
        val dnsOk: Boolean,
        val probes: List<Probe>
    ) {
        /** 登录能不能成的关键：主接口通不通 */
        val mainApiOk: Boolean get() = probes.firstOrNull()?.ok == true
    }

    /** 单项探测的超时：自检要在几秒内出结果，不能让用户干等 */
    private const val PROBE_TIMEOUT_MS = 6_000L

    /**
     * 探测专用的 client。
     *
     * 不用 [ApiClient.http]：那个是给正常请求用的（connect 20s / read 30s），
     * 自检用它的话用户要盯着转圈半分钟。而且探测不该带会话 Cookie ——
     * 免得把登录态带到一个只是探活的请求上。
     */
    private val probeClient: OkHttpClient by lazy {
        OkHttpClient.Builder()
            .connectTimeout(PROBE_TIMEOUT_MS, java.util.concurrent.TimeUnit.MILLISECONDS)
            .readTimeout(PROBE_TIMEOUT_MS, java.util.concurrent.TimeUnit.MILLISECONDS)
            .callTimeout(PROBE_TIMEOUT_MS * 2, java.util.concurrent.TimeUnit.MILLISECONDS)
            .build()
    }

    /**
     * 跑一遍自检。
     *
     * 每项独立超时、并行跑，总耗时约等于单项超时。所有探测都吞掉异常 ——
     * 自检失败本身不是错误，失败信息才是要报告的内容。
     */
    suspend fun diagnose(context: Context): Report = withContext(Dispatchers.IO) {
        val (netLabel, metered) = networkType(context)

        val dnsOk = try {
            InetAddress.getAllByName(ApiClient.BASE_URL.removePrefix("https://"))
                .isNotEmpty()
        } catch (_: Exception) {
            false
        }

        val probes = coroutineScope {
            val main = async {
                probe(context, context.getString(R.string.diag_probe_main)) {
                    request(ApiClient.BASE_URL + ApiClient.API_PREFIX + "/configuration/all")
                }
            }
            val gateway = async {
                probe(context, context.getString(R.string.diag_probe_gateway)) {
                    request("http://go.nchu.edu.cn/?id=78")
                }
            }
            val mini = async {
                probe(context, context.getString(R.string.diag_probe_miniapp)) {
                    request("http://miniapp.app.nchu.edu.cn/")
                }
            }
            listOf(main.await(), gateway.await(), mini.await())
        }

        Report(netLabel, metered, dnsOk, probes)
    }

    private suspend fun probe(context: Context, label: String, block: suspend () -> Unit) = withContext(Dispatchers.IO) {
        val start = System.currentTimeMillis()
        try {
            block()
            Probe(label, true, context.getString(R.string.diag_probe_ok), System.currentTimeMillis() - start)
        } catch (e: Exception) {
            Probe(label, false, explain(context, e), System.currentTimeMillis() - start)
        }
    }

    private fun request(url: String) {
        val request = Request.Builder().url(url).get().build()
        probeClient.newCall(request).execute().use { resp ->
            // 只要能拿到响应就算链路通；状态码交给上层判断业务
            resp.body?.close()
        }
    }

    /**
     * 把异常翻译成用户看得懂的一句话。
     *
     * **不给可执行建议的报错等于没报错** —— 所以每条都带上「你该做什么」。
     */
    private fun explain(context: Context, e: Exception): String = when (e) {
        is UnknownHostException -> context.getString(R.string.diag_err_dns)
        is java.net.SocketTimeoutException -> context.getString(R.string.diag_err_timeout)
        is java.net.ConnectException -> context.getString(R.string.diag_err_refused)
        is javax.net.ssl.SSLHandshakeException -> context.getString(R.string.diag_err_ssl)
        is java.net.SocketException -> context.getString(R.string.diag_err_reset)
        else -> {
            val msg = e.message.orEmpty()
            if (msg.contains("Failed to connect", true) || msg.contains("ECONNRESET", true)) {
                context.getString(R.string.diag_err_unreachable)
            } else {
                context.getString(R.string.diag_err_other, msg.take(60).ifBlank { e.javaClass.simpleName })
            }
        }
    }

    /** 当前是 WiFi 还是移动数据 —— 移动数据是本问题的高发场景，提示里要点名 */
    private fun networkType(context: Context): Pair<String, Boolean> {
        val cm = context.getSystemService(Context.CONNECTIVITY_SERVICE) as? ConnectivityManager
            ?: return context.getString(R.string.diag_net_unknown) to false
        val caps = cm.getNetworkCapabilities(cm.activeNetwork)
            ?: return context.getString(R.string.diag_net_none) to false
        val metered = cm.isActiveNetworkMetered
        val label = when {
            caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) -> context.getString(R.string.diag_net_wifi)
            caps.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR) -> context.getString(R.string.diag_net_cellular)
            caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET) -> context.getString(R.string.diag_net_ethernet)
            caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN) -> context.getString(R.string.diag_net_vpn)
            else -> context.getString(R.string.diag_net_other)
        }
        return label to metered
    }
}
