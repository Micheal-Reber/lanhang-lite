# NexioSchedule 的「灵动岛」实现调研

> 调研时间 2026-10-27。源码取自 `github.com/HaoZai000/NexioSchedule` master 分支 zip 快照
> （最近提交 2026-10-25），关键文件 `androidApp/.../reminder/IslandNotificationHelper.kt`（1271 行）、
> `CourseReminderHelper.kt`（2131 行）、`shizuku/`。
>
> **结论**：它**没有自绘灵动岛**。所谓「灵动岛」是把一条普通通知交给小米 HyperOS 的
> 「超级岛」渲染：`Notification.extras` 里塞一份未公开的 JSON 协议（`miui.focus.param`），
> 系统收到后用岛的正常 UI 画出来，倒计时由**系统侧 Chronometer** 自刷，App 不需要逐秒重推。
> Shizuku 与「能不能出岛」无关，只在发通知前临时切断 `com.xiaomi.xmsf` 的网络（疑似绕过
> 焦点通知的联网校验）。iOS 端的灵动岛是另一条完全不同的实现（ActivityKit Live Activity）。
>
> ⚠️ 许可证：NexioSchedule 是 **AGPLv3**，本项目是 **MIT**。协议字段属于「接口事实」可以借鉴，
> 但代码不能复制粘贴——AGPL 有传染性，会要求本项目整体改为 AGPL。

## 1. 三个先分清的概念

| 名字 | 本质 | 谁负责渲染 | 本项目能不能用 |
|---|---|---|---|
| 小米**超级岛**（HyperOS「焦点通知」） | 通知 + 私有 JSON 模板 | 系统（HyperOS） | 能试，未公开协议、跨版本易碎 |
| iOS **灵动岛** | ActivityKit **Live Activity** | 系统（iOS 16.1+/26 增强） | 不能（跨平台） |
| Android **实时动态通知**（Live Updates / ProgressStyle） | Android 16 起的官方通知样式 | 系统 | 与岛无关的另一条回退路径 |

代码里 `isIslandSupported()` 只探测第一种；第三种是它的**降级目标**
（`ReminderStr.islandOffHyperSummary`：关闭后使用实时动态通知）。

## 2. 总体链路

```
AlarmManager（课前 N 分钟，默认 20）
   └→ AlarmReceiver ────────────────┐
                                    ├→ CourseReminderHelper
每分钟刷新链 WidgetRefreshReceiver ─┘      │
   （跨日重排 / 补发 / 岛对账）              ▼
                                   IslandNotificationHelper
                                    ├─ buildIslandParamsJson()   ← 拼 JSON
                                    ├─ Notification.Builder(...)
                                    ├─ extras["miui.focus.pics"] = Bundle(Icon…)
                                    ├─ extras["miui.focus.param"] = JSON 字符串
                                    └─ NotificationManager.notify(id, n)
                                              │
                                    （可选）Shizuku 断 xmsf 网络 100ms
```

**关键事实：没有任何自定义 View、悬浮窗、Overlay 权限。** 全流程就是一次
`NotificationManager.notify()`。`androidApp/src/main/aidl/.../IPrivilegedService.aidl`
整个文件只有一个方法 `setPackageNetworkingEnabled(int uid, boolean enabled)`，与画岛无关。

## 3. 设备能力探测

```kotlin
fun isIslandSupported(context: Context): Boolean = try {
    val clazz = Class.forName("android.os.SystemProperties")
    val method = clazz.getMethod("getBoolean", String::class.java, Boolean::class.javaPrimitiveType)
    method.invoke(null, "persist.sys.feature.island", false) as Boolean
} catch (e: Exception) { false }
```

`persist.sys.feature.island` 是 HyperOS 的私有系统属性。非小米/HyperOS 设备读不到 → `false`
→ 走实况通知。没有版本号判断、没有机型白名单，**只认这一个属性**。

## 4. 一条岛是怎么拼出来的

### 4.1 通知本体

```kotlin
val builder = Notification.Builder(context, CHANNEL_ID)   // course_reminder_island
    .setSmallIcon(R.mipmap.ic_launcher)
    .setContentTitle(title)      // 「高等数学 08:00」
    .setContentText(content)     // 「第1-2节｜教1-201｜张老师」
    .setContentIntent(pendingIntent)
    .setAutoCancel(true)

val notification = builder.build()
notification.extras.putString("miui.focus.param", islandParams)   // ← 岛的全部内容
```

渠道属性：
- `IMPORTANCE_HIGH`
- **`setBypassDnd(true)`** —— 代码注释说明：不放行的话，开了「上课勿扰」后超级岛会被一起屏蔽。

### 4.2 extras 两件套

| key | 类型 | 内容 |
|---|---|---|
| `miui.focus.pics` | **Bundle**（注意是 Bundle 包一层） | `miui.focus.pic_app_icon`、`pic_app_icon_dark`、`pic_small`、`pic_small_dark`，值都是 `Icon.createWithResource(...)` |
| `miui.focus.param` | String（JSON） | 岛的结构与文案 |

小岛区域引用的 `"pic": "miui.focus.pic_small"` 就是指向 `miui.focus.pics` 里那个 key 的名字——
**字符串对不上就不显示图标**。

### 4.3 `param_v2`：通知本体的三层组件

| 字段 | 值 | 作用 |
|---|---|---|
| `business` | `"course_reminder"` | 运营场景标识（官方必填） |
| `protocol` | `1` | 协议版本 |
| `enableFloat` | `true`/`false` | 是否弹悬浮胶囊 |
| `islandFirstFloat` | `true` | 「先岛后通知」的顺序 |
| `updatable` | `true` | 允许同 id 更新 |
| `outEffectSrc` | `"outer_glow"` / `""` | 展开态外发光（可关） |
| `reopen` | `"reopen"` | 重复展示策略 |
| `sequence` | 递增 long | **保证多次更新不乱序**（原子计数器，从当前秒数起） |
| `aodTitle` | 课程名 / 精简地点 | 息屏显示的标题 |
| `baseInfo` | `{type:2, title, content, colorTitle, colorTitleDark, …}` | 文本组件 |
| `picInfo` | `{type:1, pic:""}` | 图形组件（空） |
| `hintInfo` | `{type:2, content, title, timerInfo, subContent, subTitle, actionInfo, …}` | 按钮/倒计时区 |

`hintInfo.timerInfo` 是倒计时的核心：

```json
"timerInfo": { "timerType": -1, "timerWhen": 1730000000000, "timerTotal": 0, "timerSystemCurrent": 1730000000000 }
```

`timerType = -1` + `timerWhen = 目标时刻` + `timerSystemCurrent = 下发时刻`，
**系统自己按这两个时间戳算剩余并逐秒刷新**，App 不需要每分钟重推一次。
`timerType = 0` 表示静态（不倒数）。

`hintInfo.actionInfo` 可以挂一个按钮，intent 用 Intent URI 字符串：

```
"intent:#Intent;action=com.lanhang.lite.ACTION_TOGGLE;component=<pkg>/.reminder.ClassDndReceiver;end"
```

NexioSchedule 用它做「上课勿扰」一键开/关；`actionIntentType: 1` 则是启动 Activity。

### 4.4 `param_island`：岛的两个区域

| 字段 | 值 | 说明 |
|---|---|---|
| `islandProperty` | `1` | 岛的展示属性 |
| `islandTimeout` | `3600` | 超时时长（代码里只写了数字，单位未标注，按秒理解） |
| `bigIslandArea.templateNo` | `2` | 文本模板 |
| `bigIslandArea.imageTextInfoLeft` | `{type:1, textInfo:{title: 左槽文案}}` | **左侧槽位** |
| `bigIslandArea.textInfo` | `{title: 右槽文案}` | **右侧槽位** |
| `bigIslandArea.sameWidthDigitInfo` | `{content:"距上课", timerInfo:{…}}` | 等宽数字倒计时（替换右槽） |
| `smallIslandArea.picInfo` | `{pic:"miui.focus.pic_small"}` | 缩略岛图标 |

左槽/右槽的内容是**用户可配**的（设置项「超级岛左侧 / 右侧」）：课程名 / 上课地点 / 倒计时。

### 4.5 三种岛态

| 态 | notification id | 内容 | 生命周期 |
|---|---|---|---|
| 课前倒计时 | 1003 | 左：课程名，右：距上课 + Chronometer | 到上课时刻 |
| 已上课 | 1004 | 静态「正在上课」 | **15 秒**后自动收起 |
| 课中 | 1005 | 课程名 + 距下课倒计时 + 「查看课表」按钮 | 挂到下课 |

**为什么必须是三个 id**：代码注释写明——「同 ID 更新被岛框架视为静默替换，
Chronometer 会卡 00:00」。切换时先 `cancel` 旧 id（并连带 cancel 兄弟 id，否则残留一条停在 00:00 的岛），
再用新 id 发新通知。

## 5. 状态切换：两条腿走路

只有闹钟不行，只有轮询也不行，它是**两者叠加**：

**腿一：精确闹钟。** 上课时刻排一个 `PendingIntent` 广播 → `onClassStart()` 切态；
下课时刻排一个 → `IslandDismissReceiver` 收起。闹钟里带 `course_start_millis`，
到点先比对当前状态里的 `startMillis`，**不一致就是迟到的旧闹钟，直接丢弃**
（否则会误收掉下一节课刚发出来的岛）。

**腿二：分钟级刷新链兜底。** `WidgetRefreshReceiver` 每分钟跑一次，调
`reconcileIslandCountdown()`：

- 开关关了 / 设备不支持 → 收起所有岛；
- 已过下课 → 收起；
- **到了上课时刻但还没切换**（闹钟被 Doze 延迟或丢失）→ 立即补切；
- 迟到超过容忍窗口（隔夜、重启后的残留）→ 不补，直接收起，避免弹一个过期的「已上课」。

`finally` 里 unconditionally 排下一次刷新，任何一步抛异常都不能断链。

顺带把「闹钟丢了会自动补」这件事也解决了：`checkPendingPreClassReminders()` 在同一轮里
检查「应该已提醒但没提醒」的课并补发。

## 6. Shizuku 到底在干什么

```kotlin
// 发通知前
ShizukuManager.setXmsfNetworkingEnabled(context, false)   // 断 xmsf 的网络
sendNotificationDirect(context, id, notification)          // notify()
delay(100)
ShizukuManager.setXmsfNetworkingEnabled(context, true)     // 立刻恢复
```

实现路径（`PrivilegedServiceImpl` / `setPackageNetworkingEnabledViaBinder`）：
拿到 `IConnectivityManager` 的 binder，用反射调隐藏 API
`setFirewallChainEnabled(FIREWALL_CHAIN_OEM_DENY=9, true)`，再
`setUidFirewallRule(9, xmsfUid, 0=ALLOW / 2=DENY)`。

**代码里没有写明动机**（只有「XMSF networking disabled, sending notification」这类日志）。
按代码形态推断：HyperOS 的焦点通知在渲染前有一次经 `com.xiaomi.xmsf` 的校验/上报，
断掉它的网络可以让这次校验走不通、从而退回到**纯本地按参数渲染**。
这是**推断，不是文档结论**，需要真机验证才能确认。

三个必须知道的事实：

1. **Shizuku 不是必须的。** `useShizukuBypass` 默认 `true`，但 `!isShizukuAvailable()` 时
   直接 `sendNotificationDirect()` —— 不装 Shizuku 也能发岛。
2. **门槛极高**：用户要另装 Shizuku（还需无线调试/root 激活）并授权本 App。
   对校园工具类 App 来说，这个转化率基本为零。
3. **有副作用**：断 `xmsf` 网络 100ms，理论上会影响小米推送通道；
   代码用 `Mutex` 串行 + `finally` 恢复，就是为了把这 100ms 的影响面压到最小。
   `CRITICAL: Failed to restore XMSF networking!` 这条日志说明作者自己也知道这里会出事。

## 7. 值得抄走的工程细节（与岛无关也对）

1. **窄槽位必须精简文案。** 岛槽位只有十几个半角宽，实测「新校区J02西414」被截成
   「新校区J…」——正好丢掉房号。所以他们做了「缩略态精简」（正则 / AI 两种方式），
   并且**展开态仍显示原文**，精简只服务缩略态。
2. **测试态与真实态彻底隔离**：独立 notification id（5000/5001/5002）+ 独立 SP 文件。
   否则点「测试」会把真实课的 state 写脏，测试闹钟还会把真实岛收起。
3. **`sequence` 必须单调递增**：并发/乱序更新时，系统按 sequence 决定谁是最新。
4. **状态持久化 + 过期校验**：所有闹钟携带「我注册时的课程开始时间」，触发时比对，
   不一致就丢弃。这是所有「延迟触发」类问题的通用解法。
5. **「已上课」只显示 15 秒**：`ISLAND_STARTED_VISIBLE_MS = 15_000`。岛是打扰，不是留档。
6. **收藏起要连带兄弟 id**：三态共存时只 cancel 一个，屏幕上会留一条卡在 00:00 的残岛。
7. **超时兜底**：`islandTimeout: 3600`，就算状态机崩了，系统一小时后也会收走。
8. **`setBypassDnd(true)`**：不然用户开「上课勿扰」时，最重要的提醒会被自己屏蔽掉。

## 8. 对我们（Lanhang Lite）的可行性

### 8.1 法律边界

| 能做什么 | 不能做什么 |
|---|---|
| 按调研结论**重写**自己的一套：同样的 extras key、同样的 JSON 字段名 | 复制 `IslandNotificationHelper.kt` 的代码（AGPLv3 传染） |
| 用「协议事实」（字段名、模板号、timerInfo 语义） | 复制它的注释、常量组织、函数结构 |

实际写法上，我们只需要 200~300 行（拼 JSON + 发通知 + 一个切态闹钟），
比它的 1271 行少得多——它那 1271 行里大半是三态状态机、测试隔离、文案精简、
Shizuku 兜底这些「工程化」内容。

### 8.2 技术可行性

| 项 | 我们的情况 | 判断 |
|---|---|---|
| 架构 | 原生 Kotlin + View（它是 KMP + Compose） | 更简单，没有 expect/actual |
| 课表数据 | `ScheduleRepository` 已有整学期缓存 | 现成 |
| 上课时刻 | `PeriodClock` 唯一时间源 | 现成 |
| 通知 | `MomentNotify` 已示范渠道/权限/栈 | 现成 |
| 闹钟 | 上课提醒方案已定（精确闹钟 + 降级） | 复用 |
| 设备 | 目标用户是 NCHU 学生，小米占比高 | 值得做，但不能只做小米 |

### 8.3 建议的三层落地

**第一层（必做）**：普通通知的上课提醒 —— 见 `docs/schedule-class-reminder-research.md`。

**第二层（可选开关）**：HyperOS 上尝试发「超级岛」模板通知。

- 开关默认**关**，设置页标注「实验功能，仅部分小米机型生效」；
- 探测 `persist.sys.feature.island`，false 时开关置灰；
- 发送失败/无效果 → **静默回退普通通知**（用户至少能看到提醒）；
- 提供「发一条测试岛」按钮（独立 id），因为除了真机没人知道协议还灵不灵；
- 不做 Shizuku bypass：收益（可能更稳）远小于成本（装 Shizuku + 断推送 100ms）。

**第三层（不建议）**：跟它的三态状态机对齐（倒计时→已上课→课中）。
这层价值主要在「课中挂一条距下课倒计时」，但它带来 3 个 id、SP 状态、分钟级对账、
迟到校验等一整套复杂度。在只有「课前提醒」需求的前提下不划算。

### 8.4 风险清单

| 风险 | 说明 | 缓解 |
|---|---|---|
| 协议未公开、随时变 | HyperOS 大版本可能改字段/改模板号 | 开关可关 + 失败回退普通通知 + 只当「锦上添花」 |
| `persist.sys.feature.island` 读不到 | 反射 `SystemProperties` 属 hidden API，未来可能被限制 | `try/catch` 返回 false，不影响主流程 |
| 不同机型/主题渲染差异 | 缩略态槽位宽度、AOD 文案截断 | 文案一律精简，长文本只放展开态 |
| 无法自动化验证 | 只能真机看 | 「测试岛」按钮 + 日志 |
| 用户误以为坏了 | 非小米设备上开关置灰 | 设置项写明机型限制 |

## 9. 待确认

1. 我们是否要做第二层（HyperOS 超级岛）？如果需要，得先在你的 HyperOS 真机上
   验证协议是否仍然生效（我可以写一个最小验证版：只发一条固定参数的岛，不改动现有提醒流程）。
2. 如果要，「左侧/右侧槽位可配」「息屏标题」「展开光效」这些子选项做到什么程度？
   建议先只做固定布局（左：课程名，右：距上课倒计时）。
3. 课中「距下课倒计时」要不要？这是它最有产品力的部分，也是复杂度最高的部分。

## 10. 字段速查（抄这张表就够拼一条岛）

> 为可读性省略了一批空字符串字段（`subTitle` / `extraTitle` / `specialTitle` /
> `subContent` / `picFunction` / `showContentDivider`）。原实现里**这些都显式给了空值**，
> 建议照抄时一并保留 —— 少字段在部分 HyperOS 版本上可能整条不渲染，而我们没有文档可查。

```
extras["miui.focus.pics"] = Bundle {
    "miui.focus.pic_app_icon"      -> Icon
    "miui.focus.pic_app_icon_dark" -> Icon
    "miui.focus.pic_small"         -> Icon
    "miui.focus.pic_small_dark"    -> Icon
}
extras["miui.focus.param"] = """
{
  "param_v2": {
    "business": "our_tag", "protocol": 1,
    "enableFloat": true, "islandFirstFloat": true, "updatable": true,
    "outEffectSrc": "outer_glow", "reopen": "reopen",
    "sequence": <递增>, "aodTitle": "<息屏标题>",
    "baseInfo": { "type": 2, "title": "<课程名>", "content": "<节次｜地点>",
                  "showDivider": true, "colorTitle": "#111111", "colorTitleDark": "#ffffff",
                  "colorContent": "#333333", "colorContentDark": "#cccccc" },
    "picInfo": { "type": 1, "pic": "" },
    "hintInfo": {
      "type": 2, "content": "距上课", "title": "", "subContent": "上课地点", "subTitle": "<地点>",
      "timerInfo": { "timerType": -1, "timerWhen": <上课毫秒>, "timerTotal": 0,
                     "timerSystemCurrent": <当前毫秒> }
    }
  },
  "param_island": {
    "islandProperty": 1, "islandTimeout": 3600,
    "bigIslandArea": {
      "templateNo": 2,
      "imageTextInfoLeft": { "type": 1, "textInfo": { "title": "<左槽>", "content": "" } },
      "sameWidthDigitInfo": { "content": "距上课",
        "timerInfo": { "timerType": -1, "timerWhen": <上课毫秒>, "timerTotal": 0,
                       "timerSystemCurrent": <当前毫秒> } }
    },
    "smallIslandArea": { "picInfo": { "type": 1, "pic": "miui.focus.pic_small",
                                      "picDark": "miui.focus.pic_small_dark" } }
  }
}
"""
```

配色字段（`colorTitle` / `colorContent` 及其 `*Dark`）是**写死的十六进制**，
不跟随系统深色模式自动反色，所以两套都要给。
