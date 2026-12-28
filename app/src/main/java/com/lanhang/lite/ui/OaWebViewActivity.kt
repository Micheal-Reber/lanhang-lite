package com.lanhang.lite.ui

import android.annotation.SuppressLint
import android.content.ActivityNotFoundException
import android.content.Context
import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Bundle
import android.view.MotionEvent
import android.webkit.ConsoleMessage
import android.webkit.CookieManager
import android.webkit.PermissionRequest
import android.webkit.ValueCallback
import android.webkit.WebChromeClient
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.appcompat.app.AppCompatActivity
import androidx.core.view.isVisible
import androidx.core.view.doOnLayout
import androidx.lifecycle.lifecycleScope
import com.lanhang.lite.R
import com.lanhang.lite.schedule.ExamImport
import com.lanhang.lite.core.LocaleHelper
import com.lanhang.lite.core.toast
import com.lanhang.lite.databinding.ActivityOaWebviewBinding
import com.lanhang.lite.net.isJwtFresh
import com.lanhang.lite.oa.OaApi
import com.lanhang.lite.session.Session
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONObject

/**
 * 内置浏览器：办事大厅的应用落地页 + 校外站点（「赣青二课」）。
 *
 * ## 两套请求头，按站点分（2026-11-14 从分叉第 18 / 71 / 74 轮搬入）
 *
 * 原来这里是「无差别」的：所有站点都带一整套 RCE 伪装头（Token / DeviceID / Cookie 头）、
 * 都在 UA 里追加 `MicroMessenger`、都开 `useWideViewPort`。校外站点因此有三种不同的白板：
 * - 带 RCE 头去敲第三方站点，被当成非法客户端；
 * - 显式 `Cookie` 头会**盖掉** WebView 自己的 CookieJar，学生邮箱（Roundcube）的
 *   `roundcube_sessid` 每次都丢；
 * - `MicroMessenger` 会让「微信内嵌」版登录页死等 `WeixinJSBridge`（WebView 里永远等不到），
 *   而 `useWideViewPort` 会把标准自适应页面量成 0 高。
 *
 * 现在：**校内域（`*.nchu.edu.cn`）** 照旧带全套装扮；**校外域** 只带一个干净 UA，
 * Cookie 只走 CookieManager。
 */
class OaWebViewActivity : AppCompatActivity() {

    override fun attachBaseContext(newBase: Context) {
        // 语言切换见 LocaleHelper：用 createConfigurationContext 包 base context，
        // 切语言时由设置页显式 recreate()，不走系统的 per-app locale（会黑屏）
        super.attachBaseContext(LocaleHelper.wrap(newBase))
    }

    companion object {
        private const val EXTRA_URL = "url"
        private const val EXTRA_APP_TOKEN = "appToken"
        private const val EXTRA_FETCH_APP_ID = "fetchAppId"
        private const val EXTRA_REFRESH_ELECTRICITY = "refreshElectricity"

        /** true = 「从教务导入考试」模式：多显示一个导入按钮，并注入解析表格的 JS 桥 */
        const val EXTRA_EXAM_IMPORT = "examImport"
        private const val EXTRA_TITLE = "title"

        /** 网页 `<input type="file">` 弹系统选择器的请求码 */
        private const val REQUEST_FILE_CHOOSER = 4001

        /** 网页发起扫码（赣青二课签到）的请求码 */
        private const val REQUEST_SCAN_FOR_WEB = 4003

        /** 网页通过 getUserMedia 请求摄像头/麦克风时，补申请系统权限的请求码 */
        private const val REQUEST_MEDIA_PERMISSION = 4004

        /** 扫码前补申请 CAMERA 权限的请求码 */
        private const val REQUEST_CAMERA_FOR_SCAN = 4005

        /** 官方 `goBack()` 特判的表单设计器域（在它上面按返回直接关页面） */
        private const val FORM_DESIGN_URL = "https://form-design-m.paas.nchu.edu.cn/"

        fun open(
            context: android.content.Context,
            url: String,
            appToken: String?,
            title: String?,
            examImport: Boolean = false
        ) {
            context.startActivity(
                intent(
                    context = context,
                    url = url,
                    appToken = appToken,
                    title = title,
                    examImport = examImport,
                )
            )
        }

        fun intent(
            context: android.content.Context,
            url: String,
            appToken: String? = null,
            title: String? = null,
            examImport: Boolean = false,
            fetchAppId: String? = null,
            refreshElectricity: Boolean = false,
        ): Intent {
            val intent = Intent(context, OaWebViewActivity::class.java)
                .putExtra(EXTRA_URL, url)
                .putExtra(EXTRA_APP_TOKEN, appToken)
                .putExtra(EXTRA_TITLE, title)
                .putExtra(EXTRA_EXAM_IMPORT, examImport)
                .putExtra(EXTRA_FETCH_APP_ID, fetchAppId)
                .putExtra(EXTRA_REFRESH_ELECTRICITY, refreshElectricity)
            // 小组件/服务等非 Activity context 必须带 NEW_TASK，否则
            // 「Calling startActivity() from outside of an Activity context」直接崩
            if (context !is android.app.Activity) {
                intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            }
            return intent
        }
    }

    private lateinit var binding: ActivityOaWebviewBinding
    private lateinit var headers: HashMap<String, String>

    /** 当前站点 host（校外站点的登录态按它存取，见 [WebLoginStore]） */
    private lateinit var host: String

    /** 校内域名（`*.nchu.edu.cn`）：决定要不要带 RCE 伪装头 */
    private var campusHost = true

    /** 首次加载的地址；真正的 `loadUrl` 要等 WebView 拿到最终高度（见 [startLoad]） */
    private var startUrl: String = ""

    /** 把当前页面上的考试表格抓回来（JS 在 [ExamImport.SCRIPT_JS]，按表头文字定位列） */
    private fun importExamsFromPage() {
        binding.webView.evaluateJavascript(ExamImport.SCRIPT_JS, null)
    }

    /**
     * 只做一件事：接收 JS 抓来的 JSON。
     *
     * 安全边界：桥只在 [examImportMode] 下注册，且只暴露 `post(String)` 一个方法；
     * JS 侧只读 DOM，不做任何页面改动。
     */
    private inner class ExamImportBridge {
        @android.webkit.JavascriptInterface
        fun post(json: String?) {
            if (json.isNullOrBlank()) return
            runOnUiThread {
                val termId = com.lanhang.lite.schedule.ScheduleRepository
                    .loadCached()?.data?.termId.orEmpty()
                val added = com.lanhang.lite.schedule.ExamImport.import(json, termId)
                when {
                    added < 0 -> toastText(getString(R.string.exam_import_empty))
                    added == 0 -> toastText(getString(R.string.exam_import_none_new))
                    else -> {
                        toastText(getString(R.string.exam_import_done, added))
                        setResult(RESULT_OK)
                        finish()
                    }
                }
            }
        }
    }

    private fun toastText(text: String) {
        runCatching {
            android.widget.Toast.makeText(this, text, android.widget.Toast.LENGTH_SHORT).show()
        }
    }

    /** 页面只加载一次：inset 回调会来很多次，兜底定时器也会来一次 */
    private var pageLoaded = false
    private var layoutReady = false
    private var tokenReady = true

    /** debug 包（诊断脚本只在 debug 注入，正式包不带任何额外 JS） */
    private val DEBUGGABLE: Boolean
        get() = (applicationInfo.flags and android.content.pm.ApplicationInfo.FLAG_DEBUGGABLE) != 0

    /** 网页发起的文件选择请求；用户取消时必须回 null，否则那个 input 永远卡在等待中 */
    private var fileCallback: ValueCallback<Array<Uri>>? = null

    /**
     * 网页（getUserMedia）请求摄像头/麦克风、但系统权限还没给时，把这次请求挂住，
     * 拿到权限后在 [onRequestPermissionsResult] 里补 grant —— 少这一步网页拿到的是
     * NotAllowedError，表现得像「进了扫码页但画面全黑」。
     */
    private var pendingMediaRequest: PermissionRequest? = null

    /** 用户点了扫码但还没拿到 CAMERA 权限：授权回来后自动继续起扫码页 */
    private var scanPendingAfterPermission = false

    /** 考试导入模式（2026-11-26）：只在「从教务导入」入口打开时为 true */
    private var examImportMode = false

    @SuppressLint("SetJavaScriptEnabled")
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        binding = ActivityOaWebviewBinding.inflate(layoutInflater)
        setContentView(binding.root)
        setSupportActionBar(binding.toolbar)
        // 左上角返回箭头：布局里挂了 navigationIcon，但**这里必须接监听**，否则点了没反应
        // （全仓 20 个 toolbar 页面都接了，只有这页漏过 —— 2026-11-13 用户反馈「校园卡支付退不出来」）
        binding.toolbar.setNavigationOnClickListener {
            if (!goBackOrExit()) finish()
        }

        // 考试导入模式：显示「导入本页考试」按钮，并注册只读 DOM 的 JS 桥
        examImportMode = intent.getBooleanExtra(EXTRA_EXAM_IMPORT, false)
        if (examImportMode) {
            binding.fabExamImport.isVisible = true
            binding.fabExamImport.setOnClickListener { importExamsFromPage() }
            runCatching {
                binding.webView.addJavascriptInterface(ExamImportBridge(), ExamImport.BRIDGE_NAME)
            }
            binding.toolbar.title = getString(R.string.exam_import_title)
        }

        // 避开状态栏/挖孔；底部也让开导航栏（页面自带底部 tab 的站点，比如赣青二课，
        // 不然最后一排会被三键导航压住）
        androidx.core.view.ViewCompat.setOnApplyWindowInsetsListener(binding.root) { v, insets ->
            val bars = insets.getInsets(androidx.core.view.WindowInsetsCompat.Type.systemBars())
            v.setPadding(v.paddingLeft, bars.top, v.paddingRight, bars.bottom)
            // 🔴 等 WebView **真正完成这次 layout** 之后再 loadUrl（2026-11-15 修「赣青二课顶部
            // 被压掉一行」）：页面按视口高度排版，先加载再改高度，站点里 position:fixed 的头部 /
            // 吸顶 tab 会整体错位。
            //
            // 这里**不能用 `v.post {}`**（第一版就是这么写的，没修好）：`View.post` 的 runnable
            // 是被塞进 ViewRootImpl 的 RunQueue，在**下一次 performTraversals 的开头**执行 ——
            // 也就是「这批 padding 还没 measure/layout」的时候。等于什么都没等到。
            // `doOnLayout` 挂在 WebView 上，保证回调时它的新高度已经量好、布好。
            binding.webView.doOnLayout {
                layoutReady = true
                startLoad()
            }
            insets
        }

        val url = intent.getStringExtra(EXTRA_URL)
        if (url.isNullOrEmpty()) {
            finish()
            return
        }
        title = intent.getStringExtra(EXTRA_TITLE) ?: getString(R.string.web_title_fallback)

        host = Uri.parse(url).host.orEmpty()
        campusHost = host.endsWith("nchu.edu.cn")
        // OA 那几个 H5 没有 viewport meta、靠 980px 视口排版，反过来还要微信指纹；
        // 其余站点（学生邮箱、赣青二课、各业务系统）都是标准自适应页面，两个开关都要关
        val oaHost = host.endsWith("app.nchu.edu.cn") || host == "go.nchu.edu.cn"

        val settings = binding.webView.settings
        settings.javaScriptEnabled = true
        settings.domStorageEnabled = true
        settings.databaseEnabled = true
        if (oaHost) {
            settings.loadWithOverviewMode = true
            settings.useWideViewPort = true
        }
        settings.mixedContentMode = android.webkit.WebSettings.MIXED_CONTENT_COMPATIBILITY_MODE

        val netType = "WIFI"
        // 照抄原版指纹：去掉 "; wv"，追加 NchuApp UA；MicroMessenger 只给 OA 站
        val baseUa = settings.userAgentString.replace("; wv", "")
        settings.userAgentString = "$baseUa NchuApp/${Session.appVersion} NetType/$netType" +
            if (oaHost) " MicroMessenger/8.0.47.2560" else ""

        // 同步会话 Cookie 进 WebView（原版 syncCookie 行为，收紧域与协议范围）：
        // 1. 主站会话（RCESESSIONID / nginx-1 域）：只写 https 主 API 原域并加 `; Secure`，
        //    不往 http、不往 nchu.edu.cn 根域、不往其它子域扩散 —— 否则校内任意一个子系统
        //    （或一次 http 明文请求）都能拿到主站会话票。
        // 2. 其它子系统自身会话（miniapp / lib-zw 等本身只支持 http 的站点）：保留按原域读写，
        //    保证已有免登不被破坏；但同样去掉 http 根域 / http go 泛化，只在 https 下做跨域兜底。
        val cm = CookieManager.getInstance()
        cm.setAcceptCookie(true)
        com.lanhang.lite.net.ApiClient.allCookies().forEach { (domain, cookie) ->
            val isMainSession = domain.equals("nginx-1.app.nchu.edu.cn", ignoreCase = true) ||
                cookie.split(";").any { it.trim().startsWith("RCESESSIONID=") }
            if (isMainSession) {
                setCookies(cm, "https://nginx-1.app.nchu.edu.cn", cookie, secureOnly = true)
            } else {
                setCookies(cm, "http://$domain", cookie)
                setCookies(cm, "https://$domain", cookie)
                if (domain.endsWith("nchu.edu.cn")) {
                    setCookies(cm, "https://nchu.edu.cn", cookie)
                    setCookies(cm, "https://go.nchu.edu.cn", cookie)
                }
            }
        }
        cm.flush()

        // 校外站点的登录票据常常是会话 Cookie，只活在内存里：本页一关就没了。
        // 先把上次存下的写回去，加载完 / 本页暂停时再存一次（见 WebLoginStore）。
        if (!campusHost) {
            WebLoginStore.restore(this, host)
            runCatching { cm.flush() }
        }

        // ⚠️ 千万别写成 `appToken?.let { put("Token", it) } ?: run { ...ldapToken... }`：
        // `HashMap.put` 返回的是**旧值**，首次插入返回 null，于是 elvis 把「put 成功」误判成
        // 「appToken 为空」，接着用 Session.ldapToken 把刚取到的 appToken 覆盖掉。
        // ldapToken 约 2 小时过期，拿过期的去请求，网关只回 `Error.aspx?code=4000`
        // （客户端身份鉴权失败），界面上就是那张「身份信息已过期」的页面。
        // 2026-10-26 实测：设备里 ldapToken 已过期 179 分钟，导致网上办事大厅每个应用都打不开；
        // 用新取到的 appToken 请求同一地址则 302 正常跳转。
        //
        // 🔴 这套头**只发给校内站点**：带 RCE 头去敲校外站点会被当成非法客户端（白板原因之一）。
        // 另外**不要再手工塞 `Cookie` 头** —— 显式 Cookie 头会盖掉 WebView 自己的 CookieJar，
        // 学生邮箱（Roundcube）的 roundcube_sessid 每次都因此丢掉，静态资源拿不到同一个会话。
        // 会话 Cookie 已经在上面逐条写进 CookieManager 了。
        val appToken = intent.getStringExtra(EXTRA_APP_TOKEN)?.takeIf { it.isNotBlank() }
        val fetchAppId = intent.getStringExtra(EXTRA_FETCH_APP_ID)?.takeIf { it.isNotBlank() }
        val token = appToken ?: Session.ldapToken.takeIf { it.isNotBlank() && isJwtFresh(it) }
        headers = HashMap<String, String>().apply {
            if (campusHost) {
                token?.let { put("Token", it) }
                put("Version", Session.appVersion)
                put("DeviceID", Session.deviceId(this@OaWebViewActivity))
                put("NetType", netType)
                // 原版带 ssid（要定位权限才拿得到）；我们不要那个权限，留空串与官方口径保持一致
                put("ssid", "")
            }
        }
        if (intent.getBooleanExtra(EXTRA_REFRESH_ELECTRICITY, false)) {
            sendBroadcast(
                Intent(this, com.lanhang.lite.electricity.ElectricityWidgetProvider::class.java)
                    .setAction(com.lanhang.lite.electricity.ElectricityWidgetProvider.ACTION_REFRESH)
            )
        }
        if (campusHost && appToken == null && fetchAppId != null) {
            tokenReady = false
            lifecycleScope.launch {
                val fetched = withContext(Dispatchers.IO) {
                    runCatching { OaApi.appToken(fetchAppId) }.getOrNull()
                        ?: runCatching { OaApi.freshLdapToken() }.getOrNull()
                }
                if (!fetched.isNullOrBlank()) {
                    headers["Token"] = fetched
                }
                tokenReady = true
                startLoad()
            }
        }
        // 认证失败只会表现为一张错误页，先把「用了哪种令牌、多长」记下来，下次一眼可查
        android.util.Log.d(
            "OaWebView",
            "Token 来源=${if (appToken != null) "appToken" else "ldapToken"} " +
                "len=${token?.length ?: 0} campus=$campusHost host=$host"
        )

        // 🔴 JS 桥只给二课站点：网页能直接调 App 的口子，不给其它校外站点留入口。
        // 站点那边的 `CP2.showScanQr` 是空壳（Promise 永不 resolve），由 GqhwScripts 接管后
        // 调这里的 LhScan.scan()（见 ScanBridge）。
        val gqhwHost = host.contains("jxmediacenter.com")
        if (gqhwHost) {
            runCatching { binding.webView.addJavascriptInterface(ScanBridge(this), "LhScan") }
        }

        // 网页里的 `<input type="file">` 要 App 代弹系统选择器（「赣青二课」上传头像 / 证明材料）
        binding.webView.webChromeClient = object : WebChromeClient() {
            override fun onShowFileChooser(
                webView: WebView?,
                filePathCallback: ValueCallback<Array<Uri>>?,
                fileChooserParams: FileChooserParams?,
            ): Boolean {
                fileCallback?.onReceiveValue(null)
                fileCallback = filePathCallback
                val pick = fileChooserParams?.createIntent()
                    ?: Intent(Intent.ACTION_GET_CONTENT).apply {
                        type = "*/*"
                        addCategory(Intent.CATEGORY_OPENABLE)
                    }
                return try {
                    @Suppress("DEPRECATION")
                    startActivityForResult(pick, REQUEST_FILE_CHOOSER)
                    true
                } catch (_: Throwable) {
                    fileCallback = null
                    false
                }
            }

            /**
             * 网页 console 全部转进 logcat（tag OaWebView）。
             *
             * uni-app 站点白屏时，唯一的线索就是控制台里那几条报错 —— 没有这一层，
             * 用户报「二课打不开」时只能靠猜。返回 true 表示已处理，不再写系统日志。
             */
            override fun onConsoleMessage(msg: ConsoleMessage): Boolean {
                val text = "${msg.message()} (${msg.sourceId()}:${msg.lineNumber()})"
                when (msg.messageLevel()) {
                    ConsoleMessage.MessageLevel.ERROR -> android.util.Log.e("OaWebView", text)
                    ConsoleMessage.MessageLevel.WARNING -> android.util.Log.w("OaWebView", text)
                    else -> android.util.Log.i("OaWebView", text)
                }
                return true
            }

            /**
             * 网页用 getUserMedia 要摄像头/麦克风（二课自带的 html5-qrcode 扫码页）：
             * 清单里声明了权限还不够，这里必须显式 grant，否则网页拿到 NotAllowedError，
             * 表现就是「进了扫码页但画面全黑」。
             */
            override fun onPermissionRequest(request: PermissionRequest?) {
                if (request == null) return
                val wanted = request.resources.orEmpty().filter {
                    it == PermissionRequest.RESOURCE_VIDEO_CAPTURE ||
                        it == PermissionRequest.RESOURCE_AUDIO_CAPTURE
                }
                if (wanted.isEmpty()) {
                    runCatching { request.deny() }
                    return
                }
                val need = wanted.mapNotNull {
                    if (it == PermissionRequest.RESOURCE_VIDEO_CAPTURE) Manifest.permission.CAMERA
                    else Manifest.permission.RECORD_AUDIO
                }.filter { checkSelfPermission(it) != PackageManager.PERMISSION_GRANTED }
                if (need.isEmpty()) {
                    runCatching { request.grant(wanted.toTypedArray()) }
                        .onFailure { runCatching { request.deny() } }
                    return
                }
                // 系统权限还没给：先挂住这次请求，拿到权限后在 onRequestPermissionsResult 补 grant
                pendingMediaRequest?.let { runCatching { it.deny() } }
                pendingMediaRequest = request
                runCatching { requestPermissions(need.toTypedArray(), REQUEST_MEDIA_PERMISSION) }
                    .onFailure {
                        pendingMediaRequest = null
                        runCatching { request.deny() }
                    }
            }
        }

        binding.webView.webViewClient = object : WebViewClient() {
            override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
                // 正在按返回往回退时，页面又自己往前跳 —— 这一段历史是「重定向链」
                //（校园卡支付：go 网关 → ykt 支付页，每一跳都被下面那句 loadUrl 写进历史，
                // 于是回退一步立刻又被弹回原页，按多少次都出不来，2026-11-13 实测）。
                // 这种跳转**不入历史**，直接继续往回退；退到底就关页面。
                if (unwinding) {
                    view.post {
                        if (view.canGoBack()) view.goBack()
                        else {
                            unwinding = false
                            finish()
                        }
                    }
                    return true
                }
                // 非 http(s)：tel: / mailto: / weixin:// / alipays:// / intent:// 一律交系统。
                // 丢给 WebView 的话它只会加载失败、什么都不发生 —— 用户看到的就是「点充值没反应」
                // （2026-11-14 从分叉第 74 轮搬入：缴电费拉起微信/支付宝）。
                val scheme = request.url.scheme?.lowercase()
                if (scheme != "http" && scheme != "https") {
                    openExternal(request.url.toString(), request.url)
                    return true
                }
                if (!request.isForMainFrame) return false
                // 每次跳转仅对校内站点带伪装头；跳往第三方站点时绝不泄露 Token/DeviceID 等请求头
                val targetCampus = request.url.host.orEmpty().endsWith("nchu.edu.cn")
                if (!targetCampus) return false
                val target = normalizeGatewayUrl(request.url.toString())
                view.loadUrl(target, headersFor(target))
                return true
            }

            override fun onPageFinished(view: WebView, url: String) {
                super.onPageFinished(view, url)
                binding.progress.hide()
                // 登录往往发生在页面内部（uni-app 不整页重载），这里顺手存一次登录态
                if (!campusHost) WebLoginStore.save(this@OaWebViewActivity, host)
                // 二课站点：接管扫码入口 + 兜住站点自身的两个 H5 bug（详见 GqhwScripts）。
                // 两段脚本都带幂等守卫，SPA 内多次 onPageFinished 重复注入无副作用。
                if (gqhwHost) {
                    runCatching { view.evaluateJavascript(GqhwScripts.SCAN_BRIDGE_JS, null) }
                    runCatching { view.evaluateJavascript(GqhwScripts.COMPAT_JS, null) }
                    // 「二课成绩」页头部多留了 26px 状态栏位置，把顶部那排 tab 压掉一半（详见 GqhwScripts）
                    runCatching { view.evaluateJavascript(GqhwScripts.HEADER_JS, null) }
                    // 只在 debug 包跑：把页面内部的真实视口/滚动/顶部元素位置打进 logcat
                    //（tag OaWebView），用来定位「顶部被裁」到底是谁的问题。release 不注入。
                    if (DEBUGGABLE) {
                        runCatching { view.evaluateJavascript(GqhwScripts.DIAG_JS, null) }
                    }
                }
            }
        }

        startUrl = normalizeGatewayUrl(url)
        // 兜底：极少数环境（无系统栏 / 不派发 inset）永远等不到回调，别让页面一直空白。
        // 800ms 比 doOnLayout 晚得多，正常路径永远走不到这里。
        binding.root.postDelayed({
            layoutReady = true
            startLoad()
        }, 800)
    }

    /**
     * 真正开加载。
     *
     * 从 `onCreate` 里直接 `loadUrl` 改到这里，是因为**高度必须先定死**：本页是
     * 「根布局 padding 出状态栏/导航栏 + 顶栏占一条」，这些都是布局之后才生效的；
     * 页面一旦先按整屏 `100vh` 排好版、随后视口被压矮几十像素，站点里靠 vh 定位的固定头部
     * 会先错位一次再重排，白白闪一下。
     *
     * 注意：二课「分类统计/学期统计」被压掉一半**不是**这个原因（当时判断错了），真因是页面自己
     * 多留了 26px 状态栏、和写死的分类条 `top: 54px` 撞在一起 —— 见 [GqhwScripts.HEADER_JS]。
     */
    private fun startLoad() {
        if (pageLoaded || !layoutReady || !tokenReady || startUrl.isEmpty()) return
        pageLoaded = true
        val target = normalizeGatewayUrl(startUrl)
        binding.webView.loadUrl(target, headersFor(target))
    }

    /** 网关 `go.nchu.edu.cn` 实测支持 HTTPS：http 链接统一升级为 https，保护随请求发出的 Token 头 */
    private fun normalizeGatewayUrl(raw: String): String {
        val uri = Uri.parse(raw)
        if (uri.scheme.equals("http", ignoreCase = true) &&
            uri.host.equals("go.nchu.edu.cn", ignoreCase = true)
        ) {
            return uri.buildUpon().scheme("https").build().toString()
        }
        return raw
    }

    /**
     * Token / DeviceID 只在 HTTPS 请求里发送；目标仍是 http（如 miniapp / m.app 落地页）时剥掉，
     * 防止首跳加密了、后续跳转或子链接又把 Token 明文带出去。
     */
    private fun headersFor(url: String): Map<String, String> {
        if (url.startsWith("https://", ignoreCase = true)) return headers
        return headers.filterKeys { it != "Token" && it != "DeviceID" }
    }

    /**
     * 把非 http(s) 的链接交给系统（拉起微信 / 支付宝 / 拨号 / 邮件，或 `intent://` 打包跳转）。
     *
     * 两个真实原因（分叉第 74 轮记录）：
     * 1. Android 11+ 的包可见性 —— 清单里没有 `<queries>` 时，系统根本不告诉我们设备上装了
     *    微信 / 支付宝，`startActivity` 必然抛 `ActivityNotFoundException`，被 `runCatching`
     *    吞掉之后用户看到的就是「点了没反应」（清单里已补齐）；
     * 2. 支付跳转常用 `intent://…#Intent;scheme=alipays;package=…;end` 这种打包形式，
     *    直接 ACTION_VIEW 打不开，得先用 `Intent.parseUri` 解包。
     *
     * 按「解包 → 直接 VIEW → 兜底地址 → 明确提示」四级依次尝试，**绝不再静默失败**。
     */
    private fun openExternal(raw: String, uri: Uri) {
        if (raw.startsWith("intent:", ignoreCase = true)) {
            val parsed = runCatching { Intent.parseUri(raw, Intent.URI_INTENT_SCHEME) }.getOrNull()
            if (parsed != null) {
                if (runCatching { startActivity(parsed) }.isSuccess) return
                val fallback = parsed.getStringExtra("browser_fallback_url")
                if (!fallback.isNullOrBlank()) {
                    if (runCatching {
                            startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(fallback)))
                        }.isSuccess
                    ) return
                }
            }
            // `intent://` 里可能是 weixin:// 之类，再按普通 scheme 试一次
            val scheme = raw.substringAfter("scheme=", "").substringBefore(";")
            if (scheme.isNotBlank()) {
                if (runCatching {
                        startActivity(Intent(Intent.ACTION_VIEW, Uri.parse("$scheme://")))
                    }.isSuccess
                ) return
            }
            toast(R.string.oa_web_open_app_failed)
            return
        }
        val view = Intent(Intent.ACTION_VIEW, uri)
        try {
            startActivity(view)
        } catch (_: ActivityNotFoundException) {
            toast(R.string.oa_web_open_app_failed)
        } catch (_: SecurityException) {
            toast(R.string.oa_web_open_app_failed)
        }
    }

    /**
     * 网页里的 `LhScan.scan()` 落到这里：起原生扫码页（[ScanQrActivity]）。
     *
     * JavascriptInterface 的回调线程不是主线程，必须切回 UI 线程再开 Activity。
     * CAMERA 权限在这里补申请 —— 分叉那边的实现依赖「网页曾经用 getUserMedia 请求过摄像头」
     * 这个副作用，我们接管 CP2 之后网页不再走那条路，所以必须自己申请，否则扫码永远直接取消。
     */
    fun startScanForWeb() {
        runOnUiThread {
            if (checkSelfPermission(Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED) {
                launchScan()
            } else {
                scanPendingAfterPermission = true
                runCatching {
                    requestPermissions(arrayOf(Manifest.permission.CAMERA), REQUEST_CAMERA_FOR_SCAN)
                }.onFailure {
                    scanPendingAfterPermission = false
                    toast(R.string.scan_qr_permission_needed)
                }
            }
        }
    }

    private fun launchScan() {
        runCatching { startActivityForResult(ScanQrActivity.intent(this), REQUEST_SCAN_FOR_WEB) }
            .onFailure { toast(R.string.scan_qr_permission_needed) }
    }

    /**
     * 把扫码结果按站点约定回填给网页那个挂起的 Promise。
     *
     * 站点判定是 `code == 1` 且 `data.qrCode` 有值，结构必须严格对上；
     * 取消时回 `{code:0}`，让网页自己决定提示什么，不会一直挂着。
     */
    private fun deliverScanResult(resultCode: Int, data: Intent?) {
        val text = if (resultCode == ScanQrActivity.RESULT_SCANNED) {
            data?.getStringExtra(ScanQrActivity.EXTRA_RESULT).orEmpty()
        } else {
            ""
        }
        val js = if (text.isEmpty()) {
            "window.__lhScanResolve && window.__lhScanResolve({code:0});"
        } else {
            val quoted = JSONObject.quote(text)
            "window.__lhScanResolve && window.__lhScanResolve({code:1,data:{qrCode:$quoted}});"
        }
        runOnUiThread { runCatching { binding.webView.evaluateJavascript(js, null) } }
    }

    /** 权限回来：扫码继续 / 把挂起的 getUserMedia 请求补 grant 或 deny */
    override fun onRequestPermissionsResult(
        requestCode: Int,
        permissions: Array<out String>,
        grantResults: IntArray,
    ) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        when (requestCode) {
            REQUEST_CAMERA_FOR_SCAN -> {
                val pending = scanPendingAfterPermission
                scanPendingAfterPermission = false
                if (!pending) return
                if (grantResults.firstOrNull() == PackageManager.PERMISSION_GRANTED) {
                    launchScan()
                } else {
                    toast(R.string.scan_qr_permission_needed)
                }
            }
            REQUEST_MEDIA_PERMISSION -> {
                val req = pendingMediaRequest
                pendingMediaRequest = null
                if (req == null) return
                val wanted = req.resources.orEmpty().filter {
                    it == PermissionRequest.RESOURCE_VIDEO_CAPTURE ||
                        it == PermissionRequest.RESOURCE_AUDIO_CAPTURE
                }
                val granted = wanted.isNotEmpty() && wanted.all { res ->
                    val perm = if (res == PermissionRequest.RESOURCE_VIDEO_CAPTURE) {
                        Manifest.permission.CAMERA
                    } else {
                        Manifest.permission.RECORD_AUDIO
                    }
                    checkSelfPermission(perm) == PackageManager.PERMISSION_GRANTED
                }
                runCatching {
                    if (granted) req.grant(wanted.toTypedArray()) else req.deny()
                }
            }
        }
    }

    /** 把系统文件选择器的结果回填给网页（多选取 clipData，单选取 data，取消回 null） */
    @Deprecated("WebView 的文件选择仍走 onActivityResult（FileChooserParams 没给 ActivityResult API）")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        // 二课扫码页回来：把结果交还给网页那个挂起的 Promise
        if (requestCode == REQUEST_SCAN_FOR_WEB) {
            deliverScanResult(resultCode, data)
            return
        }
        if (requestCode != REQUEST_FILE_CHOOSER) {
            super.onActivityResult(requestCode, resultCode, data)
            return
        }
        val cb = fileCallback ?: return
        fileCallback = null
        val uris: Array<Uri>? = if (resultCode != RESULT_OK || data == null) {
            null
        } else {
            val clip = data.clipData
            if (clip != null && clip.itemCount > 0) {
                Array(clip.itemCount) { clip.getItemAt(it).uri }
            } else {
                data.data?.let { arrayOf(it) }
            }
        }
        cb.onReceiveValue(uris)
    }

    override fun onPause() {
        super.onPause()
        // 有些站点是登录成功后才写 Cookie、页面没重载：离开前再存一次
        if (::host.isInitialized && !campusHost) WebLoginStore.save(this, host)
    }

    override fun onDestroy() {
        binding.webView.apply {
            stopLoading()
            webChromeClient = null
            removeAllViews()
            destroy()
        }
        super.onDestroy()
    }

    /**
     * 正在按返回往回退的途中（见 [shouldOverrideUrlLoading] 的重定向链处理）。
     *
     * 用户一碰屏幕就清掉：这一段退完了，之后的跳转恢复「进历史」的正常语义。
     * 靠 `dispatchTouchEvent` 而不是定时器判定 —— 自动重定向不会带触摸，用户操作一定会带。
     */
    private var unwinding = false

    /** 上一次按下返回时的地址与时间：同一地址连按两次 = 这页自己退不动，直接退出 */
    private var lastBackUrl: String? = null
    private var lastBackAt = 0L

    override fun dispatchTouchEvent(ev: MotionEvent): Boolean {
        if (ev.actionMasked == MotionEvent.ACTION_DOWN) unwinding = false
        return super.dispatchTouchEvent(ev)
    }

    /**
     * 返回一页；没有可退的历史就返回 false（调用方据此关页面）。
     *
     * 与官方 `RceWebViewActivity.goBack()` 同语义（它的关闭按钮 = `if (!goBack()) finish()`），
     * 另带官方对表单设计器的特判：那一页往回退会掉回网关页，官方直接关页面。
     *
     * 2026-11-14 补一条兜底（分叉第 74 轮）：**同一地址连按两次返回 = 直接退出**。
     * 单页应用（uni-app 的 hash 路由）和「返回后页面自己又重定向回原地址」这两种情况下
     * `canGoBack()` 恒为真但画面一动不动，没有这条规则用户会被困在网页里出不来。
     */
    private fun goBackOrExit(): Boolean {
        val wv = binding.webView
        val now = System.currentTimeMillis()
        val current = wv.url.orEmpty()
        if (lastBackUrl == current && now - lastBackAt < 3000L) return false
        lastBackUrl = current
        lastBackAt = now
        if (!wv.canGoBack()) return false
        val cur = wv.copyBackForwardList()?.let { list ->
            list.getItemAtIndex(list.currentIndex)?.url
        }.orEmpty()
        if (cur.contains(FORM_DESIGN_URL)) return false
        unwinding = true
        wv.goBack()
        return true
    }

    override fun onBackPressed() {
        if (!goBackOrExit()) {
            unwinding = false
            super.onBackPressed()
        }
    }

    /**
     * 逐条写 Cookie。
     *
     * `CookieManager.setCookie` 一次**只吃一条**；把 `"a=1; b=2"` 整串丢给它，会存成一条
     * 名字里带分号的畸形 Cookie —— 第三方站点（学生邮箱这类）拿到畸形 Cookie 直接渲染成白板。
     * `ApiClient.allCookies()` 返回的正是拼好的整串，所以必须在这里拆开。
     */
    private fun setCookies(cm: CookieManager, target: String, raw: String, secureOnly: Boolean = false) {
        raw.split(";").forEach { piece ->
            val item = piece.trim()
            if (item.contains('=') && !item.startsWith("=")) {
                val value = if (secureOnly) "$item; Secure" else item
                runCatching { cm.setCookie(target, value) }
            }
        }
    }
}
