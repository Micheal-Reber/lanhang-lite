# 把蓝航Lite 做成 Windows 桌面应用

> **2026-12-07 更新（已推翻第 2 节的推荐）**：用户明确要求「UI 与 Windows 设计完全对齐」。
> Compose Desktop 做不到字面意义的对齐（字体渲染走 Skia、滚动条/右键菜单/系统对话框都要自绘），
> 所以框架改判为 **WinUI 3（C#/.NET 8）**，代价是 `engine` 要重写成 C#（约 2～3 周）。
> 好消息：这次验证工程 `_desktop-spike` 跑出来的 JVM 版可以当**参照实现**，用它录 fixture 给 C# 端对测。
> 新的界面判据见 `docs/windows-ui-spec.md`；工程已建在 `desktop/`。
> 第 1 节的实测结论（engine 可移植、协议层可复用）对 C# 重写同样有效 —— 它证明了协议在桌面环境下走得通，
> 只是加速换成 `HttpClient` 而已。

> 调研时间 2026-12-07。范围：只读盘点 `app/` + `engine/`，另加一个一次性验证工程 `_desktop-spike/`（已 gitignore，可随时删）。
> **没有改动任何 Android 端代码**，Android 构建不受影响。

**结论先行：**

1. **这次不用重写网络层。** 我把 `engine/` 的 3,881 行源码原样编进 JVM，配 8 个 `android.*` 替身类（约 300 行）就编译通过，并且**真的打到了学校服务器**：`GET /api/configuration/all` 返回 `HTTP 200`、`code:10000`、4942 字节真实配置。TLS、DNS、Cookie（含 `RCESESSIONID` 的 `path=/api`）、Gson 解析全部正常。这与 iOS 那次完全不同 —— 那次 OkHttp/Gson 要换成 Ktor/serialization，这次**一行都不用换**。
2. **推荐 Compose Multiplatform Desktop（Kotlin/JVM）**，UI 重写、业务层零改动。和 iOS 那次"纯 SwiftUI"的结论相反：可原样搬的代码从 8%（约 3.0k 行）涨到 19%（约 6.9k 行），而**真正决定工期的是协议层 —— 那 6,395 行网络与模型代码 100% 复用，iOS 是 0%**。少掉的正是最贵的那部分：重新验证登录、握手、Cookie、Srun。
3. **Windows 版不该是"手机 App 摆到大屏上"。** 真正有价值的形态是：**托盘常驻 + 桌面悬浮课表 + 课前 Toast**，外加一个 PC 上的刚需 —— **校园网一键认证**（每次开机都要开浏览器登录一次，这个痛点手机上根本不存在）。
4. 工期 **6～7 人周**（课表 + 提醒 + 悬浮窗 + 成绩 + 校园网 + 打包），比 iOS 的 9～12 周短。工作圈另算 2～3 周，IM 建议直接放弃（融云没有桌面端 SDK）。
5. 有 **6 件事和 Windows 犯冲**，包括 Win11 桌面小组件（JVM 做不了，用悬浮窗替代）和未打包应用的 Toast 必须注册 AUMID（否则静默失败）。见 §6。
6. 分发走 `jpackage` 出 MSI + winget 上架，**不需要备案、不需要审核** —— 这一点比 iOS 轻松太多。

---

## 1. 实测：engine 在 JVM 上真的跑起来了

### 1.1 做了什么

`_desktop-spike/` 里是一个独立的最小工程：把 `../engine/src/main/java` 直接加进源码集，再补一层 `android.*` 的替身实现。**engine 源码一个字符都没改。**

| 需要替身的 Android API | 出现次数 | 替身实现 | 真实性 |
|---|---|---|---|
| `android.content.Context` | 12 文件 | 目录 + 文件式 SharedPreferences | 等价 |
| `android.content.SharedPreferences` | 3 | Properties 文件（带类型前缀） | 等价 |
| `android.util.Base64` | 4 文件 | `java.util.Base64`（处理 URL_SAFE/NO_PADDING） | 等价 |
| `android.util.Log` | 4 文件 | println | 等价 |
| `android.os.Build` | 2 文件 | 常量（设备指纹） | 需替换 |
| `android.provider.Settings.Secure` | 1 | 一次生成、落盘复用的 UUID | 等价（更好的做法） |
| `android.net.ConnectivityManager` 等 | 2 文件 | 返回 null，逼 `SrunApi` 走纯 JVM 的 `interfaceIpv4()` | 需重写（见 §4.3） |
| `android.security.keystore.*` | 1 文件 | 编译占位 | **需换成 DPAPI** |
| `com.lanhang.lite.engine.R`（29 个 string id） | 2 文件 | 稳定编号占位 | 需接文案表 |

### 1.2 实测输出

```
== 蓝航Lite 桌面端可行性验证 ==
[1] ApiClient 初始化成功 base=https://nginx-1.app.nchu.edu.cn
[2] 设备号=a79e0bb153584e62（桌面替身，生产要换成本机持久化 UUID）
[3] HTTP 200，4942 字节
    前 200 字符：{ "code" : 10000, "result" : { "features" : { "qrcode" : ...
    → 网络层可用：TLS / DNS / Cookie / JSON 全部打通
```

编译产物 160 个 class，唯一告警是 `CookieJar.saveFromResponse` 的参数名不一致（Android 的接口声明叫 `cookies`），无实际影响。

### 1.3 这意味着什么

- **协议知识不用重学一遍。** 登录 RSA 加密、Cookie 的 path 语义、miniapp 握手与 JWT 刷新、空 body 判会话失效、Srun 的 `学号+身份域`、图书馆座位的 `AppClient/uid/auth`、融云圈的 `user_id` —— 这些全在 engine 里，桌面端直接继承。iOS 那次的最大风险（双端协议漂移）在这里**根本不存在**。
- **`app/` 里那 3,000 行纯规则也能直接搬。** `ScheduleWeek`（周次解析 + `coerceIn`）、`PeriodClock`（12 节时刻表）、`DayCourses`（单双周过滤 + 冲突）、`LocalCourse`、`CourseItem`——它们零 Android 依赖，加进 `core` 就能用。
- **但 shim 只能用来验证，不能当成品。** 它靠"劫持 `android.*` 包名"跑起来的，engine 以后只要多用一个新的 Context 能力（`startActivity`、`getColor`）就会崩，而且崩得很隐蔽。长期方案见 §7：把 20 处引用抽成 6 个方法的 `Platform` 接口。

---

## 2. 三条路线

| | A. Compose Desktop（Kotlin/JVM） | B. WinUI 3（C#/.NET） | C. Tauri / Electron |
|---|---|---|---|
| 复用 engine | **0 改动**（实测） | 全重写 3.9k 行 → 2 周 + 协议漂移风险 | 全重写（Rust/Node 代理） |
| 复用纯规则 | 3k 行照搬 | 3k 行重写 | 重写 |
| 界面语言 | Kotlin（你熟） | 新增 C#/XAML | TS/HTML（你熟 WebView 那套） |
| 观感 | Material → 需自绘 Fluent（Mica/Acrylic 可做） | **最原生**（Mica、Fluent 控件、系统 Toast 一等公民） | 网页观感 |
| 体积 | 45～60 MB（自带裁剪 JRE） | 10～25 MB | Tauri 8～15 MB / Electron 90 MB+ |
| 冷启动 | 1～2 s（JVM） | <0.5 s | Tauri 快 / Electron 1～3 s |
| Win11 小组件 | ❌ | ✅（MSIX + COM） | ❌ |
| 首版工期 | **基准（6～7 周）** | +3 周（重写逻辑 + 重新验证协议） | +4 周（且无法复用 engine） |

**选 A 的核心理由**：engine 是闭源的、承载全部协议细节的 3,881 行，在 JVM 上 0 成本复用；而 UI 不管选哪条路都要重写。C# 路线唯一的收益是"观感更 Windows"，代价是 3 周重写 + 一次完整的协议回归 —— 对一个单人维护的自用工具，不划算。

**什么情况应该改选 B**：如果你打算把它做成面向全校的正式桌面产品（要上 winget / 要 MSIX / 要系统级集成），那 3 周买"原生质感 + Widgets + 原生 Toast"是值的。

> ⚠️ 一个诚实的提醒：Compose Desktop 不是"Windows 原生控件"。它是 Skia 自绘 + 原生窗口。如果"原生"对你指的是"用 Windows 自己的控件"，那只有 B 满足。如果指的是"双击就能跑、有托盘、有小窗、不套浏览器"，A 完全满足。

---

## 3. Windows 版该长什么样

### 3.1 形态（这是与手机版最大的区别）

```
┌─ 托盘图标 ── 右键菜单：打开课表 / 今日课程 / 校园网认证 / 开机自启 / 退出
│
├─ 主窗口（1000×680 起）  课表网格 7×12 + 成绩 + 设置
│
├─ 悬浮课表窗（可选）  无边框 / 半透明 / 置顶 / 记住位置 / 只显示"今天 + 下一节"
│
└─ 课前 Toast  提前 N 分钟，点一下打开主窗口并定位到那节课
```

### 3.2 功能取舍

| 现有功能 | 桌面端 | 理由 |
|---|---|---|
| 课表网格 / 翻周 / 自建课 / 冲突 | **主角** | 大屏一览，比手机强 |
| 课表导出 .ics / .csv | **升级** | PC 上能直接导入 Outlook、打印 A4 |
| 课前提醒 | **保留**（Toast + 托盘） | 需要托盘常驻，见 §4 |
| 桌面悬浮课表 | **新增** | 手机上的小组件在这里的等价物 |
| **校园网认证** | **升级为主角** | PC 每次开机都要开浏览器登录一次，这是桌面端最硬的刚需 |
| 成绩 / 学期切换 / 统计 | 保留 | |
| 图书馆座位 | 可选 | 抢座在 PC 上反而更快 |
| 办事大厅 / 赣青二课 | 降级为"用系统浏览器打开" | 内嵌 WebView 成本高（见 §6.3） |
| 工作圈 | 第二阶段（可选） | 7,183 行 UI 重写，PC 上刷动态价值低 |
| 私信 IM | **放弃** | 融云只有移动端 + Web SDK，没有桌面端；私有云 2.9 更不可能 |
| 身份码 | **砍** | 门禁扫码用手机，PC 上没有使用场景 |
| 相机扫码（二课签退） | 砍或可选项 | `zxing-javase` 能读摄像头，但优先级最低 |
| APK 自更新 | **砍** | 改 winget / 自建更新检查 |

### 3.3 校园网认证为什么值得当主角

Android 上这个功能是"顺手做的"，因为手机连 WiFi 会弹门户页。PC 上不一样：

- 开机 → 连上校园网 → **没有网** → 得打开浏览器 → 等门户跳转 → 输账号密码 → 点登录。
- 每天至少一次，宿舍重启路由后还要再来一次。
- 桌面端做的事：托盘右键「连接校园网」→ 1 秒完成，密码经 DPAPI 加密存本地，可勾选「开机自动认证」。

这是 Windows 版唯一一个"手机上做不到/没必要、PC 上天天要用"的功能，值得单独做一块 UI（状态卡 + 一键认证 + 在线时长）。

---

## 4. 平台能力映射（Android → Windows）

| 现有实现 | Windows 对应 | 备注 |
|---|---|---|
| `AlarmManager` + 64 槽位 + 码段对账 | **托盘常驻 + 协程定时器** | 不需要系统级闹钟：进程活着就能触发。但要处理「睡眠唤醒后补发」——醒来先补发错过的，再排下一条 |
| BOOT / TIME_SET / TZ / 升级 四路自愈 | 开机自启 + 唤醒检测 | 通知不是系统托管（不像 iOS），进程死了就没了，所以**托盘常驻是前提** |
| `ScheduleWidgetRenderer` 1,295 行 RemoteViews | **悬浮窗**（Compose `Window(undecorated, alwaysOnTop)`） | Win11 Widgets 做不了（§6.1）。悬浮窗反而比小组件更实用：能一直显示在屏幕角落 |
| 状态栏胶囊 / promoted 通知 | 无对应 | Windows 没有常驻通知；用悬浮窗承担「一眼看到下节课」 |
| `NotificationCompat` | **Toast**（`ToastNotificationManager` via JNA） | ⚠️ 未打包应用必须先注册 AUMID（§6.2），否则静默失败 |
| `KeystoreUtil` AES-GCM | **DPAPI**（`CryptProtectData` via JNA） | 按当前用户加密，比自管密钥简单；换机/重装即失效正是期望行为 |
| `SharedPreferences` | `%APPDATA%\LanhangLite\*.prefs`（JSON/Properties） | 与 Android 同位：Cookie、登录态、课表缓存 |
| OkHttp + CookieJar | **原样** | 实测通过 |
| `usesCleartextTraffic` | **无对应** | Windows 没有 ATS，`http://miniapp...` 直接能用（这是 Windows 比 iOS 省事的地方） |
| `WebView`（办事大厅/二课） | WebView2（JNA/COM，Windows 自带）或系统浏览器 | §6.3 |
| `ScanQrActivity` + Camera1 + zxing | `zxing-javase` + `WebcamCapture` | 优先级最低 |
| zxing 生成身份码 | `zxing-javase`（`QRCodeWriter`） | 已经能复用同一套 zxing |
| `UpdateApi` APK 下载安装 | winget 或自建「检查 → 下载 MSI → 静默安装」 | §9 |
| 精确闹钟权限 / 电池白名单页 / 延迟日志 | **全删** | Windows 没有 ROM 冻结这回事（但**睡眠**会造成类似的延迟，见 §6.4） |
| insets / edge-to-edge | 无对应 | 窗口内布局，不需要 |
| `SeatMapView` 自绘座位图 | Compose `Canvas` | 1:1 平移 |
| 包体积 R8/WebP | 无对应 | 但 JRE 裁剪有意义（`jlink` 只留必需模块） |

---

## 5. UI 与设计语言

现有 Android 端的"液态玻璃底栏"在 Windows 上：

- **Compose Desktop 没有现成的玻璃材质**，但 Win11 的 **Acrylic / Mica** 可以通过 DWM API（`DwmSetWindowAttribute` + `SetWindowCompositionAttribute`，JNA 调用）做出来，效果比 iOS 的 `.glassEffect()` 限制更少。
- 建议：主窗口用 **Mica**（Win11 22H2+，跟随桌面壁纸），悬浮窗用 **Acrylic**（半透 + 模糊，贴桌面读得清）。
- 自绘标题栏（`undecorated` + 自己画最小化/最大化/关闭）才能让 Mica 铺满，否则内容被系统标题栏切断——这是 Compose Desktop 做 Fluent 观感最常见的坑。
- 主题：亮/暗跟随系统（读 `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme`），保留现有的亮/暗/跟随三档设置。
- 字体：中文用 **微软雅黑 UI / 思源黑体**，数字用 **Segoe UI Variable**（课表时间列用它更好看）。
- 高 DPI：Compose Desktop 走 JVM 的 HiDPI 支持，需要实测 125%/150% 缩放下的网格对齐（网格是自绘图，最容易糊）。

---

## 6. 六件和 Windows 犯冲的事

### 6.1 Win11 桌面小组件：做不了

Windows 11 的 Widgets Board 第三方支持要求：MSIX 打包 + 注册 COM 组件（Windows App SDK 的 Widget Provider）。JVM 进程没法注册 COM server，**Compose Desktop 路线彻底不可行**。

**替代方案就是 §3.1 的悬浮窗**，而且它比小组件更好用：小组件要用户主动打开 Widgets 面板才看得到，悬浮窗可以一直贴在屏幕角落。

### 6.2 未打包应用的 Toast 默认发不出来

这是最容易浪费半天的地方。Win32 未打包程序要发 Toast，必须满足：

1. 有一个带 `System.AppUserModel.ID` 的**开始菜单快捷方式**（安装时写入 `%APPDATA%\Microsoft\Windows\Start Menu\Programs\`）；
2. 在 `HKCU\Software\Classes\AppUserModelId\<AUMID>` 下注册 `DisplayName` 和 `IconUri`；
3. 用同一个 AUMID 创建 `ToastNotificationManager` 的 notifier。

少任何一步都**不报错，就是弹不出来**。（jpackage 生成的 MSI 不会自动做这件事，要在安装后跑一段注册逻辑，或首次启动时自检并补注册。）

### 6.3 内嵌 WebView 成本不低

- **WebView2**：Windows 自带运行时，但要通过 COM 调起来 —— JNA 手写接口大概 300 行，且第三方封装库（`compose-webview` 之类）成熟度参差。
- **JCEF**：能跑，但要额外 100 MB+ 的 Chromium，直接毁掉包体优势。
- **建议**：办事大厅 / 二课这类"偶尔用一次"的页面，**直接 `Desktop.browse()` 打开系统浏览器**。代价是登录态带不过去（Cookie 在 App 的 OkHttp 里，不在浏览器里），用户要重新登录一次 —— 这对"偶尔用"是可以接受的取舍。真要做内嵌，只在"必须保持登录态"的页面做 WebView2。

### 6.4 睡眠 ≠ 关机，但提醒照样会晚

Windows 没有 MIUI 那种"冻结后台"，但**合盖睡眠**期间进程是停的。醒来后定时器会立刻补发所有错过的提醒 —— 结果是「早上 7:45 的课，8:10 开盖才响」。

对策（按可靠性排序）：
1. 托盘常驻 + 开机自启（基础）
2. 睡前把未来 24 小时的提醒**同时写进系统计划任务**（`schtasks`，可勾选"唤醒计算机运行"）—— 这是 Windows 上唯一能穿透睡眠的机制，代价是任务表里有几十条记录
3. 醒来时检测"错过几条"，一次性合并成一条「今天还有 3 节课」的补发通知，而不是连弹 3 条

第 2 条是可选增强，第 1 + 3 条必须做。

### 6.5 没有应用内自更新

Windows 上你得自己解决更新：检查版本 → 下载 MSI → 运行安装器（会弹 UAC）→ 重启。或者依赖 winget（`winget upgrade`）。第一次做会遇到"更新时文件被占用"（JVM 还开着），需要"下载后延迟到下次启动再装"。

### 6.6 JVM 的固有成本

- 内存常驻 ~150–250 MB（8 GB 笔记本可接受，但要知道）。
- 冷启动 1–2 秒（可以用 AppCDS 或者干脆"开机自启 + 常驻托盘"绕过去 —— 用户永远不关它，就没有冷启动）。
- 中文输入法：Compose Desktop 在 Windows 上走 TSF，基本可用，但候选框位置偶有偏移，**设置页的输入框要实测**。

---

## 7. 代码怎么分

目标结构（`core` 与 `desktop` 是新增，`app` 是现在的 Android 工程）：

```
LanhangLite/
  core/            ← 现在的 engine + app 里那 3,000 行纯规则，platform-agnostic 的 Kotlin/JVM 库
  desktop/         ← Compose Desktop 应用
  app/             ← 现在的 Android 应用（依赖 core，行为不变）
```

### 7.1 `core` 化的改造清单（约 2 天）

engine 里只有 20 处平台调用，把它们收进一个接口：

```kotlin
interface Platform {
    val kv: KvStore                  // 替代 SharedPreferences（Cookie、登录态、设置）
    val filesDir: File               // 替代 Context.filesDir（调试日志）
    val isDebug: Boolean             // 替代 applicationInfo.flags
    val deviceId: String             // 替代 Settings.Secure.ANDROID_ID
    fun secretStore(): SecretStore   // 替代 Keystore（Android: AES-GCM / Windows: DPAPI）
    fun localIpv4(): String?         // 替代 ConnectivityManager + NetworkInterface
    fun networkLabel(): String       // 替代 NetworkDoctor 的「Wi-Fi / 移动数据 / 有线」
    fun string(id: Int): String      // 替代 Resources（29 个 R.string key）
}
```

- Android 侧提供一个 `AndroidPlatform(context)` 实现（把现在的逻辑原样搬进去）；
- Windows 侧提供 `DesktopPlatform()`；
- `ApiClient.init(platform)` 取代 `init(context)`。

**这是唯一需要动 Android 端的改动**，而且行为等价（`app` 只需在 `Application.onCreate` 里改一行注入）。收益是两端共用 3,881 + 3,000 行，以后协议改一次两端都对。

> 短期可以先用 `_desktop-spike` 里的 shim 把界面跑起来（验证过可行），但**别在 shim 上继续加功能** —— 等 `Platform` 抽出来再补，否则后面每加一个功能都会踩一次"某个 Context 方法不存在"。

### 7.2 桌面工程的目录

```
desktop/
  src/main/kotlin/com/lanhang/desktop/
    Main.kt              # 入口、单实例、托盘、开机自启
    ui/schedule/         # 网格 + 翻周 + 自建课（Canvas 自绘，坐标逻辑照搬）
    ui/grades/  ui/settings/  ui/campusnet/
    window/FloatingSchedule.kt   # 悬浮窗
    notify/ToastNotifier.kt      # AUMID 注册 + Toast
    platform/DesktopPlatform.kt  # Platform 的 Windows 实现
```

---

## 8. 分阶段计划与工期

| 阶段 | 内容 | 人周 | 判据 |
|---|---|---|---|
| **0. core 化** | 抽 `Platform` + `core` 模块 + Android 侧接线 + 回归（Android 必须照常构建） | 1 | Android 端功能无变化，`core` 可单独跑测试 |
| **1. 骨架** | Compose Desktop 工程 + 登录页 + 主窗口 + 自绘标题栏 + Mica + 单实例 | 1 | 能登录、能拉本周课表 |
| **2. 课表** | 网格自绘 + 翻周吸附 + 按周缓存 + 今日高亮 + 自建课 + 冲突 | 2 | 能替代手机版看课表 |
| **3. 桌面化** | 托盘 + 悬浮窗 + Toast 提醒 + 开机自启 + 睡眠补发 | 1.5 | 课前准点弹，角落能看到下一节 |
| **4. 外围** | 成绩 + 校园网一键认证（DPAPI 存密码）+ `.ics/.csv` 导出与打印 | 1.5 | 开机不用再开浏览器 |
| **5. 打包** | jlink 裁剪 + jpackage MSI + 安装后注册 AUMID + 更新检查 | 0.5 | 别人能装、能收到通知 |
| **合计** | | **6～7 周** | |

加工作圈 +2～3 周；加内嵌 WebView2 +1 周；IM 不做。

---

## 9. 打包与分发

- **jpackage**（Compose Desktop 的 `packageDistributionForCurrentOS` 就是它）：产出 app-image 或 MSI，自带裁剪后的 JRE。
  - 用 `jlink` 只保留 `java.base` / `java.desktop` / `java.net.http` / `jdk.crypto.ec` 等必需模块，能把 JRE 从 ~45 MB 压到 ~25 MB，安装包落在 35～45 MB。
  - 打 MSI 需要 **WiX Toolset 3.x**（jpackage 的硬依赖，第一次会卡在这）。
- **签名**：没有代码签名证书 → 首次运行弹 SmartScreen「Windows 已保护你的电脑」。EV 证书一年 $200–400，明显不划算。折中：放 SHA256 + 说明文档，或者干脆走 winget（winget 安装时不做 SmartScreen 拦截）。
- **winget 上架**：向 `microsoft/winget-pkgs` 提一个 manifest（YAML，指向 GitHub Release 的 MSI URL + hash），免费、无需签名、无需备案，用户 `winget install LanhangLite` 一条命令装好，`winget upgrade` 直接更新。**这是 Windows 上性价比最高的分发方式。**
- **更新**：优先靠 winget；App 内只做「检查 GitHub Release 有新版本 → 提示用户 `winget upgrade`」。
- **不需要**：备案、审核、开发者年费（除非签名）。

---

## 10. 风险清单

| 风险 | 影响 | 缓解 |
|---|---|---|
| Compose Desktop 的 Toast / 托盘 / 全局热键都要 JNA | 有坑，非一等公民 | 阶段 3 单独留时间；先写 10 行 demo 验证 Toast |
| 中文输入法在 Compose Desktop 上偶有候选框偏移 | 登录页、自建课表单体验差 | 阶段 1 就实测，不留到后期 |
| 高 DPI 下自绘网格发虚 | 课表观感 | 用 `LocalDensity` 换算，禁用整数像素假设 |
| `core` 化的改动触碰 Android 端 | 可能导致 Android 构建/行为回归 | 先加 `Platform` 接口再逐个替换，每步跑 Android 构建 |
| 睡眠导致提醒延迟 | 与 Android 同样的痛点换了个形式 | 托盘常驻 + 醒来合并补发；可选计划任务唤醒 |
| JVM 内存/启动 | 老笔记本体验 | 开机自启 + 常驻，用户不关就没有冷启动 |

---

## 11. 建议的下一步（3 天验证）

动手前先花 3 天做一件事，专门验证"爽不爽"而不是"能不能"：

1. 用 `_desktop-spike` 的 shim 起一个 Compose Desktop 窗口，画一个**静态课表网格**（不需要真实数据，硬编码几门课）；
2. 加一个托盘图标 + 一个悬浮窗；
3. 发一条 Toast（先按 §6.2 注册 AUMID）。

三件事都跑通 → 按 §8 排期；任何一件卡住（尤其是 Toast 和中文输入），卡的那点会决定后面所有设计，先解决它。

---

## 附：验证工程怎么跑

```bash
cd _desktop-spike && bash compile.sh
```

它做两件事：用缓存里的 `kotlin-compiler-embeddable` 离线编译 `engine` + shim（沙箱里 Gradle 解析不到 2.3.21 的 plugin marker，所以绕过 Gradle），然后跑 `spike.MainKt` 打一次真实接口。这个目录已加入 `.gitignore`，正式工程建起来后可以删掉。
