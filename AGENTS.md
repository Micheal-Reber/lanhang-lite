# AGENTS.md — 蓝航 Lite（com.lanhang.lite.im）

南昌航空大学官方 App「蓝航」（`cn.edu.nchu.nahang`，UA 标识 `NchuApp/1.0.14`）的第三方轻量客户端。
功能范围：账号登录 + 课表原生渲染（周视图/网格）+ 成绩（学期切换/统计）+ 工作圈（融云圈动态）+ 设置（亮/暗主题开关、壁纸动态取色开关、课表导出 .ics/.csv/分享）；底栏四 Tab（课表/工作/工作圈/设置）。不做 OA 应用列表。
**2026-12-01 起只有单版本**：轻量版（`com.lanhang.lite`）停更，私信版沿用 `com.lanhang.lite.im`
并把应用名改成「蓝航 Lite」。`src/im` 已并入 `src/main`、flavor 已删除；`ImBridge` 的注入
机制（`ImInitializer` 进程启动前 install）保留 —— 别再按「两个版本」写条件代码，也别把 `R.bool.has_im` 当唯一开关（现在恒为 true）。
（成绩曾被用户移除，2026-10-21 应用户要求加回；2026-11-14 导航互换：成绩从底栏 Tab 挪到设置里当二级页，底栏第二项换成「工作」——就是原设置里的「网上办事大厅」。）

---

## 1. 主要数据来源（API 端点）

### 1.1 主 API：`https://nginx-1.app.nchu.edu.cn/api`
官方 App 自身的 REST 接口，常量取自反编译 `cn.edu.nchu.nahang.ui.CustomHttp:13` 与 `ui.utils.HttpUtils:35`。

| 端点 | 用途 | 说明 |
|---|---|---|
| `POST /user/security_login` | 登录 | body：`username`、`password`(RSA 加密)、`agent{platform,device_id}`、`status`、`device_info{...}`；返回 LoginInfo（token、cookie 随 OkHttp 会话保存） |
| `GET /configuration/all` | 全局配置 | 下发 `password_public_key_rsa`（登录密码公钥）等，见 `net/Security.kt` |
| `GET /apps/getLdapToken` | LDAP 令牌 | **必须带登录 Cookie**；返回 `{"code":10000,"result":"字符串"}`（不是嵌套对象！）→ 用作课表握手的 `Token` 头 |
| `GET /apps/getAppToken/{appId}` | OA 应用令牌 | 同样返回 `{"code":10000,"result":"字符串"}` |
| `POST /apps/all` | OA 应用列表 | body `{"state":[0,1]}`；本项目仅保留接口，UI 已删除应用列表 |
| `GET /user/refreshUserByDel/{userId}` | 登录态探测 | 登录成功后调用 |

成功码：一般 `code=10000` 且外层 `{"code":..,"msg":..,"result":..}`；token 类接口用 `RawTokenResponse` 解析（见 `net/Models.kt`）。

### 1.2 课表 miniapp：`http://miniapp.app.nchu.edu.cn`
课表不是主 API，是独立「小程序」站点，须先经网关握手换会话：

1. **握手**：`GET https://go.nchu.edu.cn/?id=78&state=/schedule`（**走 https**，go 网关支持 443；miniapp 不支持 443 仍 http），带请求头：
   - `Token` = ldapToken（步骤 1.1）
   - `Version` = `1.0.14`
   - `DeviceID` = ANDROID_ID
   - `User-Agent` = 完整 UA 指纹（见下）
   服务端 302 → `miniapp.app.nchu.edu.cn/api/auth?uid=...&signtext=...&redir=/schedule`
   （**signtext 由服务端生成，客户端不做签名**）→ 跟随后获得 miniapp 会话 Cookie（存入 `ApiClient` CookieJar）。
   **安全约定（2026-12-28）**：带 `Token` 头的网关请求统一走 `net/GatewayAuth.kt`（`MiniappApi`、
   `LibrarySeatApi` 已接入）——**手动跟随 302**，`Token`/`DeviceID` 只发 https 网关第一跳，
   后续跳只带 UA（OkHttp 默认自动跟随跨域只剥 `Authorization`、不剥自定义 `Token` 头，会把
   ldapToken 泄露给 http 落地页或伪造 302 的外站）；跳转 host 必须在 `*.nchu.edu.cn` 内。
2. **取数**：`GET /api/common?method=GetSchedule&week=N`，带同一 UA。
   成功 `{"code":0,"msg":"ok","data":{...}}`（**成功码是 0，不是 10000**）。
   **关键坑（2026-10-22 实测）**：`GetSchedule` 返回的是**该周展开的课程集合**，不是全量课表——不带 `week` 参数=只返回当前周该上的课（当周不开的课根本不在里面，本地 `isWeekValid` 过滤变不出来）。官方 chunk_698.js 每次切周都重新请求 `GetSchedule&week=N`。必须按周请求、按周缓存。
   **会话坑**：miniapp 会话失效时服务端仍返 `200` 但 **body 为空**；ldapToken（JWT）约 2 小时过期，握手会返 `Error.aspx?code=4000 客户端身份鉴权失败`。`MiniappApi.fetchCommon` 已实现：空 body → `clearMiniappCookies()`（**只清 miniapp 域，勿用 clearCookies() 全清会删掉 RCESESSIONID**）→ `handshake`（内部先 `isJwtFresh` 判断并用 RCE 会话 `getLdapToken` 刷新）→ 重试一次。

`GetSchedule` 数据结构（models 见 `schedule/ScheduleModels.kt`）：

```json
{"code":0,"data":{
  "xnxqId":"2026-2027-1",
  "week":{"当前周次":"8","起始周次":"1","结束周次":"20"},
  "schedule":[{"星期":"星期一","节次":[{"节次名":"05","课程":[
    {"课程名":"...","教师":"...","教室":"...","周次":"6-15","单双周":"0"}]}]}]
}}
```
- `周次`：如 `"6-15"`、`"1-16,18"`；`单双周`：`0`=每周、`1`=单周、`2`=双周
- 一天最多 11 节；`节次名` 是两位字符串（"01"~"11"）

#### 成绩（同一 miniapp，state=/score）
- 入口：OA 应用列表（`POST /api/apps/all`）下发 `http://go.nchu.edu.cn/?id=78&state=/score`（与课表同 id=78）
- **会话复用**：与课表同一 miniapp 会话（同一 `_uuid` Cookie），无需二次握手（已实测）；页面 JS chunk 见 miniapp `/public/js/727.*.js`
- `GET /api/common?method=GetXnxqList` → `{"code":0,"data":[{"学期ID","学期名称","当前学期":"1"}...]}`
- `GET /api/common?method=GetStudentScore&xnxqId=2025-2026-1` → `{"code":0,"data":[{"课程名称","学分","总成绩","课程性质","课程属性","考试方式","总学时","课程号","学年学期ID"}...]}`
- models 见 `grades/GradeModels.kt`；当前学期可能为空数组（期中无成绩属正常）

**UA 指纹**（`MiniappApi.UA`，抄自官方 `RceWebViewActivity.java:229` 的拼接规则）：
```
Mozilla/5.0 (Linux; Android 16; 23116PN5BC Build/BP2A.250605.031.A3) AppleWebKit/537.36
(KHTML, like Gecko) Version/4.0 Chrome/153.0.8010.36 Mobile Safari/537.36
NchuApp/1.0.14 NetType/WIFI MicroMessenger/8.0.47.2560
```

### 1.3 其他站点（WebView / 独立子系统）
- `https://form-design-m.paas.nchu.edu.cn/`（表单）
- `go.nchu.edu.cn/?id=60/63/79/83` 等（官方各功能入口）
- `?id=78&state=/schedule`（课表入口）——该地址**未在官方代码硬编码**，由 OA 应用数据动态下发 + 抓包探测确认。
- 网上办事大厅工作台 `https://nginx-1.app.nchu.edu.cn/workbench/application.html`（地址来自 `GET /api/configuration/all` 的 `features.work.url`，不写死）。**我们不用这个页面**，只取它的接口（见 1.6）。
- 网络认证自助服务 `http://srunwebserver.device.nchu.edu.cn:8800/site/nchu`（用 `OaWebViewActivity` 打开，SSO 回跳要校内网）
- 校园网认证门户 `http://10.1.88.4`（**仅校园网内可达**；走原生协议，不用 WebView，见 1.7）
- **赣青二课**（江西省高校第二课堂成绩单平台）`https://gqhw.jxmediacenter.com/#/`：
  **校外**独立站点，Vue + uni-app 单页应用（`#/` 是 hash 路由，去掉就是白屏），
  服务端 `/apps/all` 里没有它。2026-11-14 用户要求接进「工作」Tab，做法是**本地补一条宫格入口
  + WebView 承载**（常量见 `oa/OaNativeApps.kt`，由 `OaHallFragment` 注入「团学活动」分组）。
  **不做原生页**：上百条前端路由且全程要登录态。它同时也是 `OaWebViewActivity`「校外站点不带
  RCE 伪装头」和 `WebLoginStore`（会话 Cookie 持久化）这两个改动的由来。
  **扫码签到/签退 + 「我的活动」白屏**（2026-11-15 同步分叉第 77 轮，`ui/GqhwScripts.kt`）：
  - 站点右上角扫码按钮走 `window.CP2.showScanQr({needResult:1})`。这个 `CP2` 是青新闻 App 注入的桥，
    站点自己铺的 stub 返回的 Promise **永不 resolve** → 点了毫无反应。所以由 `GqhwScripts.SCAN_BRIDGE_JS`
    把 `CP2.showScanQr` 换成「调 `LhScan.scan()` → 起 `ScanQrActivity`（Camera1 + zxing 解码）→
    resolve `{code:1,data:{qrCode}}`」，取消回 `{code:0}`（`OaWebViewActivity#deliverScanResult`）。
  - 🔴 **不要对二课伪装微信 UA**。分叉试过（想让扫码按钮走站点自带的 html5-qrcode），实测**整页重载、
    Vue 根本没挂载**（`#app` 消失），比原来更糟。`CP2` 在 WebView 里本来就是完整的整套桥对象，
    缺的只是 resolve —— 接管它才是正解。
  - 🔴 **JS 桥只在 `jxmediacenter.com` 注入**（`addJavascriptInterface(ScanBridge, "LhScan")`），
    不给其它校外站点留任何能调 App 的口子。
  - **CAMERA 权限要自己申请**（`startScanForWeb` 里）：分叉的实现依赖「网页曾用 getUserMedia 请求过摄像头」
    这个副作用，我们接管 CP2 之后网页不再走那条路，不自己申请的话扫码页永远直接回取消。
    另外 `WebChromeClient.onPermissionRequest` 也要显式 grant（网页自带的 html5-qrcode 扫码页要
    `getUserMedia`，少这一步是「进了扫码页但画面全黑」）。
  - **「我的活动 → 更多」白屏**是两个 H5 bug 叠加：① 该页 `onLoad` 第一句就 `this.$refs.draftsItem.handleSearchData("")`，
    而 `draftsItem` 是「草稿箱」tab 的组件，默认 tab 下没渲染 → TypeError → 挂载中断；
    ② 就算挂上，`.content-list → .uni-scroll-view` 整条祖先链高度都是 0，滚动容器又带 `overflow:hidden`，
    内容被整块裁掉。`GqhwScripts.COMPAT_JS` 用 Vue.mixin 给 `$refs.draftsItem` 打桩（`handleSearchData`
    延后 300ms 转给实例自身，它正是首屏加载的触发器，不能留空实现），并用 `lhFixList()` 给第一个
    `overflow:hidden` 祖先补一个确定高度。
  - 排查入口：`onConsoleMessage` 把网页 console 全量打进 logcat（tag `OaWebView`）。uni-app 白屏时
    唯一的线索就是那几条报错。
  - **扫码页三件必须做的事**（2026-11-15 同步分叉第 78/79 轮，`ui/ScanQrActivity.kt`）：
    ① 🔴 **预览必须自己算 centerCrop**。Camera1 没有 `SCALE_TYPE_CENTER_CROP` 这类开关，
    `SurfaceView` 用 `MATCH_PARENT` 就是把 4:3 的画面按屏幕比例硬拉（1220×2656 上横向拉长一倍多）。
    `CoverSurfaceView.onMeasure` 按 `ratio = previewH / previewW` 放大到盖住父容器，父容器居中 + 裁剪。
    **注意是 `previewH / previewW`（反的）**：`setDisplayOrientation(90)` 之后画面转成竖版，
    显示宽/高 = 原高/原宽，写反了竖屏下更歪。
    ② **取景框用 Canvas 画，不引图片**：四周压暗分四块 `drawRect`（别用 `CLEAR` 图层挖洞，
    相机预览上会掉帧）+ 方形取景区（边长 `min(w,h)*0.66`，中心上移 6% 给底部提示让位）+ 四角亮线 + 扫描线。
    ③ **手电筒先问 `supportedFlashModes` 再设**：模拟器与不带补光灯的前摄返回空列表，
    直接设 `FLASH_MODE_TORCH` 抛 `IllegalArgumentException`；设置失败要**回滚按钮状态**
    （按钮亮着但没补光比不亮更误导人），`stopPreview` 里也要复位 —— 否则下次进来按钮还停在上次的状态。
    图标见 `res/drawable/ic_torch.xml`（Material `flashlight_on`，`fillType="evenOdd"` 才挖得出筒身，
    自绘三版全失败：像插头 / 像 T 字 / 像叉子）。
  - 🔴 **uni-app 的页面是复用的，DOM 补丁不能只挂 `mounted`**：从活动详情按返回，列表页走的是
    `onShow`，`mounted` 不会再触发，而缓存页面重新摆上来时那条 flex 高度链**又塌回 0** → 又白屏
    （「点右下角刷新才恢复」就是「只有重建 DOM 才会触发修复」的指纹）。`COMPAT_JS` 现在三个触发点：
    `mounted`（首次）/ `created` 里给页面 `$options.onShow` 包一层（120/500/1500ms 各补一次）/
    700ms 低频轮询兜底（`document.hidden` 时跳过）。`lhFixList` 第一句就是找 `.list-bg`，找不到立即返回，开销可忽略。
  - 🔴 **`OaWebViewActivity` 的 `loadUrl` 必须在系统栏 inset 落地之后**（2026-11-15 用户报「赣青二课顶部被压掉一行」）：
    本页的最终高度 = 屏幕 − 状态栏 − 顶栏 − 导航栏，而这几段 padding 是布局后才生效的。
    早先 `onCreate` 里直接 `loadUrl`，页面先按整屏 `100vh` 排好版，随后视口被压矮几十像素，
    站点里 `position:fixed` 的顶栏 / 吸顶 tab 就整体错位（表现是某排文字只剩半截）。
    现在 `startLoad()` 由 inset 回调里的 `v.post {}` 触发（另加 600ms 兜底），页面一开始拿到的就是最终高度。
    **任何「加载后再改 WebView 尺寸」的改动都会重新引入这个问题**（键盘、分屏、旋转同理）。

### 1.4 会话与 Cookie
- 主 API 会话：登录下发 `RCESESSIONID`（**path=/api**），持久化在 SP `lanhang_cookies`（重启不丢）；miniapp `_uuid` 仅内存。
- 融云圈鉴权取 cookie 值须用 **`https://nginx-1.app.nchu.edu.cn/api/` 探测 URL 匹配**（用根路径会漏掉 path=/api 的 RCESESSIONID），取 `=` 后的值。
- 登录态持久化在 `SharedPreferences lanhang_session`（`session/Session.kt`），**仅存本机，不上传**。

### 1.5 工作圈（融云圈，`https://nginx-1.app.nchu.edu.cn/moments/api`）
- `POST /user/auth` body **`{"cookie":"<RCESESSIONID值>","user_id":"<staff.id>"}`**（键名是 `user_id`！）→ `{"code":20000,"result":{"authorization":...}}`；成功码 **20000**，`20003`=auth过期自动重登重试
- `GET /timeline?from_feed_id=&size=10` → `{feed_ids:[...]}`；`POST /feed/batch?with_comments=true&comment_size=50&with_likes=true&like_size=50` body **`{"ids":[...]}`** 拿动态正文
- `POST /like {"feed_id"}`、`DELETE /like/{id}`、`POST /comment {"feed_id","type":0,"content","reply_to":""}`；请求带 `authorization` 头
- 用户姓名头像：主 API `POST /staffs/batch` body `{"ids":[...]}` → `code:10000`，**数据在 `result.data[]`**（不是顶层 `data`，排查时容易读错成「返回空」），元素含 `id,name,portrait_url,portrait_big_url,depart_name,duty_name`（`getUserId()` 返回的是 `id`）
- 个人资料（工作圈点头像）：`GET /staffs/{id}` 才有 `email`/`mobile`/`org`/`userOrgencode`/`orgs_info`，**失败码 10001 NOT_PERMITTED 必须回退 `staffs/batch`**（学生查同学就是这条路径，不回退＝整页空白）；**成功但 `portrait_*` 为空串时也必须用 `staffs/batch` 补头像地址**（见下文头像红线）
- ⚠️ **学号与院系有两个反直觉的坑（2026-10-25 真机实测 `<学号>` 账号）**：
  - `staffs/batch` 的 `staff_no` 可能是**完整邮箱**（`<学号>@stu.nchu.edu.cn`），直接当学号渲染会让身份码条形码里编进邮箱。一律走 `StaffBrief.studentNo`（内部 `substringBefore('@')`），**不要直接用 `staff_no`**。
  - `depart_name` 对**学生**是**班级代码**（`<班级代码>`）不是学院名；真学院要取 `org` 的第一段（`仪器科学与光电工程学院-2024-<班级代码>`），或 `orgs_info[0].path` 里最靠后的中文名节点（path = 学校 › 学生 › 学院 › 2024 › 班级）。专业是 `userOrgencode`，只有 `staffs/{id}` 有。
- 隐私位：`GET /user/getUserStatusById/{id}` → `mailFlag`/`telFlag`/`userWorkFlag`… **0 = 公开，非 0 = 打码**；查看者身份 `GET /user/getUserWork`（`"0"` = 学生，**返回的是 JSON 数字不是字符串**，Gson 转 String 字段可正常得到 `"0"`）；学校名 `company_id` → `GET /companies/{id}`
  - 实测（学生账号本人）：`telFlag=1, mailFlag=0, messageFlag=1, userWorkFlag=0, friendFlag=0`；`getUserWork → 0`；`/companies/{id} → name=南昌航空大学`。
- 登录模型坑：LoginInfo JSON 字段是 **`staff`**（`@SerializedName`），staff 里是 **`id`** = 融云 userId
- 请求/响应调试 dump：`filesDir/moments_last.json`（含 req/resp）

### 1.6 网上办事大厅（工作台接口，`oa/` 包）
- 列表 `POST /api/apps/all` body **`{"state":[0,1]}`**（**必须带 RCE 会话 Cookie**）→ `result.type1.apps` / `result.type2.apps` / `result.type2.types[].apps{id,name,description,home_page_url,logo_url,state,type,order_num}`；无会话时 `{"code":10108,"msg":"no login"}`
  - **实测（2026-10-25，60 个应用）**：`type1.apps` 与 `type2.apps` **都是空数组**，内容全在 `type2.types[]`（7 个分类，每组 1–20 个）。所以「基础应用 / 其他应用」两个分组永远不会出现，分类名取 **`type_name`**（不是 `name`）。
  - 字段命名不一致：`/apps/all` 用 `order_num`，`/apps/{id}` 用 **`orderNum`** → 模型两个都得认（`@SerializedName(alternate)`）。
  - 落地页有**明文 http**（如 `miniapp` / `m.app` / `lib-zw`），依赖清单里 `android:usesCleartextTraffic="true"`，去掉它会让这些应用打不开；
    但 **`go.nchu.edu.cn` 一律升级 https**：`OaWebViewActivity` 的 `normalizeGatewayUrl` 会把 go 的 http 链接改 https，
    且 `headersFor` 只在 https 请求附带 `Token`/`DeviceID`；主站 `RCESESSIONID` 同步进 WebView 时只写 `https://nginx-1...` 并加 `; Secure`（不扩散到 http 或根域）。
- 单应用 `GET /api/apps/{id}` → `home_page_url`（下架的应用回非 10000）
- 打开令牌 `GET /api/apps/getAppToken/{id}` → `{"code":10000,"result":"<token>"}`，**一次性**，每次打开都要重新取
- **WebView 的 `Token` 头必须是新取的 `appToken`，不能用 `Session.ldapToken`**
  - `ldapToken` 约 2h 过期，过期的拿去请求，网关（`go.nchu.edu.cn`）回 **`Error.aspx?code=4000`（客户端身份鉴权失败）**；
    完全没带 Token 则是 **`code=20000`**。两个码含义不同，别混。
  - 2026-10-26 踩过：`OaWebViewActivity` 写成 `appToken?.let { put("Token", it) } ?: run { …ldapToken… }`，
    而 **`HashMap.put` 返回旧值（首次为 null）**，elvis 把「put 成功」误判成「appToken 为空」，
    用过期的 ldapToken 覆盖了刚取到的 appToken → 大厅里每个应用都打不开。
    **凡是要写 `x?.let { map.put(k, it) } ?: 兜底` 的地方，一律先算值再 put**（`val v = x ?: fallback; v?.let { put }`）。
  - `OaApi.freshLdapToken()` 是唯一合法的 ldapToken 退路（先 `isJwtFresh` 判有效期，过期就重新取）。
  - 实测（PC 脚本，同一地址同一时刻）：新 appToken → `302 ehallFrom.aspx?uid=…&signtime=…` ✅；过期 ldapToken → `302 Error.aspx?code=4000` ❌。
    另外 **`ehallFrom.aspx` 这一跳不能再带 `Token`**（带了就 4000），WebView 跟 302 时天然不带 additionalHttpHeaders，正好符合。
- 收藏 `GET /api/apps/favorites` → `result.apps: [appId]`，**只读**（写入接口未逆向）；拿不到就当没有，只影响排序
- 落地页为空或 `rce://chat?…` 时官方跳公众号会话，我们没有 IM → 提示「该应用只能在官方 App 内打开」
- 调研与工作台 H5 契约全文见 `docs/oa-hall-and-campus-network-research.md` §2.3

### 1.7 校园网（深澜 Srun 5.2.2，`campusnet/` 包）
- 认证门户 `http://10.1.88.4`（HTTP，**仅校园网内可达**；连不上 = 不在校园网，这就是「不读 SSID」的判定依据）→ 302 到 `/index_1.html` → `/srun_portal_pc?ac_id=1&theme=pro`
- 三次 GET：`/cgi-bin/get_challenge?...&username=&ip=` → `/cgi-bin/srun_portal?action=login&…` → `/cgi-bin/rad_user_info`（状态）/ `action=logout`（下线，参数 `username/ip/ac_id`）
- 本地要算三个参数：`hmd5 = HMAC-MD5(challenge, 密码)`、`info = "{SRBX1}" + 自定义base64(XXTEA(json, challenge))`、`chksum = SHA1(每段前拼 challenge)`；json 键序固定 `username/password/ip/acid/enc_ver`；`n=200`、`type=1`、`enc_ver=srun_bx1`
- **自定义 base64 字母表**（标准表服务端不认）：`LVoJPiCN2R8G90yg+hmFHuacZ1OWMnrsSTXkYpUq/3dlbfKwv6xztjI7DeBE45QA`
- 🔴 **XXTEA 必须用「深澜变体」，不是标准 XXTEA**（2026-10-25 校内实测踩实）：
  - 门户 `Portal.js` 的 `encode()` 被混淆成三步加法 `m = (z>>>5 ^ y<<2); m += (y>>>3 ^ z<<4 ^ (d^y)); m += (k[(p&3)^e] ^ z)`；
  - 标准 XXTEA 是 `((z>>>5 ^ y<<2) + (y>>>3 ^ z<<4)) ^ ((sum^y) + (key^z))`，**两者数学上不等价**；
  - 用标准实现本地自测怎么都对，服务端稳定回 **`auth_info_error`**（chksum 已通过，只是 info 解不开）；
  - 换成本文件里的变体后服务端立刻回 `error:ok` + `suc_msg:ip_already_online_error`。
  - 另：输出**不裁剪**，长度固定 `v.size*4`（含末尾长度字），服务端用 `l(v,true)` 自行还原。
- 参数打包细节：按 **UTF-16 码元**（完整 16 位，不是低字节）小端压进 32 位字，末尾追加码元数；`n = v.size - 1`（最后一个下标，不是元素数），轮数 `6 + 52/(n+1)`
- `hmd5` 有两种历史变体（HMAC-MD5 / `md5(密码+challenge)`），开关是 `SrunApi.USE_LEGACY_HMD5`；实测 NCHU 用 HMAC-MD5（js-md5 的双参形式就是 HMAC）
- `ac_id` 首次从门户首页跳转地址探测（`ac_id=(\d+)`），探测不到用保存值；**NCHU 实测 `ac_id=1`**
- 🔴 **用户名必须带身份域，否则一律「账号不存在」（2026-10-26 真机实测）**：
  - 深澜接的是 **LDAP**，账号在 LDAP 里是「学号 + 身份域」：`<学号>@stu.nchu.edu.cn`（学生）、`工号@nchu.edu.cn`（教职工）、`@tmp`（其他）。
  - 只发裸学号 → 服务端回 **`E2531: User not found`**（界面上就是「账号不存在或不在认证范围」）；
    带上域 → 同一账号立刻变成 `E2901: ldap_bind error`（= 账号找到了，只是密码错）。**两者只差一个后缀，症状完全误导。**
  - 门户前端 `main.js` 明写 `portal.userInfo.username + portal.userInfo.domain`；
    身份域下拉在登录页 HTML 里：`<select id="domain">` → `<option value="1-@stu.nchu.edu.cn" selected>`。
  - 实现：`SrunApi.detectDomains()` 解析该下拉（不写死），`login()` 按域依次尝试，
    **只有 E2531 才换域**（其它错误重试无意义，且服务端有失败次数限制 E2533）。
    命中的域存进 `CampusNetStore.domain`，下次直接用。
  - **`get_challenge` / `srun_portal` 的 `username` / `info` 里的 `username` / `chksum` 里的 username，四处必须一致**（都带域）。
  - 下线同理：要按**服务端认的会话名**（`rad_user_info` 的 `user_name`，带域）才能下掉。
- 门户错误码以它自带的 `lang.js` 为准（`static/themes/pro/js/lang.js`）：
  `E2531` 用户不存在 / `E2553` 帐号或密码错误 / `E2901` 第三方认证(LDAP)错误=密码错 / `E2532` 认证间隔太短(10秒) /
  `E2533` 密码错误次数超限(锁定5分钟) / `E2616` 已欠费 / `E2620` 达最大同时在线数 / `E2806` 账号未开通在此区域 / `E2842` IP 无需认证即可上网
- `error=ok` 只代表签名链路对，**是否真上线要看 `suc_msg`**：同 IP 已有会话回 `ip_already_online_error`（`SrunApi.ALREADY_ONLINE`），UI 要单独提示，不能报「认证成功」
- `rad_user_info` 实测字段：在线时长是 **`sum_seconds`**（没有 `online_time`）、流量 `sum_bytes`、`user_name` 带域名（`<学号>@stu.nchu.edu.cn`，显示前截 `@`）、另有 `products_name`/`online_device_total`
- 门户 `CREATER.defaultMethod = "sms"` 但 `portalChange` 含 `pass` → **用户名密码登录可用**（页面默认显示短信而已）
- 自助服务 `:8800` 公网可达，但 SSO 回跳 `10.1.88.9:8800` 要校内网

### 1.8 成员录（组织架构 + 找人，`directory/` 包）
- **范围**：按组织架构浏览成员 + 按姓名/学号/手机号搜索，直达个人主页（`moments/UserProfileActivity`）。
  **无任何通信能力**（无私聊/IM/好友关系），也**不引第三方库**。模块名刻意不叫「通讯录」——那会暗示有私信。
- 端点全在**主 API** `/api`（官方 `cn.rongcloud.rce.lib.OrganizationTask` / `FriendTask`，
  与 `staffs/batch` 同族；官方 HttpClientHelper 探测 URI 是 `/api/`，不在 `/moments/api`）：
  - `GET /departments/tree` → 整棵组织树（1500+ 节点一次下发，`parent_id` 为空的是根；客户端自拼树）
  - `GET /departments/root?offset=&limit=` / `GET /departments/{id}/branches?offset=&limit=` →
    某层的子部门 + 成员（**`type` 1 = 部门，其余 = 人员**），分页 50/页
  - `POST /staffs/search` body `{"keywords":[q],"with_orgs":"0","type":1}` → 按**姓名/学号/工号**找人
  - `POST /user/search/mobile` body `{"keywords":[q]}` → 只认手机号；仅当关键词是 11 位数字时补查，
    两路按 id 去重（统一入口 `RceApi.searchMembers`）
- `branches` 的成员条目**没有学号**，要用 `POST /staffs/batch` 批量补（一次请求，别逐个查）；
  学号一律走 `StaffBrief.studentNo` / `StaffSearchHit.studentNo`（`staff_no` 可能是完整邮箱，红线见第 5 节）
- 缓存（`DirectoryRepository`，`filesDir/directory/`）：树 12h、部门成员 6h 磁盘缓存 + 层级内存 LRU；
  **搜索结果不落盘**（查询词任意还带手机号，缓存收益低）
- 列表**不显示手机号**：个人主页已按隐私位（telFlag）打码，列表绕过隐私位直出不合适；
  按手机号搜人不受影响（手机号是查询词不是展示项）。个人主页的掩码矩阵（第 5 节）照旧
- 返回层级：搜索态算一层（先清关键词）→ 退一级目录 → 根层才退出

### 1.9 私信（融云 IMLib 私有云，`src/im/` 源集，仅 im 变体）

- **不是自建服务**：学校把 RCE 的 token 直接当融云 token 用，客户端连的是学校私有云
  （`nginx-1.app.nchu.edu.cn:1444`）。所以「接私信」= 接一个 SDK + 三次调用，不需要自己的服务端。
- **配置** `GET /api/configuration/all` → `features.im`（**公开接口就下发，不需要登录**；2026-10-31 实测）：
  ```json
  {"app_key":"25wehl3w7y4ew","navi_urls":["https://nginx-1.app.nchu.edu.cn:1444"],
   "media_urls":["https://nginx-1.app.nchu.edu.cn:1446"],"stats_urls":["http://xxx"]}
  ```
  模型 `ImInfo` 在 `engine/.../net/Models.kt`。`stats_urls` 是占位，别用。
- **连接三步，顺序不能变**：
  1. `RongIMClient.setServerInfo(navi, media)` —— **必须在 init 之前**，否则 SDK 去连默认
     `nav.cn.ronghub.com`（这网络不通），而且失败只表现为「连不上」，不会提示「配置写错了」；
  2. `RongIMClient.init(context, appKey)`；
  3. `RongIMClient.connect(token, cb)` —— token 就是**主 API 登录下发的那个**（官方
     `CacheTask.getToken()`），**没有单独的 IM token 接口**；只有回调 `onTokenIncorrect()` 时才
     `POST /api/user/refresh_token`（`{"code":10000,"result":{"token":"…"}}`）换一个存 `Session.imToken`。
- **SDK 锁死 2.9.x**：见第 5 节依赖例外（为什么必须本地 aar + 两处补丁）。
- **运行时**：SDK 自带 `io.rong.imlib.ipc.RongService`（`:ipc` 进程）+ 本地 sqlite（`libsqlite.so`）。
  推送组在两个 manifest 里 `tools:node="remove"`：`PushService` 会再起 `io.rong.push` 进程，
  `PushReceiver` 声明了 intent-filter 却没 `exported`（targetSdk 31+ merger 直接报错）。
- **代码**（只有 im 变体编译）`src/im/java/com/lanhang/lite/im/`：
  - `ImClient.kt`：连接状态机 / 会话列表 / 最近 40 条 / 发文本 / 未读清零；
    `IPC_DISCONNECT` 这类瞬时错误自动退避重连（0.8s / 3.2s / 7.2s）；
  - `ImConversationsActivity` / `ImChatActivity`：**原生 View**（Compose 不扩散到新页面）；
  - `ImCreateGroupActivity`：发起群聊（成员多选 → 建群，协议与入口见下「发起群聊」）；
  - `ImInitializer`：ContentProvider，进程启动即把入口注入 `core/ImBridge`；
  - `ImNotify.kt`：收到私信的系统通知（见下条）；`ImDebugReceiver.kt`：debug 专用测试通知 +
    会话消息字段转储（`DEBUG_DUMP_CHAT`）。
- 🔴 **文件消息的远端地址不一定在 `mediaUrl`**（2026-11-15 用户报「文件打不开，提示网络问题」）。
  从设备上拉 `files/<appKey>/<userId>/storage`（**没有 .db 后缀的 SQLite**，还有 `-wal`/`-shm`）
  看到的原始 content 是：
  ```json
  {"name":"s73c.png","size":153702,"type":"bin","fileUrl":"https://…:1446//v4/…png"}
  ```
  即对端把**远端地址塞进了 `fileUrl`，`mediaUrl` 是空的**。而 `downloadMediaMessage` 内部只用
  `mediaUrl` → 直接失败，界面就是我们那句「文件下载失败，检查网络后重试」。
  所以：`ImClient.remoteOf()` 两个字段都认（`mediaUrl` 优先，其次 `fileUrl`，只取 http(s)），
  **下载自己走 `ApiClient.http`**（`fetchToRecvDir`），SDK 只在「连远端地址都拿不到」时兜底。
  落点 `filesDir/im/recv/<key前32>_<safeFileName>` 与 `copyToRecvDir` **同一套命名**：
  下完那次复制会命中已有文件不重复拷，下次点开也不必再联网（按 `size` 判完整性）。
  排查手段：`adb shell curl -o /dev/null -w '%{http_code} %{size_download}' '<url>'` —— 
  这次实测 `200 / 153702`，和库里 `size` 一致，一眼就能证明「文件本身没问题、是地址没取到」。
  **打开文件的唯一入口是 `ImFileOpen`**（`recvFile` / `ensureInRecvDir` / `openBestEffort`）：
  聊天页气泡和「聊天详情 → 文件」列表都走它。它的落点 `filesDir/im/recv/<key前32>_<safeFileName>`
  必须与 `ImClient.fetchToRecvDir` 完全一致 —— 不一致就会每次点开都重下一遍。
- **文件类型：官方没有白名单，我们也不能加**（2026-11-15 调研，反编译 `RceExtensionModule` /
  `io.rong.imkit.widget.provider.FilePlugin` / `ui/file/FileListActivity`）：
  - 发送：+ 面板的「文件」是 IMKit `FilePlugin` → 自带 `FileManagerActivity`（浏览本机任意文件，
    要 `READ/WRITE_EXTERNAL_STORAGE`），**多选**，每个文件单独发一条消息；发出去只做
    `FileMessage.obtain(file://path)` + **`setType(后缀)`**（不是 MIME）+ `sendMediaMessage`。
    我们对应 `OpenMultipleDocuments()` + `*/*`（SAF，不要存储权限），`ImClient.sendFile` 里
    `type = suffixOf(name)`（1–8 位字母数字，否则留空）—— 两边 `type` 语义必须一致，
    否则官方客户端那边所有文件都显示成通用图标。
  - 接收：官方 `FileListActivity` 按 `type` 分图标（`startsWith("doc")`→word、`equals("mp3")`→music、
    `equals("xlsx")`→excel、`equals("pdf")`→pdf，其余按文件名后缀走 `FileTypeUtils`）；
    IMKit 资源里一共 13 组后缀（apk/audio/excel/file/image/key/numbers/other/pages/pdf/ppt/video/word）。
    **这 13 组只影响图标，不影响能不能收**：任何类型都照收，点开交系统（`RceFilePreviewActivity`）。
  - 我们这边：`ImFileOpen.resolveMime` → 精确 MIME，没应用认领再退通配 chooser，
    所以任意类型都能打开/保存。**别为了「只发文档」加 MIME 过滤** —— 用户要发 zip/apk/日志都得能发。
  - 文件名一定要带扩展名（有些 provider 的 `DISPLAY_NAME` 没后缀）：`withExtension()` 用
    `ContentResolver.getType(uri)` 反查补上，否则对方既没图标也推不出用什么应用打开。
- **聊天详情（2026-11-15，`ImChatDetailActivity`，对齐官方 `PrivateChatDetailActivity`）**：
  - 入口是聊天页顶栏「⋮」（`menu_im_chat.xml` + 布局 `app:menu`，**NoActionBar 主题下
    `onCreateOptionsMenu` 不会被调用**，图标还要 `mutate().setTint(colorOnSurface)`）。
  - 内容：头像 + 名字（单聊点进个人主页）→ 聊天内容（文件 / 图片 / 搜索）→ 添加新成员 →
    消息免打扰 → 会话置顶 → 清除聊天记录。
  - 三个开关**全部落到融云**，不自存本地状态（会同步服务端，换设备一致）：
    `getConversation().isTop` + `getConversationNotificationStatus` 读，
    `setConversationToTop` / `setConversationNotificationStatus` 写。
    程序化回填开关时要用一个 `bindingSwitches` 标记屏蔽 listener，否则页面一打开就把设置写回去。
  - 🔴 **清除记录后必须清 `ImClient.threads` 再 `notifyChanged()`**，并用 `setResult(RESULT_CLEARED)`
    让聊天页重新 `render()`：它读的是内存缓存，只调 `clearMessages` 是清不掉屏幕上的消息的。
  - 单聊的「添加新成员」= **把这个会话变成群聊**（官方也是跳建群页），
    `ImCreateGroupActivity.startWith(ctx, id, name)` 把当前对方预选上；群聊加人服务端没接口，
    点了给一句「暂不支持，请在官方 App 里操作」，不要假装成功。
  - **文件 / 图片 / 搜索合并成一个 `ImChatHistoryActivity`**（`MODE_FILE` / `MODE_IMAGE` / `MODE_SEARCH`）：
    三者骨架一样，分三个 Activity 会把加载/空态/返回抄三遍。取数用
    `getHistoryMessages(type, targetId, objectName, 0, 100)`（objectName 分别是 `RC:FileMsg` /
    `RC:ImgMsg`），搜索用 `searchMessages(...)` —— 别在本地把最近 N 条全拉下来再过滤，
    会话长了以后「最近 100 条」里可能一条文件都没有。
  - ⛔ **不做「举报」**：官方那个按钮点下去只 `new Timer().schedule(…, 2000)` 然后弹
    「举报成功，我们会认真核实」，**不发任何网络请求**（反编译 `ui/ReportActivity.java`）。
    本应用不做假提交。要举报请走官方渠道。
  - 🔴 **Kotlin 的 KDoc 里不要写通配 MIME 字面量**（星号 + 斜杠 + 星号）：那对符号就是块注释的
    结束符，写进去会把注释提前闭合，编译器报的是一串 `Expecting member declaration`，
    根本看不出是注释的问题。今天为这个坑白编译了两次。
- **入口**（2026-10-31 第三轮，用户要求「设置里专门开一个私信入口」）：
- **评论里的人名可点进主页**（2026-11-02）：`MomentAdapter.buildCommentLine` 把人名做成
  `NameSpan`（`ClickableSpan` 子类，`updateDrawState` 保留链接色、去掉下划线），点击走 `onUser`；
  正文和行内边距仍是「回复这条评论」。⛔ 以前整行一个 `setOnClickListener`，点名字和点正文
  都是回复（用户反馈「点人名和点评论全是回复」）。
  ⚠️ 挂 `ClickableSpan` 必须给 `TextView.movementMethod = LinkMovementMethod` 才会响应，
  而它**顺带把 TextView 变成 clickable**（`fixFocusableAndClickableSettings`）→ 文字区域的
  「点击回复」「长按评论」会被吞掉，所以这两件事要在 `tvCommentLine` 上也挂一份，
  行上的监听只负责文字以外的内边距。`onUser == null` 的宿主退回 `ForegroundColorSpan`
  （点击仍是回复，不会「点名字没反应」）。
- **长按评论按对象分派**（2026-11-19 用户报「长按别人的评论提示没有可删除评论」）：
  `MomentAdapter` 的长按回调带**具体那条 `CommentEntry`**（`null` = 长按在评论区空白处），
  宿主统一走 `MomentActions.onCommentLongPress` / 同名私有方法：
  自己的评论 → 直接二次确认删除；**别人的评论 → 复制正文**；空白处 → 仍弹「我的评论」列表。
  ⛔ 别把回调做成只传 `MomentItem`：评论区里别人的评论占绝大多数，那样长按绝大多数时候是死路。
  复制用 `copyCommentText()`（`MomentActions.kt` 顶层），**Android 13+ 不再自己 toast** ——
  系统剪贴板浮层已经提示过，再弹一条就是重复。
- **应用内更新**（2026-11-02，**状态机与 Hoshi Reader 的 `features/update` 一致**）：
  `update/` 包八个文件 + 关于页一行「检查更新」。
  链路：`GET api.github.com/repos/Micheal-Reber/lanhang-lite/releases/latest`
  → 比 `tag_name`（`v0.9.2`，只认三段数字）→ 按**包名**挑资产 → `DownloadManager` 下到
  `getExternalFilesDir(DOWNLOADS)/lanhang-update.apk` → 校验 `digest` 的 sha256 → `FileProvider`
  + `ACTION_VIEW` 拉起系统安装器。
  - 本地记录 `UpdateRecord`（`UpdateStore`，SharedPreferences 存 JSON）含
    `status ∈ AVAILABLE / SKIPPED / DOWNLOADING / DOWNLOADED / FAILED`，与 Hoshi 的
    `UpdateDownloadRecordStatus` 一一对应；`downloadUrl`/`fallbackUrls`/`sha256`/`downloadId` 都落盘
  - **失败重试按上次失败的 url 往后挪一个候选**（`UpdateAsset.urlAfterFailed`），不用「尝试次数」计数
    —— 计数器在进程重启/清缓存后会归零，而失败地址是持久化的
  - **API 走镜像成功时，下载地址也优先镜像**（`preferMirrors`），与 Hoshi 同语义
  - `ACTION_DOWNLOAD_COMPLETE` 静态接收器把校验结果写回记录：用户点完下载就切走/杀进程，
    回来也是「已下载」而不是永远「正在下载…」
  - 支持「跳过此版本」：自动检查遇到 SKIPPED 的同版本不再提示，手动点「检查更新」仍会提示
    （`UpdateChecker.check(ignoreSkipped = !silent)`）
  - 🔴 **资产必须按变体挑**：`lanhang-lite-X.Y.Z.apk` 是轻量版、`lanhang-lite-im-X.Y.Z.apk` 是私信版。
    选错不是报错，是**装成另一个应用**（包名不同）。兜底只允许「release 里恰好一个 apk」。
  - 🔴 **debug 包不给下载按钮**：release 与 debug 签名不同，覆盖安装必失败。检查照常跑（否则自测不了），
    发现新版本时按钮改成「打开下载页」。
  - `api.github.com` 国内经常不通 → 实测过可用前缀（2026-11-02，手机与 PC 都 200）：
    **`gh-proxy.com` 对 API 与 apk 都通**；`ghproxy.net` 只对 apk 通且慢；`ghproxy.vip` 403、
    `gh.llkk.cc` 超时 —— 别加回来。
  - Android 8+ 安装前要 `canRequestPackageInstalls()`，没开就跳 `ACTION_MANAGE_UNKNOWN_APP_SOURCES`
    （带 `package:`）。`Intent.clipData` 必须设：部分 ROM 只认 clipData 里的 uri，否则「有界面但安装失败」。
  - **与 Hoshi 的三处已知不同**（都是刻意取舍）：
    ① 调度：它用 WorkManager 每日周期任务；我们没引 work-runtime，改成 **App 启动时检查 + 24h 节流**
    （不做后台定时，用户不开 App 时提示也没意义）；② 存储：DataStore → SharedPreferences；
    ③ 资产：它按 ABI 分包，我们按 flavor 包名。
  - 日志 tag `LanhangUpdate`：`adb logcat -s LanhangUpdate` 能看到 release 版本、资产列表、挑中的包、
    下载 url 与失败原因。
- **保存图片**（2026-11-02）：全屏预览页右上角 `btnSave` → `core/ImageSaver`。工作圈图片和私信图片
  共用 `ImagePreviewActivity`，所以两处都能存。分两条路：
  - **Q（29）及以上**：`MediaStore` + `RELATIVE_PATH = Pictures/LanhangLite` + `IS_PENDING` 先占位再落盘，
    **不需要任何权限**；`IS_PENDING` 忘了复位的话文件在相册里永远不可见
  - **Q 以下**：走 SAF（`CreateDocument("image/*")`）让用户自己选位置。**不要**为老设备申请
    `WRITE_EXTERNAL_STORAGE`：im 的清单里有 `tools:node="remove"` 要移除 IMLib 自带的同名权限，
    再加回来会触发 merger 冲突，得不偿失
  - MIME 用 `BitmapFactory` 只读文件头（`inJustDecodeBounds`）判定，**不按 URL 后缀猜**
    —— 工作圈地址常带查询串、后缀也可能和真实格式不一致
  - 下载走 `ApiClient.http`（媒体服务器公网可读），文件名 `lanhang_yyyyMMdd_HHmmss.ext`；
    保存期间按钮置灰，避免弱网下连点
  - 没做成「长按图片保存」：这块的单击是关闭，长按会和 `ZoomImageView` 的双击/拖动手势抢事件
- **退出登录在「我的资料」页最下面**（2026-11-01 用户要求从设置目录页搬过来）：
  `activity_user_profile.xml` 的 `btnLogout`（`OutlinedButton` + `ic_logout` + `colorError` 描边/文字），
  `isSelf` 时才显示 —— 别人的资料页不该出现「退出登录」。`UserProfileActivity.confirmLogout/performLogout`
  与原来设置页那套完全一致：M3 二次确认 → `Logout.clear()` → `LoginActivity` 带
  `NEW_TASK|CLEAR_TASK` 重启。**清理逻辑只有 `session/Logout.kt` 一处**，别在页面里复制。
  两个 flavor 共用 `src/main`，改一次两边都生效，不需要 flavor 额外动作。
  1. **设置目录页 `rowIm`**（`fragment_settings.xml`，紧接「成员录」下方）：图标 + 标题 + chevron，
     **平时单行**；只有未读 > 0 时才长出第二行「N 条未读」。
     🔴 **不要写「和老师同学单聊、群聊」这类说明文字**（2026-10-31 用户明确要求删掉，
     `im_entry_summary` 字符串已一并删除，别再捡回来）。lite 版整行含上面那条分隔线 `dividerIm`
     一起 GONE。**直接开独立 Activity**，不塞进设置页的 `detailContainer`（设置页的返回栈是给二级页用的，
     混进去返回层级会乱）。
  2. **个人主页「发私信」行**（`activity_user_profile.xml` 的 `cardMessage`，看自己时隐藏）。
  🔴 **成员录里不要再放私信入口**（2026-10-31 曾加过一个带未读徽标的 `rowIm`，用户当天要求删掉：
  与设置页那个入口重复）。成员录只负责「找到人」，跟人说话走个人主页或设置 → 私信。
  **顶栏不放图标**：工作圈顶栏已有 搜索/通知/我的动态 三个，再加一个会把「通知」挤进溢出菜单
  （2026-10-31 用户截图反馈）。工作圈 → 点头像 → 个人主页 → 发私信，这条路也通。
  `src/main` 只认 `ImBridge`（`open` / `openChat` / `unread` / `warmUp`）这个空壳，**不出现 `io.rong.*`**。
- **消息类型（2026-10-31 第三轮补全）**：文本 / 图片 / 文件 / 位置 / 视频 / 语音，`ImMessage.kind` 目前六态
  （`KIND_TEXT/IMAGE/FILE/LOCATION/VIDEO/VOICE`）。
  - 🔴 **发送接口不能混**：图片、文件走 `sendMediaMessage`（要上传，回调是 `ISendMediaMessageCallback`）；
    **位置必须走 `sendLocationMessage`**（回调是普通 `ISendMessageCallback`）。位置走 `sendMediaMessage`
    的后果是「点了没反应 / 只回错误码」——2026-10-31 实测踩过。
  - 图片/文件发送前先把 `content://` **复制进 `cacheDir/im/`** 再给 SDK：Photo Picker / SAF 给的是
    临时读权限，上传是异步的，授权失效后 SDK 再读就失败（表现为「发不出去」）。
  - 位置：照参考项目 `ImMedia.currentLocation` —— 只挑 `isProviderEnabled` 的 provider、取 `time` 最新的、
    `Geocoder` 反查放 IO 线程、查不到就用「纬度, 经度」兜底。**不主动 requestLocationUpdates**
    （为了发一条消息拉起 GPS 常亮不值得，也会让用户以为在偷偷定位）。
- **表情**：Unicode emoji 网格（`ImChatActivity.EMOJIS`，8 列），**不放位图、不引表情库**（包体积零增量）；
  插入到光标处。键盘 / 表情 / 附件三者互斥：键盘一露头（`ime.bottom > 0`）就 `hidePanels()`。
- **输入条两态（2026-11-16 用户拿微信截图要求对齐，推翻了 11-15 那版）**：
  `[语音/键盘] [输入框 或 按住 说话] [表情] [＋ 或 发送]`，最左那颗 `btnVoiceMode` 常驻、图标两态
  （mic ⇄ `ic_im_keyboard`）；`btnHold` 与 `editText` 同 `weight=1` 互斥；`btnSend` 与 `btnAttach`
  叠在同一个 FrameLayout 里互斥（有字才出发送键，语音模式一律出「＋」）。
  - 上一版是「麦克风挤在发送键位置、语音模式下输入框还在」，用户明确否掉：**要整条切过去**。
  - 语音模式下 **`btnEmoji` 是 GONE**（用户第三轮要求）：长条靠 weight 把那 48dp 也吃下来，
    一路延伸到「＋」左边，中间不留空档。语音模式下打不开表情面板（进语音时 `hidePanels()`），
    所以不会出现「面板开着却没有键关掉」。
  - 切模式：进语音 `hideKeyboard()` + `editText.clearFocus()`（只 hide 不 clear 焦点，某些 ROM 会再弹回来）；
    回文字 `post { showKeyboard() }`（同一帧 showSoftInput 会被忽略）。点表情 / 「＋」时传
    `popKeyboard = false`，否则键盘弹出来又被 inset 回调的 `hidePanels()` 收掉，面板闪一下。
  - 🔴 `hideKeyboard()` 只是**发起**收起：键盘动画那几帧 `ime.bottom` 仍是旧值，inset 回调里的
    `if (ime.bottom > 0) hidePanels()` 会把刚展开的面板自己关掉（表现「点表情闪一下就没了」）。
    开面板统一走 `openPanel()`，`panelOpening` 标记在 400ms 内屏蔽那次收起。
  - 「按住 说话」高 32dp、比输入框矮（里面只有一行字，跟着字号走才不显空）；整行高度由两侧
    48dp 图标键撑着，所以两态切换行高不跳。
  - 录音浮层 `voiceOverlay` 在根 FrameLayout 里居中，**wrap_content 且不 clickable**：触摸必须继续
    派发给 `btnHold`，浮层一旦可点，按下那一帧手势就断了。提示语两态（上滑可取消 / 松开即取消），
    计时 200ms 一跳（1000ms 跳秒的边界抖动肉眼可见）。
  - 🔴 **语音气泡必须关 `textIsSelectable`**（2026-11-16 用户报「只能点播放按钮，点气泡没反应」）：
    `textIsSelectable=true` 的 TextView 把单击当「开始选字」吞掉，`OnClickListener` 不触发。
    只有语音整块关掉；文字/文件/位置仍可选中复制。注意 `setTextIsSelectable` 会重置 clickable，
    必须在挂监听之前调。语音气泡宽度随时长增长（72dp + 1.4dp/秒），整块可点就要求点击区不能太窄。
  - 「按住 说话」`onTouchEvent` **所有分支都返回 true**：连多指之类认不出的 action 也要吞掉，
    否则系统中途收走手势，松手既不发也不停，录音一直挂着。
- **顶栏只有「刷新 + 加号」，加号是下拉菜单**（2026-11-13 对齐官方）：`menu_im_conversations.xml`
  只剩 `action_im_refresh` + `action_im_add`；点加号弹**自写 `PopupWindow`**
  （`ImConversationsActivity.showAddMenu`，`bg_im_add_menu` 圆角 `corner_md` + `item_im_add_menu` 图标文字行），
  顺序：**发起群聊 / 添加好友 / 校园卡支付 / 新朋友 / 我的好友**。
  - ⚠️ 2026-11-22 用户实测原版**没有「加入群聊」**，应用户要求整项删除（菜单项、输群号对话框、
    `ImClient.joinGroup` / `doJoinGroup` / `RESULT_*` 三个原因码、中英各 8 条 `im_join_group*`）。
    本文件早先记的「官方五项含加入群聊」来自反编译时代，现已不成立 —— 别再照那条补回来。
    `ic_group` 要留：`AvatarView` 群头像占位、设置页都用它。
  - **我的好友**（2026-11-22）= `ImFriendsActivity`：`RceApi.friends()` 全量好友 + 搜索，
    点行进聊天（`ImChatActivity.start`），**长按删除好友**（`RceApi.deleteFriend`，
    与个人主页底部那颗按钮同一接口/同一套确认文案）。布局与行复用转发页那两份 XML。
  - **转发目标选择**（2026-11-22）= `ImForwardActivity`：列表 = 最近会话 + 好友（去重、可搜索），
    点行回传 peerId/isGroup，由聊天页 `forwardLauncher` 调 `ImClient.forward`。
    🔴 别只从「最近会话」里选：单聊会话只有聊过才存在，排除当前会话后常剩不下人（用户实测只能选到群）。
  - 为什么不用 appcompat `PopupMenu`：菜单挂在 toolbar 上，`toolbar.menu` 给的是 `MenuItem`，
    `PopupMenu(anchor)` 需要的锚点 View 拿不到（`ActionProvider` 的 View 不可靠）。自己画反而可控。
    定位 `getLocationOnScreen(toolbar)` → Y 落在顶栏正下方，`Gravity.END` 让右缘贴屏幕右侧。
    `onPause`/`onDestroy` 必须 `dismiss()`（否则切后台回来还挂着一层）。
  - 🔴 **`PopupWindow.setBackgroundDrawable` 不能写成合成属性 `background = …`**：它只有
    `getBackground()`，Kotlin 视作 val，直接编译失败（2026-11-13 踩过）。
  - **添加好友** = `DirectoryActivity.start(context, focusSearch = true, title = getString(R.string.im_add_friend))`
    （成员录搜索态；那页仍不做通信能力，好友请求在个人主页发）。
  - **校园卡支付** = `OaWebViewActivity.open(ctx, "http://go.nchu.edu.cn/?id=63&state=0018", token, …)`，
    Token 用 **ldapToken**（官方 `MyService` 定期刷的就是它）→ 走 `OaApi.freshLdapToken()`
    （先判 JWT 有效期、过期才重取，别直接读 `Session.ldapToken`，过期的网关回 4000 且看不出原因）。
- **发起群聊（2026-11-13，推翻旧结论「建群要融云 app secret」）**：入口在上面的加号菜单，
  页面 `ImCreateGroupActivity`（`src/im/`，独立于 `DirectoryActivity` —— 那页文档写着「不含任何通信能力」）。
  - 🔴 **学校 RCE 服务端有 `POST /groups`**（官方 `GroupTask.GROUP_CREATE`），**带登录 Cookie 即可建群，
    不需要融云 app secret**。IMLib 2.9 客户端确实没有 `createGroup`，但那只是 SDK 那一半 —— 旧结论只说对了这半句。
  - 协议（反编译 `GroupTask.createGroup` / `SetGroupInfoActivity`）：body `{name, portrait_url, member_ids, type}`；
    `type` = `GroupInfo.GroupType.CUSTOM.ordinal()` = **0**；`portrait_url` 官方默认就是 `""`；
    🔴 **`member_ids` 必须含自己**（`CreateGroupActivity.onClickConfirmButton` 会补当前 userId）。
    实现在 `RceApi.createGroup(name, memberIds)`。
  - **选 1 人不建群**：官方 `arrayList.size()==2`（含自己）分支直接开单聊，我们照做（选 1 人 → 进聊天页）。
  - **10606 = 成员里有非好友**（官方 `SetGroupInfoActivity` 硬编码提示「非好友不能建群」）→
    翻成 `im_create_group_not_friend`。所以列表数据源只给**好友 + 搜索**，不做组织树浏览（勾了也建不成）。
  - 默认群名 = 成员姓名用「、」拼、总长 ≤16 字（照 `generateDefaultGroupName`，**放不下就停、不截断**）。
  - 建成后必须 `ImClient.registerCreatedGroup(id, name)`：把群塞进 `joinedGroups` + `notifyChanged()`
    + 已连接时 `RongIMClient.syncGroup(...)` 再 `refreshConversations()` —— 否则本地库没有群资料，
    聊天页标题和列表群名是空的（与 `joinGroup` 同一个坑）。
- **加入群聊**：加号菜单 → `action_im_join_group` → 群号 + 可选群名对话框 → `ImClient.joinGroup`。
  🔴 **「我加入的群」必须单独拉**（2026-11-01 用户反馈「我原来蓝航有一个群聊，这里没显示」）：
  融云会话列表是**本地 sqlite** 的记录，**只有往来过消息的会话才存在**；全新装的客户端本地库是空的，
  只要群最近没新消息（或离线补偿时限已过），`getConversationList` 里根本没有它。SDK 2.9 又
  **没有 `getGroups()`**（只有 join / quit / sync），所以群清单只能问学校：
  `GET /api/groups/mine?offset=0&limit=100&type=0`（官方 `GroupTask.GROUP_LIST`，实测 404/10108
  说明路径对、只是要登录 Cookie）→ `ImClient.loadGroups()` 解析后与本地会话**按 peerId 合并**，
  本地没消息的群以 `time = 0` 追加到末尾，界面显示「暂无消息」而不是「还没有私信」。
  ⚠️ `GROUP_LIST` 这个常量在官方 1.0.14 里**声明了但没有任何引用**，响应结构没有 model 可抄，
  所以引擎只回**原始 JSON**（`RceApi.myGroupsRaw`），解析放在 `ImClient.parseGroups` 里按
  数组/data/groups/list 多形状兜底；`type` 取值也没有文档，type=0 解析不出来时会再用空 type 试一次。
  同时 `joinedGroups` 必须 `@Volatile`，且**先赋值再 `refreshConversations()`** —— 写成
  `main.post { joinedGroups = ... }` 再立刻刷新会抢跑，群合不进列表。
  - 群头像：`/groups/mine` 实测 **`portrait` 为 null**（学校没给群设头像；官方客户端是拿成员头像
    拼合图，反编译 `GroupTask.GROUP_PORTRAIT_COMPOSITE_MAX_NUMBER = 9`）。所以走
    `AvatarView.bindGroup(name, portrait)`：有地址显示照片，没有地址**画群图标**
    （圆形 `colorSecondaryContainer` 底 + `ic_group` 双人剪影，内边距 = 边长 26%）。
    ⚠️ 群可以放占位、个人不行 —— 人的「彩色首字圆」会被误认成真头像（2026-10-26 用户否掉）；
    群名常是「240853H」这种编号，取首字更莫名其妙。
    ⚠️ `AvatarView` 现在持有 coil 的 `Disposable`，切占位前必须 `dispose()`：coil 成功回调
    会**自己**贴 drawable、不看 generation，不取消就会出现「群图标闪一下被旧图盖掉」。
  - 本地没有历史时（刚补进来的群、换设备）用 `getRemoteHistoryMessages(type, targetId, now, count, cb)`
    要一页云端历史。**别用 `getHistoryMessages` 那些 2.9 的重载** —— 参数里有含义不明的 int，
    猜错就是「一条都不返回」。
- ⚠️ 输入条那两个图标按钮（表情 / 更多）**不要 `selectableItemBackgroundBorderless`**：
  那是圆形波纹，用户 2026-10-31 明确要求去掉，现在 `android:background="@null"`。
- **消息类型**：**文本 + 图片**（2026-10-31 补图片；此前 `toImMessage` 对图片返回 null，
  表现为「对方发了图，这边什么都没有」）。图片要点：
  - 🔴 **缩略图与预览图必须分开**（2026-10-31 用户实测「放大很模糊」）：
    `ImMessage.imageUrl` = 气泡用缩略图（`thumbUri` 优先，小、下得快）；
    `ImMessage.fullImageUrl` = 预览用原图，**`remoteUri` 必须排第一**（`remoteUri` → `localUri` → `thumUri`）。
    🔴 别写成「本地优先」：SDK 收图时会把**缩略图**下到本地并填进 `localUri`，本地优先等于拿缩略图放大，
    仍然糊（2026-10-31 连踩两次）。参考项目 miuix 的映射也是 `remoteUri ?: localUri`。
    工作圈也是这么分的：九宫格 `displayUrl` / 预览 `url`。
  - 预览页解码尺寸要让 coil 按**控件 1.5 倍**（封顶 2000px）取样（`ImagePreviewActivity`）：
    默认按 View 尺寸 = 屏宽，双指放到 2.5x 只是把 1080 的位图拉伸，看着就是糊。
  - 统一由 `pick(vararg)` 挑地址：已落盘的 `file://` → `http`（媒体服务器 `:1446`）→ `content://`；
    **只剩「指向不存在文件」的 `file://` 时返回 null**，界面显示一块占位底色 ——
    把不存在的路径丢给 coil 会是一片空白，分不清「没收到」还是「加载失败」。
  - 没落盘时 `ensureImageDownloaded()` 主动调 `downloadMediaMessage`（历史消息、离线补发经常没下来），
    回调里把那一条替换成带地址的版本，界面自动出图；失败只打日志不重试（下次进会话再试）。
  - 气泡：`ivImage` 与 `tvBubble` 二选一，宽 ≤66% 屏、高 ≤40% 屏，`adjustViewBounds` 等比 +
    `clipToOutline` 配 `bg_im_image` 圆角（GradientDrawable 自带 outline，不用引第三方变换库）。
  - 会话列表预览：`ImConversation.previewKind` 三态（TEXT / IMAGE / OTHER）——
    图片显示「[图片]」、语音/文件等显示「[消息]」，**不能都落到「还没有私信」**（那是空会话文案）。
  - **点图放大**：复用 `moments/ImagePreviewActivity` + `ZoomImageView`（ViewPager2 左右滑、双指/双击缩放、
    单击关闭），把本会话所有图片地址一起传进去；**占位块（无地址）不挂点击**，否则复用 holder 会打开别人的图。
- **系统通知**（`ImNotify`，渠道 `im_message`，IMPORTANCE_HIGH）：
  - **只在长连接在线时才有**：融云不是推送通道，App 进程被清掉/强停之后收不到任何消息。
    为了让「切到后台也收得到」，`ImBridge.warmUp()` 在 `MainActivity.onResume` 里调用，
    让 SDK 在进程启动后静默建连（未登录直接跳过，幂等）。
  - **一个会话一条通知**（id = `4800 + peerId.hashCode() 低 11 位`，同会话后一条覆盖前一条）；
    点击用 `TaskStackBuilder`（MainActivity + 聊天页），否则从聊天页返回会直接掉到桌面。
  - 不进通知的情形：自己发的（多端同步）、**正在看的那条会话**
    （`ImClient.visibleThreadKey`，由 `ImChatActivity.onResume/onPause` 维护）；
    非文本消息（图片等）也提醒，正文退成 `[消息]`。
  - 图标/底色必须 `setSmallIcon(ic_notifications)` + `setColor(notification_accent)`，与上课提醒、
    工作圈互动统一。权限判定走 `NotifPermission.isGranted(ctx, CHANNEL_ID)`，别自己写。
  - 通知权限：**只在第一次进私信页、且 `NotifPermission.state == ASKABLE` 时问一次**；
    其余状态（拒绝且不再询问 / 总开关关 / 渠道关）不弹，否则每次进页面都弹「去设置」就是骚扰。
- **体积（2026-10-31 实测）**：lite 3.20MB → im **5.10MB**（+1.82MB；加通知后 5.12MB）。构成：so 1.43MB
  （arm64 的 `libRongIMLib.so` 672KB + `libsqlite.so` 825KB）+ dex 1.12MB（R8 全量 keep `io.rong.**`）。
  只打 arm64-v8a；补 v7a 再多 ~0.8MB。
- **连接已验证通**（2026-10-31 真机）：`config features=true im=true appKey=…` → `init … navi=…:1444`
  → `connect tokenLen=92` → `connected userId=…`，连上即同步离线消息。
  🔴 排查口诀：界面上的「读取学校配置失败」曾是因为**在主线程调同步 OkHttp**
  （`NetworkOnMainThreadException`），且那句话由 `runCatching{}.getOrNull()` 吞异常伪造出来 —— 见 §1 的读配置代码。
- **已读回执（2026-11-12，聊天页 + 会话列表都显示）**：
  - 发：`ImClient.sendReadReceipt(peerId, at)` → `sendReadReceiptMessage(PRIVATE, …)`，**只发单聊**（群聊是另一套逐人回执，不做）。时机：`markRead`（onResume 进/回聊天页）+ 正在看的会话收到新消息 + 连上时补发。
  - 收：`RC:ReadNtf` 被 `handleCmdMessages` 吃掉并 `return true`，**不会进 `setOnReceiveMessageListener`**（无幽灵通知风险），刷新只能挂 `RongIMClient.setReadReceiptListener` → `applyReadReceipt`（把内存里 `mine && time <= until` 的标成已读）。SDK 收到回执时**只保证改消息表**（回调 onSuccess 才发），气泡那侧读 `SentStatus` 是对的。
  - 🔴 **native 不改会话行**：2026-11-12 实测收到回执后重启，`Conversation.getSentStatus()` 仍是 SENT。会话列表的「已读」标签必须靠 `readUntil` 水位线（SP `lanhang_im_read` 持久化 + 连上后 `verifyReadStates` 去消息表补种子），否则重启就消失。官方蓝航同样是手动补内存标志（`ConversationListFragment:396`），不是重查会话表。
  - 🔴 `ImChatActivity.render()` 必须给 DiffUtil **快照**（`.toList()`）：`ImClient.thread()` 回的是内部可变列表，原样传则 old/new 是同一对象，元素原地改掉后 DiffUtil 判「无变化」，新消息与已读状态都不刷新（列表页没这问题，它每次 `conversations = merged` 换新列表）。
  - 展示：聊天页我发出的消息 `HH:mm · 已读/未读`（`tvState`，`im_msg_state_*`）；会话列表最后一条是我发的且已读 → `tvRead` 标签（**不显示「未读」**，避免与未读徽标混淆，官方同）。
  - **会话行排版（2026-11-13 用户要求）**：第一行 = 昵称（weight=1）→ `tvRead` / `tvUnread` 徽标 → **`tvTime` 是行内最后一个子 View，永远钉在行尾**；第二行只有 `tvPreview`。徽标原先放在第二行行尾（正好在时间正下方），来一条消息时用户看到的是「1 把时间挤到前面去了」。改 `item_im_conversation.xml` 时别把徽标挪回第二行、更别排到 `tvTime` 后面 —— 徽标出现只该压缩昵称。
- **调试通知不用等人发消息**：`am broadcast -n <包>/com.lanhang.lite.im.ImDebugReceiver
  -a com.lanhang.lite.im.DEBUG_NOTIFY`（只 debug 包生效，判 `FLAG_DEBUGGABLE`；本项目没开
  `buildFeatures.buildConfig`，没有 `BuildConfig.DEBUG`）。该 receiver `exported="true"` 是必须的：
  本机 `run-as` 报 `unknown package`，而 shell 给 `exported=false` 的组件发显式广播会被拒。

---

## 2. 反编译获取的内容

### 2.1 位置与工具
- 反编译产物：`decompiled/sources/`（jadx 导出的官方 APK Java 源码；`decompiled/resources/` 未保留资源导出）。
- 工具：`tools/jadx/`（jadx **1.5.3**，`bin/jadx.bat`，另有 `tools/jadx.zip`）。
- 重新反编译示例：`tools\jadx\bin\jadx.bat -d decompiled 官方APK.apk`（官方 APK 不入库）。

### 2.2 关键逆向结论（反编译依据 → 本项目实现）

| 反编译证据（file:line） | 结论 | 本项目实现 |
|---|---|---|
| `cn/rongcloud/rce/lib/AuthTask.java:55` `USER_SECURITY_LOGIN = "/user/security_login"` | 登录走融云 RCE SDK 的 security_login | `RceApi.login()` |
| `AuthTask.java:301,320` `RSAUtils.encrypt(password)`；有公钥时走 security_login 否则 `/user/login` | 密码 RSA 加密 | `Security.encryptPassword()`（`RSA/None/PKCS1Padding`，公钥来自 `/configuration/all`） |
| `cn/rongcloud/rce/lib/config/FeatureConfigManager.java:23` `CONFIG_SERVER_URL = "/configuration/all"` | 配置下发端点 | `RceApi.configurationAll()` |
| `cn/edu/nchu/nahang/ui/CustomHttp.java:13`、`ui/utils/HttpUtils.java:35` `baseUrl = "https://nginx-1.app.nchu.edu.cn"` | 主 API 基址 | `ApiClient.BASE_URL` |
| `cn/edu/nchu/nahang/ui/oa/OAFragment.java:246` `get("/api/apps/getLdapToken", ...TokenBean)` | ldapToken 取法（需 Cookie） | `RceApi.getLdapToken()` + `executeTokenString()` |
| `OAFragment.java:192-201,250` header 放 `Token`/`Version`/`DeviceID`/`ssid`，结果存 SP | 网关请求头格式 | `MiniappApi.handshake()`（未发 `ssid`，实测非必需） |
| `OAFragment.java:269+` 定时刷新 Token；`:301` OkHttp GET 带 UA 头，`:314` `handleRedirect(Location)` | 网关 302 手工跟随模式 | OkHttp 默认跟随 302，Cookie 进 CookieJar |
| `cn/edu/nchu/nahang/ui/oa/RceWebViewActivity.java:215-218` Token/Version/DeviceID/ssid；`:229` UA 拼接 `NchuApp/{ver} NetType/WIFI MicroMessenger/8.0.47.2560` | WebView 注入头与 UA 指纹 | `MiniappApi.UA`、握手请求头 |
| `OAFragment.java:418`、`ui/oa/OASearchAppsAdapter.java:87` `get("/api/apps/getAppToken/{id}", ...)` | 应用令牌 | `RceApi.getAppToken()` |
| `ui/MainActivity.java:841` `go.nchu.edu.cn/?id=63...`；`SettingActivity:132,138` id=79/83；`LoginActivity:181,642` id=60 | go 网关入口集合（**不含 id=78**） | 课表 id=78 为探测所得 |
| `AuthTask.java:46` `/user/login`、`:47 /user/login_refresh`、`:53 /user/reset_password` 等 | 其余账号端点备用 | 暂未使用 |
| IM/推送相关：`io.rong.imkit`、`cn.rongcloud.rce`、小米推送等 | 官方 App 是融云 IM 壳 | 本项目完全不涉及 |

反编译代码**仅供参考**，官方 App 代码受其许可约束，本项目只重写独立的 Kotlin 实现（接口协议属事实性信息）。

---

## 3. 代码结构（`app/src/main/java/com/lanhang/lite/`）

### 3.1 改某个功能先读哪里（owner 索引）

只写**不变量**，实现细节看代码。改到跨界行为时先把这条约束看完再动手。

| 我要改… | 先读 | 不可破坏的约束 |
|---|---|---|
| 登录 / 会话 / 令牌 | `net/ApiClient.kt`、`net/RceApi.kt`、`session/Session.kt` | 主会话是 `RCESESSIONID`（path=/api），持久化在 SP `lanhang_cookies`；取 cookie 值必须用 `/api/` 探测 URL |
| 课表取数与缓存 | `net/MiniappApi.kt`、`schedule/ScheduleRepository.kt` | `GetSchedule` 必须带 `week`；空 body = 会话失效 → **只清 miniapp 域 cookie**；ldapToken 约 2h 过期 |
| 课表界面（周视图 / 网格 / 切周） | `schedule/ScheduleFragment.kt` | 有缓存不联网，只有下拉刷新才覆盖；切周无缓存才按周补拉（`ensureWeekData`）；网格常量见 3.3 |
| 节次作息时间 | `schedule/PeriodClock.kt` | **全 App 唯一时间表**：网格时间列、小部件倒计时、.ics 导出都从这里取，不得另写副本 |
| 课表配色 / 背景 / 预览 | `schedule/ScheduleStyle.kt`、`ScheduleBackdrop.kt`、`SchedulePreview.kt`、`ScheduleBackgroundActivity.kt` | 语义色只在 `ScheduleStyle` 里按用途取名，禁止在布局或渲染器里写 `Color(0xFF…)` |
| 课表导出（.ics/.csv/文本） | `schedule/ScheduleExporter.kt` | CSV 列名与正文是**对外格式**，改动等同改用户数据；文案走资源 |
| 成绩 | `grades/` | 复用课表 miniapp 会话，**不二次握手**；当前学期可能为空数组（期中正常）。**2026-11-14 起不是底栏 Tab**，是设置目录点开的二级页（`MainActivity.openGradesFromSettings`，返回箭头 + 收底栏） |
| 工作圈 | `net/MomentsApi.kt`、`moments/` | 成功码 **20000**（不是 10000）；`20003` = auth 过期，自动重登重试一次；auth body 键名是 `user_id` |
| 个人资料 / 个人动态 | `moments/UserProfileActivity.kt`、`moments/MyMomentsActivity.kt` | 两级页面（仿官方）：资料 → `个人动态` 进 `MyMomentsActivity`。**掩码必须照官方矩阵**（见第 5 节），不能因为服务端返回明文就直接显示 |
| 网上办事大厅 | `oa/OaHallFragment.kt`、`oa/OaApi.kt` | 原生宫格，不套工作台 H5（那个页面必须注入 `loginCode/loginCookie/language` 并调 `waitNativeCode()`，判错就整页白屏）。Token 是**一次性**的，每次点卡片都要重新取。**2026-11-14 起是底栏「工作」Tab**（原独立 `OaHallActivity` 已删，Fragment 嵌 MainActivity，顶栏/系统栏归宿主） |
| 成员录（组织浏览 + 找人） | `directory/`、`net/RceApi.kt` 末段（departments/searchMembers） | 只做「列表 + 搜索 + 跳个人主页」，**不加私聊/好友等任何通信能力、不引第三方库**；模型必须留 `-keep class com.lanhang.lite.directory.**`（见 proguard-rules.pro）；学号用 `studentNo` 派生字段（staff_no 可能是邮箱） |
| 校园网账号 / 一键认证 | `campusnet/SrunApi.kt`、`campusnet/CampusNetStore.kt` | 认证只在前台手动触发（**不做打开 App 自动认证、不做后台保活**）；密码必须 Keystore AES-GCM 加密后存（官方明文存 `pwd` 的做法不能学）；判断在不在校园网用门户探针，**不读 SSID**（免定位权限） |
| 桌面小部件 | `widget/ScheduleWidgetData.kt` → `ScheduleWidgetRenderer.kt` | 文案在 **Data 层就 resolve 成 String**（RemoteViews 拿不到资源引用）；切换语言后必须调 `ScheduleWidgetUpdater.updateAll()` |
| 课程提醒（移植自 Sleepy） | `reminder/` 包（页面在 `settings/ReminderFragment`；`ReminderPrefs` / `ReminderScheduler` / `ReminderNotify` / `ReminderData` / `VendorLiveCardRenderer` / `FluidCloudService` / `ClassDndScheduler`） | 行为与 Sleepy `widget/notification/` 逐项对齐；`GetSchedule&week=N` 只返回该周课，**跨周提醒必须先走 `ReminderData.ensureWeeksCovered()` 补按周缓存**，否则下周才开始的课整门排不进闹钟；课前闹钟 7 天窗口预排 + 每日 00:05 全量重同步；`requestCode = 100 + (epochDay%100000)*20 + 起始节次`（`ReminderData.armedKey`），不与小部件码段冲突；总开关关闭时下面三卡**整体隐藏**（不是置灰）；勿扰进入前快照 filter、离开时恢复；勿扰与课前闹钟都只认 `ReminderPrefs` 一个真值（`before_class_mode`：banner/fluid 互斥） |
| 设置 / 主题 / 语言 | `settings/SettingsFragment.kt`、`session/AppLanguage.kt` | 语言走 `LocaleHelper.prime` + 显式 `recreate()`，**不要**混用 `setApplicationLocales`（`App.kt` 里已在清理系统侧残留） |
| 底栏 / 主题壳 | `ui/MainActivity.kt`、`ui/LanhangTheme.kt`、`ui/navigation/` | Compose 仅限液态玻璃底栏与 FAB，不得扩散到其他界面。玻璃底栏是「贴合内容」的紧凑胶囊（2026-11-09 用户要求）：宽 = 4 Tab × `TabWidth`(76dp) + 两侧 `ContentMargin`(4dp)，水平居中、不铺满屏幕，高 64dp；触摸透传边界在 `MainActivity.forwardTouchOutsideBar`，两处必须共用 `compactPillWidthDp`（改宽度只改 `TabWidth`） |
| 诊断日志 | `settings/Diagnostics.kt` | 落盘前必须脱敏（cookie/token/password）；日志不得包含 cookie 原值 |
| 界面文案 | `res/values*/strings.xml` | 两个语言文件键集与占位符必须一致，改完跑 `python tools/check_strings.py` |

### 3.2 目录清单

以下是常用链路清单（不是全量索引，以实际文件为准）。

```
App.kt                      启动 init 顺序：ApiClient → MiniappApi → MomentsApi → Session → applyTheme → AppContext → ScheduleRepository → GradesRepository
net/
  ApiClient.kt              OkHttp 单例、BASE_URL/API_PREFIX、跨子域 CookieJar（持久化 SP lanhang_cookies）、firstSessionCookieValue(/api/ 探测+RCESESSIONID 优先）
  RceApi.kt                 主 API（login/configurationAll/getLdapToken/getAppToken/allApps/staffsBatch/staffInfo + 成员录：departments*/searchStaff*/searchMembers）
  MiniappApi.kt             握手（含 isJwtFresh 自动刷 ldapToken）+ GetScheduleRaw/GetXnxqListRaw/GetStudentScoreRaw（dump 到 filesDir，空 body 自动重握手重试）+ probe()
  MomentsApi.kt             融云圈鉴权+时间线/点赞/评论（dump moments_last.json）
  Models.kt                 ApiResponse/RawTokenResponse/LoginInfo(staff)/StaffInfo(id)/StaffBrief/ConfigInfo
  Security.kt               RSA 公钥加密密码
session/
  Session.kt                SharedPreferences 持久化（username/name/token/ldapToken/gradesTerm/themeMode/language，appVersion 常量）
  AppLanguage.kt            语言三选一（跟随系统/中文/English），只存偏好 + prime，切换后由设置页 recreate()
schedule/
  ScheduleModels.kt         GetSchedule 数据模型 + isWeekValid/isOddEvenValid
  CourseItem.kt             课表展示项（课程 + 节次区间），连上多节时由 mergeCourses 合并
  PeriodClock.kt            作息时间表唯一来源（11 节）：start/end/rangeText/startText/endText
  ScheduleRepository.kt     loadCached()/loadCachedWeek(n)/refresh(week)；主缓存 schedule_cache.json（week=null 写）+ 按周缓存 schedule_w<N>.json（week=N 写）；内含 AppContext
  ScheduleWeek.kt           **「实际当前周」唯一推算口径**（课表页 / 小组件 / 导出共用）；服务端 currentWeek 会随缓存过期，必须按锚点时间推进
  ScheduleFragment.kt       全部 UI 逻辑（周视图 renderWeekView 周一~周日七天、网格 renderGrid、单按钮切视图 btnViewSwitch（2026-10-25 由分段按钮改回，为让周次居中）、周次 TonalButton 胶囊 + BottomSheet 选周）；**顶栏那组控件（‹ / 周次胶囊 / › / 视图切换）2026-10-31 已搬到 Activity 顶栏 `scheduleHeader`（activity_main.xml，靠右对齐、与工作圈 Tab 的顶栏动作图标同一侧；「课表」标题用 weight 撑开顶到左边）。原日历按钮已删：点周次胶囊即弹周次选择（`showWeekPicker`）。本页只保留监听与配色（视图从 requireActivity() 取，不要再用 view.findViewById）**；**数据策略：有缓存直接显示不联网，只有下拉刷新才联网覆盖；切周无该周缓存才按周补拉（ensureWeekData）；周次由 ScheduleWeek 推算，onResume/切 Tab/跨周定时器三处重新对齐（applyWeekInfo / syncActualWeek / startWeekRolloverWatcher）**；SwipeRefreshLayout 根级包裹（同成绩/工作圈）
  ScheduleStyle.kt          课表语义色（accentFill/onAccentFill/onBackgroundVariant…）+ 圆角/徽标绘制
  ScheduleBackdrop.kt       课表自定义背景预设（渐变/纯色/图片）
  SchedulePreview.kt        背景选择页的迷你课表示意（占位数据，不读真实课表）
  ScheduleBackgroundActivity.kt  背景选择页
  ScheduleExporter.kt       .ics / .csv / 分享文本 导出（时间取自 PeriodClock）
grades/
  GradeModels.kt            XnxqListResponse/GradeSemester/ScoreResponse/GradeItem（字段带 @SerializedName 中文键）
  GradesRepository.kt       学期列表+各学期成绩缓存（grades_semesters.json / grades_<term>.json），复用课表握手
  GradesFragment.kt         学期胶囊行(bg_week_pill 复用)+统计卡(加权平均/学分/课数)+成绩列表；GradeAdapter 内部类
moments/
  MomentModels.kt           MomentFeed/FeedContent/LikeEntry/CommentEntry 等
  MomentAdapter.kt          MomentItem(可变点赞评论)+九宫格图片；图片点击传 (urls, index)
  MomentsFragment.kt        时间线加载/翻页/点赞/评论/发表（含图片选择与上传）
  MomentCommentSheet.kt     评论/回复输入弹层（M3 BottomSheet，五个动态页面共用；IME inset 见第 5 节）
  MyMomentsActivity.kt      我的动态（按年分组）
  MomentImageUploader.kt    融云图片上传（压缩到服务器大小上限再传）
  LiquidGlassFab.kt         发表按钮的液态玻璃 FAB（Compose，见第 5 节例外）
  UserInfoCache.kt          userId→姓名头像缓存（批量走 staffsBatch）
  ZoomImageView.kt          自写可缩放图（捏合/双击1x↔2.5x/放大后拖动，MATRIX+clamp）
  ImagePreviewActivity.kt   应用内图片预览（ViewPager2 多图滑动+顶部计数+单击关闭，黑底 Fullscreen 主题）
reminder/                 课程提醒（2026-11-07 移植自 Sleepy，行为/功能/设置项/实时卡片逐项对齐）
  settings/ReminderFragment.kt  设置页（六块：总开关 / 每日 / 课前 / 勿扰 / 后台可靠性）；**2026-11-14 起是设置二级页**
                            （原 ReminderActivity 已删：独立 Activity 吃的是系统窗口转场，与二级页的 fade-through 不一致）
  ReminderPrefs.kt         偏好与闹钟账本（lanhang_reminder / lanhang_alarm_ledger）
  ReminderData.kt          课程→钟点（PeriodClock 唯一时间表）；跨周提醒走 `ensureWeeksCovered` 补按周缓存
  ReminderScheduler.kt     课前 7 天窗口预排 + 每日 00:05 重同步 + 每日摘要/明日预告/勿扰边界 5 个接收器
  ReminderNotify.kt        渠道（lanhang_daily / lanhang_before_class / lanhang_fluid_v2）+ 摘要/横幅通知
  VendorLiveCardRenderer.kt 实时卡片（ProgressStyle + promoted ongoing + 厂商 extras），尺寸/布局与 Sleepy 一致
  VendorLiveCardSupport.kt / VendorLiveNotificationAdapters.kt  厂商检测/extras/设置页候选（`detectLiveCardVendor`、`inspectVendorCapability`；不猜厂商私有资格）
  FluidCloudService.kt     前台服务：课前 N 分钟→上课窗口内持续投放流体云（15s 推进）
  FluidNotificationSession.kt 投放会话（15s tick / 首帧补位）；`FluidCastState` 在 `FluidCloudService.kt`（服务存活 = 投放中）
  ClassDndScheduler.kt     上课自动勿扰：配对闹钟 + 进入前快照 filter、离开恢复
  CourseLiveCardState.kt   卡片状态唯一来源（进度/倒计时/文案）；厂商检测/`LiveCardVendor` 在 `VendorLiveCardRenderer.kt`
  ReminderReliability.kt   通知权限/精确闹钟/电池白名单/小组件/厂商卡片/promoted 六项探针
  ReminderLegacyCleanup.kt 一次性撤掉 2026-11-07 之前 v0.9 的旧「上课提醒」闹钟（码 5000/5300..5321/4900/4899/5450；组件名串仍可取消，无需旧类）
  ReminderRescheduler.kt   300ms 防抖重排枢纽（改时间、切换开关都走它）
oa/
  OaModels.kt               OaApp/OaAppsAll/OaTypeGroup/OaRow（Header+App 扁平行，供 GridLayoutManager 跨列）
  OaApi.kt                  apps()/appInfo()/favorites()/appToken()；10108 = 会话失效，翻成人话
  OaHallAdapter.kt          宫格适配器（标题跨满行、应用占一格；logo 用 Coil，失败退 ic_view_grid）
  OaHallFragment.kt         「工作」Tab 办事大厅：搜索 + 分类宫格 + 下拉刷新；点卡片取一次性 Token → OaWebViewActivity（2026-11-14 由同名 Activity 改成 Fragment）
directory/
  DirectoryModels.kt        Department/DepartmentTree/OrgEntry/DepartmentBranches/StaffSearchHit（@SerializedName 映射服务端下划线键；本包整体 R8 keep）
  DirectoryRepository.kt    树 12h / 部门成员 6h 磁盘缓存（filesDir/directory/）+ search() + studentNos()（staffsBatch 补学号）
  DirectoryAdapter.kt       四种行：小节标题/面包屑、部门、成员、加载更多（notifyDataSetChanged，列表规模小不上 DiffUtil）
  DirectoryActivity.kt      成员录主页：组织树下钻 + 搜索（260ms 防抖）+ 触底翻页；唯一出口 UserProfileActivity
campusnet/
  SrunCrypto.kt             MD5/SHA1/HMAC-MD5 + XXTEA + 深澜自定义 base64（srunInfo 的 {SRBX1} 前缀）
  SrunApi.kt                get_challenge/login/logout/status/detectAcId/detectDomains/localIpv4；错误码翻译；不走 ApiClient（认证服务器不需要蓝航 Cookie）
  CampusNetStore.kt         账号/ac_id/身份域/密码：密码用 Keystore AES-GCM 加密，SP 只存 base64(iv):base64(ct)
  CampusNetAuth.kt          认证共享流程（App 内页面与桌面小组件都走它，保证行为一致）
  CampusNetActivity.kt      状态卡（已认证/未认证/无法连接）+ 账号卡（记住密码开关）+ 自助服务入口；下线二次确认
settings/
  SettingsFragment.kt       主题三选一 + 语言、课表工具（导出 .ics/.csv/分享文本，见 ScheduleExporter）+ 诊断 + 关于卡
  Diagnostics.kt            非致命错误落盘（diagnostics.log，脱敏后写入）+ 诊断报告拼装
ui/
  LoginActivity.kt          登录 → 自动 handshake + refresh 导入课表
  MainActivity.kt           Toolbar + 底栏四 Tab（switchTab hide/show）；菜单：调试导出/退出登录
  LanhangTheme.kt           Compose 主题（仅供底栏与 FAB）
  navigation/               液态玻璃底栏（Compose）+ liquid/ 手势与动画实现
  OaWebViewActivity.kt      内置浏览器：校内站带 RCE 伪装头 / 校外站干净 UA；文件上传、外链交系统、校外登录态（WebLoginStore）、二课扫码桥
  ScanQrActivity.kt         网页扫码页（Camera1 + zxing 解码，黑底全屏锁竖屏）；只由 OaWebViewActivity 拉起
  ScanBridge.kt             网页可调的 `LhScan`（只有 scan/log 两个方法，仅在二课域名注入）
  GqhwScripts.kt            二课站点两段注入脚本：接管 CP2.showScanQr + 兜住「我的活动」白屏
  WebLoginStore.kt          校外站点会话 Cookie 持久化（SP `web_login`，只处理非 nchu 域；退出登录时清）
widget/
  ScheduleWidgetData.kt     小部件快照：按周取数、合并、**在这里把文案 resolve 成 String**
  ScheduleWidgetRenderer.kt 绘制（Canvas + RemoteViews 双路径），时间取自 PeriodClock
  ScheduleWidgetUpdater.kt  触发刷新（含语言/主题变更后的强制刷新）
  ScheduleWidgetProvider.kt / ScheduleWidgetSmallProvider.kt  两个尺寸的 AppWidgetProvider
  TodayNavCore.kt / TodayNavStore.kt  今日课程翻页状态
  CampusNetWidgetData.kt    校园网小组件状态缓存（**存结构化状态，文案渲染时现算**）
  CampusNetWidgetRenderer.kt 校园网小组件绘制（状态点 + 标题 + 副标题）
  CampusNetWidgetProvider.kt 校园网小组件：点一下认证 / 已认证时点「下线」跳 App 确认
util/
  LocaleHelper.kt           Context 语言包装（prime / wrap），被 AppLanguage 与各 Activity 使用
```

### 3.3 课表 UI 关键参数（`ScheduleFragment.renderGrid`，勿随意改）
- 布局常量：`rowH=56dp, gapH=4dp, gapW=5dp, timeW=46dp, bandH=22dp`
- 休息带：`breaksAfter = {4 → R.string.schedule_break_noon, 8 → R.string.schedule_break_evening}`；带的 Y = `k*(rowH+gapH) + breaksBefore(k)*bandH`（漏加 breaksBefore 会与右侧错位）
- `mergeCourses` **不得**跨节次 4→5、8→9 合并（跨带块高度需另加 bandH，故直接禁止）
- 行定位：`yTopOfRow(p) = (p-1)*(rowH+gapH) + breaksBefore(p)*bandH`
- 节次时间：**唯一来源 `PeriodClock.rangeText(p, p)`**（不要在 renderGrid 里另写一份时间表；历史上出现过 3 份副本）
- 课程配色：**M3 tonal**（2026-10-25 改）。`hue = name.hashCode()*137.508f % 360` 保证同课同色、异课色相拉开；
  `ScheduleStyle.courseTone()` 成对返回 container / onContainer（亮底给浅容器 + 深字，暗底反过来）。
  **不要再退回"高饱和底 + 白字"**——那套和 M3 卡片体系不兼容，深色模式下尤其刺眼。
- **网格页是「固定层 + 裁剪视口里的滑动层」两层结构（2026-10-30）**：`body` = `axisLayer`（左侧节次/时间列，
  以及时间列那一段横线、休息带、左边界竖线 —— 这些每周都一样，钉住不滑）+ `colsViewport`
  （`clipChildren=true`）里的 `cols`（7 天列的竖线、今天底色、休息带、课程块）。表头同理
  （`headerViewport` + `headerCols`）。只有 `Page.sliding` 里的层会被 `ScheduleWeekPager` 平移，
  `Page.root`（`ScheduleSwipeLayout`）永不平移；**行程按滑动层宽度算**（= 屏宽 − `timeW`），
  用外层容器宽度会让下一页错开一个时间列的宽度。滑动层内部坐标一律走 `xInCols(d) = xOfCol(d) - timeW`。
  视口必须裁剪：列区左移时不裁会盖到时间列上。
  - 🔴 **翻周是整页平移，左侧时间列跟着一起滑（2026-10-30 定稿，别再"钉住"它）**：`buildGridPage`
    返回 `Page(..., sliding = emptyList())` → `Page.sliding` 退化成 `[root]`，整页（表头 + 时间列 + 7 天列）
    一起平移，行程 = 屏宽。
    - 曾经只平移 7 天列、把时间列钉住（"每周都一样，不该滑出去再滑回来"）。那一层**不参与平移却要
      跟着纵向滚动**，两页并排时原地叠在同一屏幕位置，两页 `scrollY` 差几像素就露出两套时间交错
      （用户 2026-10-30 连报两次，截图为证）。`INVISIBLE`、`removeView`、`pruneHost` 都试过：都是
      在给"钉住"这个前提打补丁，用户最终选择直接改回整页平移。
    - 靠「让两页 scrollY 严格相等」掩盖也不行：`View.post` 的 Runnable 跑在下一帧 `performTraversals`
      **之前**，新建页那时还没 measure，`scrollTo` 会被钳；纵向对齐一律用 `doOnNextLayout`
      （翻页落定那一刻还会再对齐一次，见 `commit`）。
    - `pruneHost()` 保留：宿主里只允许「当前页 + 相邻页」两个 root，多出来的页会把它自己的列区露出来。
    - 对照：参考项目 `Nuclear-Potatoes/lanhang-lite-miuix`（Compose）**没有跟手平移**，`weekSwipe`
      只做手势判定、松手直接换周重建整页 —— 它那边永远只有一页，自然不会有这类残影。

**几何仍是手算（这是课表本身的性质，不属于"自绘"）**：时间表是行列矩阵，必须绝对定位；
但**视觉元素全部是 M3 组件**（`MaterialCardView` 课程块 / 表头 / 休息带，`MaterialCardView` 网格面板，
`MaterialButton` 顶栏，`MaterialButtonToggleGroup` 视图切换）。禁止在这些格子里再引入 `GradientDrawable`
画卡片底——2026-10-25 之前的 `bg_grid_panel` / `bg_day_summary` / `bg_day_section` / `bg_week_pill` /
`bg_circle_button` / `bg_count_chip` 六个自绘背景已全部删除。

---

## 4. 构建与调试

### 环境（本机固定路径）
- Gradle：`E:\dev\gradle\gradle-8.14.3\bin\gradle.bat`（**项目内 gradlew.bat 已丢失，必须绝对路径调用**；AGP 8.13 要求 Gradle ≥8.13，8.9 不够用）
- JDK17：`E:\dev\jdk-17`，Android SDK：`E:\dev\android-sdk`，adb：`E:\dev\android-sdk\platform-tools\adb.exe`
- AGP 8.13.2 / Kotlin 2.3.21 / compileSdk 36 / minSdk 26 / targetSdk 35

### 常用命令
```powershell
# 构建（workdir = E:\Projects\lanhang-thirdparty）
# 两个 flavor（2026-10-31 起）：lite = 轻量版（com.lanhang.lite）；im = 带私信（com.lanhang.lite.im，可与轻量版共存）
# 注意：`assembleDebug` / `assembleRelease` 会把**两个 flavor 各编一遍**（耗时翻倍）；
# 只想编一个就用带 flavor 的任务名。
& "E:\dev\gradle\gradle-8.14.3\bin\gradle.bat" assembleLiteDebug --console=plain
# 输出：app\build\outputs\apk\lite\debug\app-lite-debug.apk（~16MB，debug 不走 R8，别拿它估包体积）
#       app\build\outputs\apk\im\debug\app-im-debug.apk
# 发行版：assembleLiteRelease / assembleImRelease（需 gradle.properties 里的 lanhangRelease* 四项 + jks）
# 体积（2026-10-31 实测）：lite 3.20MB；im 5.12MB（含 IMLib + 私信通知，只 arm64-v8a；补 v7a 约 +0.8MB）

# 文案守卫（改了 res/values*/strings.xml 后必跑；退出码非 0 = 未完成）
python tools/check_strings.py
python tools/check_strings.py -v    # 追加列出已定义但未引用的键

# 语言包装守卫（新增 Activity / 页面后必跑；漏 LocaleHelper.wrap 退出码 1）
python tools/check_locale_wrap.py

# 动效守卫（改任何动画/转场后必跑；裸写时长、非 M3 缓动、crossfade(false) 退出码 1）
python tools/check_motion.py
python tools/check_motion.py -v     # 追加列出液态玻璃豁免文件

# 死代码守卫（删功能/改版后必跑；未引用资源、未引用文案、只声明未调用的函数，退出码 1）
python tools/check_dead_code.py

# 未使用 import 守卫（Kotlin 编译器不报这个，只能靠脚本）
python tools/check_unused_imports.py

# 安装（HyperOS 会拦直接 install，必须走 pm install -r）
& "E:\dev\android-sdk\platform-tools\adb.exe" push app\build\outputs\apk\debug\app-debug.apk /data/local/tmp/lanhang.apk
& "E:\dev\android-sdk\platform-tools\adb.exe" shell pm install -r /data/local/tmp/lanhang.apk

# 读取课表原始响应 / 缓存 / 会话（logcat 中文乱码，勿用 logcat 看内容）
adb shell run-as com.lanhang.lite cat files/schedule_wcur.json
adb shell run-as com.lanhang.lite cat files/schedule_cache.json
adb shell run-as com.lanhang.lite cat shared_prefs/lanhang_session.xml
adb shell run-as com.lanhang.lite cat shared_prefs/lanhang_cookies.xml   # RCESESSIONID 等
adb shell run-as com.lanhang.lite cat files/xnxq_list.json               # 学期列表
adb shell run-as com.lanhang.lite cat files/score_2025-2026-1.json       # 成绩
adb shell run-as com.lanhang.lite cat files/moments_last.json            # 工作圈最近 req/resp
```

### 双版本（lite / im，2026-10-31）
- 两个 flavor 在 `app/build.gradle.kts`：`lite`（`com.lanhang.lite`）、`im`（`applicationIdSuffix = ".im"`，
  **可与轻量版共存安装**；ABI 只留 arm64-v8a —— IMLib 的 so 在 v7a 上还要多 0.8MB）。
- 能力开关是资源布尔 `R.bool.has_im`：`src/lite/res/values/bools.xml` = false、
  `src/im/res/values/bools.xml` = true。**共享代码一律 `resources.getBoolean(R.bool.has_im)` 判断**，
  `src/main` 里不许出现任何 `io.rong.*` 符号 —— 一旦 import 了，lite 变体要么编译失败，
  要么把 4.7MB 的 aar 拖进包体。新增 flavor 必须两边都定义这个 bool，漏了编译期报错（不会静默 false）。
- 私信代码 / 资源 / 清单全放 `src/im/`（`java`、`res`、`AndroidManifest.xml`），
  aar 用 `imImplementation(files("libs/im_lib-2.9.24-patched.aar"))` 引入（不走 Maven，见 §5 依赖规则）。
- 应用名必须区分：`src/im/res/values/strings.xml` 覆盖 `app_name` =「蓝航Lite 私信」，
  否则共存时桌面两个同名图标分不清。
- versionCode 两边同源递增；applicationId 不同，升级互不影响。

### 包体积（2026-10-28 精简，release 4.19MB → 3.10MB / −26%）
不要再靠删代码来减肥：`isMinifyEnabled=true` + `isShrinkResources=true` 已经在跑 R8 full mode，
未被引用的类/资源**本来就进不了包**（用 `app/build/outputs/mapping/release/usage.txt` 验证过，
自有代码零死类；里面出现的 `R8$$REMOVED$$CLASS$$N` 是类合并，不是删功能）。
真正吃体积的是**资源**，三个旋钮都在 `app/build.gradle.kts`：

- **`androidResources.localeFilters = ["zh","en"]`**（省 ~600KB arsc）：Material/AppCompat 自带 100+ 语言翻译，
  全打进 `resources.arsc`。本 App 只有 `values/`（中文）+ `values-en/`。**新增任何语言必须同步加进这个列表**，
  否则那个语言的所有库文案都会被裁掉（默认配置始终保留，中文不受影响）。
- **位图一律 WebP（`res/` 下 0 个 PNG）**（省 ~500KB）：三张 widget 预览 1000×1000 PNG(573KB) → 800×800 WebP q86(108KB)；
  adaptive icon 的 `ic_launcher_foreground` 走 q92 有损、`ic_launcher_monochrome` 走**无损**
  （monochrome 是单色 alpha 蒙版，有损会在边缘留灰边）。**不要再提交 PNG**；`*.9.png` 只能留 PNG，但本项目没有。
- **`packaging.resources.excludes`**：`DebugProbesKt.bin`（coroutines 调试探针）、`kotlin-tooling-metadata.json` 纯开发期文件。
- 剩下的 `classes.dex`（1.77MB，60%）是 Compose（液态玻璃底栏）+ RecyclerView + Material 的硬成本，
  想再降只能砍功能/换 UI 框架，不属于优化范畴。
- 复核口径：`python -c` 遍历 apk 的 `infolist()` 按 `compress_size` 分组，别用解包后的目录大小（不准）。

### 调试设施
- `MiniappApi.getScheduleRaw` 每次把返回体写 `filesDir/schedule_wcur.json`
- 「设置 → 工具 → 调试课表接口」（`SettingsFragment.debugSchedule()`）手动触发握手+拉课表并保存
  （2026-10-25 从顶栏 «更多» 菜单挪进设置，顶栏三个点已改为退出登录图标按钮）

### 临时文件与调试产物（2026-10-24）
**仓库根目录只放源码、构建脚本、文档和长期参考资料；一切测试/调试产物必须写进 `.workbuddy/tmp/`。**

- **唯一临时目录**：`.workbuddy/tmp/`，按用途分子目录：
  - `.workbuddy/tmp/dumps/` —— 抓包与响应 dump（`w1..w20.json`、`cfg_dump*`、`sched_*`、`moments_last*`）、会话快照（`cookies*.xml`、`sp_*.xml`）、`ui*.xml`（uiautomator）、日志（`*.log`、`build_log.txt`）、一次性分析脚本（`analyze_sched.ps1`、`scan_dead_code.py`）、`loc*.mp4` 录屏。
  - `.workbuddy/tmp/screenshots/` —— adb/真机截图、离线渲染出的对照图（`fab*.png`、`rt*.png`、`shot_*.png`、`band_*.png` 等）。
  - `.workbuddy/tmp/*.py` —— 离线排版/预览生成脚本（`preview_week4x4.py`、`gen_widget_preview.py`），保留可复现性，但仍在临时目录内。
- **禁止**：在仓库根目录新建 `*.png` / `*.json` / `*.xml` / `*.txt` / `*.mp4` / 临时 `.py` `.ps1`；不要用 `.workbuddy/` 根或 `app/` 下任何位置当草稿区。
- **统一清理**：`rm -rf .workbuddy/tmp`（Windows：`Remove-Item -Recurse -Force .workbuddy\\tmp`）即可一次清空全部临时文件；**`.workbuddy/memory/`、`.workbuddy/` 下的配置与项目数据不在此列，禁止一并删除**。
- **为什么**：`.workbuddy/` 已整体被 `.gitignore` 排除（含真机截图里的真实姓名/学号），放在里面既不会误提交，也能一个目录删干净；此前 86 个调试文件（54MB）散落在仓库根目录，既干扰阅读又有隐私泄漏风险。
- 设备侧 dump（`files/schedule_wcur.json` 等）仍在 App 私有目录，需要时用 `adb shell run-as com.lanhang.lite cat …` 读取，落到本机时放 `.workbuddy/tmp/dumps/`。

---

## 5. 约定与红线

- **通知权限是「开启通知类功能」的前置条件（2026-10-27，用户明确要求）**：
  - 判定与引导**只允许走** `core/NotifPermission.kt`（`isGranted` / `state` / `request` / `openSettings`），
    不要在页面里再写一份 `checkSelfPermission + areNotificationsEnabled` —— 两份判定必然走岔
    （历史上工作圈那份考虑了「拒绝且不再询问」，上课提醒那份没有）。
  - **四态**：`GRANTED` / `ASKABLE`（还能弹系统框）/ `APP_BLOCKED`（拒绝且不再询问，或通知总开关被关）
    / `CHANNEL_BLOCKED`（渠道 `importance == NONE`，`areNotificationsEnabled()` 仍是 true）。
    只有 `ASKABLE` 可以 `launch()`；后两种必须跳设置页，否则表现为「点了没反应」。
  - **用户点「开启」但没权限时，开关不得停在打开状态**：先弹回关态 → 引导授权 →
    授权回来（权限回调或 `onResume` 复检）再自动打开。留一个「开着但永远不会响」的开关，
    用户会以为搞定了，直到某天发现提醒根本没来过。
  - **权限被动失效**（用户自己进系统设置关掉）时不动开关，只显示红条 + `rearm()` 撤销闹钟：
    那是用户的选择，App 偷偷改回去更糟，但也不能出现「界面开着、实际不响」。
- **依赖引入策略：原生优先，性价比明确时才引三方库（2026-10-23 立，2026-10-25 修订）**：
  - **默认原生**：能用 Android Framework（View 体系、Canvas、RemoteViews、Handler/AlarmManager、Animation/Animator、SharedPreferences、SAF、MediaStore 等）或 AndroidX 官方 Jetpack 实现的，一律自己写，**不为了「省几行代码」引库**。AndroidX 官方件（core-ktx、appcompat、material、recyclerview、swiperefreshlayout、constraintlayout、viewpager2、activity-ktx）、Kotlin 官方件与 kotlinx-coroutines 属平台官方组件，不算第三方。
  - **什么时候可以用三方库**（满足其一，并且必须能说清「原生要付出什么」）：
    1. **规范/协议数值**：库内核是 ISO/国标里的硬数值或状态机（二维码 Reed-Solomon 分块与掩码、加密套件、压缩、协议编解码）。手写一旦有偏差就是「屏幕上看着对、扫码枪读不出」这种无法自查的故障。
    2. **工作量代差**：原生实现 ≥1 人周，而库在 <200KB 内解决问题（图像裁剪、PDF 渲染、图表）。
    3. **维护成本代差**：原生方案要跟着系统版本持续打补丁，而该库有活跃维护、稳定 API 与明确许可证。
  - **硬门槛（任一不满足就不引）**：许可证必须 MIT / Apache-2.0 / BSD（**GPL/AGPL 与商业 SDK 一律不用**——工作圈因此只重写协议、不搬融云 SDK）；不强制登录/账号绑定、不偷偷上报；minSdk 26 兼容；包体增量可接受；离线可运行、无远端下发代码。
  - **仍然禁止**：与已有依赖功能重叠的替代品（已有 okhttp 不再引 retrofit、已有 gson 不再引 moshi、已有 coil 不再引 glide）；为省事引入；**整体替换 UI 框架或设计语言**的库（M3 收敛不变，见下条）。
  - **流程（缺一步视为未完成）**：① 先向用户说明「原生方案为什么做不到、要花多少工夫」，并给出候选库的许可证 / 体积 / 维护状态；② 拿到用户明确同意；③ 改 `app/build.gradle.kts`，依赖行上写注释说明用途与边界；④ 在本节「已批准例外」登记（库名 + 版本 + 用途 + 不得扩散的边界）；⑤ 跑守卫脚本。**未经同意不得新增、替换或升级任何依赖**。
  - **已批准例外**：
    - `androidx.compose.*`（compose-bom、activity-compose、ui、material3）+ `io.github.kyant0:backdrop`：仅限 `ui/navigation/LiquidGlassBottomBar.kt` 液态玻璃底栏与 `moments/LiquidGlassFab.kt` 的玻璃效果，**不得扩散到其他页面**。
    - `com.google.zxing:core:3.5.3`：仅限 `idcard/IdCardCodec.kt` 生成身份码（QR + CODE_128）；**不得**用于扫码，不得引 `zxing-android-embedded`。
    - `app/libs/im_lib-2.9.24-patched.aar`（融云 IMLib 2.9.24，**仅 im flavor**，用户 2026-10-31 同意接入）：
      私信收发。**不走 Maven**，两个原因：① 学校私有云只认 2.9 这一代（官方蓝航 1.0.14 内置 2.9.19，
      5.x/4.x 连上去回 `RC_CONN_TOKEN_INCORRECT`，Maven 上 2.9 的最后一版是 2.9.24）；
      ② 自带两个必须自己修的问题：`io.rong.common.WakeLockUtils.startNextHeartbeat` 用 `flags=0`
      建 PendingIntent（targetSdk 31+ 会在「连接成功」回调里抛 → `:ipc` 进程一连上就崩，补丁改空实现）、
      POM 里 `com.android.support:support-compat:26.1.0` 与 androidx 撞类（走本地 aar 即绕过）。
      **边界**：只通过 `imImplementation(files(...))` 进 im 变体，代码只在 `src/im/` 里，
      `src/main` 不许出现 `io.rong.*`；推送组件（`io.rong.push.*`）已从清单 `tools:node="remove"`，
      不接第三方推送；aar 本身不入库（同 `engine.aar`，见 `.gitignore`）。
    - `androidx.core:core-ktx` **1.13.1 → 1.17.0 版本升级**（2026-10-28，用户批准）：只为
      `NotificationCompat.Builder.setRequestPromotedOngoing`（Android 16「实时动态通知」/状态栏胶囊），
      该方法 1.16 起才有、1.13.1 上不存在。**边界**：仅此一处用途，不得顺手把其他 androidx 组件跟着升上去
      （appcompat / material / recyclerview 保持现版本）。升级后必须重跑 `assembleRelease` 确认 R8 五包 keep 仍然生效。
  - **存量依赖**：`okhttp`、`gson`、`coil` 在既有用途中继续使用，不得借「已声明」扩大用途，也不得引同类替代库。
- **安装与测试（2026-10-23）**：构建通过后可以用 adb 安装 APK（HyperOS 按上文 push + `pm install -r`）。**agent 也要做测试**：可做构建/lint/单元测试、adb 启动检查崩溃、logcat 排错、缓存与导出数据校验等**非界面测试**；但**滑动屏幕、点击操作、截图/录屏等表面 UI 测试一律交由用户执行**，结果由用户反馈。
- **设置页版式（2026-10-26 定稿，对齐 Hoshi Reader）**：目录页 = **两张大圆角分组卡**，每行「左侧图标 + 标题 + 右侧 ›」，行间内缩 16dp 分隔线，分组间距 24dp，**不写分区小标题**。
  - 版式取自 `github.com/HuangAntimony/Hoshi-Reader-Android` 的 `features/settings/SettingsGroup.kt`（`GroupCard` = `RoundedCornerShape(24.dp)` + `Surface` + `tonalElevation 0`、`GroupDivider` = `padding(horizontal = 16.dp)`）；行本身用 M3 `ListItem` 规范：单行 56dp / 双行 72dp、左右 16dp、图标 24dp、图标与文字间隔 16dp、标题 BodyLarge。
  - 卡片样式 `Widget.Lanhang.Card.Large`（`themes.xml`，只多一个 `corner_card_large` = 24dp 圆角）；**用在设置目录页与关于页**。工作圈帖子使用连续时间线行，不套卡片容器；`一卡装多行` 的分组版式只用于设置/定长清单。
  - 分组一：**我的资料 / 外观 / 上课提醒 / 工具 / 成绩 / 成员录 / 私信**；分组二：**通用 / 诊断与日志 / 清除缓存 / 关于**。
    （2026-11-14 导航互换：原分组一的「网上办事大厅」行改成「成绩」——大厅进底栏变「工作」Tab，成绩从底栏挪进来当二级页；两者是同一行位置的互换。）
    （2026-11-14 用户先要求「通用」提到分组一最顶端，随后更正为「放进下面那张卡」，现为**分组二第一行**，分组一仍是「我的资料」打头 —— 别再挪。）
  - 「我的资料」是设置最顶端第一行（双行：姓名 + 学号，40dp 圆头像），进 `UserProfileActivity` 的 `isSelf` 模式。
  - 「工具」是二级页（`view_settings_tools.xml`），收纳导出课表、身份码、图书馆座位、校园网、课表接口调试。以后新增工具类功能一律挂这里，**不要再往目录页加行**。
  - 「通用」是二级页（`view_settings_general.xml`，2026-11-13 用户指定），收纳**账号本身**的设置：
    账号密码修改（go 网关 `?id=79` 的 H5）、手机号修改（`?id=83` 的 H5）、权限控制（原生
    `PermissionControlActivity`）。入口图标是 `ic_manage_accounts`，**不能用 `ic_settings`**
    （那是底栏「设置」Tab 的图标，同屏重复）。**退出登录不放这里**——与「我的资料」页底部
    那颗按钮重复（2026-11-13 用户要求删），退出仍只有 `UserProfileActivity` 一处。
    新增账号类条目一律挂这里。**隐私政策按用户 2026-11-13 的要求不做**（连同
    `OaWebViewActivity.openPlain` 无会话模式一并删除，别再加回来）。
  - 「成绩」在目录页且**单行、不带副标题**（2026-11-14 起，位置就是原「网上办事大厅」那一行）：点击走 `MainActivity.openGradesFromSettings()` 把 `GradesFragment` 盖在设置上（返回箭头 + 收底栏，系统返回键同走 `gradesBackCallback`）。**不要再给成绩加底栏 Tab，也不要恢复办事大厅那一行**（大厅已是底栏「工作」Tab）。
  - 「诊断与日志」2026-10-26 从「关于」二级页提到目录页；关于页只剩版本信息 + 反馈 + 项目链接，**不要在两处都放诊断入口**。
    2026-10-30 起点进去是**整页**（不再是 AlertDialog），**2026-11-14 从独立 Activity 改成设置二级页**
    `settings/DiagnosticsFragment`（动画与其它二级页统一，见上「二级页的两种承载方式」）。版式照
    Hoshi Reader 的 `features/diagnostics/DiagnosticsView.kt`：右侧两个动作（保存 / 分享，菜单挂在宿主顶栏
    `R.menu.menu_diagnostics`）+ 正文是**分组卡片「标签左、值右」**
    （`Card.Large`，`weight 35/65`，值右对齐且单行省略）+ 分区小标题（`LabelLarge` + `onSurfaceVariant`）。
    **等宽只给两个正文块**（应用错误记录 / 运行日志，`BodySmall` + `monospace` + `lineSpacingExtra=2dp`）：
    时间戳和异常类名在比例字体下对不齐列。采集期间内容 `invisible` + 居中 `ProgressBar`；两个图标不再禁用
    （图标在宿主顶栏上，改状态要绕一圈），改成点下去明确提示「还没准备好」（`ensureReady`）。
    数据链路：`Diagnostics.collect()` 产出**结构化** `Report`（字段 / appErrors / logLines），页面分组渲染，
    `Report.toText()` 拼纯文本给保存和分享 —— 一次采集两处用，`exec logcat` 不能跑两遍，且必须在 IO 线程。
    带 versionCode 显示（`0.9.1 (12)`）：只报 versionName 时同一个版本号可能对应几次构建。
  - **关于页分区（2026-10-26，2026-11-02 加更新行）**：① 版本信息（无标题，版本号 + 接口标识）② 「帮助与反馈」：**检查更新** + 反馈问题 ③ 「项目」源码仓库 + 开源许可 MIT。外链统一走 `SettingsFragment.openUrl()`，失败只 toast 不崩。
    「检查更新」这一行副标题就是状态机本身（`update_status_idle` / `update_checking` / `update_latest` / `update_available` / `update_downloading` / `update_ready`），**不要再弹一个二级页**；已下载完成时点行直接进安装器，不再重新检查。
  - **反馈渠道 = 仓库 Issues，是唯一渠道**（2026-10-26 用户指定）：`REPO_URL` = `https://github.com/Micheal-Reber/lanhang-lite`，「反馈问题」跳 `$REPO_URL/issues`，「源码仓库」跳 `REPO_URL`，「开源许可」跳 `$REPO_URL/blob/main/LICENSE`。**不内置站内反馈表单、不引第三方反馈 SDK**。
  - 新增二级页条目必须同时在 `SettingsFragment.setupDetail` 的 `PAGE_TOOLS` 分支挂点击，只改布局不挂监听不会报错、也不会有反应。
  - **二级页的两种承载方式（2026-11-14 统一转场后定死）**：`SettingsFragment` 的 `applyDetail` 认两种页，**转场完全相同**（都是 `Motion.fadeThrough`，顶栏原地换标题）：
    ① **布局型**（外观 / 工具 / 通用 / 清除缓存 / 关于）：inflate 一个 `view_settings_*.xml` 进 `detailContainer`，`setupDetail(page, root)` 里挂监听；
    ② **页面型**（课程提醒 `PAGE_REMINDER` → `settings/ReminderFragment`、诊断与日志 `PAGE_DIAGNOSTICS` → `settings/DiagnosticsFragment`）：逻辑量远超「几行字 / 几个 findViewById」，用**子 Fragment**（`childFragmentManager.replace(R.id.detailContainer, …)`）承载 —— 它们要 `registerForActivityResult`、要自己的协程与生命周期。
    **不要再为了一个设置子页去新建 Activity**：跨窗口的转场走的是系统默认动画（`themes.xml` 没设 `windowAnimationStyle`，实测 HyperOS 3 是整窗横移 96dp / 450ms），与 App 内 90ms 出 + 210ms 入的 fade-through 观感完全不同 —— 这正是 2026-11-14 用户报「提醒和诊断的动画和别的不一样」的根因。页面型二级页的两个 WebView / 聊天类例外见下面「私信」那条（IM 是独立会话，仍走 Activity）。
  - **页面型二级页的顶栏动作**：二级页共用宿主的 `MaterialToolbar`，所以菜单要经 `MainActivity.showToolbarSub(title, onBack, menuRes, onMenuAction)` 挂、`onOptionsItemSelected` 转发回子 Fragment（诊断页的保存/分享就是这么做的）。**不要往宿主 toolbar 上直接 `menu.add` 后不清理** —— `showToolbarMain` 必须把 `subMenuRes` 清空，否则退出二级页后图标会留在设置目录顶栏。二级页里也别再自己套 `NestedScrollView`（宿主的 `scrollDetail` 负责滚，内层再套一层会把手指的滑动吃掉），页面根的底部留白用 `content_padding_bottom_bare`。
  - **「外观」页前三项为连续开关**：暗色模式、壁纸动态取色、底栏样式；动态取色默认关闭且仅 Android 12+ 显示。主题模式为亮/暗二态，切换会覆盖旧的「跟随系统」偏好；课表背景和语言仍为点击选择项。所有设置子页卡片统一使用 `Widget.Lanhang.Card.Large`。
  - **二级页一律不带底栏（2026-10-30 用户要求统一）**：外观 / 工具 / 清缓存 / 关于 / 提醒 / 诊断这些页是在 `SettingsFragment` 内部换视图的（原先底栏还在），而身份码、校园网、图书馆座位这些仍是独立 Activity（本来就没底栏），同一层级两种版式。现在统一成「没有」：进入子页转场前由 `SettingsFragment.openDetail()` 立即隐藏底栏，成绩页同样提前隐藏；`MainActivity.showToolbarSub()` 保持隐藏，`showToolbarMain()` 放回来（淡入）。切 Tab 离开、系统返回键退回目录、亮暗主题/语言 recreate 恢复也经由 Toolbar 同步。页面底部留白用 `content_padding_bottom_bare`（32dp），不要再用 `content_padding_bottom`（112dp，那是给底栏让位的）。
  - 「我的资料」页**不做举报按钮**（2026-10-26 用户明确不要，官方那页底部的「举报」不要照抄）、**不显示「个人动态」入口**（`cardPosts` 隐藏，「我的动态」在主导航已有入口）、自己看自己**不打码**。
- **图书馆座位预约（2026-10-25，`library/` 包）**：座位系统是**独立子系统** `lib-zw.lib.nchu.edu.cn`（厂商「洄图」），与蓝航 OA 不同域、Cookie 独立。三条不能改的约定：
  - **登录复用统一身份**：`RceApi.getLdapToken()` → 带 `Token/Version/DeviceID` 头访问网关 `go.nchu.edu.cn/?id=76` → 302 落地后服务端种下 `AppClient/uid/auth`；会话失效只清 `lib-zw` 域 Cookie（`ApiClient.clearCookiesMatching`），不碰统一身份。
  - **每个请求都要 `LAB_JSON=1`**（否则返回 HTML），**POST 必须是扁平表单**（`application/x-www-form-urlencoded`）。写成 `data[beginTime]=…` 或 JSON 会被服务端当空值，报「参数错误: 预约时段为过去时间」——这个坑很隐蔽，别再改回去。
  - **业务规则由服务端下发的 `range` 驱动**（当天可约、7:00–23:00、单次 1–6h、`max_num=1`），客户端只做约束与展示，不写死时段；**只查当天**且 `beginTime` 必须晚于当前时刻；`max_num=1` 所以选中即 `bookSeats`，不走 `lockSeats` 的多人锁座流程。
  - **写操作（预约/签到/暂离/续座/签退/取消）必须二次确认**：违约会影响信用、座位会被释放。状态机与按钮映射见 `MySeatBookingsActivity.BookingAdapter.actionsFor`（0 待签到 / 1 使用中 / 2 暂离中 / 其余终态无操作）。
  - 🔴 **`POST /Seat/Index/checkIn` 只适用于「蓝牙签到」**（原设计是 iBeacon 靠近检测）。馆方只配扫码签到时它必然失败 —— 用户看到的「点签到一直提示失败」就是这个。官方前端按 `sign_in_qrcode` / `sign_in_bluetooth` 两个 SDUI 字段分三个走向，映射见 `SeatBooking.signByQrCode`：**`signByQrCode` 为真时不给「签到」按钮，入口只有「签到码」**。别再把 `checkIn` 当唯一签到入口。
  - 🔴 **签到码页必须轮询，只出码等于没签到**（2026-11-15 同步分叉第 76 轮）：官方 `ht.Seat.CodeSignPage` 出码后每 2 秒 `POST /Seat/Index/checkSignQRCode`（`{"data":{"str":"<码>"}}`），`CODE=="ok"` 且 `DATA.dynamicQRCodeUrl` 非空才算签上；**「还没被扫」回的就是 `CODE != ok`，是正常中间态**。所以 `pollCheckSign()` **不能复用 `call()`** —— 后者把 `CODE != ok` 当错误抛，等于把正常等待判成失败。节奏与状态文案见 `SeatSignCodeActivity.startPolling`。
  - **`checkSignQRCode` 是唯一按 JSON 发的接口**：axios 的 `isObject` 分支发 `application/json`，被拒才回落扁平表单（`LibrarySeatApi.execCheckSign`）。这条是「POST 必须扁平表单」的例外，别推广到别的接口。
  - **预约成败别只看响应体**：`bookSeats` 判定是 `CODE=="ok" && DATA.result=="success"`，但服务端**有时已经建单**却回非 success（重复预约之类）→ 用户看到「预约失败」，回头「我的预约」里却有一条。`book()` 在两条失败路径上都回查 `confirmedBookingId(beginAt)`（该时段是否已有待签到订单），查到就按成功算。只用于纠偏，查不到照常抛错。
  - **时间一律走 `SeatBooking.serverNowSec()`**（`nowTime` + 页面停留时长），不要直接用拉取时刻的定值 `serverNow`：页面停几分钟后签到窗口会算错，暂离的 `comeBackTime` 也会送早。签到窗口、`canCheckIn()`、`perform(STEP_OUT)` 都用它。
  - **「我的预约」有待签到订单时每 15 秒静默重拉**（不转圈、失败不弹 toast）：签到往往在馆内签到机或微信端完成，本机不重拉会一直停在「待签到」——即「已经扫码签到却提示尚未签到」。没有待签到订单就跳过，全部转终态后自动停。
  - 座位图是 **SDUI 网格坐标**（`x/y/w/h` 单位=格，平面图 20px/格），渲染见 `SeatMapView`（原生 Canvas，只画座位包围盒，避免整图缩放后座位小到点不中）；平面图只是背景，加载失败退化成纯色底仍可下单。
  - **座位图是「视口 + 内部变换」，禁止再套 `HorizontalScrollView`（2026-10-26 加缩放）**：缩放后需要**双向**平移，而 Android 没有原生双向滚动容器（横滚 + 竖滚嵌套会互相抢手势），所以 `SeatMapView` 自己维护 `scale/tx/ty`，布局里宽度 `match_parent`、超宽内容内部拖动。手势：双指捏合（锚点=双指中心，`minScale`=整图适配宽度，上限 4×）、双击 1×↔2.5×、单指拖动平移、单击选座。
  - **和父容器 `NestedScrollView` 抢手势的规矩**：单指拖动只有在「该方向内容确实超出视口」（`canPan`）时才 `requestDisallowInterceptTouchEvent(true)`；竖向装得下时一律让父容器滚页面，否则手指落在图上页面就滚不动。双指按下会 disallow，**UP/CANCEL 必须无条件放开**——漏放会导致双指缩放一次后整个页面列表再也滚不动。
  - 单击选座用 `onSingleTapConfirmed`（不是 `onSingleTapUp`）：后者在双击的第一下就会选中座位。命中检测要把触点逆变换回内容坐标，容差用 `dp(3f) / scale`（放大后不能跟着变宽松）。
  - 调研与接口清单见 `docs/library-seat-reservation-research.md`。
- **网上办事大厅 = 底栏「工作」Tab（`oa/` 包，2026-11-14 改版）**：
  - 入口就是**底栏第二项「工作」**（2026-11-14 用户要求导航互换：设置目录的「网上办事大厅」行改名「工作」进底栏，同一行位置换成「成绩」二级页）。独立的 `OaHallActivity` 已删，页面本体是 `OaHallFragment`，嵌进 MainActivity 的 `fragmentContainer` —— **顶栏标题（`tab_work`）、系统栏 inset、语言包装都归宿主**，Fragment 只管搜索框/宫格/下拉刷新。早先「不加底栏 Tab」的结论已被这次需求推翻，别按旧文改回去。
  - **「赣青二课」是本地补的宫格条目**（2026-11-14，`oa/OaNativeApps.kt` 的 `GQHW_APP_ID`）：服务端 `/apps/all` 没有它，`OaHallFragment.buildRows` 在最后拼一组「团学活动」。打开路径**不走 OA 网关、不取 `appToken`**（那套 Token 头对校外站没意义，还可能被当非法客户端），直接 `OaWebViewActivity.open(url, appToken = null)`。它只跟着**服务端加载成功或走缓存**出现 —— 首屏彻底加载失败时宫格是空的（错误页），不会只留这一格。
  - **`OaWebViewActivity` 的站点分档（必须保持，2026-11-14 从分叉第 18/71/74 轮搬入）**：
    | | 校内 `*.nchu.edu.cn` | 校外（二课 / 学生邮箱 / 图书馆） |
    |---|---|---|
    | RCE 伪装头（`Token`/`DeviceID`/`Version`/`ssid`） | 带 | **不带**（带了被当非法客户端 → 白板） |
    | `MicroMessenger` UA 尾巴 | 只有 `app.nchu.edu.cn` / `go.nchu.edu.cn` | **不带**（「微信内嵌」登录页会死等 `WeixinJSBridge` → 白板） |
    | `useWideViewPort` / `loadWithOverviewMode` | 同上两个域开 | **关**（标准自适应页会被量成 0 高 → 白板） |
    | `Cookie` 请求头 | **谁都不带**（显式头会盖掉 WebView 的 CookieJar，Roundcube 的 `roundcube_sessid` 直接丢） | 同左 |
    另外三条硬约束：① 写 Cookie 必须**逐条拆**（`setCookie` 一次只吃一条，"a=1; b=2" 整串会存成畸形 Cookie → 第三方站白板）；② 校内域的票要**补写一份到 `nchu.edu.cn` 根域与 `go.nchu.edu.cn`**（改密码 / 改手机号那两页在 go 上，host-only 票带不过去 → 「身份鉴权失败」）；③ 非 http(s) 链接（`weixin://` / `alipays://` / `intent://`）必须交系统并处理 `intent://` 解包，清单里也要有 `<queries>`，否则 Android 11+ 包可见性会让 `startActivity` 直接失败 → 「点充值没反应」。
  - **网页上传要有 `onShowFileChooser`**：缺了这一层，网页里 `<input type="file">`（二课的头像 / 证明材料）点了毫无反应；取消时要 `onReceiveValue(null)`，否则那个 input 永远卡在等待中。多选取 `clipData`。
  - **校外登录态**：见 `ui/WebLoginStore.kt` —— 会话 Cookie（无 Expires）只活在内存里，本页一关就丢，所以在 `onPageFinished` / `onPause` 抄进 SP、下次建 WebView 先写回。**只管校外域**（校内归 ApiClient），退出登录时由 `session/Logout` 连同 `CookieManager.removeAllCookies` 一起清，避免换账号后二课还是上一个人。
  - 底栏是两套并存：玻璃底栏 tabs 列表 + `menu_bottom_nav.xml` 的 `nav_work`，与 `TAB_WORK = 1`、`TAB_OF_MENU`/`menuIdOf` 必须四处同步（见 MainActivity companion 的对应表）。
  - 成绩盖在设置上时（`openGradesFromSettings`）若从小部件等路径直接 `switchTab`，会先撤掉 `gradesBackCallback` 并把成绩页一起藏掉 —— 新增跳转路径不用特殊处理，走 `switchTab` 即可。
  - **做原生宫格，不套工作台 H5**：`features.work.url` 那个页面是给「原生注入 + WebView」设计的，缺 `window.loginCode/loginCookie/language` 或没调 `waitNativeCode()` 就整页白屏；它自己还会 `document.cookie = loginCookie + ";domain=" + document.domain`，容易和 CookieJar 打架。列表一律走 `POST /api/apps/all`。
  - `getAppToken` 是**一次性**令牌：每次点卡片都要重新取，**不要缓存**（第二次打开会 401）。宫格数据已带 `home_page_url` 时不要重复请求 `/apps/{id}`。
  - `10108` = 会话失效，必须翻成「登录状态已失效，请重新登录」，不要把 `no login` 原样抛给用户。
  - `rce://chat` 深链没有 IM 兜底：提示「该应用只能在官方 App 内打开」，不许崩、不许开空白页。
  - 调研与工作台 H5 契约见 `docs/oa-hall-and-campus-network-research.md`。
- **校园网（2026-10-25，`campusnet/` 包）**：
  - **只做前台手动认证**（用户明确不要「打开 App 自动试一次」）。禁止自动重连、后台 Service、`JobScheduler` 轮询——厂商省电策略下必然失败，还烧电。
  - **判断在不在校园网用门户探针**（`GET http://10.1.88.4/cgi-bin/rad_user_info`，3s 超时）：**不要读 SSID**。Android 10+ 读 SSID 需要定位权限，13+ 还要 `NEARBY_WIFI_DEVICES`，为一个认证功能弹定位权限不可接受。
  - **密码必须加密存储**：`CampusNetStore` 用 Keystore AES-GCM，SP 里只有 `base64(iv):base64(ct)`；默认**不勾**「记住密码」，只有用户主动勾选且认证成功后才落盘。官方明文存 `pwd` 的做法不得照搬。
  - **失败不要盲目重试**：服务端有锁定/踢设备策略。错误码只翻译能确认的几个（`SrunApi.errorText`），其余原样回显；连续失败提示走自助服务改密码。
  - 🔴 **「账号不存在」的真因是用户名少了身份域，不是账号填错（2026-10-26 真机对照实测）**：
    - 裸学号 `<学号>` → 服务端 `E2531: User not found`；`<学号>@stu.nchu.edu.cn` → `E2901: ldap_bind error`（=账号找到了，只是密码错）。
      **一个后缀之差，症状却指向「账号不存在」，极具误导性。**
    - 门户是 LDAP 认证，账号名 = 学号 + 身份域；身份域从登录页 `<select id="domain">` 读（`SrunApi.detectDomains`），**不写死**。
    - 登录时**只有 E2531 才换域重试**；密码错/欠费/已在线一律不重试（服务端有 E2533 失败次数限制，多试会把自己锁了）。
    - **四处用户名必须一致**：`get_challenge` 的 `username`、`srun_portal` 的 `username`、`info` JSON 里的 `username`、`chksum` 里的 username——都要带域。
    - 下线要用服务端认的会话名（`rad_user_info` 的 `user_name`，带域），否则下不掉。
  - 下线会断开本机网络，属于破坏性操作 → **必须二次确认**。
  - `ac_id` / `hmd5` 变体 / `enc_ver` 是**只能真机校对**的三项（校外验证不了）；`hmd5` 开关是 `SrunApi.USE_LEGACY_HMD5`，改协议前先跑一次真实认证并看诊断日志。
  - 认证服务器的请求**不走 `ApiClient`**：那是带着蓝航 Cookie 的客户端，没必要也不应该把会话发给认证门户。
  - 🔴 **取 IP 与发请求都必须认「校园网那张网卡」，不能信 `getActiveNetwork()`（2026-10-26 真机实测）**：
    手机同时有 `wlan2 10.74.105.115/24`（校园网，未认证 → **没有默认路由**）和
    `rmnet_data1 10.228.216.175/27`（蜂窝）时，`Active default network` 指向的是**蜂窝**。
    旧实现用 `activeNetwork` 取 IP → 拿运营商地址去认证必然失败；请求也从蜂窝出口走 → `10.1.88.4` 超时，
    用户看到「认证失败 / 未连接校园网」，而实际上一个认证请求都没到门户。
    - 现在 `SrunApi.campusNetwork()` 遍历 `allNetworks` 只挑 `TRANSPORT_WIFI` / `TRANSPORT_ETHERNET`（以太网优先）；
    - `localIpv4()` 从该网络的 `LinkProperties` 取地址，退路 `interfaceIpv4()` 只认 `wlan*` / `eth*`，
      **绝不把 `rmnet*` / `ccmni*` 当备选**——宁可报「没有获取到本机 IP」，也不要拿错地址去试；
    - `portalClient(context, probe)` 用 `network.socketFactory` 把 socket 绑到该网卡。
      **新增门户请求一律走 `portalClient`，不要直接 `http.newCall`**；`status/login/logout/detectAcId` 都要传 `context`。
    - `allNetworks` 在 API 31 被标 deprecated（替代是异步 `registerNetworkCallback`），认证是同步流程、不值得引入状态机，
      保留并 `@Suppress("DEPRECATION")`。
  - **清单必须有 `ACCESS_NETWORK_STATE`**（normal 权限，安装即授予、不弹窗）：缺它 `activeNetwork` 抛
    `SecurityException`，`localIpv4` 第一行就炸、认证直接跳 catch，表现就是「点『立即认证』永远失败」。
    `localIpv4` 内部**不许抛异常**（调用方要用它算签名参数），取不到返回 null，由界面报 `campus_net_no_ip`。
  - 排查口径：`adb shell ip -4 route show table all | grep -E 'default|wlan'` 看默认路由在谁身上；
    `dumpsys connectivity | grep TRANSPORT_WIFI` 为空说明系统层面根本没有 WiFi 网络（此时免谈认证）。
- **当前周次必须按锚点推算，禁止直接用缓存里的 `weekInfo.currentWeek`（2026-10-26）**：服务端返回的周次只代表**拉取那一刻**，跟着缓存落盘后就不再变。旧实现课表页直接读它 → 上周写的缓存这周还显示第 8 周，用户必须手动下拉刷新才跳到第 9 周。统一口径是 `schedule/ScheduleWeek.kt`：`anchorWeek + 两个周一之间的周差`（锚点由 `ScheduleRepository.refresh(null)` 写入 `Session.scheduleWeekAnchorAt/Week`；无锚点回退缓存文件 mtime 同一算法），最后钳到 `startWeek..endWeek`。课表页、桌面小部件（`ScheduleWidgetData.resolveWeek`）、日历导出（`ScheduleExporter.resolveCurrentWeek`）**三处必须共用这一份**，新增第四处读周次的代码也必须走它。课表页另需在 `onResume`、`onTabSelected`、跨周定时器（`startWeekRolloverWatcher`，到下一个周一 00:00:05）三处重新对齐，只靠生命周期回调会漏掉「一直停在课表页跨过周一零点」的情况。
- **课表下拉刷新与横滑翻周的手势契约（2026-10-26）**：课表页的 SwipeRefreshLayout 直接子视图是内容层 FrameLayout（2026-10-31 顶栏工具条上移后连内容层一起包，见 `fragment_schedule.xml` 的 `contentLayer`），`canChildScrollUp()` 会永远返回 false，必须用官方回调 `setOnChildScrollUpCallback { activeScrollView().canScrollVertically(-1) }` 告诉它真实状态，否则「表格滚到中间往下拖」也被当下拉刷新（不滚动、只弹指示器）。
  - 横滑手势挂在**每页外壳 `ScheduleSwipeLayout.dispatchTouchEvent`** 上（2026-10-30 对齐 miuix 版课表），不再挂 `NestedScrollView` 的 `OnTouchListener`：课程卡片/日卡片是 `MaterialCardView` + `OnClickListener`（可点击），会消费 `ACTION_DOWN`，而有子 View 接手后父级的 `OnTouchListener` **连 DOWN 都收不到** → 旧实现「按空白能滑、按课表块滑不动」。
  - 手势返回值契约随之改变：**没判定为横向时一律返回 false**（竖向手势必须原样交给 NestedScrollView / SwipeRefreshLayout，否则就是上面那颗滞留圆球的根因）；判定为横向后才返回 true 并给子 View 补一个 `ACTION_CANCEL`（不清按下态会残留涟漪和被中断的点击）。`ACTION_DOWN` 时 `requestDisallowInterceptTouchEvent(true)` 占住手势，判定为竖向立刻放回 `false`；横向时顺手 `swipeRefresh.isEnabled = false`，手势结束（`onGestureEnd`）无条件恢复并删 `settleRefreshIndicator()` 兜底。
  - 横滑准入：**1.5 倍 touchSlop 且 |dx| > |dy|**（下拉时的横向漂移不能算进翻页）；松手时再要求 **|dx| > 1.2|dy|**，斜着划只回弹。位移/速度一律用 `rawX` 与未平移的接收者算，**别对 MotionEvent 做平移补偿**（那个补偿只在「被触摸的 view 自己也在平移」时才需要）。
  - 兜底：手势结束调 `settleRefreshIndicator()`（`isEnabled=false → true` 触发库内部 `reset()`，不触发刷新回调，排在库自带 200ms 回弹之后），正在刷新/正在拖动时不碰。指示器配色走 `setColorSchemeColors(style.accent)` + `setProgressBackgroundColorSchemeColor(style.circleFill)`，不要留系统白圆盘。
- **课表周缓存必须给整学期缓存让路（2026-10-26）**：下拉刷新走 `refresh(null)`，只覆盖 `schedule_cache.json`（整学期全量），**不会更新**切周时拉下来的 `schedule_wN.json`。而渲染取数是 `weekData[week] ?: loadCachedWeek(week) ?: scheduleData`——周缓存优先级更高，于是「教务撤掉的课刷新后没了、清后台重进又出现」（用户实测）。
  - `loadCachedWeek()` **必须比较 mtime**：比整学期缓存旧的周缓存直接删掉并返回 null（整学期数据本身就是最新全量）；
  - `refresh(null)` 写盘成功后调 `clearWeekCaches()`；`ScheduleFragment.refresh()` 成功后 `weekData.clear()`（内存里的按周数据同样过期）；
  - 新增读周缓存的地方一律走 `ScheduleRepository.loadCachedWeek()`，不要自己拼 `schedule_wN.json`（小部件、导出、设置页都已在用）。
- **课表导出保存路径（2026-10-23）**：导出 `.ics`/`.csv` 必须走系统文件选择器（SAF `ActivityResultContracts.CreateDocument`），保存路径由用户自己选择；禁止写死固定目录、禁止静默保存。导出范围为**整学期**（`ScheduleExporter.plan` 的 `startWeek..endWeek`），CSV 带 UTF-8 BOM（Excel 中文）；实现见 `schedule/ScheduleExporter.kt`（plan/buildIcs/buildCsv/buildText）。
- **小部件预览（2026-10-23）**：选择器里的预览必须同时给 `previewImage`（位图，API ≤30 与兜底）和 `previewLayout`（可缩放布局，API 31+ 优先），见官方 `develop/ui/views/appwidgets/previews`。**预览资源里禁止用固定 dp 偏移画内容**：2×2「今日课程」原用 layer-list（top=34dp/bottom=118dp 等 inset）画色条，2×2 高度 <152dp 时 inset 溢出、色条被裁成 0 高 → picker 只剩一张纯白卡片（实测 237px 高的预览里色条完全没出现）；现改为 `drawable-nodpi/widget_schedule_today_preview.webp`（800×800 位图，按 `ScheduleWidgetRenderer.renderToday` 的几何/配色绘制）+ weight 分配的 `layout/widget_schedule_today_preview.xml`。另外 API 35+ 在 `ScheduleWidgetUpdater.pushGeneratedPreview()` 里用 `AppWidgetManager.setWidgetPreview` 推送真实渲染结果（系统限频 ~2 次/小时，本地再限 12h，时间戳存 `Session.widgetPreviewPushedAt`）。
- **CSV 必须能被 Sleepy 导入（2026-10-23）**：Sleepy（github.com/lingion/sleepy）的 `ScheduleParser.parseCsv` 规则：列名按**包含匹配**（课程/星期/开始节数/结束节数/周次/类型/教师/教室/开始时间/结束时间）；**星期只认「周一…周日」或 1-7，写「星期一」会解析失败→跳过整行→「未能解析任何课程」**；节次必须是「开始节数+结束节数」两列（单列会被当成“节次”把多节连上压成 1 节）；一行 = 一个「星期+起止节+周次区间」，**不能按周展开**（否则导入成几十条重复课程）。故 `buildCsv` 走 `collectSlots`（保留原始 `周次`/`单双周`）而不是 `collectOccurrences`（按周展开，仅供 ICS/文本）。Sleepy 的 CSV 导入不读日期，`startDate` 默认取导入当天，需用户在确认框把「开学日期」改成第 1 周周一（导出对话框里已加提示）。
- 成绩 2026-10-21 应用户要求加回（勿再以旧「不做成绩」为由删除）；**2026-11-14 起它是设置二级页、不是底栏 Tab**（导航互换，见上「设置页版式」的「成绩」行与 owner 表）；OA 应用列表、IM 仍不做。
- **2×2「今日课程」翻天导航（2026-10-23 加，2026-10-24 改版 + 修 vivo 错位）**：底部左右两个按钮 **◀ ▶** 切换前后一天，**翻到别的日期后中间才多出 ⟳（回到今天）**——当天本来就在今天，不显示它（隐藏后按钮组从 80dp 收到 52dp，左侧胶囊因此能用完整文案）。语义对齐 Sleepy（github.com/lingion/sleepy 的 `TodayDateNavCore`，独立实现，未抄代码）：每个实例在 `widget_today_nav` SP 里存 `(selectedEpochDay, anchorEpochDay)`，**anchor ≠ 今天就回到今天**（隔天自动复位，靠午夜闹钟触发的 updateAll 生效）；偏移 `coerceIn(-92, +92)` 天，目标日期再钳到学期首周周一~末周周日；跨周没缓存时 `ScheduleRepository.refresh(week)` 补拉（6s 超时，失败保持当前渲染）。实例删除时 `onDeleted` 清状态。
  - **底栏（胶囊 + ◀ ⟳ ▶）必须 100% 是布局里的真实 View，一个像素都不许画进位图（2026-10-24，vivo 实测 bug）**。根因：位图是**应用进程**按自己的 `displayMetrics.density` 画的，而 `widget_schedule_week.xml` 是**桌面进程** inflate 的、dp 走桌面的 Configuration；vivo/OriginOS 会给桌面小部件套独立缩放，两边 density 一不相等，画在位图里的底板就和布局里的图标错开，**越靠左偏得越多**（真机截图：最左的 ◀ 底板上是空的、⟳ 骑在两个底板中间、▶ 才勉强对齐）。现在底板/图标/点击热区是同一个 View，缩放到哪都不会错位；位图只画标题 / 课程行 / 空态文案（这些不需要和任何 View 对齐）。
  - 几何：按钮 **24×18dp**、间距 4dp、组右边距 9dp、底栏高 22dp（按钮在其中垂直居中 → 距底 11dp）；三个 ImageView 装在 `wrap_content` 的横向 LinearLayout 里靠 `bottom|end`，**不要再用固定 `marginEnd` 定位**（中间 ⟳ 一 GONE 就错位）。整组仅 2×2 且高度 ≥ `FOOTER_MIN_HEIGHT_DP`(130dp) 时 VISIBLE；高度不够时胶囊一起隐藏（位图同样按 `FOOTER_HEIGHT_DP`(22dp) 给底栏留空，两边必须一致）。
  - **浅/深两套各占一组 View**（`widget_nav_group` / `widget_nav_group_dark`、`widget_week_pill` / `widget_week_pill_dark`），绑定时只切 `setViewVisibility` + `setTextViewText` + `setOnClickPendingIntent`。**禁止 `views.setInt(id, "setBackgroundResource"/"setTextColor", …)` 这类反射调 View 方法**（launcher 端可能静默拒绝，且插件化桌面行为不一致）。改几何时两组必须一起改。
  - 胶囊文案由 `ScheduleWidgetRenderer.footerLabel(context, week, target, compact)` 生成；宽度由外层 `layout_weight="1"` 的容器约束，放不下交给 TextView `ellipsize`。**2×2 在 vivo 实测只有 ~110~130dp 宽**（不是设计的 154dp），所以 `NARROW_WIDTH_DP=150` 以下改用无空格短文案（`widget_week_compact`）。
  - 点击走 `ACTION_PREV_DAY/NEXT_DAY/RESET_DAY` 广播（显式组件 + `EXTRA_APPWIDGET_ID`）→ `ScheduleWidgetProvider.onReceive` → `goAsync` → `ScheduleWidgetUpdater.handleNavAction`；`handleNavAction` 里对「已经在今天」的 RESET 保留**直接 return** 作兜底。
- **校园网小组件（2026-10-26 新增，`widget/CampusNetWidget*.kt`）**：桌面 2×2 状态卡，点一下认证。
  - 点击行为（用户拍板）：**App 里勾了「记住密码」→ 直接认证**（密码从 Keystore 取，`CampusNetStore.password()`）；**没存 → 跳 App 的校园网页**输密码（小组件没有输入框）。
  - 认证流程**必须走 `CampusNetAuth.authenticate()`**，不要在小组件里另写一份（域探测、身份域重试这些细节很容易只改一边）。App 的校园网页也调它，两边行为保证一致。
  - 🔴 **渲染路径（`renderWidget`）绝不做网络请求**（2026-10-26 用户反馈「App 里下线了，小组件还显示在线的页面」时踩到）。`updateAppWidget` 在**主线程**调用，OkHttp 同步请求会抛异常；一旦把 `SrunApi.status()` 写在渲染路径里，异常被吞掉 → 小组件永远拿不到新状态，只会显示上一次的缓存。**渲染只读本地缓存，联网查询一律放协程**（`refreshAll` / `runAuth`），查完写缓存再触发一次渲染。
  - 🔴 **缓存里存「结构化状态」而不是「成品文案」**（枚举 + IP + 在线秒数 + 失败原因），文案在渲染时按当前语言现算。缓存成品文案会有两个问题：切语言后小组件显示旧语言的字；「是否在线」只能靠文案字符串猜，猜错就是用户反馈的那个 bug。
  - 🔴 **「连不上门户」≠「没在线」**：`status == null`（不在校园网 / 网断了）时**保留原状态**不动；只有门户明确回 `not_online_error` 才置 OFFLINE。否则在电梯里掏手机看一眼，小组件就从「已认证」跳成「未认证」。
  - **认证成功后直接写 ONLINE**，不要再查一次状态接口确认：认证刚完成时门户的状态还没刷新（实测回 `not_online_error`），拿它当权威会把明明成功的认证写成「未认证」。
  - 状态同步的三个触发点：① App 里认证成功 → `refreshAll`；② App 里下线成功 → `markOffline`（下线是确定结果，不必再查网络）；③ App 打开校园网页刷新状态 → `syncStatus`（复用那边刚查到的权威状态）。另有 10 分钟一次的 `ELAPSED_REALTIME` 心跳兜底（用非 WAKEUP 闹钟，熄屏不唤醒、不要 `SCHEDULE_EXACT_ALARM` 权限）。
  - 已认证时按钮变「下线」，但**下线是破坏性操作（会断本机网），必须二次确认**——小组件里没法弹对话框，所以跳 App 由 `CampusNetActivity` 弹确认框（`EXTRA_CONFIRM_LOGOUT`）。
  - 渲染沿用课表小组件的约定：**文字画进位图、按钮用布局里的真实 View**（位图是应用进程按自己的 density 画的，布局是桌面进程 inflate 的，两边 density 不一致会错位）；浅/深两套 View 只切 `setViewVisibility`，**禁止 `views.setInt(id, "setBackgroundResource"/"setTextColor", …)` 反射调 View 方法**。
  - 排查口径：`adb shell dumpsys appwidget | grep -A3 CampusNetWidgetProvider` 看系统是否注册；MIUI 桌面添加实例可用 `am broadcast -a com.miui.home.launcher.action.INSTALL_WIDGET -n com.miui.home/.launcher.InstallWidgetReceiver --ei appWidgetId <id> --ei widgetId <id> --es packageName com.lanhang.lite --es className com.lanhang.lite.widget.CampusNetWidgetProvider`；**`am broadcast -a android.appwidget.action.APPWIDGET_UPDATE` 会被系统拒绝**（Permission Denial，只有桌面有权限发），验证刷新要走真实桌面交互或直接看 `lanhang_campus_widget.xml` 缓存。
- **4×4 周视图的视觉口径 = 课表页（2026-10-27 改版，用户要求「与整体 UI 一致」）**：`CanvasRenderer` 不再自成一派，
  三条硬约束照抄 `ScheduleFragment.renderGrid` 的做法：
  - **表头是纯文字两行（周几 + 日期），今天用 `palette.primary`**。**不要再画每列的圆角色块底板**——
    旧版 7 块实色块 + 最左一格空白块，在深色卡片上又重又碎，还把「今天」的强调稀释掉了。
  - **网格用 1dp 分隔线**（`palette.divider`，onSurface 12%），横线只画在星期区（不穿过节次列）。
    课程块后画并跨行覆盖内部横线。间距常量 `gapH/gapW=2dp` 就是「线所在的缝」，线画在缝中央。
  - **课程卡走 M3 tonal，容器色/文字色一律取 `ScheduleStyle.courseColors(name, darkSurface)`**（companion 里的纯函数，
    课表页与小组件共用的唯一来源）。**禁止在小部件里自己 HSL 压深 + 白字**——旧实现就是这么和课表页跑偏的。
    圆角：卡片 16dp（corner_lg）、课程块 8dp（corner_sm）、表头无极小圆角。
  - **节次列只画「节次号 + 开始钟点」**（`PeriodClock.startText`），行高 ≥22dp 才显示钟点。「08:00-08:45」整段在
    44dp 列宽下 7.5sp 也会被截成「08:00-08…」（实测），比分两行更糟；下课时间由色块跨几节 + 课表页可见。
  - **单节块（`height < slotH*1.6`）课名改横排**（`drawShortName`，7~11dp 自适应、不画教室）：竖排在这种 24dp 高的块里
    一列只能放一个字，3 个字的课名会变成「体…」。多节块仍按下面的竖排两列规则。
  - 表头日期格式 `M/d`（与课表页一致，不再 `M-d`）；节次列宽 44dp、外留白 8dp、表头 46dp（窄/矮时 38dp）。
- **4×4 周视图课程名 = 竖排、最多两列、整组居中（2026-10-24，用户明确要求）**：课程名**必须竖排**（一个字一行），一列排满才折到右边第二列（左列先填，右列承接剩余），**最多 `NAME_MAX_COLS=2` 列**，整组在色块里水平 + 垂直居中。**不要改成横排折行**——用户实测横排（`高等数/学B3` 那种）会把色块左右撑满，看起来被拉宽；竖排两列只占两个字宽，两侧自然留白。
  - 字号按块自适应（`fitNameSize`）：从 `NAME_MAX_SIZE_DP=12dp` 往下找第一个满足「列数≤2 且两列总宽 ≤ 块宽（扣 `NAME_PAD_H_DP` 2.5）且每列行数×`NAME_ROW_SPACING`(1.14) ≤ 可用高」的字号，下限 `NAME_MIN_SIZE_DP=7dp`；**不要退回全局统一字号**——4×4 里并行分栏的窄块只有半列宽，取全网格最小值会把整周的字一起压到下限。
  - 列距 `NAME_COL_GAP=0.30`（原 0.12 太近，「高等数学B3」会被读成一行行的「高学 / 等B / 数3」）。
  - 行距 1.14 不是 1.0：汉字字形高约 1.0em，基线以下还有 descent(≈0.22em)，行距太紧最后一行会压到底部的教室行。绘制基线用 `groupTop + row*rowH + size*0.78`。
  - `roomReserve`（底部教室行预留）必须 ≥ `min(12dp, 块高*0.32)`：教室字号约 7dp、基线距底 5.6dp，字形顶部实际到距底 ~12dp，只留 7dp 会让最后一行课程名和教室叠在一起。
  - 排不下的字用「…」占最后一格（不是直接截掉，否则看不出被截断）。改排版后可用 `.workbuddy/tmp/preview_week4x4.py` 离线出图核对几何（该脚本逐行对齐 `CanvasRenderer`）。
- **小部件预览图必须与真实渲染一致（2026-10-23）**：`drawable-nodpi/widget_schedule_today_preview.webp`（800×800，picker 的 previewImage）由 `.workbuddy/tmp/gen_widget_preview.py` 生成；改了 `TodayRenderer` 的几何、按钮个数、文案后必须重跑该脚本（`python gen_widget_preview.py <输出路径>`，依赖 Pillow），否则选择器里看到的和放置后不一致。149dp 宽度下底部胶囊放不下「第 4 周」，会退成 `widget_week_compact`（「第4周」）。
  4×4 的 `widget_schedule_preview.webp`（800×800，浅色主题）**已按新渲染重出（2026-10-27）**：做法不是手绘，而是临时加一个 `exported=true` 的 Activity，用样例课表调
  `ScheduleWidgetRenderer.render(this, snapshot, 350, 350)`（先 `Session.themeMode="light"`）把位图写进
  `getExternalFilesDir`，`adb pull` 回来缩放到 800×800 转 WebP 覆盖资源，**用完把临时 Activity 和 manifest 项删掉**。
  改了 `CanvasRenderer` 的几何/配色/字号后必须重出，否则选择器里还是旧样式。
- **2×2「今日课程」排课规则（2026-10-23，用户明确要求）**：
  - **上完即走**：今天已经下课（`PeriodClock.endMinute(end) <= 现在`）的课**不再出现在小部件里**，后面的课依次顶上来；不是「按当天课时从前到后截断」。翻到昨天/明天时不做时间过滤，只按节次顺序取前几节。
  - **最多 [MAX_TODAY_ROWS]=3 节**（`ScheduleWidgetRenderer.MAX_TODAY_ROWS`，用户说「总共能显示三节」，后面又提到「不多于四节」，按前者实现，改常量即可）。隐藏的课不画「+N」胶囊——2×2 没有多余高度，课时增加靠前面的课下课后自动补位。
  - **倒计时**：正在上的那节（`start <= now < end`）在**行右侧**显示「剩 N 分」（`widget_today_countdown`，向上取整、最少 1 分），其余行右侧显示教室。倒计时只按分钟跳，所以 `ScheduleWidgetUpdater.refreshTick()` 在**上课期间排链式 60s 单次闹钟**（`ACTION_TICK`）重绘；离下课不足 60s 就精确排在下课那一刻（那次重绘负责让这节课消失、下一节顶上来）。**没上课时排到下一节上课时刻，今天全上完/没放实例就取消闹钟**，不空转。
  - **闹钟必须用 `AlarmManager.ELAPSED_REALTIME`（非 WAKEUP）**：熄屏不唤醒设备，亮屏后补一次，因此**不需要 SCHEDULE_EXACT_ALARM 权限**；别改成 `setExact*`（会抛 SecurityException）或 `setRepeating`（会被批量延迟）。
  - **节次时间只有一个来源**：`schedule/PeriodClock.kt`（08:00-08:45 … 20:50-21:35）。小部件判断上课/下课、算倒计时都走它，禁止再硬编码第三份时间表。
  - **空态要区分**：今天本来有课但全上完了显示「今天的课已上完」（`widget_today_done`），不要复用「今天没有课程」。
  - 布局几何随 3 行改为 outerPad 9dp / header 24dp / headerGap 5dp / cardGap 4dp / footer 22dp（2×2 实测 149dp → 每行 24dp，单行排版）；改这些常量时必须同步 `drawNavButtons`、`layout/widget_schedule_week.xml` 与预览图/预览布局。
- 工作圈只重写协议不搬融云 SDK 代码（io.rongcloud.moment 为商业 SDK）。
- **头像一律用 `ui/AvatarView`（2026-10-26 用户定稿）**：头像**只显示本人照片，取不到就什么都不显示**。
  用户明确否掉了两种兜底：① 灰色/白色占位圆（深色主题里是一排白球）；② **姓名首字母彩色圆**
  （"怎么头像都变成个人名称首字母了"）。所以 `AvatarView.bind(name, url, altUrl)` 的行为是：
  照片成功→照片；主地址失败→试备用尺寸（`portrait_url` ↔ `portrait_big_url`）；都失败→**留空**。
  - 新增头像位必须用这个组件，别再写 `ImageView + coil.load + placeholder`；`bg_avatar_placeholder` 已删除。
  - 自己的头像不要等网络：`UserInfoCache.selfBrief` 会用 `Session.avatarUrl`（登录/资料页回填过就有）。
  - **地址一律走 `StaffBrief.bestPortrait`（大图优先、缩略图兜底）/ `altPortrait`（另一档尺寸，做 `altUrl`）**，不要直接读 `portrait_url`。实测 `POST /staffs/batch` 和 `GET /staffs/{id}` **两个接口都带 `portrait_big_url`**（`…:5080/HDPhoto/<md5>.png`），缩略图那档是 `…:5080/thumbnail/<md5>.png`，两档都是零填充到 128KB/256KB 的合法 PNG（IEND 之后全是 0，Android/coil 能正常解码）。四处已统一：设置页账号卡、个人资料页、身份码页、工作圈动态卡。
  - **`GET /staffs/{id}` 会返回「有名字、头像字段是空串」的记录**（2026-10-26 用设备会话实测 `某同学`：`portrait_url=""`、`portrait_big_url=""`，同一时刻 `POST /staffs/batch` 对这个人两档地址都有）。所以：`RceApi.staffInfo` 拿到单接口结果后如果 `bestPortrait` 为空，**必须再用 `staffsBatch(listOf(id))` 把地址补回来**，其余字段仍以完整版为准。以前只处理 `10001 NOT_PERMITTED` 异常、不处理「成功但空串」，结果资料页、工作圈列表、设置页账号卡一起变空白。
  - **`UserInfoCache` 写入不许降级**：`put()` 里如果旧记录有头像、新记录没头像，保留旧的两档地址（只更新其它字段）；`resolve()` 对「缓存里有记录但没头像」的 id 允许补一次（用 `retried` 集合去重，否则列表每次刷新都为同一个没照片的人重打网络）。否则一次污染＝该用户整个进程生命周期都空白。
  - 设置页账号卡（`SettingsFragment.bindAvatar`）地址取 `Session.avatarUrl` / `known.bestPortrait`，缺了就 `UserInfoCache.resolve` 补一次（**不要再单独查 `/staffs/{id}`**——那个接口反而可能给空串）；`Session.avatarFetchedAt` 在请求**发出前**就写（失败也记），否则每次进设置都会重发请求。**单人接口失败时不许把已有的大图地址降级成缩略图。**
  - 取不到会在诊断日志留记录（`[Avatar]`，每次启动最多 3 条，含"无头像地址"），用来区分「没有地址」「网络到不了」「解码失败」——不要改成静默失败。
- **个人主页是「资料页 + 个人动态」两级页面（2026-10-25，用户选定方案 B）**：点头像/昵称 → `UserProfileActivity`（资料卡 + 「个人动态」行），再点进 `MyMomentsActivity`（复用「我的动态」页，传 `EXTRA_USER_ID` 即看别人）。**不要合并成单页**，也**不要把「我的动态」入口搬进资料页**。
  - **掩码矩阵（照抄官方 `StaffDetailFragment:130-205`，不得放宽）**：查看者是学生时——目标是学生 → 显示「学号」行；目标是教职工 → **整行隐藏**；`telFlag != 0` → 手机号 `********`；`mailFlag != 0` → 邮箱 `********` 且不可点。教职工查看者一律明文。
  - **权限位取不到时按最严处理**（手机号/邮箱都打码），不要假设公开。
  - **学号/工号标题动态变**：目标 `userWorkFlag == 1` → 「工号」，否则「学号」；学生账号的 `duty_name` 常等于学号/纯数字，**不能当职务渲染**。
  - **学号一律用 `StaffBrief.studentNo`，不要用 `staff_no`**：`staffs/batch` 对部分学生返回的是完整邮箱（`<学号>@stu.nchu.edu.cn`），身份码页的条形码也会跟着编错。
  - **院系不能直接取 `depart_name`**：学生对它是班级代码（`<班级代码>`）。顺序是 `org` 首段 → `orgs_info[0].path` 的学院节点 → `depart_name`（且必须不是纯编码）→ `extra`；专业单独取 `userOrgencode`。
  - 空态要分开：从没发过（`moments_user_empty`）vs 对方设置不可见（`20009` → `moments_user_no_auth`），不要都写成「暂无动态」。
  - 调研与字段来源见 `docs/moments-user-profile-research.md`。
  - **好友关系拆两处（2026-11-13 用户要求）**：加好友 / 同意申请 / 等待对方同意 → `cardFriend` 那张卡的行；**已是好友 → 「删除好友」→ 页面最下面的 `btnDeleteFriend`**，与「退出登录」同一版式（`Widget.Material3.Button.OutlinedButton` + `colorError` 描边/文字/图标 `ic_person_remove`）。好友态时 `cardFriend` 整卡隐藏，判定仍只在 `bindFriendRow` 一处。两颗底部按钮不会同屏（退出登录只在 `isSelf`、删除只在看别人），别为了「合并」把它们塞进同一个 when。
  - 🔴 **加好友验证语的默认值是「我是〈我自己的名字〉」**（2026-11-15 用户实测报错）：那一页作用域里的
    `name` 是「正在查看的那个人」，早先图省事写成 `showInviteDialog(name)`，验证语就被填成
    「我是〈对方名字〉」—— 发给对方的一句话里把自己写成了对方。自己的名字走 `selfName()`
    （`UserInfoCache` → `Session.name` → 学号）。官方也是取自己的 StaffInfo
    （`InviteFriendActivity`：`format(rce_i_am, CacheTask…getMyStaffInfo().getName())`）。
- **文档与注释禁用真实个人信息（2026-10-29）**：学号 / 工号 / 姓名 / 手机号 / 借书证号一律写成 `<学号>`、`<班级代码>`、`某同学` 这类占位符。代码注释随源码公开、会被搜索引擎索引（`AGENTS.md` 与 `docs/` 2026-10-29 已移出公开仓，但同为本机文档、仍要遵守），真机实测只写「实测某个学生账号」，**不要贴真实值**（哪怕只是注释）。
- **工作圈删除只走 `MomentActions`（2026-10-28）**：动态删除是 `DELETE /moments/api/feed/{feed_id}`，成功码仍是 **20000**（`MomentsApi.deleteFeed`）。**五个动态页面**（时间线 `MomentsFragment` / 我的动态 `MyMomentsActivity` / 详情 / 搜索 / 筛选结果）一律调 `MomentActions.askDeletePost` / `askDeleteComment`，**禁止各写一份**——复制两份迟早出现「详情页能删、搜索页点了没反应」。
  - 判据：动态 `feed.user_id == Session.userId` 才露「删除动态」（卡片右下角蓝字 + 长按整张卡片，两个入口都进同一个确认框）；评论 `comment.user_id == Session.userId` 且 **`comment_id` 非空**（服务端没回 id 就删不了，界面上直接藏掉而不是点了报错）。
  - 别人的内容**根本不显示删除键**，不要「先显示再让服务端回 403」——服务端本来就只允许删自己的。
  - 删成功后**本地摘除那一项**（`MomentAdapter.remove(feedId)` / 从 `MomentItem.comments` 移除后 `notifyItemChanged`），不要整页重拉：重拉会把用户滚到的位置弹回顶部，还可能因为缓存把刚删的动态又刷出来。
- **工作圈评论整行可点（2026-10-23）**：禁止把所有评论拼进一个 TextView 用 `ClickableSpan` 做回复（旧实现只有人名能点，点正文毫无反应）。现在每条评论独占一行 `layout/item_moment_comment.xml`，动态挂到 `item_moment.xml` 的 `llComments`；整行（含行末空白）点击 = 回复该评论作者（`onReply(item, comment.user_id)`），多行复用子 View 避免重复 inflate。注意：行设了 `clickable` 会吞掉触摸流，**长按删除必须挂在同一行**（`onCommentsLongPress`），否则父容器收不到长按。
- **评论输入只走 `MomentCommentSheet`（2026-11-04）**：五个动态页面（时间线 / 我的动态 / 详情 / 搜索 / 过滤结果）的「评论 / 回复」一律 `MomentCommentSheet.show(...)`，**禁止再各写一份 `EditText + MaterialAlertDialogBuilder`** —— 旧实现三份复制粘贴，连「成功后回刷单条动态拿 comment_id」都各写一遍，改一处必漏两处。
  - 版式照官方蓝航的评论弹层（2026-11-04 用户指定，见 `sheet_moment_comment.xml`）：**居中标题 + 蓝色描边圆角输入框（`OutlinedBox`、`boxStrokeColor=?attr/colorPrimary`、1~4 行）+ 两个等宽胶囊按钮**（取消 tonal / 发送实心）。弹层**只占键盘上方那一块**，不要做成铺满屏的编辑页，也不要左侧标题 + 右边按钮那套对话框版式。
  - 空白时「发送」禁用、发送中只锁「发送」按钮（`sending` 标志 + 按钮置灰）、失败保留弹层与已输入内容。
    🔴 **发送中不要把 `etComment.isEnabled` 置 false**：输入框一旦失焦，键盘会跟着收起，弹层高度当场跳一下；防连点靠 `sending` 标志与按钮禁用就够了。
  - 🔴 **IME 要自己补，且要减掉导航栏**：MDC 的 `Widget.Material3.BottomSheet` 只处理导航栏 inset（`paddingBottomSystemWindowInsets=true`），键盘弹起不会把内容顶上去。做法是**给内容根加底部 padding `max(0, ime - navigationBars)`**——弹层贴窗口底边，内容根长高同样多就把内容顶到键盘上方，弹层自身仍只有内容高度；直接加 `ime` 会在有导航栏的设备上多空一截。
    - 🔴 **监听必须挂在 `dialog.window.decorView` 上，不能挂在内容根**：弹层内部的 `CoordinatorLayout` 是 `fitsSystemWindows` 的，挂在内容根上有机会一层都收不到（收不到＝键盘盖住按钮），而且不报错、只能靠肉眼发现。`setOnShowListener` 里再 `requestApplyInsets(decor)` 补一次派发。
    - 不要用 `translationY` 做这个偏移：MDC 的 `InsetsAnimationCallback.onEnd` 会把弹层的 `translationY` 复位成 0，键盘收起的瞬间弹层会自己跳回去。
  - 成功后先更新 `MomentItem`（服务端 comment_id 是长按删除的唯一依据）再回调宿主 `notifyItemChanged`；宿主不要自己再写发送逻辑。
- **暗色适配（2026-10-21）**：新写 UI 的文字/卡片底/分隔线一律用 `?attr/color*`（XML）或 `getThemeColor(ctx, MaterialR.attr.color*)`（代码），**禁止硬编码黑字 hex**（如 #1D1B20/#49454F）与固定浅底（如 #FEF7FF）；课表网格与周视图已全部改主题属性；课程块 2026-10-25 起走 M3 tonal（`ScheduleStyle.courseTone`），不再用高饱和底 + 白字。
- **语言切换走 LocaleHelper + recreate()，禁止用系统 per-app locale（2026-10-24 重写）**：`util/LocaleHelper.wrap(base)` 用 `createConfigurationContext` 包住 Activity/小部件的 base context，切换时 `AppLanguage.apply(mode)`（存 `Session.language` + `LocaleHelper.prime`）+ `requireActivity().recreate()`。**不要用 `AppCompatDelegate.setApplicationLocales`**——它走系统 relaunch，切换过程有约 0.4s 纯黑帧（实测 Android 15），且 `configChanges="locale|layoutDirection"` 拦截也不行（设置页文字不刷新、切 tab 假死，已回滚）。口径对照 E:\app_start 的 `util/LocaleHelper`。接入点：每个 Activity 的 `attachBaseContext`（Login/Main/OaWebView/ImagePreview/ScheduleBackground/MyMoments/IdCard/Publish，**共 8 个，新增一个就得补一个**）、`App.onCreate` prime 一次（顺带清掉旧版写进系统的 per-app locale）、小部件文案在 `ScheduleWidgetRenderer.render/renderToday/footerLabel` 与 `ScheduleWidgetUpdater` 的 contentDescription、`ScheduleWidgetData` 的兜底课名处 wrap。**新增 Activity 必须自己加 `attachBaseContext`，新增小部件/通知文案必须用 `LocaleHelper.wrap(context)`**，否则语言不跟随。
  漏包的后果很隐蔽：这套方案是「各入口自己包」，漏掉不报错、不崩溃、日志无痕，只有**系统语言 ≠ App 内语言**时才暴露——表现为该页面单独用了系统语言（2026-10-25 `PublishMomentActivity` 就是这样：系统英文、App 中文时，发表页整页英文）。所以新增页面后跑 `python tools/check_locale_wrap.py`（扫描含 Activity 继承或 `setContentView` 的文件，缺 `LocaleHelper.wrap` 即退出码 1）。
- `res/values/colors.xml` **禁止整体覆盖**（曾误删 primary/primary_dark/gray 导致构建失败）。
- 图标用官方 Material Symbols（如 `drawable/ic_calendar.xml` = Material Symbols Rounded `calendar_month` 原版路径 + `translateY=960` 转换），配 `?attr/colorPrimary` 着色。
- 课表数据只存本机（filesDir 缓存 + SP），不外传；密码仅在登录时 RSA 加密上送。
- **每次功能实现完必须安装（2026-10-23）**：任何功能（新特性/修改）实现完成后，流程固定为「构建 → adb 安装到设备（上文 push + `pm install -r`）→ 非界面测试（启动/崩溃/logcat/构建校验）→ 交付」，**不允许只构建不安装就交付**；滑动、点击、截图等表面测试由用户完成，结果由用户反馈。
- **临时文件只进 `.workbuddy/tmp/`（2026-10-24，用户明确要求）**：截图、抓包 dump、会话快照、日志、一次性脚本一律放 `.workbuddy/tmp/{screenshots,dumps}/`，**仓库根目录保持干净**（根目录只留 `AGENTS.md` / `README.md` / `LICENSE` / `build.gradle.kts` / `settings.gradle.kts` / `gradle.properties` / `local.properties` / `.gitignore` 与 `app/`、`.workbuddy/memory/`、`decompiled/`、`tools/`、`_pocketdiary/`、`_backdrop/` 等目录）。清理时只删 `.workbuddy/tmp`，不得连带删除 `.workbuddy/memory` 或其他项目数据。细则见第 4 节「临时文件与调试产物」。
- **删功能、改版 UI 之后必须跑死代码守卫（2026-10-31）**：`python tools/check_dead_code.py`。它查三类东西：未引用的 res 文件（drawable/layout/menu/xml/anim/mipmap，按 `R.x.n` / `@x/n` / ViewBinding 类名三种方式匹配）、未引用的 strings 条目（**会把 engine 模块一起统计**，只看 app 会误报整片引擎文案）、只声明未调用的 `fun`（已排除 import 行，否则「只有 import 在用」会被当成有引用）。同日审计就靠它翻出 10 条废弃文案 + 1 个死函数。
- **新增/删除引用后跑未使用 import 守卫**：`python tools/check_unused_imports.py`。Kotlin **不会**对未使用 import 告警（只有 IDE 提示）；它排除 `getValue/setValue` 这类委托属性必需的 import，别把这两个当死 import 删掉。
- **「一行小函数」必须共用一份**（2026-10-31 收编）：`toast()` 曾在 21 个页面各写一份、还分三种实现（SHORT / LONG / 吃 resId）；`dp()` 8 处；时间格式化 5 处。现在统一到 `core/ToastExt.kt`（`Context.toast` / `Fragment.toast`，调用点不用改）、`core/TimeText.kt`（`clock` / `dayLabel`）。小时片段的 `SimpleDateFormat` 再出现就是回退。
- **改任何 `res/values*/strings.xml` 后必须跑文案守卫（2026-10-25）**：`python tools/check_strings.py`（纯标准库，无依赖）。它校验两个语言目录的键集双向一致、格式化占位符数量/类型一致、`<plurals>` 的 quantity 不越界、数组条目数一致、`R.string.x` 与 `@string/x` 不悬空。**Android 缺翻译键是静默回退默认语言**——不报错、不崩溃，只在界面上出现中英混杂，靠人工 review 一定漏。脚本退出码非 0 即视为未完成。
- **界面文案一律走资源，且错误文案不在抛出点解析（2026-10-25）**：非 UI 层（`net/`、仓库、上传器）只能抛 `core.ApiException(code, TextRef)`，**禁止 `getString`**；UI 层用 `Throwable.userMessage(context, 操作名资源)`（`core/Errors.kt`）或 `ApiException.text.resolve(context)`。原始异常文本只进 `diagnostics.log`，不要往 toast 里喷堆栈。`catch (e: Exception)` 开头必须 `if (e.isCancellation) return@launch`，否则切 Tab/退出页面时协程取消会误报失败。
- **界面规范统一 Material Design 3（2026-10-25 收敛，用户明确要求）**：
  - **主题**：`Theme.Material3.DayNight.NoActionBar`（MDC 1.12.0）。**不启用 dynamic color** —— 校方蓝 `@color/primary`(#084168) 固定，不跟壁纸取色。新页面直接继承 `Theme.LanhangLite`，不要另立主题。
  - **中性色阶显式定义（2026-10-25 追加）**：`colors.xml` 里的 `surface` / `surface_container_lowest…highest` / `on_surface` / `on_surface_variant` / `outline` / `outline_variant` 是**由品牌蓝推导的冷灰**，`values-night/colors.xml` 给深色版本，主题里统一映射成 `colorSurface*` 等属性。**不要依赖 Material3 库默认的中性色**（`#FFFBFE`/`#E6E0E9` 是紫灰，与校方蓝同屏会发脏）；也不要绕过属性直接引 `@color/surface_*`。
  - **尺寸 token 唯一来源 `res/values/dimens.xml`**：字号 `@dimen/text_*`（M3 type scale，最小 11sp）、圆角 `@dimen/corner_*`（4/8/12/16/28/full）、间距 `@dimen/space_*`（4dp 网格）、卡片/列表 `@dimen/card_padding`(16dp) / `card_gap`(12dp) / `list_item_height_two_line`(72dp) / `list_icon_gap`(16dp)。**布局里禁止直写 `textSize="14sp"` / `cardCornerRadius="16dp"` / 非 4 倍数的 margin-padding**。
    - **固定高度的格子必须按内容自适应（2026-10-25 真机踩坑）**：文字是 sp、随系统字号缩放，dp 写死的高度在用户开大字号时会把最后一行裁掉。课表时间列原固定 56dp 行高，实测设备 fontScale≈1.15 时「节次号+两行起止时间」需要 ~60dp，每行最后那条时间（08:45、09:40…）被分割线切掉一半。修法：`ScheduleFragment.timeRowHeight()` 用同样排版造一个探针 cell `measure()` 出内容高，取 `max(56dp, 内容高+6dp)`；这类多行小字容器一律关掉 `includeFontPadding`（默认字体留白按行叠加，三行就能吃掉 8dp）。同理，窄列里的字号不能用固定 sp 硬扛，用 `TextViewCompat.setAutoSizeTextTypeUniformWithConfiguration` 自适应下限（课名 9~11sp、教室 8~11sp）。
  - **字重**：用 `android:textAppearance="@style/TextAppearance.Lanhang.*"`（`HeadlineSmall`/`TitleMedium`/`BodyLarge`/`BodyMedium`/`BodySmall`/`LabelLarge`，继承官方 M3 字阶，只覆写 textSize）。**禁止裸写 `android:textStyle="bold"`** —— 那是合成加粗，M3 的强调字重是 medium，由 textAppearance 自带。
  - **顶栏**：统一 `style="@style/Widget.Lanhang.Toolbar"`（继承官方 `Widget.Material3.Toolbar.Surface` → surface 底 + onSurface 前景 + 无阴影 + TitleLarge 22sp），高度 `@dimen/top_app_bar_height`(64dp，不含状态栏，inset 由各 Activity 的 `OnApplyWindowInsetsListener` 补)。**禁止再写 `android:background="?attr/colorPrimary"` 做主色顶栏**（2026-10-25 前的 M2 风格，已全部改掉）。
  - 🔴 **顶栏高度必须是 `layout_height="wrap_content"` + `android:minHeight="@dimen/top_app_bar_height"`，不能写 `?attr/actionBarSize`**（2026-10-30 踩过）：insets 监听补的 `paddingTop = 状态栏高度` 在**固定高度内部**占位，状态栏一扣（24–32dp）就只剩二十来像素 —— `activity_blocked_users.xml` 就这么写的，用户看到的是「顶栏完全显示不出来」，标题和返回键都被压没了。检查：`grep -rn 'actionBarSize' app/src/main/res/layout/` 应为空。
  - 🔴 **顶栏菜单必须用 `app:menu="@menu/..."` 挂在布局上，`override onCreateOptionsMenu` 在 NoActionBar 主题下根本不会被调用**（2026-10-30 踩过）：`Base.Theme.LanhangLite` 的 parent 是 `Theme.Material3.DayNight.NoActionBar`，没有 ActionBar 就没有菜单宿主 —— 代码写了 `onCreateOptionsMenu`/`onOptionsItemSelected` 也不会报错、不会崩，只是**右上角什么都没有**。正确做法两选一：① 布局里 `app:menu` + `toolbar.setOnMenuItemClickListener`（诊断页、图书馆座位页这么写）；② `setSupportActionBar(toolbar)` 后再 override。图标再 `mutate().setTint(colorOnSurface)` 一次，与 MainActivity 一致。
    已知存量问题：`MomentMessagesActivity`（互动消息「全部已读」）是 ① 的反例 —— override 了 `onCreateOptionsMenu` 但布局没挂 menu，按钮一直没显示，修的时候按上面改。
  - **每个 Activity 都必须自己补系统栏 inset（2026-10-26 踩过）**：`targetSdk 35` 在 Android 15+ 强制 edge-to-edge，漏写监听时标题会直接压在状态栏下面（`CampusNetActivity` / `OaHallActivity` 就漏了，用户截图反馈「贴太顶」）。标准写法照 `UserProfileActivity`：监听挂在 `binding.root`，`toolbar` 只补 `paddingTop = bars.top`（底部置 0，避免和 height 叠加），滚动容器补 `paddingBottom = 基准值 + bars.bottom`，**基准值必须在监听外先取**（insets 会多次回调，读当前值是累加）。新增页面先对照 `grep -rln setContentView` 与 `grep -rln setOnApplyWindowInsetsListener` 两份清单，差集必须为空。
  - **主题拆成 Base + 明暗两态**：`Base.Theme.LanhangLite`（`values/themes.xml`）持有全部条目，`Theme.LanhangLite` 只在 `values-night/themes.xml` 里覆写 `windowLightStatusBar=false`。改主题只改 Base，**不要再把整份 style 复制到 values-night**（复制版不会与 values 合并，历史上已漏同步过一次）。
  - **点分样式名必须显式写 `parent`**：AAPT 对 `A.B.C` 会隐式推断父样式 `A.B`，找不到就让整包资源链接失败（报 `resource style/Widget not found`）。`Widget.Lanhang.*` / `TextAppearance.Lanhang.*` / `Base.Theme.*` 全部遵守。
  - **卡片（2026-10-25 二次收敛）**：需要卡片容器的页面一律 `style="@style/Widget.Lanhang.Card"`，它继承官方 `Widget.Material3.CardView.Filled`（容器 `?attr/colorSurfaceContainerHighest` + 12dp 圆角 + 0 海拔 + 0 描边），**布局里不要再逐个写 `cardBackgroundColor` / `cardCornerRadius` / `cardElevation`**。卡片内容内边距 `@dimen/card_padding`。卡片内的嵌套容器可用 `Widget.Lanhang.Card.Nested` 或 `bg_moment_interact.xml`（`colorSurfaceContainerLow` + 12dp）。工作圈帖子使用连续时间线行，不套卡片容器。要整体换卡型只改 `Widget.Lanhang.Card` 的 parent（Elevated / Outlined）。
  - **2026-10-26 补充：大圆角卡**。设置目录页 / 关于页使用 `Widget.Lanhang.Card.Large`（24dp，`corner_card_large`），仍然**不允许在布局里散写 `cardCornerRadius`**。成绩页仍是 12dp 的 `Widget.Lanhang.Card`。
  - **列表项（设置页 / 成绩卡 / 工作圈时间线行）**：`minHeight=@dimen/list_item_height_two_line`(72dp)、内边距按布局与内容层级设置、主文案 `BodyLarge` + `colorOnSurface`、副文案 `BodyMedium` + `colorOnSurfaceVariant`、分割线 `@dimen/divider_thickness` + `colorOutlineVariant`。**分割线缩进保持一致**。
  - **筛选器**：学期/星期这类单选筛选用官方 `Widget.Material3.Chip.Filter`（封装在 `Widget.Lanhang.Chip.Filter` + `layout/item_term_chip.xml`），**禁止再用 `GradientDrawable` 在代码里手画胶囊**（旧实现在 `GradesFragment.renderTerms`，硬编码 13sp 且选中态靠手改 stroke）。M3 filter chip 自带选中容器色、描边、涟漪和 48dp 触摸区。
  - **对话框**：一律 `MaterialAlertDialogBuilder`，**不要再用 `android.app.Dialog` + 自定义圆角背景**（课程详情已于 2026-10-25 改造，课程色改用内容顶部 4dp 色条）。M3 的 `customPanel` 不带内边距，自定义内容的 padding 要自己给（见 `dialog_course_detail.xml`）。
  - **颜色取值**：XML 用 `?attr/color*`，代码用 `MaterialColors.getColor(view, com.google.android.material.R.attr.colorXxx)`。**禁止硬编码 hex**（例外：课程块彩色底白字、身份码卡片、小部件位图/预览、图片预览黑底、成绩分数档位色）。
  - **不受 token 约束的自绘区**：`widget_*.xml` 与 `view_schedule_preview.xml`（与 `ScheduleWidgetRenderer` 的 Canvas 渲染逐像素对齐，改字号/圆角会让选择器预览与放置后不一致）、`activity_id_card.xml`（设计稿式卡片，需截图出示）、Compose 液态玻璃底栏（用户明确要求不在收敛范围）。
  - **动效统一 Material Design 3 Motion（2026-10-25 收敛，用户明确要求）**：
    - **时长 token 唯一来源 `res/values/motion.xml`**：`motion_short1…short4`(50/100/150/200) / `motion_medium1…2`(250/300) / `motion_fade_through_out`(90) / `motion_fade_through_in`(210)。代码里读 `Motion.duration(context, R.integer.motion_*)`，**禁止裸写 `duration = 220` / `.setDuration(300)` / `tween(300)`**（散写是「改一处不同步其它处」的根因）。
    - **缓动 token 唯一来源 `res/interpolator/m3_*.xml`**：`m3_emphasized_decelerate`(0.05,0.7,0.1,1 进入屏幕) / `m3_emphasized_accelerate`(0.3,0,0.8,0.15 退出屏幕) / `m3_standard`(0.2,0,0,1 工具型)。代码统一走 `ui/Motion.kt`（`emphasizedDecelerate/emphasizedAccelerate/standard`），**禁止 `DecelerateInterpolator` / `OvershootInterpolator` / `BounceInterpolator` 等 Framework 遗留曲线**（不在 M3 easing 集）。
    - **转场选型**：同级目的地切换（Tab 切换、周次翻页、周/网格视图切换）用 **fade through**（出 90ms emphasizedAccelerate → 重建 → 入 210ms emphasizedDecelerate，封装在 `Motion.fadeThrough` / `Motion.fadeIn`）；有空间关系的导航才用 shared axis；缩略图变全屏用 container transform。
    - **官方组件内置动效不许绕过**：`CircularProgressIndicator` 用 `show()/hide()`（自带 fade+scale），**不要直改 `visibility`**；BottomSheet/Dialog/ripple/SwipeRefresh 已由 MDC 默认值保证合规，不要覆写。
    - **图片加载禁止 `crossfade(false)`**：换课表背景 / 缩略图硬替换会闪，一律 `crossfade(true)`。
    - **按下反馈主体是 state layer，不是缩放**：FAB 之类允许轻微缩放，但幅度 ≤0.96 且必须临界阻尼（`spring(dampingRatio = 1f)`），**不得做欠阻尼回弹**。
    - **落地位置约束**：Tab 切换的过渡必须挂在 `commitNow()` **之后**对目标页根视图播 View 动画（`FragmentTransaction.setTransition` 在 commitNow 下不播放，且会打乱液态玻璃底栏的当帧采样，见 `MainActivity.switchTab` 注释）。
    - **豁免区**：`ui/navigation/LiquidGlassBottomBar.kt`、`ui/navigation/liquid/**`、`moments/LiquidGlassFab.kt` 的玻璃参数（spring/EaseOut 与 token 体系不是同一维度），以及 `ui/Motion.kt` 本身。**改完动画一律跑 `python tools/check_motion.py`**（退出码非 0 = 未完成）。

---

## 6. 已知债务（影响后续决策，完成即移出本表）

- **Compose 落在 9 个文件，不是 2 个**：第 5 节写「仅限液态玻璃底栏与 FAB」，实际还包括 `ui/navigation/ViewBackdrop.kt`、`ui/navigation/liquid/` 3 个实现文件（`DampedDragAnimation` / `InteractiveHighlight` / `DragGestureInspector`，`DockTouchState` 无 compose 依赖不计）+ `ui/LanhangTheme.kt` + `MainActivity.kt:90`、`MomentsFragment.kt:140` 两处 `setContent`（宿主不可避免）。语义仍是「只用于这两个控件」，但数量表述需按实际维护。2026-11-12 复核过全量 `^import androidx.compose` 清单。
- **零自动化测试**：无 `src/test`、无 `androidTest`。`isWeekValid`、`mergeCourses`、`ScheduleExporter.buildIcs`、`PeriodClock` 都是纯函数，是可测的；但加 `testImplementation(junit)` 属新增依赖，**需用户批准后才能加**（在此之前用 `tools/check_strings.py` 这类零依赖脚本兜底）。
- **23 个 `object` 单例 + `init(context)`**：`GradesRepository` / `ScheduleRepository` 等无法在测试里替换依赖。改造方向是「构造参数注入 + 默认参数」，**不引入 DI 框架**（撞第 5 节红线）。
- **页面态仍有两套写法（2026-10-25）**：`core/LoadState` 目前只用在 `GradesFragment`（Loading/Ready/Failed 三态 + `renderScores` 单点渲染）。`MomentsFragment`（分页）与 `ScheduleFragment`（缓存优先，故意先渲染缓存）仍是各自的 `tvEmpty` + 布尔量，未强行套用——等有测试兜底再改，避免为统一而统一。失败/空态渲染已统一走 `ui/UiStates.kt`（`showFailure` / `showEmpty`），新页面请直接用。
- **`net/` 与仓库层已不再 `getString`（2026-10-25 完成）**：文案统一为 `core/TextRef`（`Res`/`Raw`/`Joined`），在 UI 层首次接触 Context 时才 resolve；`ApiException` 携带 `TextRef`，`message` 只作日志标签（`ApiException(code): #资源id`）。**新增代码禁止在抛出点 getString**。
- **仓库层仍持有 `AppContext`（部分）**：`ScheduleRepository` / `GradesRepository` 还通过 `AppContext.instance` 取 `Session.deviceId(...)`（握手需要 Context）。文案依赖已消除，Context 依赖待改成构造注入。
- **顶栏不随滚动变色（2026-10-25）**：M3 small top app bar 的 surface 底与页面背景同色，规范上滚动时应切成 `colorSurfaceContainer`。当前 `activity_main.xml` 是 ConstraintLayout 里直放 `MaterialToolbar` + `FragmentContainerView`，没接 `AppBarLayout`，所以顶栏恒为 surface。要补齐得重构成 `CoordinatorLayout + AppBarLayout + scrollFlags`，牵动 5 个页面的根布局，暂不做。
- **间距 token 尚未全面引用（2026-10-25）**：`dimens.xml` 已定义 `space_*`，但布局里的 `16dp`/`12dp`/`8dp` 大多仍是直写值（值本身已对齐 4dp 网格，只是没走 token）。非 4 倍数的遗留值已全部归整，视觉一致性已达成；token 化留给后续批量重构，别为新页面继续直写非 token 值。

