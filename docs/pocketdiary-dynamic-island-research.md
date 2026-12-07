# PocketDiary 的「灵动岛」实现调研

调研对象：`github.com/Micheal-Reber/PocketDiary`（MIT），源码快照在 `.workbuddy/tmp/pocketdiary/`。
考察范围：`data/focus/FocusNotifier.kt`(330 行)、`FocusNotificationPlan.kt`(74 行)、
`FocusService.kt`(394 行)、`AndroidManifest.xml`、`ui/settings/FocusSettingsScreen.kt`。

---

## 0. 一句话结论

**它没有自绘任何东西，也没有用小米的私有协议**——走的是 Google 官方的
**Android 16 Live Updates**（`Notification.ProgressStyle` + `setRequestPromotedOngoing` + `POST_PROMOTED_NOTIFICATIONS`），
系统自己把这条常驻通知提升成**状态栏芯片**（就是 Android 版的灵动岛）。

这条路和上一份文档里 NexioSchedule 的 `miui.focus.param` 完全不同：
一个是公开 API（官方文档明写），一个是逆向出来的私有 extras。**代价是版本门槛硬**：
必须 Android 16 QPR1 及以上，且用户授予「实时活动」权限。

---

## 1. 两条路线摆在一起看

| | PocketDiary（本文） | NexioSchedule（前一份调研） |
|---|---|---|
| 通道 | Android 16 官方 Live Updates | HyperOS 私有 `miui.focus.param` JSON |
| 实现形态 | 一条普通通知 + 3 个开关 | 通知 extras 里塞两段 JSON + 4 个 Icon |
| 需要悬浮窗/Overlay | 否 | 否 |
| 设备门槛 | **Android 16 QPR1+**（且用户授权） | HyperOS 2+（`persist.sys.feature.island`） |
| 用户可关 | 能（系统设置里「实时活动」单独一项） | 能（系统「超级岛」设置） |
| 维护风险 | 低（公开 API，随 AndroidX 走） | 高（字段随时可能变） |
| 代码量 | 与本功能相关约 35 行 | 1271 行（含三态状态机） |
| 许可证 | MIT（本项目也是 MIT，可参考写法） | AGPLv3（代码不能拷） |

对 Lanhang Lite 的现实意义：**路线一能合法照抄，路线二只能重写**。

---

## 2. 出岛需要同时满足的六件事

官方文档（`developer.android.com/develop/ui/views/notifications/live-update`）列的硬条件，
PocketDiary 逐条踩过，按它的落点记：

| # | 条件 | PocketDiary 的落点 |
|---|---|---|
| 1 | 样式必须是 Standard / BigText / Call / Progress / Metric | `androidx.core` 的 `NotificationCompat.ProgressStyle` |
| 2 | 声明非运行时权限 `android.permission.POST_PROMOTED_NOTIFICATIONS` | Manifest 第 19 行 |
| 3 | 调 `setRequestPromotedOngoing(true)` | `FocusNotifier.kt:204` |
| 4 | `setOngoing(true)`（`FLAG_ONGOING_EVENT`） | `FocusNotifier.kt:133` |
| 5 | 必须有 `contentTitle` | 有（段名 · 还剩 mm:ss） |
| 6 | 不能有 `customContentView` / 不能 `setColorized` / 不能是 group summary / 渠道不能 `IMPORTANCE_MIN` | 全满足；渠道是 `IMPORTANCE_LOW` + 无声 + 无振动 + 无角标 |

> **第 2 条是作者踩过的坑**：commit `2026-10-17 04:12` 明写「Manifest 补 POST_PROMOTED_NOTIFICATIONS
> 非运行时权限（官方硬性要求之一，缺了系统不会把常驻通知提升成状态栏药丸，
> **之前申请 setRequestPromotedOngoing 一直无效**）」。只调 API 不声明权限，是完全静默失败的。

---

## 3. 一条岛是怎么拼出来的

### 3.1 声明的三样东西

```xml
<uses-permission android:name="android.permission.POST_PROMOTED_NOTIFICATIONS" />
<uses-permission android:name="android.permission.FOREGROUND_SERVICE" />
<uses-permission android:name="android.permission.FOREGROUND_SERVICE_SPECIAL_USE" />
...
<service android:name=".data.focus.FocusService"
         android:foregroundServiceType="specialUse" />
```

它把这条岛挂在**前台服务的常驻通知**上（`startForeground(7101, ...)`），
不是另外发一条——省掉「FGS 通知」与「岛通知」两份状态要同步的麻烦。

### 3.2 通知本体

```kotlin
NotificationCompat.Builder(ctx, CHANNEL_ID)     // CHANNEL_ID = "focus_timer", IMPORTANCE_LOW
    .setSmallIcon(R.drawable.ic_focus_live)     // ← 必须是白色剪影矢量，见 §4.2
    .setContentTitle("专注 · 还剩 24:31")
    .setContentText("接下来是：休息 5m")
    .setOngoing(true)
    .setSilent(true)
    .setOnlyAlertOnce(true)                     // ← 每秒重推必须加，否则反复打扰
    .setShowWhen(record.running)
    .setPriority(NotificationCompat.PRIORITY_LOW)
    .setCategory(NotificationCompat.CATEGORY_STOPWATCH)
    .setVisibility(NotificationCompat.VISIBILITY_PUBLIC)
    .setContentIntent(openIntent(ctx, record.taskId))
```

### 3.3 状态栏芯片的倒计时：`setWhen` 交给系统

这是整份实现里**最值得抄的一招**：

```kotlin
if (record.running) {
    builder.setWhen(System.currentTimeMillis() + remainingMs)   // 结束时刻，给未来时间戳
}
```

官方对 `when` 的规则（文档原文，中文版同义）：

- `when` 在**未来 2 分钟以上**：芯片显示倒计时「5min」。当前 10:05、`when` 设 10:10 → 芯片「5min」。
- `when` 在过去：不显示文本。
- 想要秒级走字：`setUsesChronometer(true)` + `setChronometerCountDown(true)`，
  Chronometer 只要为正就一直显示。

也就是说**倒计时是系统在刷，App 不需要逐秒推送**。这一点比 NexioSchedule 那套
`timerInfo{timerType:-1, timerWhen, timerSystemCurrent}` 的道德风险低得多（那是私有字段）。

> 注意：PocketDiary 同时设了 `setWhen(...)` 和 `setShortCriticalText("24:59")`，
> 文档说的是「二选一」。两者同时在场时以谁为准没有文档保证——它之所以不出问题，
> 是因为它每 1 秒重推一次（见 §3.5），两条信息都是新的。

### 3.4 分段进度条

```kotlin
val style = NotificationCompat.ProgressStyle()
plan.segments.forEach { segment ->
    style.addProgressSegment(
        NotificationCompat.ProgressStyle.Segment(segment.durationMs)   // 单位：秒（与 progress 同单位即可）
            .setColor(if (segment.role == FOCUS) FocusColors.phaseFocus else FocusColors.phaseBreak)
    )
}
builder.setStyle(style.setProgress(plan.progressMs))
builder.setRequestPromotedOngoing(true)
if (record.running) builder.setShortCriticalText("24:59")
```

`segments` 是整轮循环 `[专注, 休息, 专注, 休息, ...]`，颜色按角色分（专注走 primary、休息走 tertiary）。
Android 16 以下降级成 `setProgress(100, percent, false)` 线性条（`FocusNotifier.kt:187`）。

**主题色的桥接**：`FocusService` 不是 Composable，拿不到 `MaterialTheme`，所以有一个
`data/focus/FocusColors.kt` 用两个 `@Volatile var` 由主题侧 `publish()` 过来。
这也解释了为什么「走过的部分」会跟着动态取色走。

### 3.5 它为什么还是要每秒重推

```kotlin
private const val TICK_MS = 1000L
while (isActive) { ...; refreshNotification(current); delay(TICK_MS) }
// refreshNotification → startForeground(NOTIFICATION_ID, buildOngoing(...))
```

原因很朴素：**标题里带着 mm:ss**（「专注 · 还剩 24:31」），不重推就停住了。
`setWhen` 的芯片倒计时虽然自己会走，但通知正文不会。

对 Lanhang Lite 的启示：如果只需要「课前 15 分钟 → 上课」这段距离的倒计时，
**完全不需要 1 秒 tick**——标题写「15 分钟后上课」，芯片靠 `setWhen(上课时刻)` 自己走，
零重推、零耗电。这是比照着抄更合适的形态。

---

## 4. 四个真踩过的坑（都记在 commit 里）

### 4.1 `NotificationCompat.ProgressStyle` 需要 `androidx.core` 1.17+

commit 原话：「core-ktx 1.13.1→1.17.0（ProgressStyle 自 1.17 才有，**1.19.1 要 compileSdk 37 + AGP 9.1 撑不住**）」。
本项目当前 `core-ktx` 是 `1.13.1`，要用得升到 1.17.0 —— 而且这一条正好落在
AGENTS.md 第 5 节的「需要新依赖必须先问用户」范围内。

### 4.2 小图标必须是白色剪影矢量，不能塞启动图标

commit 原话：「`setSmallIcon(R.mipmap.ic_launcher)` 是**黑底不透明 PNG**，小图标槽位**只取 alpha 通道再统一染色**，
直接塞启动图标会渲染成实心色块、书本图案全丢」。

做法是专门描一个 24dp 单色 vector（`drawable/ic_focus_live.xml`），只留 alpha 形状。
这个坑对 Lanhang Lite 同样致命——我们的 `ic_launcher` 是带底色的。

### 4.3 不要画「走过的部分」，系统自己会画

commit 原话：「按用户反馈回退上一轮多加的 `setProgressTrackerIcon`（走过的部分由系统自己画成**加粗**，
之前那个白色游标显得多余）」。

### 4.4 单位与索引的两个细节错误

- 线性降级时 `setProgress` 的 `max` 与 `progress` 单位必须一致（曾不匹配）。
- 分段索引：最后一个长休息时 `cycleIndex == interval`，会让下标绕回**首段**；
  且每段长度要取「当前段实际长度」而非硬编码专注段长。

---

## 5. 它没做的四件事（对我们反而是机会）

| 缺口 | 后果 | 官方给的解法 |
|---|---|---|
| 没调 `NotificationManager.canPostPromotedNotifications()` | 用户在系统里关了「实时活动」时，App 以为发成功了，**静默无芯片** | 用它决定设置页开关是否可点 |
| 没跳 `Settings.ACTION_MANAGE_APP_PROMOTED_NOTIFICATIONS` | 用户不知道去哪开 | 设置页加一行「去开启」 |
| 没 `setDeleteIntent` | Live Update 允许用户**临时收起**，它下一秒 tick 又弹回来——文档明确警告这会招致用户直接吊销权限 | 用 deleteIntent 记录「被收起」，本段不再重推 |
| 版本门槛只判 `SDK_INT >= 36` | Android 16.0（非 QPR1）上 `ProgressStyle` 能画，但**芯片不会出现**；`POST_PROMOTED_NOTIFICATIONS` 是 QPR1 才加的 | 用 `Build.VERSION.SDK_INT_FULL` / minor version 判 36.1 |

另外还有一条自己写出来的坑：**`setOnlyAlertOnce(true)` 与 `setSilent(true)` 不能省**，
否则每秒重推会变成每秒打扰。

---

## 6. 对 Lanhang Lite 的可行性

### 6.1 场景匹配度

官方 usage criteria 三条：**ongoing（正在发生）、user-initiated（用户发起）、time-sensitive（需要持续关注）**。
并且明确把 **"upcoming calendar events"（即将到来的日历事件）列为不适当用途**，
但同段留了口子：「events that are about to start can use a Live Update … apps must tune their triggers
to only appear when the activity is imminent」。

对「上课提醒」的落点：

- **合规形态**：提前量到点 → 发岛（「10 分钟后 高等数学 · 教三 201」）→ **上课时刻撤销**。
  窗口 15 分钟内、用户自己开的开关、有明确起止，属于「imminent」，站得住。
- **不合规形态**：整节课挂着倒计时「距下课 32min」。那是 ambient information，官方点名不要。

### 6.2 最小落地（不引 OEM 私有协议）

不需要 `ProgressStyle`，**Standard style 也能被提升**。理论最小实现：

```xml
<uses-permission android:name="android.permission.POST_PROMOTED_NOTIFICATIONS" />
```

```kotlin
val n = NotificationCompat.Builder(ctx, "class_reminder")
    .setSmallIcon(R.drawable.ic_notif_class)          // 白色剪影矢量
    .setContentTitle("10 分钟后 高等数学")              // 5 必须有 title
    .setContentText("教三 201 · 8:00 上课")
    .setOngoing(true)                                  // 4
    .setRequestPromotedOngoing(true)                   // 3
    .setWhen(classStartMillis)                         // ← 芯片倒计时，未来 10 分钟 → 显示「10min」
    .setOnlyAlertOnce(true)
    .setCategory(NotificationCompat.CATEGORY_REMINDER)
    .build()
```

不满足条件（低版本 / 用户关了实时活动）时，系统就当普通通知显示，**不需要分支判断**。
成本估：Manifest 1 行 + 通知构建加 2 行 + 一个剪影图标 + 一个设置开关，**不到 60 行**。

要分段进度条（比如「今天 4 节课」的进度）才需要升 `core-ktx` 1.17.0 + `ProgressStyle`，那是可选项。

### 6.3 和上一份 NexioSchedule 方案的关系

| 层 | 内容 | 判断 |
|---|---|---|
| 一 | 普通通知的上课提醒（`schedule-class-reminder-research.md`） | 必做，所有版本可见 |
| 二 | 在这条通知上叠 `setRequestPromotedOngoing` + `setWhen` | **推荐**，官方 API，60 行以内，坏了自己退化 |
| 三 | HyperOS 超级岛私有协议（Nexio 路线） | 不建议，字段随时变、只能重写 |
| 四 | 三态状态机 + 课中倒计时 | 不建议 |

**关键差异**：层二不是「另一个功能」，它就是层一那条通知的两个 flag。
层一做完之后再叠层二，改动面极小；层三则是另起一套并行实现。

### 6.4 需要先确认的一件事

用户设备必须跑 **Android 16 QPR1+** 并且授予「实时活动」权限，否则整条路在这一台机器上等于不存在。
PocketDiary 的 `targetSdk` 也只有 35（`compileSdk 36`），说明**提升不要求 targetSdk 36**，
这一点对我们的 `targetSdk 35` 是好消息。但机型是否真能出芯片，只能真机验。

---

## 7. 待确认

1. Lanhang Lite 目标机型的 Android 版本与是否有「实时活动」系统开关（需真机看设置页）。
2. 是否接受把 `core-ktx` 从 1.13.1 升到 1.17.0（只有想用分段进度条才需要）。
3. 上课提醒的岛窗口定多长：建议「提前量 → 上课时刻」，不做课中倒计时。
4. 是否加 `canPostPromotedNotifications()` 自检行（建议加，否则用户关了开关会以为功能坏了）。
