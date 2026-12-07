# 把蓝航Lite 搬到 iOS 的方案调研

> 调研时间 2026-11-29。范围：只读盘点 `app/`（146 个 kt）与 `engine/`，未改动任何 Android 代码。
> 目标平台基线：iOS 26（Liquid Glass 已是系统原生能力）、Xcode 26、Swift 6。

**结论先行：**

1. 这个项目要"移植"的东西比看上去少得多。**36.7k 行 Kotlin + 10.4k 行 layout XML 里，真正能原样搬走的只有约 3k 行纯规则代码（8%）。** 其余 92% 是 Android View 体系、RemoteViews、AlarmManager 的产物，在 iOS 上是负资产。
2. **"复用现有 UI"是幻觉**：全项目只有 9 个文件用 Compose（还只是液态玻璃底栏），所以 Compose Multiplatform 并不能帮你少写一行界面 —— 你要先把 17.5k 行 View 重写成 Compose，再让它跑在 iOS 上，总工作量比直接写 SwiftUI 更大。
3. 推荐 **SwiftUI 纯原生重写 + 用契约 fixture 防双端漂移**，不引 KMP、不引 Flutter。理由是纯逻辑太小（3k 行），KMP 的基础设施成本（Kotlin/Native 编译、OkHttp→Ktor、Gson→serialization、Swift 互操作、SKIE）约等于直接重写，且把唯一会修 iOS 的人挡在 Xcode 之外。
4. **技术上 iOS 比 Android 省事**：通知不会被 ROM 冻结（你最大的痛点直接消失）、没有包体焦虑、没有 insets 地狱、不用精确闹钟权限。**但有 6 件事 iOS 根本做不到**，必须先决定砍还是换（见 §5）。
5. **分发是最大的非技术障碍**：中国区 App Store 现在要求 App 备案，而备案主体必须与域名/接入资源一致 —— 学校域名你备不了；加上未授权使用校园接口（5.2.1），**这条路基本走不通**。现实路径是自签 + 自动续签（见 §6）。

---

## 1. 先量一下要搬的东西

| 层 | 文件 | 行数 | iOS 上的命运 |
|---|---|---|---|
| 界面层（Fragment / Activity / Adapter / 自绘 View / Compose） | 32 个页面类 + 若干 | **17,565** | 全废，重写 |
| 布局 XML | 64 个 | **10,368** | 全废，删 |
| 平台服务（`widget/` + `reminder/` + `update/`） | 37 | **6,920** | 大部分废，见 §4 |
| 网络 / 模型 / 仓储（`engine/` + `grades`/`oa`/`session`/`core`） | 30 余 | **6,395** | 逻辑 1:1 可译，代码全废 |
| 纯规则（零 `android`/`androidx` import） | 33 | **≈3,000** | **可直接对译，是真正的资产** |

细化看几个大块：

- `schedule/` 6,185 行 —— 其中 `ScheduleFragment`(1,599) + `ScheduleWeekPager`(589) + `ScheduleBackdrop`(536) 是纯界面；`ScheduleWeek`(129) + `PeriodClock`(67) + `DayCourses`(113) + `LocalCourse`(61) + `CourseItem`(39) 是纯规则，加起来不到 450 行。
- `widget/` 3,218 行 —— `ScheduleWidgetRenderer`(1,295) 是 RemoteViews 手工摆位，iOS 上归零；`ScheduleWidgetData`(144) + `TodayNavCore`(69) 这类"今天第几节 / 下一节课是哪门"的推导可以照搬。
- `reminder/` 2,861 行 —— `VendorLiveCardRenderer`(392) + `FluidCloudService`(233) + `VendorLiveNotificationAdapters`(211) + `VendorLiveCardSupport`(86) 是小米超级岛，`ClassDndScheduler`(223) 是勿扰切换，**合计 1,145 行在 iOS 上一个字节都用不上**。真正可复用只有槽位对账的算法（`ReminderScheduler` 里那套"7 天窗口 + 码段对账"）。
- `moments/` 7,183 行 / 30 个文件 —— 工作圈，几乎全是 Adapter + 列表页，重写；但 `MomentMessageFilter`(57) / `MomentUnread`(63) 这类过滤规则能搬。

**这条账的意义：不要按"36k 行 → 估个工期"来想这件事，要按"12 个页面 + 6 个平台能力"来想。**

---

## 2. 三条路线

### 2.1 对比

| | A. SwiftUI 纯原生 | B. KMP 共享逻辑 + SwiftUI | C. Compose Multiplatform 全共享 |
|---|---|---|---|
| 共享什么 | 无（用 fixture 保一致性） | `engine` 网络层 + 3k 行规则 | 逻辑 + 界面 |
| 首版工期（单人） | 基准 | **+2～3 周**（多平台工程 + 依赖迁移 + 互操作） | **+4～6 周**（必须先把 View 全改 Compose） |
| 长期双端维护 | 改两次 | 改一次（逻辑）/ 改两次（界面） | 改一次 |
| iOS 观感 | 原生，Liquid Glass 白送 | 原生 | Compose 自绘，滚动/输入手感与原生有差 |
| 小组件 / Live Activity / 通知 | 原生 | 原生（仍需 Swift 写） | 仍需 Swift 写 |
| 最大风险 | 双端行为漂移 | Kotlin/Native 编译慢、OkHttp/Gson 无处安放、跨语言调试割裂 | 花了最大代价却没得到原生质感 |

### 2.2 为什么 C 在这项目上最慢

CMP 的宣传语是"一套 Compose 跑双端"，隐含前提是**你现在的 UI 是 Compose**。本项目不是：

```
146 个 kt 文件里，import androidx.compose 的只有 9 个
```

也就是说 CMP 路线要先做一件纯投入的事：把 `ScheduleFragment` 那种"自绘 View + 手势判定"、`ScheduleWeekPager`、`MomentAdapter` 等重写成 Compose。写完之后 Android 端的观感还会变一次（自绘网格的像素对齐、M3 动效 token 都要重新调），等于顺手做了个 Android 重构。**这条路只在"你本来就想把 Android 端迁到 Compose"时才划算。**

### 2.3 KMP 什么时候才回本

回本条件很硬：**共享的逻辑要足够大且要持续演进。**

- 现在纯规则只有 3k 行，其中 `GqhwScripts`(332) 还是 JS 字符串，真正会被反复改的大概 2k 行（周次解析、单双周、提前量、今天第几节、工作圈过滤）。
- `engine/` 3.9k 行看着诱人，但它 90% 是 OkHttp + Gson 的样板（CookieJar、并发 Map、`suspendCancellableCoroutine` 桥接）。搬到 Kotlin/Native 要换 Ktor + kotlinx.serialization，**换完之后剩下的"协议知识"也就 1k 行左右**，而协议知识更适合写成文档 + fixture（§7），因为它一旦定稿就很少改。
- 代价：每次改共享模块都要跑 Kotlin/Native 链接（比 Swift 编译慢一个量级），iOS 侧调试要跨语言断点，出问题时要判断是 Kotlin 还是 Swift。

**判断标准：如果一年内你预计改动共享逻辑超过 30 次，选 B；否则选 A。**

### 2.4 推荐：A + 契约 fixture

```
Lanhang/                      # Xcode 工程
  App/                        # 入口、TabView、主题、语言
  Features/
    Schedule/                 # 网格 + 翻周 + 自建课 + 冲突 + 导出
    Grades/  Moments/  Library/  Directory/  CampusNet/  IdCard/  Oa/
  Platform/                   # Keychain、CookieJar、ATS、BGTask、Haptics
  Widgets/                    # WidgetKit extension（课表 + 校园网）
  LiveActivity/               # 课中倒计时（对应原 promoted 通知）
LanhangKit/                   # 纯 Swift Package，零 UIKit 依赖，可单测
  Net/  Schedule/  Reminders/  Models/
LanhangKitTests/
  Fixtures/                   # 从 Android 端导出的真实请求/响应（脱敏）
```

把 `LanhangKit` 做成**不依赖 UIKit 的 Swift Package**，等价于 Android 侧的 `engine` + 纯规则层：能上单测、能跑 fixture、能被小组件扩展和 Live Activity 同时引用（WidgetKit 扩展是独立进程，代码不共享就要复制一份，这是很多人第一次做 iOS 小组件踩的坑）。

---

## 3. 平台能力 1:1 映射表

按你现有的模块逐条对照。**「省」= iOS 上代码会变少，「坑」= 要重新设计。**

| 现有实现 | iOS 对应 | 备注 |
|---|---|---|
| `ScheduleFragment` 网格（自绘 + 手势） | `Canvas` / `LazyVGrid` + `DragGesture` | 翻周那套「拖过距离 + 手速」吸附判定可以直接照搬数学公式；**别用 `TabView(.page)`**，它给不了首末周阻尼回弹 |
| `ScheduleWeekPager`（ViewPager2 自研） | `ScrollView(.horizontal)` + `.scrollTargetBehavior(.paging)` | iOS 17+ 才有 paging 行为，iOS 26 上还能配 `.scrollPosition` |
| `ScheduleWidgetRenderer`(1,295) RemoteViews | WidgetKit `TimelineProvider` + SwiftUI | **省**：整个白天 12 节的 entry 一次算完交给系统，不用像 RemoteViews 那样逐格摆位 |
| 小组件「App 内改完立刻重绘」 | `WidgetCenter.shared.reloadTimelines(ofKind:)` | 语义相同，但系统不保证立刻渲染 |
| `ReminderScheduler` 64 槽位 + 码段对账 | `UNUserNotificationCenter`，**上限也是 64 条** | 数字巧合，但语义不同：iOS 保留"最早触发的 64 条"，**超出静默丢弃、不报错**。要自己按触发时刻排序裁剪，只排"接下来 64 条"，前台时补齐 |
| BOOT_COMPLETED / TIME_SET / TZ_CHANGED / MY_PACKAGE_REPLACED 五路自愈 | **不需要** | pending notification 由系统持久化，重启/换时区/升级都不掉。`UNCalendarNotificationTrigger` 的 `dateComponents.timeZone` 显式设成 `Asia/Shanghai` 即可。这套自愈代码是 Android 特有负债，iOS 上直接没有 |
| `setWhen` 倒计时胶囊（promoted） | `ActivityKit` Live Activity + `Text(timerInterval:)` | 倒计时由系统自刷，不用推送更新；灵动岛 + 锁屏两处同时显示。**注意**：需要用户在设置里允许，开始/结束要在 App 内 `Activity.request/end` |
| `NotificationCompat` 课前提醒 | `UNMutableNotificationContent` | **省**：不用再担心厂商把常驻通知整条丢掉 |
| `ClassDndScheduler`（上课开勿扰 / 下课恢复） | ❌ 无公开 API | 砍（见 §5） |
| 小米超级岛 4 个文件 ~920 行 | ❌ | 全删 |
| `KeystoreUtil` AES-GCM 加密校园网密码 | Keychain（`kSecClassGenericPassword`） | **省**：不用自己管 IV 和密钥轮换 |
| `SharedPreferences`（17 处） | `UserDefaults` + `Application Support` 下的 JSON | 结构化数据（课表缓存、工作圈快照）仍建议落文件，别塞 UserDefaults |
| OkHttp + `CookieJar` + `RCESESSIONID(path=/api)` | `URLSession` + 自管 Cookie 存储 | iOS 的 `HTTPCookieStorage` 也按 path 匹配，但跨 `URLSession` 实例不共享，建议自己实现一个小 `CookieJar` 对等物 |
| `usesCleartextTraffic="true"` | ATS：`NSAllowsLocalNetworking` + `NSExceptionDomains` | **坑**：全局 `NSAllowsArbitraryLoads` 会被审核追问；`10.1.88.4` 这种内网 IP 用 `NSAllowsLocalNetworking` 更干净；`miniapp`（http）和头像（`http://userphoto...:5080`）要逐个进 `NSExceptionDomains` |
| WebView + `addJavascriptInterface`（`LhScan`） | `WKWebView` + `WKScriptMessageHandler` | CP2 桥改成 `window.webkit.messageHandlers.LhScan.postMessage(...)`，resolve 仍需一次 `evaluateJavaScript`。`COMPAT_JS` / `HEADER_JS` / `DIAG_JS` 可以**整套照搬**（纯 JS，与平台无关），这是少数能直接复用的东西 |
| `ScanQrActivity` Camera1 + zxing + 自算 centerCrop | `AVCaptureSession` + `AVCaptureMetadataOutput` | **省**：预览层设 `videoGravity = .resizeAspectFill` 就自动裁切，之前折腾的 `previewH/previewW` 那套不用写；取景框用 SwiftUI `overlay` 画 |
| zxing 生成身份码 | `CIFilter.qrCodeGenerator` / `CICode128BarcodeGenerator` | **省**：删掉 zxing 依赖，CoreImage 原生出图，还能直接出 PDF 矢量 |
| 精确闹钟权限页 / 电池白名单页 / 延迟日志 | ❌ | 整页删除。iOS 没有被 ROM 冻结这回事，那套红字警示连同 `ReminderLog` 的延迟诊断一起砍 |
| `UpdateApi` APK 下载 + `REQUEST_INSTALL_PACKAGES` | ❌ | 删。iOS 不能自更新，最多"检查 → 跳转下载页/TestFlight" |
| 日历写入（`READ/WRITE_CALENDAR`） | `EventKit` | 或继续只做 `.ics` + `ShareLink`（**推荐**，权限更少、审核更顺） |
| 融云 IMLib 2.9.24（patch 过的 aar） | 融云 iOS SDK | **唯一可能卡死的模块**：学校私有云只认 2.9 这一代，得先问融云 iOS 侧有没有对应版本、还维不维护。建议 IM 单独排期、甚至单独做不做 |
| `SeatMapView`(431) 自绘座位图 | SwiftUI `Canvas` | 1:1 平移，坐标逻辑不变 |
| 包体积优化（R8/WebP/localeFilters） | 无对应问题 | iOS 无需这套 |

### 3.1 会省下来的东西（别低估）

1. **提醒可靠性直接解决。** `docs/reminder-reliability-vs-sleepy.md` 里那一整套"07:45 的闹钟 07:51 才到"的对抗（省电白名单、自启动、延迟日志、红字警示）在 iOS 上不存在。这是这个 App 在 Android 上最难的部分，iOS 上白送。
2. **insets / 键盘 / edge-to-edge** 那套（`ImeReveal`、`windowSoftInputMode`）全部不需要，SwiftUI 的 `safeAreaInset` + 系统键盘管理就够。
3. **液态玻璃底栏不用自己画。** 现在引了 `io.github.kyant0:backdrop` 手搓折射/色散，iOS 26 是 `.glassEffect()` 一行 + `TabView` 自动玻璃化。**但注意 HIG 的硬规则：玻璃只用于控制层（tab bar / toolbar / 浮动按钮），内容层用普通材质。** 你的课表"自定义背景图 + 玻璃底栏"正好合规；别把玻璃用在内容卡片上。

### 3.2 会多出来的坑

1. **ATS + 内网 IP**（上表），第一次跑必然全红。
2. **WidgetKit 扩展是独立进程**：共享代码必须走 framework/SwiftPM，直接 `#include` App 里的文件不行。
3. **后台没有"保活"概念**：`BGAppRefreshTask` 只是"请求"，系统可能几天不给你。所有"后台静默刷新学校数据"的设计都要改成"前台刷新 + 打开即用缓存"——好在你现在的架构本来就是缓存优先。
4. **沙盒**：不能写任意路径，导出 `.ics` 要走 `ShareLink` 或存到 App 自己的 Documents + `UIFileSharingEnabled`。
5. **自签有效期**（见 §6），不是技术坑但会持续消耗你的耐心。

---

## 4. iOS 上做不到的 6 件事

必须先决定"砍 / 换"，再动手，否则会在中途推倒重来。

| # | 现有功能 | iOS 现实 | 建议 |
|---|---|---|---|
| 1 | 上课自动开勿扰、下课恢复 | 没有公开 API（只能引导用户自己配「专注模式 + 快捷指令」） | **砍**。把文案改成"建议在系统设置里配一个上课专注模式" |
| 2 | APK 应用内自更新 | 不允许 | **砍**，改成"检查版本 → 打开网页" |
| 3 | 后台静默同步（工作圈、课表定时拉） | 只能尽力而为 | 保留前台刷新 + 进前台补拉 |
| 4 | 常驻通知 → 状态栏胶囊 | 需用户允许 Live Activity；且不是常驻通知 | **换**：Live Activity（灵动岛+锁屏），只在有课时段出现 |
| 5 | 精确闹钟权限、电池优化白名单 | 不存在 | **删** |
| 6 | 读 WiFi SSID 判断"是否在校园网" | 需要定位权限才能拿 SSID（且 iOS 26 收得更紧） | **换**：直接探测门户可达性（请求 `10.1.88.4` 超时即视为不在校园网），不需要任何权限 |

第 6 条顺带解决一个老问题：Android 侧"头像不显示先查网络"的诊断逻辑，在 iOS 上可以统一成一次可达性探测（`NWPathMonitor` 判 WiFi + 探测门户），比查 SSID 更可靠。

---

## 5. 校园网（Srun）在 iOS 上的可行性

可行，但有三点差异：

1. **不能绑定网卡发请求。** Android 上 `adb shell curl --interface wlan0` 那招在 iOS 上没有对等物。做法是：`NWPathMonitor` 确认 `usesInterfaceType(.wifi)` 且非 `isExpensive`，再直接请求门户 IP。**手机开着蜂窝时请求可能走蜂窝**，而 `10.1.88.4` 是私网地址，走蜂窝必然失败 —— 这反而是可用的判据（失败 = 不在校园网）。
2. **协议本身可移植**：`get_challenge` → `srun_portal` → `info` → `chksum` 四步、`学号+身份域` 的账号规则、`E2531` 才换域重试、`E2533` 锁定 5 分钟 —— 这些是纯规则，照搬即可，包括那套错误码表。
3. **加密**：`SrunCrypto`（148 行，零 Android import）用的应该是 xEncode/自定义 base64 那套纯算法，**这是少数能几乎逐行翻译的文件**。

⚠️ 注意：`engine` 模块是闭源的，iOS 端要么你自己照着重写（那 148 行算法 + 协议流程），要么就得把 `engine` 拆出一份不依赖平台的 Kotlin 再转 —— 后者又绕回 KMP 的取舍。

---

## 6. 分发：能不能上 App Store

**结论：中国区正式上架基本不可行，走自签。**

| 路径 | 可行性 | 说明 |
|---|---|---|
| 中国区 App Store | ❌ 基本不行 | ① 2023 年起 App 备案强制，2026 年中国区校验收紧，未填备案号"能过审但搜不到/更新被拦"；② 备案要求主体、域名、接入服务器三方信息一致 —— 域名和服务器都是学校的，个人主体对不上；③ 《App Store 审核指南》5.2.1 知识产权：未授权使用学校接口与"蓝航"名称，学校一投诉即下架，且可能连带封开发者账号 |
| TestFlight | ⚠️ 有条件 | 外部测试要过 App Review，5.2.1 同样适用；每个 build 90 天过期；10000 人上限。适合"小范围同学试用"，不适合长期 |
| **自签（个人开发者账号 $99/年）** | ✅ **推荐** | 证书 1 年有效，每年重新签一次，最多 100 台设备 UDID。配 AltStore / SideStore 可以自动续签（7 天一次），体验接近正常安装 |
| 自签（免费 Apple ID） | ✅ 但难受 | 7 天过期，最多 3 个 App，需要每周插线重签。适合"先验证能不能跑通" |
| 企业证书 | ❌ | 苹果已严控发放与滥用，随时吊销 |

**所以这件事的真实定位是「个人/小圈子的自用客户端」，不是「上架产品」。** 这也决定了优先级：先把自己每天要用的课表跑通，工作圈、IM 这些可以永远不做。

---

## 7. 分阶段计划与工作量

假设：单人、会 Swift 但没写过完整 iOS App、有 Android 端代码可对照、每周投入 15 小时左右。

| 阶段 | 内容 | 人周 | 交付判据 |
|---|---|---|---|
| **0. 打通协议** | Xcode 工程 + `LanhangKit` 骨架 + ATS + Cookie 存储 + 登录（RSA 加密）+ LDAP token + miniapp 握手 + `GetSchedule` 解析 | **1.5～2** | 命令行能打印出本周课表 JSON |
| **1. 可用的课表** | 网格视图（含午休/晚休色带）+ 左右翻周（吸附+阻尼）+ 按周缓存 + 今日高亮 + 课程配色哈希 | **2～3** | 能替代 Android 版看课表 |
| **2. 提醒** | `UNUserNotificationCenter` 64 条窗口排布（复用槽位对账思路）+ Live Activity 倒计时 | **1～1.5** | 课前准时弹，锁屏/灵动岛有倒计时 |
| **3. 小组件** | WidgetKit 课表（中/大）+ 点开跳转 + 校园网状态卡 | **1.5** | 桌面可看今天课程 |
| **4. 补齐外围** | 成绩、图书馆座位、办事大厅（WKWebView）、身份码（CoreImage）、扫码（AVFoundation）、校园网认证、设置/主题/语言 | **3～4** | 功能对齐 lite 版 |
| **5. 工作圈** | 时间线、点赞评论、搜索/过滤/屏蔽、互动消息、图片预览 | **3～4** | — |
| **6. IM（可选）** | 融云 iOS SDK 私有云适配 | **2～4 且不确定** | 先问融云再排期 |

**做（0～4）≈ 9～12 人周，能拿到一个"每天真的会用"的 iOS 版；加工作圈到 13～16 人周；IM 另算。**

对比一下：如果走 KMP 路线，阶段 0 会变成 3～4 周（多平台工程 + Ktor + 序列化 + 互操作 + Xcode 集成），阶段 1～6 不变。**除非你确定长期双端并行，否则这 2 周换不回本。**

---

## 8. 防双端漂移：契约 fixture

不用 KMP 也能保证两端行为一致，成本极低：

1. 在 Android 端加一个 **debug-only** 的导出按钮/脚本，把这几类"输入→输出"存成 JSON 落到 `docs/fixtures/`：
   - `GetSchedule` 原始响应 → 解析后的 `DayCourses`（含周次过滤、单双周、冲突标记）
   - `GetStudentScore` 原始响应 → 学期列表 + 统计结果
   - 周次字符串样本：`"6-15"`、`"1-16,18"`、`"1-5,7,9-11"`、跨年、假期周
   - `PeriodClock` 的 12 节时刻表 → "现在第几节 / 距下课几分钟"
   - 提前量 0～30 分钟 → 应排出的通知 (时间, 内容) 清单
2. iOS 端 `LanhangKitTests` 直接读同一批 fixture 断言。
3. **协议变更时先改 fixture 再改两端**，这样"Android 改对了、iOS 没跟上"会在 CI/单测里立刻暴露。

这套东西的价值高于共享代码：它把"协议知识"从某个平台的实现里剥离出来，变成了可验证的规格。你 `AGENTS.md` 里已经积累了大量这种知识（周次语义、E2531、64 槽位、头像地址），只是还没固化成机器可校验的形态。

---

## 9. 如果只想先验证"值不值得做"

最小可行验证，**3～5 天**：

1. 免费 Apple ID 自签一个空壳 App，只做一件事：登录 + 拉本周课表 + 用一个 `List` 显示出来。
2. 顺手验证三个最可能翻车的点：ATS 能不能放行 `http` 的 miniapp 和头像、Cookie（`RCESESSIONID` path=/api）在 `URLSession` 里能不能持久化、ldapToken 2 小时过期后的握手重试是否照常。
3. 三点全通 → 按 §7 排期；有一点卡住 → 卡的那点会决定后面所有取舍，先解决它。

---

## 10. 一句话建议

**做，但按"12 个页面 + 6 个平台能力"来做，不是按"36k 行"来做；用 SwiftUI 重写而不是搬代码；先做课表+提醒+小组件这三件每天都会碰的事，工作圈和 IM 留到确定要长期维护之后。**

如果一年内你有第二个想上的平台（macOS / 桌面 / Web），再回头考虑 KMP —— 到那时纯逻辑层已经因为 fixture 被打磨干净了，迁移成本比现在低。
