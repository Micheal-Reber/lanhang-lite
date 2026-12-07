# 网上办事大厅 · 校园网账号 · 一键认证 接入调研

> 调研时间：2026-10-25 · 性质：**只调研，未改动业务代码**
> 数据来源：
> ① 项目内 `decompiled/`（官方「蓝航」App 反编译）；
> ② **线上实测**：`GET /api/configuration/all`（公开，无需登录）、`https://nginx-1.app.nchu.edu.cn/workbench/application.html` 及其 `setting.js`/`config.js`/`static/js/main.js`、`http://srunwebserver.device.nchu.edu.cn:8800/` 登录页与 `/site/nchu` 跳转链、`http://web.nchu.edu.cn/api/api.ashx`（数字资源导航）；
> ③ 学校公开文档（`nic.nchu.edu.cn` 校园无线使用手册）。
> 受限项：设备离线（`adb devices` 为空），且本机不在校园网内（`10.1.88.4` 不可达），凡涉及认证服务器内部返回的，都标了「待真机」。

---

## 1. 结论（TL;DR）

| 项 | 结论 |
|---|---|
| 网上办事大厅是什么 | 官方 App 的「工作」Tab = 一个 H5 工作台，地址来自 **`features.work.url`**，实测为 `https://nginx-1.app.nchu.edu.cn/workbench/application.html`（同一域，公开可访问） |
| 它的数据从哪来 | 页面自己打 `POST /api/apps/all`（带 `RCESESSIONID` Cookie）拿应用列表；点卡片时 `GET /api/apps/{id}` 取 `home_page_url`，再拼 `?webviewtitle=<应用名>` 让**原生**拦截 |
| 原生要做几件事 | ①注入 `window.loginCode/loginCookie/language` 并调用 `waitNativeCode()`；②拦 `webviewtitle=` 的跳转 → `GET /api/apps/getAppToken/{appId}` → 新开 WebView 带 `Token` 头；③`onPageFinished` 时把 Cookie 同步进 `CookieManager` |
| 本项目现状 | **`ui/OaWebViewActivity.kt` 已经存在**（UA/头部/Cookie 同步都做了），但**没有任何调用方**，且缺「注入 + 应用令牌拦截」两段；`/api/apps/all` 也没接 |
| 校园网是谁的系统 | **深澜 Srun 认证计费系统 v5.2.2**（自助服务页脚实证）。认证门户 `10.1.88.4`（HTTP，仅校内可达），自助服务 `srunwebserver.device.nchu.edu.cn:8800`（公网可达） |
| 官方 App 有没有校园网功能 | **没有**。反编译里没有任何 portal / Srun / WiFi 认证代码（`getWIFISsid` 只用于给 OA WebView 拼 UA 和 `ssid` 头）。学校文档里的「一键上网」指的是**另一个客户端**，不是蓝航 App |
| 一键认证能否原生实现 | 能。深澜 5.x 是纯 HTTP JSONP 三段式（`get_challenge` → `srun_portal` → `rad_user_info`），**0 新增依赖**（MD5/HMAC/SHA1/XXTEA 自己写，约 200 行） |
| 主要难点 | ①`ac_id` 需从门户页读，不能写死；②`hmd5` 有 MD5 与 HMAC-MD5 两种版本，必须照 NCHU 门户 JS；③密码要落地存储（必须自己加密，官方是**明文存**，别学）；④`10.1.88.4` 只在校园网内可达 |
| 官方的一个坏味道 | `SPUtils.put(this, "pwd", this.pwd)` —— 登录成功后把**统一身份认证密码明文**写进 SharedPreferences，只为了 `onReceivedHttpAuthRequest` 里做 Basic Auth。我们在 `LoginActivity:395` 复现过这个行为就会发现，**绝不能照抄** |

---

## 2. 网上办事大厅

### 2.1 地址与配置来源（实测）

```
GET https://nginx-1.app.nchu.edu.cn/api/configuration/all   （withCookie = false，公开）
→ code 10000
  features.work = {
    "url":  "https://nginx-1.app.nchu.edu.cn/workbench/application.html",
    "urls": ["https://nginx-1.app.nchu.edu.cn/workbench/application.html"],
    "enable": true
  }
```

对应本项目 `net/Models.kt` 里 **早就有** 的模型：

```kotlin
data class ConfigInfo(val features: Features? = null) {
    data class Features(..., val work: Work? = null, ...)
    data class Work(val enable: Boolean? = null, val url: String? = null)
}
```

也就是说：**入口地址不需要猜，也不需要写死，跟着配置走**（校方随时可换）。

工作台自身是纯静态 H5 + jQuery：

```
/workbench/application.html
  ├─ setting.js        → { server: "https://nginx-1.app.nchu.edu.cn/api" }
  ├─ config.js         → 按 hostname 选环境（测试/正式），最终 win.server = setting.server
  └─ static/js/main.js → render/storage/format 等工具函数（模板渲染是手写 {{}} 引擎）
```

### 2.2 官方链路（反编译实证）

```
MainActivity 的「工作」Tab
  └─ OAFragment（com.tencent.smtt WebView，即 X5）
       ├─ mUrl = FeatureConfigManager.getWorkUrl()        ← features.work.url
       ├─ header = { Version, DeviceID, ssid, User-Agent, Token }
       │     Token  = GET /api/apps/getLdapToken          （同一个 ldapToken，我们已有）
       │     ssid   = SystemUtil.getWIFISsid() 的 URLEncode 值
       │     UA     = 系统 UA + " NchuApp/1.0.14 NetType/WIFI(<ssid>) MicroMessenger/8.0.32.2300"
       ├─ handleRedirect(): OkHttp 关闭自动跳转，手动跟 302 直到最终 URL
       │     → webView.loadUrl(最终URL, header)
       ├─ onPageFinished(url):
       │     ├─ 若 url 含 "application"
       │     ├─ syncCookie(url, cookie)  → CookieManager.setCookie
       │     └─ evaluateJavascript(
       │          window.loginCode="<学号>"; window.loginCookie="<RCESESSIONID=...>";
       │          window.language="zh"; javascript: waitNativeCode() )
       └─ shouldOverrideUrlLoading(url):
             ├─ rce:// 协议 → 直接 startConversation
             ├─ URL 含 webviewtitle= → 按 name/description 反查 appId
             │     → GET /api/apps/getAppToken/{appId}
             │     → startActivity(RceWebViewActivity, url + Token)
             └─ 一律 return true（全部自己接管）
```

### 2.3 工作台 H5 的契约（读源码得到，这是本次最硬的产出）

```js
// ① 必须有原生注入，否则页面拿不到会话
window.loginCode   // 学号/工号，官方取 CacheTask.getCode()
window.loginCookie // "RCESESSIONID=xxxxx"
window.language    // "zh" | "en"
waitNativeCode()   // 原生注入完必须主动调一次

// ② 页面自己把会话写进 document.cookie（不是原生写）
document.cookie = loginCookie + ";path=/;domain=" + document.domain + ";"

// ③ 应用列表（HTTP 契约）
POST  {server}/apps/all      body {"state":[0,1]}
  → { code:10000, result:{
        type1: { apps:[...] },                       // 基础应用
        type2: { apps:[...],                         // 其他应用（无分类）
                 types:[ { id, orderNum, type_name, apps:[...] } ]  // 其他应用（分类）
               } } }
GET   {server}/apps/favorites  → { code:10000, result:{ apps:[ "<appId>", ... ] } }
GET   {server}/apps/{id}       → { code:10000, result:{ id, name, description,
                                   home_page_url, pc_home_page_url, logo_url,
                                   state, type, order_num, range } }
GET   {server}/apps/getAppToken/{id} → { code:10000, result:"<一次性 token>" }

// ④ 点卡片（publicInfo）
url = result.home_page_url
url += (url.indexOf('?') > -1 ? "&" : "?") + "webviewtitle=" + result.name
window.location.href = url            // ← 原生就是靠这个参数识别「要开应用了」
// home_page_url 为空时 → "rce://chat?conversation_type=7&id=" + appId（跳该应用公众号会话）
```

应用条目字段（`OAWebAppBean.Type2Bean.TypesBean.AppsBean`，反编译）：

| 字段 | 含义 |
|---|---|
| `id` / `name` / `description` | 应用 id、名称、一句话说明（原生反查 appId 就靠 `name` 和 `description` 做 URLEncode 比对） |
| `home_page_url` | 移动端落地页（**点进去真正加载的就是它**） |
| `pc_home_page_url` | PC 端地址 |
| `logo_url` | 卡片图标 |
| `state` / `type` / `order_num` / `range` | 上下架状态、类型、排序、可见范围 |

实测未登录时：

```
POST /api/apps/all {"state":[0,1]}  → {"code":10108,"msg":"no login"}
GET  /api/apps/favorites            → {"code":10108,"msg":"no login"}
```

即：**应用列表必须带 RCE 会话 Cookie**，不是公开接口。

### 2.4 两个页面该用哪套「容器」

| | 官方做法 | 我们的建议 |
|---|---|---|
| WebView 内核 | 腾讯 X5（`com.tencent.smtt`） | **系统 WebView**。X5 要额外几十 MB，且我们已经在 `OaWebViewActivity` 里用系统 WebView 跑通过课表 miniapp |
| Cookie | `CookieManager.removeAllCookies()` 后重设（会清掉其它页面会话） | 只 `setCookie` 我们的域，**不清空**（清空会把工作圈的 H5 会话一起干掉） |
| 头部 | `Token`/`Version`/`DeviceID`/`ssid`/`UA` 全带 | 全带。`ssid` 拿不到就留空（不能为拿 SSID 去要定位权限，见 §3.6） |
| 应用跳转 | `getAppToken` 换新 token 再开页 | 同样。注意 token 是**一次性**的，每次开应用都要重新取 |

### 2.5 本项目现状与差距

| 能力 | 状态 |
|---|---|
| `OaWebViewActivity`（UA 指纹 + RCE Cookie 同步 + Token/Version/DeviceID 头 + 返回键处理） | ✅ 已存在，但**零调用方**（`grep OaWebViewActivity` 只有自身） |
| `ConfigInfo.Features.Work` 模型 | ✅ 已有 |
| `RceApi.getLdapToken()` / `getAppToken(appId)` | ✅ 已有（`executeTokenString`，`code=10000` 时取 `result` 字符串） |
| `/api/apps/all`、`/api/apps/{id}`、`/api/apps/favorites` | ❌ 没有 |
| `window.loginCode/loginCookie/language` 注入 | ❌ 没有 |
| `webviewtitle=` 拦截 + 开应用 | ❌ 没有 |
| `ssid` 头 | ❌ 没有（建议直接不做） |
| 办事大厅入口（设置页/主页 Tab） | ❌ 没有 |

### 2.6 接入方案

**方案 A：纯 WebView（最快，半天）**
保留官方工作台 H5 原样，只补齐注入与跳转拦截。

```
设置/主页 → OaWebViewActivity(url = features.work.url)
  onPageFinished → evaluateJavascript(loginCode/loginCookie/language + waitNativeCode())
  shouldOverrideUrlLoading:
      url 含 webviewtitle= → 取 name → 找 appId（可先用 /apps/{id} 反查，见下）→ getAppToken → 新开 OaWebViewActivity
```

**方案 B：原生宫格 + 应用内 WebView（推荐，1 天）**
用 `POST /api/apps/all` 原生渲染九宫格（分类 + 收藏），点卡片直接 `getAppToken` 开 WebView。好处：

- 首屏 0 白屏、可离线缓存上次列表、可按名称搜索（官方 `OASearchActivity` 也是这个思路）；
- 顺手把「常用应用」做成可收藏（`/apps/favorites` 只读，写入接口未逆向）；
- 校方换 `work.url` 时我们仍能工作（配置优先，列表来自 API）。

代价：要自己写一个 `RecyclerView` 宫格（已有 `item_seat_booking` 之类的 M3 卡片可以复用视觉）。

**方案 C：完全原生（不现实）**
每个应用都是独立 H5，没法原生化。不做。

> 关于「怎么拿到 appId」：官方在跳转时按 `name`/`description` 与 URL 里的 `webviewtitle` 做 URLEncode 字符串相等比对。这条路很脆（改名就失效）。方案 B 直接持有 appId，天然没这个问题。

### 2.7 坑

1. **一定要在 `onPageFinished` 之后注入**，且在 `application` 路径才注入（官方判断 `url.contains("application")`）。判错了页面会一直白屏等你调 `waitNativeCode()`。
2. **`document.domain` 写入 Cookie**：如果 WebView 里域名是 `nginx-1.app.nchu.edu.cn`，而我们又往 `http://` 和 `https://` 都 setCookie，可能产生重复 Cookie，`RCESESSIONID` 会被拼两遍 → 服务端取到脏值。要按 scheme 精确写。
3. **`getAppToken` 是一次性令牌**：同一个应用退出再进必须重新取，不能缓存复用。
4. **应用可能被关闭**：`/apps/{id}` 在应用下架时返回非 10000（官方 `getAppInfo` 里那句「应用已关闭，暂时无法使用」），要给出人话提示而不是空白页。
5. **`rce://chat` 协议**：官方用 `rce://` 深链跳公众号会话。我们没有 IM，遇到就直接 toast「请在官方 App 内查看」，不要崩。
6. **返回键**：应用内 H5 有 iframe/二级页，`canGoBack()` 要先 `goBack()`；工作台首页再按返回才 `finish()`（`OaWebViewActivity` 已实现）。
7. **明文流量**：`usesCleartextTraffic` 已经是 `true`（manifest 第 15 行），工作台 https、门户 http 都能跑。
8. **别清空 CookieManager**：官方 `syncCookie` 会 `removeAllCookies()`，那是给单页应用用的；我们工作圈/课表共用 CookieJar，清空会牵连其它页面。

---

## 3. 校园网账号设置 与 一键认证

### 3.1 事实（线上实证 + 学校文档）

| 项 | 值 |
|---|---|
| 认证系统厂商 | **深澜（Srun）认证计费系统 v5.2.2**（自助服务页脚：`深澜认证计费系统v5.2.2`，`Powered by srun.com`） |
| 认证门户（Portal） | `http://10.1.88.4`（HTTP，**仅校内网可达**；本机实测不可达） |
| 自助服务 | `http://srunwebserver.device.nchu.edu.cn:8800/` → `218.65.113.234`（**公网可达**，本机实测 200） |
| 无线信号 | `NCHU_Wireless`（开放 + **Web 认证**，推荐；师生都能用）、`南昌航空大学`（802.1X 自动认证，**仅教职工**）、`eduroam`（仅办公区） |
| 账号 | **统一身份认证账号**（学生=学号，教职工=工号）+ 统一身份认证密码 |
| 默认权限 | 学生默认**只开内网**（校内系统/资源），上外网需额外开通 |
| 有线 | 宿舍另有一套运营商认证客户端（`app.nchu.edu.cn` 下载），**不走**这套 Portal |
| 多设备 | 统一身份认证有**终端唯一性校验**；教职工可选「上网认证登录」实现多 PC |

自助服务实测：

```
GET http://srunwebserver.device.nchu.edu.cn:8800/            → 200，标题「登录」
    两种登录方式：
      ① 统一身份认证登录  → /site/nchu
      ② 用户名密码登录    → /login（账号 + 密码 + 验证码，密码用页内 RSA 公钥 jsencrypt 加密）

GET /site/nchu → 302
    Location: https://passport.nchu.edu.cn/loging.aspx
              ?SiteID=20
              &Timespan=2026/10/25 22:10:48
              &ReturnURL=http://10.1.88.9:8800/sso/nchu/index
              &SignText=cbdbb29afa49e707b135af5c624eecc8
    ↑ SignText 由 srunwebserver 服务端签名，客户端无法伪造 → SSO 只能「从 /site/nchu 发起」
    ↑ ReturnURL 是内网 10.1.88.9:8800，所以**整条 SSO 回跳链路必须在校园网内完成**
```

统一身份认证（passport）实测：ASP.NET WebForms，`__VIEWSTATE / __EVENTVALIDATION / __VIEWTARGET` + `username` + `password`，**默认无验证码**（多次失败后才可能出现）。技术上可自动化填表登录，但需要保存密码。

### 3.2 官方 App 到底有没有这个功能

**没有。** 反编译全量检索结论：

- 无 `eportal / srun / wlanuserip / drcom / h3c` 等认证协议特征串；
- 无 WiFi 连接/认证类（`WifiManager` 只在 `SystemUtil.getWIFISsid()` 里读 SSID，用途是给 OA WebView 拼 `ssid` 头和 UA）；
- `SettingActivity` 的 WebView 入口只有两个：改密码 `go.nchu.edu.cn/?id=79`、手机号 `?id=83`；另外 `MainActivity` 里有一卡通 `?id=63&state=0018`、忘记密码 `?id=60`，**没有校园网**；
- 官方登出/认证相关只有 IM 层，跟网络无关。

所以学校文档里那句「打开南昌航空大学客户端APP，使用一键上网快速登录」，指的是**别的客户端**（深澜配套 App 或学校旧版），蓝航 App 里没有这个功能。
→ 对我们是**空白地带，也是差异化价值点**。

### 3.3 深澜 5.x 认证协议（一键认证的核心）

纯 HTTP + JSONP，**三次 GET**，无需任何 SDK：

```
① 取挑战值
GET http://10.1.88.4/cgi-bin/get_challenge
      ?callback=jsonp_<ts>&username=<学号>&ip=<本机IP>&_=<ts>
 → jsonp_123({"challenge":"<一次性 token>","client_ip":"10.x.x.x","error":"ok","expire":"60"})
     token 60 秒有效，一次一用

② 本地算三个参数
   hmd5   = HMAC-MD5(key = challenge, msg = 密码)          ← 5.x 新版；老版是 md5(密码+challenge)
   info   = "{SRBX1}" + srunBase64( XXTEA( json, challenge ) )
            json = {"username":"<学号>","password":"<密码>","ip":"<IP>","acid":"<ac_id>","enc_ver":"srun_bx1"}
                   （紧凑序列化，键序不能变）
   chksum = SHA1( challenge+username + challenge+hmd5 + challenge+acid
                + challenge+ip + challenge+"200" + challenge+"1" + challenge+info )

③ 提交登录
GET http://10.1.88.4/cgi-bin/srun_portal
      ?callback=jsonp_<ts>&action=login&username=<学号>
      &password={MD5}<hmd5>&ac_id=<ac_id>&ip=<本机IP>
      &chksum=<chksum>&info=<info>&n=200&type=1
      &os=Android&name=Android&double_stack=0&_=<ts>
 → jsonp_123({"error":"ok","suc_msg":"login_ok","uid":...})

④ 查在线状态 / 下线
GET /cgi-bin/rad_user_info?callback=jsonp_<ts>&_=<ts>
 → {"error":"ok","user_name":"<学号>","online_ip":"...","sum_bytes":...,"online_time":...,"user_balance":...}
   未登录时 error = "not_online"
GET /cgi-bin/srun_portal?callback=...&action=logout&username=<学号>&ip=<IP>&ac_id=<ac_id>&_=<ts>
```

两个必须照抄的实现细节：

1. **自定义 Base64 字母表**（不是标准表，用标准表服务端不认）：
   ```
   LVoJPiCN2R8G90yg+hmFHuacZ1OWMnrsSTXkYpUq/3dlbfKwv6xztjI7DeBE45QA
   ```
2. **XXTEA**：标准 XXTEA（`delta = 0x9E3779B9`），但输入要按 **UTF-16 码元小端**打包成 32 位字（对齐 JS 的 `charCodeAt`），末尾追加明文长度（码元数）。

> 可直接参考的公开实现（协议文档级别，非代码拷贝）：
> `github.com/Xinzhe99/zju-autologin/blob/main/docs/srun-protocol.md`、
> `github.com/demo133/campusnet/blob/main/docs/providers.md`。
> 落地时必须用 **NCHU 门户自己的 JS** 校对一遍（`http://10.1.88.4/srun_portal_pc?ac_id=<id>&theme=pro` 页面内的混淆脚本），因为各校 5.x 存在 `md5(pwd+token)` 与 `HMAC-MD5(token,pwd)` 两种变体。

### 3.4 一键认证的落地设计

```
设置 →「校园网」
 ├─ 校园网账号      （默认 = Session.username，可改，如教职工用工号）
 ├─ 校园网密码      （Keystore AES-GCM 加密后存 SP；不落明文）
 ├─ [立即认证] / [下线] 按钮
 └─ 状态：未连接 / 已认证（在线时长 · 流量）/ 认证失败(错误码)

主页或课表页顶部可选一条「未认证」提示条 → 点击 = 一键认证
```

认证流程（全在 `Dispatchers.IO`，不阻塞 UI）：

```
1. 探测：GET http://10.1.88.4/cgi-bin/rad_user_info（超时 3s）
     ├─ 通 → 已在校内网
     └─ 不通 → 提示「请先连接 NCHU_Wireless」（不需要读 SSID，也就不需要定位/NEARBY_WIFI_DEVICES 权限）
2. 取本机 IP：ConnectivityManager.getLinkProperties(activeNetwork).linkAddresses 里第一个 IPv4
     （比 WifiManager.dhcpInfo 稳，且 API 26+ 免权限）
3. get_challenge → 算 hmd5/info/chksum → srun_portal?action=login
4. 成功 → 再查一次 rad_user_info 确认，刷新状态卡片
```

注意事项：

- **不要读 SSID 判断网络**：Android 10+ 读 SSID 需要 `ACCESS_FINE_LOCATION`（33+ 还要 `NEARBY_WIFI_DEVICES`），为一个认证功能弹定位权限，用户观感极差。用「能不能连上 10.1.88.4」做探针，零权限。
- **不做后台自动重连**：Doze + 各家 ROM 省电策略下必然不可靠，反而耗电。只做「前台一键 + 打开 App 时静默检查一次（已认证就不打扰）」。
- **密码存储**：`Session` 现在只存 token。新增 `campusPwdCipher`（AES/GCM/NoPadding，key 存 Android Keystore，`setUserAuthenticationRequired(false)`），SP 里只放 `iv + ciphertext`。
- **别学官方明文存密码**（`LoginActivity:395` 的 `SPUtils.put("pwd", 明文)`）。那是为 `onReceivedHttpAuthRequest`（Basic Auth）兜底用的，代价是密码裸奔。
- **限速**：`get_challenge` 60s 过期；连续失败时服务端可能有锁定策略（待实测），失败 3 次就提示「请到自助服务重置密码」。

### 3.5 「校园网账号设置」的两种理解，都要覆盖

| 理解 | 落点 | 建议 |
|---|---|---|
| A. App 内**绑定**校园网账号密码，供一键认证用 | 设置页「校园网」分组 + Keystore 加密存储 | ✅ 必做（一键认证的前置） |
| B. 学校的**网络认证自助服务**（改上网密码、查在线设备、踢设备） | `srunwebserver:8800` WebView，入口 `/site/nchu`（SSO） | ✅ 建议做，成本半天：复用 §2 的 WebView 容器，直接把 URL 换掉即可 |
| C. 走统一身份认证门户改密码 | `go.nchu.edu.cn/?id=79`（官方已在用这个 id 做「修改密码」） | 可选：真正的「统一身份认证改密」官方走 id=79；校园网上网密码请走 B |

因为自助服务 `:8800` 是**公网可达**的，B 项在 4G/校外也能打开（但 SSO 回跳 `10.1.88.9:8800` 需要校内网，校外会断在 passport 回跳那一步）。要提醒用户「校内网环境使用」。

### 3.6 权限与系统限制

| 事项 | 结论 |
|---|---|
| 读 SSID | **不要**。用 10.1.88.4 探针代替，零权限 |
| 本机 IP | `ConnectivityManager.linkProperties`，免权限 |
| 明文 HTTP | `usesCleartextTraffic="true"` 已开，`http://10.1.88.4` 可用 |
| 后台保活 | 不做。厂商 ROM（HyperOS 等）会杀；前台一键足够 |
| 双栈 / IPv6 | 若校园网开了双栈，`double_stack` 要按门户 JS 判断；NCHU 目前未见（待实测） |
| 终端唯一性 | 同账号多设备互踢是校方策略，客户端无法绕过，失败时给明确文案 |

### 3.7 风险与「待真机」清单

| # | 待验证 | 为什么必须先验 |
|---|---|---|
| 1 | `ac_id` 实际值 | 多数学校是 1，但从门户 `srun_portal_pc?ac_id=` 读才保险；写错必失败 |
| 2 | `hmd5` 变体（HMAC-MD5 vs md5(pwd+challenge)） | 5.x 两种都存在，错一种就 100% 登录失败 |
| 3 | `info` 的 `enc_ver`（`srun_bx1` vs `srun_bx1_1`） | 同上，须与门户 JS 一致 |
| 4 | 门户是否强制走 SSO（`/site/nchu`），用户名密码登录是否被禁用 | 若禁用，原生一键认证只能用「统一身份认证账号密码」去 SSO，链路变复杂 |
| 5 | 失败码表（密码错误 / 已在线 / 账号停用 / 欠费） | 现在是「只开内网」，欠费/停用非常常见，文案要能对应 |
| 6 | 自助服务 `:8800` 校外 SSO 是否可用 | 影响 §3.5 B 项的文案 |
| 7 | 是否与运营商链路共用 portal | 宿舍有线走运营商客户端，无线走 Srun，别混 |

### 3.8 验收清单

**办事大厅**
- [ ] 进入工作台 → 应用宫格/分类正确，不白屏
- [ ] 点卡片 → 应用内 WebView 打开，标题取 `webviewtitle`
- [ ] 应用下架 → 提示「应用已关闭」，不是空白
- [ ] 退出再进同一应用 → token 重新获取，不 401
- [ ] 返回键层级正确（H5 二级页 → 工作台 → 退出）
- [ ] 深色模式/切换语言后 H5 文案跟着变（`window.language`）

**校园网**
- [ ] 未连校园网 → 一键认证给「请先连接 NCHU_Wireless」，不卡死
- [ ] 连上但未认证 → 认证成功，状态卡片显示在线时长/流量
- [ ] 已认证 → 按钮变「下线」，下线后状态回到未认证
- [ ] 密码错误 → 明确提示，不显示技术错误码
- [ ] 杀进程重进 → 账号仍在、密码不清空、**SP 里看不到明文**
- [ ] 无定位权限、无 NEARBY_WIFI_DEVICES 权限下全流程可用

---

## 4. 工作量与落地顺序

| 阶段 | 内容 | 估算 |
|---|---|---|
| 1 | 工作台 WebView 补齐（注入 + `webviewtitle` 拦截 + `getAppToken`）+ 入口 | 0.5 天 |
| 2 | 原生应用宫格（`/apps/all` + 分类 + 搜索 + 收藏只读） | 1 天 |
| 3 | 校园网账号设置（Keystore 加密存储 + 设置页分组 + 文案中英） | 0.5 天 |
| 4 | 深澜一键认证（协议实现 + 状态机 + 错误码表） | 1–1.5 天 |
| 5 | 自助服务入口（复用 WebView，URL 换成 `:8800/site/nchu`） | 0.5 天 |

原则不变：**0 新增第三方库**（MD5/HMAC/SHA1/XXTEA/Base64 变体都是几十行手写，比引库更可控），符合 AGENTS.md 第 5 节。

---

## 5. 需要你确认的 4 个决策点

1. **办事大厅入口放哪**？①设置页一个二级入口（最省事）②底部导航新增一栏「服务」（要动玻璃底栏，成本高）③主页顶栏图标。
2. **要不要原生宫格**（方案 B），还是先做纯 WebView（方案 A）把功能跑通？
3. **校园网密码能不能存在 App 内**（Keystore 加密）？不存的话，每次一键认证都要手输，体验接近没有。
4. **一键认证的范围**：只做「立刻认证 / 下线」，还是要加「打开 App 时自动尝试认证一次」？（我建议后者，但需要明确它不保证后台常驻。）
