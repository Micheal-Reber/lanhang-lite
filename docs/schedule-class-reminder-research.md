# 上课提醒：调研与实现方案

> 调研时间 2026-10-27，基于 0.5.0 之后的工作区（工作圈搜索/过滤、课表翻页均未提交）。
>
> **结论**：用「**链式单次精确闹钟**（`setExactAndAllowWhileIdle`）＋ 纯本地缓存计算」，
> 不引 WorkManager、不做前台服务、不写系统日历。需要新增 `SCHEDULE_EXACT_ALARM`
> 特殊权限（Android 12+，14+ 默认拒绝），未授权时降级成非精确闹钟并在页面上明示「可能延迟」。
> 交互入口放**设置 → 工具 → 上课提醒**（独立页），因为开关 + 提前量 + 权限自检 + 测试按钮
> 塞不进一个对话框。

## 1. 需求边界

**要做**：按当天真实课表，在每节课开始前 N 分钟弹一条系统通知；点开进课表页。

**不做**（理由见对应小节）：

| 不做 | 理由 |
|---|---|
| 下课提醒 | 没有行动价值，只会增加噪音 |
| 课前「响铃到底」的全屏闹钟 | 上课提醒是提醒不是叫醒，打断课堂更糟；`USE_FULL_SCREEN_INTENT` 在 Android 14+ 只发给闹钟/通话类 App |
| 服务端推送 / 后台长连接 | 课表是**确定性本地数据**，不需要服务器告知；引长连接只会换来耗电与合规问题 |
| 多设备同步提醒设置 | 无账号侧存储位置，且收益低 |

## 2. 现状盘点：能复用什么

| 需要的能力 | 现有实现 | 可直接复用 |
|---|---|---|
| 课表数据 | `ScheduleRepository.loadCached()`（整学期全量 `schedule_cache.json`） | ✅ 只读本地文件，毫秒级 |
| 「今天第几周」 | `ScheduleWeek.current()`（锚点推算，不依赖服务端 `currentWeek`） | ✅ 但要补一个**未钳制**版本，见 6.1 |
| 某天的课（含合并连堂 / 单双周 / 周次过滤） | `ScheduleWidgetData.load(date)` 的 `coursesForDay()` + `merge()` | ⚠️ 逻辑对，**位置不对**，建议抽到 `schedule/` 包，见 5.1 |
| 节次 → 钟点 | `PeriodClock`（11 节 08:00–21:35，`breakAfterPeriods={4,8}`） | ✅ 唯一时间源，不要另写一份 |
| 通知渠道 / 权限判断 | `MomentNotify`（渠道创建、`hasPermission()`、`TaskStackBuilder` 栈） | ⚠️ 抄结构，**不复用渠道**（工作圈提醒和上课提醒要能被用户分别关掉） |
| 开机后重排 | `RECEIVE_BOOT_COMPLETED` 已声明，`MomentMessageReceiver` 已示范 `goAsync` + 协程 | ✅ 同款写法 |
| 跳转到课表 | `MainActivity.EXTRA_OPEN_SCHEDULE`（`ScheduleWidgetUpdater` 已在用） | ✅ |
| 链式闹钟 / 分钟 tick | `ScheduleWidgetUpdater.refreshTick()`（`ELAPSED_REALTIME`，非精确） | ⚠️ 只借「链式重排」的结构；它是**非精确**闹钟，熄屏会被攒批，不能拿来做课前提醒 |

一句话：**数据、时间、周次、通知、开机全都有，缺的只是「在正确时刻被唤醒」这一环。**

## 3. 三条硬约束（决定方案形态）

### 3.1 精确闹钟：Android 14 起默认拒绝

`setExact()` / `setExactAndAllowWhileIdle()` / `setAlarmClock()` 在 Android 12+ 都需要
`SCHEDULE_EXACT_ALARM`。**Android 14 起，targetSdk ≥ 33 的新装应用该权限默认「拒绝」**
（升级用户若原本有则保留）。本工程 `targetSdk=35`，全新安装必然落在「默认拒绝」。

获取用户授权的唯一正规路径：

```kotlin
val am = context.getSystemService(AlarmManager::class.java)
if (!am.canScheduleExactAlarms()) {
    // 跳系统「闹钟和提醒」页，不是普通权限对话框
    context.startActivity(Intent(Settings.ACTION_REQUEST_SCHEDULE_EXACT_ALARM,
        Uri.parse("package:${context.packageName}")))
}
```

并且要在 manifest 里静态注册 `AlarmManager.ACTION_SCHEDULE_EXACT_ALARM_PERMISSION_STATE_CHANGED`
的接收器（前台广播，**只能静态注册**），用户授权后立刻重排，否则要等下次打开 App 才生效。

**不能改用 `USE_EXACT_ALARM`**：它是普通权限、安装即授予，但官方政策限定「闹钟/日历类核心功能」
才可申请。课表 App 申请它有被下架/驳回的风险，而且语义上我们确实不是闹钟。

### 3.2 Doze 与国产 ROM

| API | Doze 中能否触发 | 误差 | 备注 |
|---|---|---|---|
| `set()` / `setWindow()` | 否，推到维护窗口 | 可达数小时 | 绝对不行 |
| `setAndAllowWhileIdle()` | 能 | 每 App **9 分钟**最多一次 | 只在下次维护窗口外也能响，但精度不够 |
| `setExactAndAllowWhileIdle()` | 能 | 受上面 9 分钟限频约束 | **推荐** |
| `setAlarmClock()` | 能，且触发前系统退出 Doze | 最准 | 但会在状态栏常驻闹钟图标 |

`setExactAndAllowWhileIdle` 的 9 分钟限频对本场景**没有影响**：相邻两节课的提醒时刻至少相隔
50 分钟（同一提前量下），远大于 9 分钟。

不用 `setAlarmClock()` 的取舍：它最可靠，但一天 8 节课意味着状态栏闹钟图标几乎常驻——
用户会以为「我什么时候设了闹钟」。**首版用 `setExactAndAllowWhileIdle`**；
如果后续真机实测在小米/HyperOS 上出现明显延迟，再加一个「最强提醒模式」开关切到 `setAlarmClock`。

国产 ROM 的现实：MIUI/HyperOS 的「省电策略」「自启动」会影响**后台进程**，但 AlarmManager 的
`PendingIntent` 广播通常仍能投递；被「强行停止」则所有闹钟清空。前者靠用户加白名单缓解，
后者靠「下次打开 App 时重排」自愈——不需要也不可能在代码里解决。

### 3.3 通知权限

Android 13+ 需要 `POST_NOTIFICATIONS`（已在清单，`MomentMessagesActivity` 已有一套
「首次自动问一次 → 之后交给提示条」的流程，可照搬）。Android 13 以下只检查
`areNotificationsEnabled()`（用户可能在系统里单独关了本 App 通知）。

**没通知权限就不排闹钟**：白排一遍只会空转，也让「开关是开的」变成用户眼里的谎话。

## 4. 方案比较

| 方案 | 准时性 | 耗电 | 改动面 | 结论 |
|---|---|---|---|---|
| **A. 链式单次精确闹钟（采用）** | 秒级 | 几乎为 0（只在触发时刻唤醒） | 新增 3~4 个文件 + 设置页 | ✅ |
| B. WorkManager 15 分钟轮询 | ±15 分钟（最小间隔就是 15 分钟，Doze 下更差） | 每 15 分钟唤醒一次，一天 96 次 | 小 | ❌ 课前 15 分钟提醒，晚 15 分钟等于没提醒 |
| C. 常驻前台服务 | 秒级 | 常驻通知 + 进程存活，耗电最差 | 大（还要 `foregroundServiceType`，Android 14+ 要声明理由） | ❌ 为一天 8 次提醒养一个常驻进程，不成比例 |
| D. 写系统日历 + 日历提醒 | 准（系统日历 App 负责） | 0 | 中（`WRITE_CALENDAR` + 学期全量写入 + 调课要能删干净） | ❌ 污染用户日历（一学期几百条事件），改课/换学期要精确回收，出错就是「日历里全是过期课」 |

A 的代价只有一个：**权限**。而 B/C/D 的代价是持续性的（不准 / 耗电 / 脏数据）。

## 5. 推荐方案设计

### 5.1 数据流

```
        ┌─ App 启动 / 上课提醒开关打开 / 课表刷新成功 ─┐
        ├─ BOOT_COMPLETED / MY_PACKAGE_REPLACED      ├→ ClassReminder.rearm()
        ├─ TIME_SET / TIMEZONE_CHANGED               │      │
        └─ 精确闹钟权限被授予（*_STATE_CHANGED）      ┘      │
                                                            ▼
                                    读 schedule_cache.json（**不联网**）
                                    → ScheduleWeek 真实周 → 今天的课
                                    → 找出「下一个 提醒时刻 - 提前量 > now」
                                                            │
                                          setExactAndAllowWhileIdle(该时刻, TICK)
                                                            │
                              ┌─────────────────────────────┘
                              ▼
                    ClassReminderReceiver（goAsync）
                       ├→ 仍在课前？→ 弹通知
                       ├→ 已上课？  → 不发（错过就错过）
                       └→ finally: rearm()   ← 无论成败都重排，否则链路断
```

**数据源只用整学期缓存 `schedule_cache.json`**（含各周 `周次` 字段，可算任意周）。
理由：`ScheduleWidgetData.load()` 在「目标周 ≠ 当前周」时会退化为读 `schedule_wN.json`，
缺失就返回空——那是为桌面翻天设计的，提醒用它会因为缺周缓存而静默不响。
提醒永远问「今天」，`ScheduleWeek.current()` 保证 `week == baseWeek`，走整学期缓存是对的，
但**这个前提必须靠 6.2 的检查守住**。

**把 `coursesForDay()` + `merge()` 从 `widget/ScheduleWidgetData.kt` 抽到
`schedule/DayCourses.kt`**（`object`，入参 `ScheduleData + dayIndex + week`）。
不建议让 `schedule/ClassReminder` 反向 import `widget` 包：widget 是「渲染」层，
提醒是「调度」层，两者共用的是数据变换，抽出来是最小代价。

### 5.2 调度算法

```kotlin
/** 返回下一次提醒（null = 未来 7 天没有课，或不在学期内） */
fun nextReminder(now: LocalDateTime, advance: Duration): Reminder? {
    for (offset in 0..7) {                       // 今天 + 未来 7 天，天然跨周
        val date = now.toLocalDate().plusDays(offset)
        val week = ScheduleWeek.rawWeekOf(date) ?: return null   // 学期外 → 不提醒
        for (course in DayCourses.of(date, week)) {              // 已合并连堂
            val start = date.atTime(PeriodClock.start(course.start) ?: continue)
            val triggerAt = start.minus(advance)
            if (triggerAt.isAfter(now)) return Reminder(date, course, start, triggerAt)
        }
    }
    return null
}
```

- 同一时刻多门课（合班/不同课同一节次）：合并成一条通知，别连弹两条。
- 同一门课连上 2 节（`start=1,end=2`）：只按 `start` 提醒一次。
- 提前量选项：**0 / 5 / 10 / 15 / 20 / 30 分钟，默认 15**。15 分钟是「走到教室 + 找座位」的经验值；
  0 分钟只给「就在教学楼上课」的人用，别做默认。
- 提前量大于课间长度时（如 30 分钟），提醒会落在**上一节课的课堂上**（8:25 响一次 8:55 的课），
  这是提前量语义的必然结果，不做特殊处理；页面上给一句「提前量过大时，提醒可能在上课时响起」即可。

### 5.3 排几个闹钟：最终改成「窗口预排 + 全量对账」

> 本节在实现阶段被推翻过一次。原方案是「任何时刻只挂一个闹钟，触发后重排下一个」，
> 落地时改成「一次排好未来 7 天，按码段对账」，理由见下。

原方案（单链闹钟）的问题：它是**单点**。任何一次重排抛异常，整条链就断了，而且用户看不到
任何异常 —— 直到某天发现「提醒一直没响」。这类静默失效在课表 App 上代价很高（学生真的会迟到）。

最终实现（参考 sleepy 的窗口 + 对账思路，但更简单）：

- 一次排好未来 **7 个日历天**内所有课的闹钟，每个槽位一个 requestCode
  （`5000 + 窗口内序号`，最多 64 个）；
- 每次 `rearm()` 重新算整个窗口，把**码段内这次不需要的槽位全部 `cancel`**
  —— 换课表、改提前量、关开关之后的旧闹钟靠同一次对账撤掉，不留孤儿；
- 每天 **00:05** 一次全窗口重同步（`setInexactRepeating`），把窗口往前滚，
  即使某天所有槽位都失败也能自愈；
- 代价是「一断不会全断」，但要保证每个恢复入口都重排（5.1 左侧那些触发点），
  否则窗口不会滚。

**为什么没有做 sleepy 那份「已排码集合」账本**：它的 requestCode 由 `courseId` 派生，
不记账本就不知道哪些码属于自己；我们的码是窗口内序号，按区间整扫即可（64 次 `cancel`
是微秒级），多一份账本反而多一个会和系统对不上的状态。

超过 7 天没有课（寒暑假）→ 窗口为空 → 只留 00:05 重同步心跳，不空转。

### 5.4 通知

| 项 | 取值 | 理由 |
|---|---|---|
| 渠道 | `class_reminder`，`IMPORTANCE_HIGH`，开声音 | 与工作圈的 `moment_interaction` **分开**，用户能单独关 |
| id | `4800 + 节次号`（1–11） | 一个固定 id 意味着「新提醒覆盖旧提醒」：用户还没看第一条就变成第二条。按节次分配后每节各留一条，重排同一节时只覆盖自己，用户也能逐条滑掉 |
| 标题 | 「还有 15 分钟上课」/「马上上课」（提前量 0） | 用 `strings.xml` 占位符，别拼字符串 |
| 正文 | `高等数学 · 教1-201 · 08:00-09:40` | 课程名 · 教室 · 起止；教室为空时省掉那一段 |
| 类别 | `CATEGORY_REMINDER` | 系统可以按类别做免打扰归类 |
| 点击 | `MainActivity(EXTRA_OPEN_SCHEDULE=true)` + `TaskStackBuilder` | 已有入口，别裸 `getActivity`（否则按返回直接退回桌面） |
| 不可清除 | 不加 `setOngoing` | 上课后用户要能滑掉；上课中界面已经有「今天」高亮 |

不做「全屏 Intent」「ALARM 音频流」：那是叫醒服务做的事，会穿透静音，用在上课提醒上属于越权。

### 5.5 入口与页面

**设置 → 工具 → 上课提醒**（`view_settings_tools.xml` 加一行，跳 `ClassReminderActivity`）。

放工具页而不是设置目录第一层：目录已经有账号卡 / 外观 / 工具 / 办事大厅 / 工作圈过滤 / 关于 / 诊断
七项，再插一行会把「上课提醒」和「外观」摆在同一层级——但它是**课表的功能**，
和同页的「导出课表」是同一类东西。

页面内容（`activity_class_reminder.xml`，单页不用分组）：

```
┌ 上课提醒 ─────────────────────────┐
│  [开关] 上课前提醒                  │
│         当前：提前 15 分钟          │
│  ─────────────────────────────    │
│  提前量          15 分钟  ›        │   ← 对话框单选 0/5/10/15/20/30
│  ─────────────────────────────    │
│  通知权限        已开启 / 去授权 ›  │   ← 红字：未开启时提醒不会出现
│  精确提醒权限    已开启 / 去开启 ›  │   ← 红字：未开启时可能晚到甚至被跳过
│  电池优化        未限制 / 去设置 ›  │   ← 灰字：可选，说明「部分机型需要」
│  ─────────────────────────────    │
│  [ 立即发一条测试通知 ]             │
│  [ 60 秒后测试（锁屏等待） ]        │   ← 走真实链路，验证 Doze/权限
└───────────────────────────────────┘
```

「60 秒后测试」是这套东西里**最有价值的一个按钮**：它和真实提醒走同一个
`rearm` → `Receiver` → 通知路径，用户锁屏放兜里等一分钟，就知道这台机器到底靠不靠谱。
项目历史上已经吃过「MIUI 上用 adb 广播模拟不出来，只能看日志」的亏（见 AGENTS.md 小组件一节），
一个真实的端到端测试按钮比任何文档都管用。

**但「立即」能看到、「60 秒后」看不到，是正常现象，不是 bug（2026-10-27 真机定位）**：

| 路径 | 是否经过系统闹钟 | 无 `SCHEDULE_EXACT_ALARM` 时的表现 |
|---|---|---|
| 立即测试 | 否（页面里直接 `notify`） | 立刻出现 |
| 60 秒后测试 | 是 | 排进非精确窗口，**实测 21:56:39 安排、21:58:24 才弹出（105 秒）** |

`dumpsys alarm` 实测证据：没授权时槽位闹钟 `window=+1h0m0s0ms`，
近期的测试闹钟 `window=+44s997ms`（`maxWhenElapsed` 比触发时刻晚 45 秒）；
`setAlarmClock()` 也被同一权限拦死（`SecurityException: Caller ... needs to hold
android.permission.SCHEDULE_EXACT_ALARM`），**没有其它绕过办法**。

所以页面改成：缺权限时点「60 秒后测试」先弹说明（「去授权 / 仍然测试」），
排好后按钮锁 120 秒显示「已安排 · 等待中…」——不锁的话用户会反复点，
每点一次重置一次闹钟，永远等不到。权限状态那行也从「延迟几分钟」改成更如实的
「可能晚到甚至被跳过」（晚到超过上课时刻 `handleAlarm` 会直接丢弃）。

### 5.6 存储（`ClassReminderStore`，SP，参照 `MomentsFilterStore`）

| key | 类型 | 说明 |
|---|---|---|
| `enabled` | Boolean | 总开关 |
| `advanceMinutes` | Int | 0/5/10/15/20/30，默认 15 |
| `exactAsked` | Boolean | 是否已跳过一次精确闹钟授权页（避免每次进页面都跳） |
| `notifyAsked` | Boolean | 同 `MomentMessageStore.notifyAsked` |
| `lastKey` | String | 最近一次已提醒的 `yyyyMMdd-startPeriod-name`，防重复弹 |

`lastKey` 只用于**兜底去重**（比如 rearm 时发现「提醒时刻已到但还没上课」要补发），
不参与「下一次是哪节」的计算——那是纯函数算出来的，不依赖历史。

### 5.7 权限矩阵与降级

| 通知权限 | 精确闹钟 | 行为 |
|---|---|---|
| ✅ | ✅ | 到点提醒（误差秒级） |
| ✅ | ❌ | 降级 `setAndAllowWhileIdle`，**页面红字明示「可能晚到甚至被跳过」**，不再反复弹授权页 |
| ❌ | 任意 | **不排闹钟**（不空转），页面红条 + 一键授权；授权回来后自动 `rearm()` |

**通知权限是「开启提醒」的前置条件**（2026-10-27 按用户要求收紧，口径变了）：

```
用户点开关「开」
  ├─ 有权限        → enabled=true、rearm、必要时提示精确闹钟权限
  └─ 无权限        → 开关**不置为开**（先弹回关态）→ NotifPermission.request()
                       ├─ ASKABLE          → 弹系统权限框
                       ├─ APP_BLOCKED      → 说明原因 → 跳应用通知设置页
                       └─ CHANNEL_BLOCKED  → 说明原因 → 跳该渠道设置页
                     授权回来（权限回调 / onResume 复检）→ 自动把开关打开
```

三种「没有权限」必须分开处理，只用一个布尔判断不出来的东西就在这里：

| 状态 | 判据 | 点了「去授权」应该发生什么 |
|---|---|---|
| `ASKABLE` | 13+ 未授予，且（从未申请 || `shouldShowRequestPermissionRationale`） | 弹系统权限框 |
| `APP_BLOCKED` | 13+ 拒绝且不再询问 / `areNotificationsEnabled()==false` | **只能**跳设置页（再 `launch()` 就是「点了没反应」） |
| `CHANNEL_BLOCKED` | 应用通知开着，但渠道 `importance == NONE` | 跳该渠道页（`ACTION_CHANNEL_NOTIFICATION_SETTINGS`） |

`CHANNEL_BLOCKED` 是原实现漏掉的一档：用户可以在系统里只关掉「上课提醒」而留着别的通知，
此时 `areNotificationsEnabled()` 仍是 true，只判布尔会得出「有权限」，然后通知静默消失。

**权限被动失效**（用户自己进系统设置关掉通知）时不改开关：那是一次用户选择，
App 偷偷改回去更糟。此时 `rearm()` 会把闹钟全部撤销，页面红条说明后果，
保证不出现「界面开着、实际不响」的中间状态。

判定与引导统一收敛在 `core/NotifPermission.kt`，工作圈互动与上课提醒共用一份；
原来两份各写一遍的判定已经走岔过（工作圈多考虑了「拒绝且不再询问」，上课提醒没有）。

## 6. 六个必须处理的异常

### 6.1 假期会照常提醒（`ScheduleWeek` 的钳制陷阱）

`ScheduleWeek.current()` 最后一步是 `raw.coerceIn(startWeek, endWeek)`。
**暑假里它会稳定返回 `endWeek`**，于是「今天第 20 周的课」天天有——课表页显示末周课表
（可以接受），但提醒会整个假期每天早上响（不可接受）。

必须新增一个**不钳制**的口径供提醒使用：

```kotlin
/** 真实周次；null = 不在学期区间内（寒暑假/开学前） */
fun rawWeekOf(date: LocalDate): Int?
```

实现沿用同一套锚点，只是把 `coerceIn` 换成区间判断。**不要去改 `current()` 的语义**——
课表页和小组件要的是「钳制后的可显示周次」。

### 6.2 缓存缺失 / 未登录

- 未登录、无 `schedule_cache.json`、解析失败 → **不排闹钟**，也不删除用户开关，
  页面上提示「课表数据未加载，去课表页刷新一次」。
- 这是 AGENTS.md 里那条通则的复刻：**「查不到」≠「没有」**。把「没缓存」当成
  「今天没课」处理，会静默进入「永远不提醒」，而用户以为开关是开的。

### 6.3 错过与补发

触发时刻到了，但要区分三种情况：

| 当前时刻相对课程 | 行为 |
|---|---|
| `< 上课时间`（还在课前，只是晚了点） | **照常发**（少几分钟提前量总比不提醒强） |
| `≥ 上课时间且 < 下课时间` | 不发这节课，直接排下一节（课都上了一半，提醒是干扰） |
| 已过下课 | 不发，排下一节 |

不设「迟到 5 分钟容忍」这类魔法阈值——**以上课时刻为界**就够了，语义清楚。

### 6.4 链路断裂后自愈

闹钟在下列时刻会丢，任何一个都不能漏：

| 事件 | 处理 |
|---|---|
| 重启 | `BOOT_COMPLETED`（`RECEIVE_BOOT_COMPLETED` 已声明） |
| 应用更新 | `MY_PACKAGE_REPLACED`（**容易漏**：不加的话每次发版所有用户的提醒静默失效，直到下次打开 App） |
| 用户改时间 / 换时区 | `TIME_SET`、`TIMEZONE_CHANGED` |
| 精确闹钟权限被授予 | `ACTION_SCHEDULE_EXACT_ALARM_PERMISSION_STATE_CHANGED` |
| 课表刷新成功 / 设置变更 / 打开 App | 直接调 `ClassReminder.rearm()` |

### 6.5 通知 id 冲突

单个固定 id（像 `MomentNotify` 的 `NOTIFY_ID = 4700`）在本场景不合适：工作圈是「同类事件聚合一条」
（几十个赞合成一句），上课提醒是「不同课程各自独立」——合成一条会出现「上午 8 点的课提醒被 10 点的顶掉」，
而用户还没出门。按节次分配 `4800 + periodStart`（最多 11 个），同一节重排时覆盖自己，
课程结束后也不主动清除（用户自己滑掉，比替用户决定删掉更稳妥）。

### 6.6 协程与后台线程

`BroadcastReceiver.onReceive` 不能挂起，沿用 `MomentMessageReceiver` 的
`goAsync()` + `CoroutineScope(SupervisorJob() + Dispatchers.IO)`，`finally { pending.finish() }`。
本方案的触发处理**不联网**（只读一个几十 KB 的 JSON），耗时几十毫秒，远低于 goAsync 的 10 秒上限。

`catch (e: Exception)` 里判到取消一定要 `throw e`（AGENTS.md 2026-10-25 的闪退教训），
否则后面的非挂起收尾代码会对着已销毁的界面跑。

## 7. 工作量拆分（估 4 步，约 700 行）

| 步 | 内容 | 文件 |
|---|---|---|
| 1 | 抽出 `DayCourses`（`coursesForDay` + `merge` 从 widget 迁出），widget 改为调用 | `schedule/DayCourses.kt`（新）、`widget/ScheduleWidgetData.kt` |
| 2 | 周次非钳制口径 + 下一次提醒纯函数 | `schedule/ScheduleWeek.kt`、`schedule/ClassReminderPlan.kt`（新） |
| 3 | 调度与通知：`ClassReminder`（arm/cancel/rearm/测试）、`ClassReminderReceiver`、`ClassReminderNotify`、`ClassReminderStore` | 4 个新文件 + Manifest 2 个 receiver |
| 4 | 设置入口 + 页面（开关/提前量/权限自检/测试） | `ClassReminderActivity.kt` + 2 个布局 + `SettingsFragment` + `strings.xml` 两语言 |

纯函数（`nextReminder`、`rawWeekOf`、`merge`）**理论上最该测试**，但项目目前零 `src/test`，
加 `junit` 属于新增依赖。两条路：
① 先不加依赖，用 `tools/` 下写个零依赖的 Kotlin/脚本对拍几个边界（学期末、假期、单双周、跨周）；
② 经用户批准后加 `testImplementation(junit)` 并补单测（推荐，但要先征得同意，见 AGENTS.md 第 5 节）。

## 8. 待确认（需要产品决策）

1. **提前量默认值**：建议 15 分钟，是否要按「上午/下午」分别设置？（建议不要，复杂且收益低）
2. **是否要 `setAlarmClock` 的「最强模式」**：会让状态栏常驻闹钟图标，建议先不做，真机验证不够准再加。
3. **周末是否提醒**：建议完全按课表数据（有课就提醒），不做「工作日开关」。
4. **是否在课表页顶栏加一个「提醒已开/未开」的小标**：能提高发现率，但会多一个状态位要维护。

## 9. 验收清单

- [ ] 开关打开 → 页面「下一次提醒」显示正确的时间与课程（可加一行灰字预览，比空白更让人放心）
- [ ] 重启手机后闹钟仍在（`dumpsys alarm | grep lanhang` 能看到一条 `RTC_WAKEUP`）
- [ ] 应用覆盖安装后闹钟仍在（`MY_PACKAGE_REPLACED`）
- [ ] 关掉精确闹钟权限 → 页面黄条出现，闹钟降级但仍在
- [ ] 关掉通知权限 → 不排闹钟，红条出现；授权后自动恢复
- [ ] 把系统时间改到某节课前 16 分钟 → 一分钟后应收到通知（真机手工验证）
- [ ] 寒暑假（把日期改到学期结束后）→ 不排闹钟
- [ ] 两节课间隔 10 分钟 → 两条通知各自存在，不互相覆盖
- [ ] 点通知 → 落到课表页，按返回回到主界面（不是直接退桌面）
- [ ] `python tools/check_strings.py` 退出码 0

## 10. 实现落地（2026-10-27）

### 10.1 文件

| 文件 | 职责 |
|---|---|
| `schedule/DayCourses.kt` | 新增。`某天有哪些课`的唯一实现（周次/单双周过滤、连堂合并、跨午休不合并），从 `widget/ScheduleWidgetData` 抽出，小组件改为调它 |
| `schedule/ScheduleWeek.kt` | 新增 `rawWeekOf(date, …)`：**不钳制**的真实周次，学期外返回 null |
| `schedule/ClassReminderPlan.kt` | 纯计算：槽位（某天某节 + 上课时刻 + 触发时刻），窗口内 `triggerAt > now` 的升序列表 |
| `schedule/ClassReminderStore.kt` | SP：`enabled` / `advance_minutes` / `exact_asked`；摘要文案 |
| `schedule/ClassReminderNotify.kt` | 渠道 `class_reminder`、通知构建（id = `4800 + 起始节次`）、权限判断、点开进课表 |
| `schedule/ClassReminder.kt` | 调度中心：`rearm` / `cancel` / `handleAlarm` / 两个测试入口 / 精确闹钟判断 |
| `schedule/ClassReminderReceiver.kt` | 唯一接收器：槽位闹钟、00:05 重同步、开机、应用更新、改时间/时区、精确闹钟授权、测试 |
| `schedule/ClassReminderActivity.kt` + `activity_class_reminder.xml` | 设置页：开关 / 提前量 / 三项权限自检 / 下一次提醒预览 / 两个测试 |
| `view_settings_tools.xml` + `SettingsFragment` | 工具页第一行「上课提醒」，副标题实时摘要 |
| `App.kt` / `Logout.kt` / `ScheduleFragment.kt` | 启动重排（后台线程）、退出登录撤销、课表刷新成功重排 |

### 10.2 与调研阶段的差异

1. **单链闹钟 → 窗口预排 + 码段对账**（见 5.3）。
2. **没做账本**：理由见 5.3 末段。
3. **触发时刻的二次校验保留**：`handleAlarm` 会按当天数据重算槽位，找不到就作废
   （课被撤了 / 课表换了 / 提醒关了都不会再弹）。
4. **提前量 0 要额外宽限 3 分钟**：它的触发时刻**就是**上课时刻，而系统投递天然带几十毫秒延迟，
   按「已上课就不发」一刀切会永远不响。
5. **标题按实际剩余时间算**，不写死配置的提前量：闹钟晚到几分钟时显示「还有 8 分钟上课」，
   而不是骗人的「还有 15 分钟」。

### 10.3 真机验证（Redmi K60 至尊版 / Android 16 / HyperOS 3.0）

| 验证 | 命令/方式 | 结果 |
|---|---|---|
| 排上闹钟 | 写入 `enabled=true` → 冷启动 | `logcat`: `armed 9 slots, advance=15` |
| 时刻正确 | `dumpsys alarm` 解码 | 次日 07:45 / 13:45 / 09:45 … 全部 = 上课时刻 − 15 分钟，跨周（周一 11-02 07:45）也算对 |
| 每日重同步 | 同上 | `CLASS_REMINDER_RESYNC` → 次日 00:05 |
| 降级路径 | 精确闹钟未授权（本机 `appops` = default） | 闹钟带 `FLAG_ALLOW_WHILE_IDLE`，`window=+1h` —— 所以页面上的「可能延迟」不是客套话，**实测窗口可达 1 小时** |
| 通知内容 | 以应用身份显式广播槽位 key | id `4801`（4800+第1节），标题「还有 N 分钟上课」，正文「通信系统原理 · 国103」 |
| 渠道 | `dumpsys notification` | `class_reminder`，importance=4，与工作圈渠道分开 |
| 强制停止后自愈 | `am force-stop` → 冷启动 | 闹钟清零 → 重启后重新 `armed 9 slots` |
| 覆盖安装后自愈 | `pm install -r` 后**应用进程没起** | 仍有 9 个槽位 + 1 个重同步 → `MY_PACKAGE_REPLACED` 这条路真的走了（只监听开机的话这里会是 0） |

**结论：`window=+1h` 这条要写进产品话术。** 不给精确闹钟权限时，课前 15 分钟的提醒最坏可能晚到
一小时（等于没提醒）。所以页面把「精确提醒」放在权限自检的第二行、并用红色标出未开启状态，
而不是可选建议。

### 10.4 仍未验证

- 真机到点响铃（需要等到某节课前的时刻，或用户点「60 秒后测试」）；
- 寒暑假不响（需要改系统日期）；
- 改时区、开机、应用覆盖安装三种自愈（分别需要改设置 / 重启 / 重装）。

### 10.5 投递延迟：排期是对的，晚到是系统冻结（2026-10-28）

用户反馈「设了提前 15 分钟，实际提前 10 分钟就响了」。逐项核对下来**排期没问题**，问题在投递：

| 证据 | 结论 |
|---|---|
| `shared_prefs/lanhang_class_reminder.xml` → `advance_minutes=15`，文件 mtime = 10-27 20:53（在前一天晚上就写好了） | 设置没错 |
| `dumpsys alarm` 里 `CLASS_REMINDER_ALARM` 的 `origWhen`：07:45 / 09:45 / 13:45 …，`window=0 exactAllowReason=permission` | 排期 = 上课时刻 − 15 分钟，且是**精确**闹钟 |
| `dumpsys alarm` 的 Alarm Stats：`CLASS_REMINDER_ALARM  1 wakes 1 alarms, last -2h23m`（对照 dump 时刻 = **07:51:49**） | 当天唯一那条 07:45 的闹钟，系统 **07:51:49 才投递**，晚了 6 分 49 秒 |
| 同一份 stats 里小组件 `ACTION_MIDNIGHT` 的 `last` = **08:47**（它本该在 00:05 响） | 两个无关闹钟一起被拖到「用户拿起手机」的时刻 → 典型的**后台应用被冻结、解冻后补投** |

对应关系：07:51:49 投递 → `minutesLeft = ceil(8.18) = 9` → 通知标题写「还有 9 分钟上课」，
用户按墙上的钟算就是「提前 10 分钟」。**通知里的分钟数是按当下现算的，所以它没撒谎，
撒谎的是投递时刻。**

另外排除了一个容易怀疑的方向：作息表。教务处的 2025~2026 校历只有一张时间表
（第 5 节 14:00~14:45），与 `PeriodClock` 完全一致；2020~2022 那几版校历里的
「春秋冬季（10/1–4/30）第 5 节 13:30」已经作废，不是这里的问题。

**结论与对策**：精确闹钟权限只保证「系统愿意按点叫醒你」，不保证「冻结期间也叫」。
国产 ROM 的冻结优先级高于 `setExactAndAllowWhileIdle`。App 侧能做的只有：
① 把「电池优化」做成红色警示（提醒开着却未放行时），文案直说「后台被冻结时，提醒要等你拿起手机才补响」；
② 在 `handleAlarm` / 「60 秒后测试」里各打一行投递延迟日志，下次再报「又晚了」能一眼分清
是排期错还是投递延迟；③ 通知标题继续按当下现算分钟数（不改，这是唯一诚实的做法）。
真正的解法是用户把省电策略设为「无限制」+ 允许自启动。

### 10.6 课中提醒：**已删除**（2026-10-28 用户决定）

用户原话：「我正在上课我不需要被提醒还有多久下课」。理由成立 —— 课前提醒解决的是「别迟到」，
人已经在教室之后，再挂一条「还有 N 分钟下课」的通知/胶囊纯属噪音。

删除范围：`ClassReminderStore.inClassEnabled`、`ClassReminderNotify.showInClass`、
设置页「课中提醒」整行、4 条中英文案。

**边界闹钟保留**，因为它们现在服务两件与「课中提醒」无关的事：

| 时刻 | 现在做什么 |
|---|---|
| 上课那一刻 | ① 开上课勿扰（可选）② **撤掉课前那条通知** |
| 下课那一刻 | ① 恢复勿扰原档位 ② 再撤一次通知（第二道保险） |

① 里的「撤掉」是必须的：Android 16 上课前那条是 promoted **常驻胶囊**，用户滑不掉，
不收就会一直挂着「还有 N 分钟上课」，过了上课点就变成错信息。

### 10.6b 当时的实现记录（存档）

原本的课中提醒做法，留档以防将来要恢复：

- 上下课两条边界闹钟（`RC_BOUNDARY_BASE = 5300`，按 `5300 + (节次-1)*2 + 0/1` 分配）；
- 上课时刻把课前那条**用同一个通知 id 替换**成「正在上课 · 教室 · 15:40 下课」，
  剩余时间用 Chronometer 倒计时（`setUsesChronometer` + `setChronometerCountDown` + `setWhen(endAt)`），
  不逐分钟重推；下课撤掉；
- 连堂取 `courses.maxOf { it.end }`（第 5-6 节下课是 15:40，不是 14:45）。

### 10.7 次日课程提醒：**已删除**（2026-10-28 用户决定）

用户要求去掉「每晚 21:00 播报明天第一节课」。删除范围：`ACTION_NEXT_DAY` / `RC 5450` /
通知 id 4710 / `ClassReminderNotify.showNextDay` / `ClassReminderStore.nextDayEnabled` 与
`NEXT_DAY_HOUR` / 设置页那一行 / 5 条中英文案。

两处**必须一起做**的收尾（代码删了但状态还在）：

1. **系统里已经排好的那个闹钟**：`rearm` 里加 `cancelLegacyNextDay()`，按同一个 action 建
   `FLAG_NO_CREATE` 的 PendingIntent 把它撤掉（`PendingIntent` 匹配不看 extras，能命中），
   否则当晚 21:00 会白唤醒一次、广播过去没有任何分支处理。发过一版之后这段可删。
2. **SP 里的残留键**（`next_day_enabled` / `in_class_enabled` / `island_enabled`）：
   `ClassReminderStore.init` 里一次性清掉，且只在真有残留时写盘。留着无害，但将来若同名功能
   加回来、默认值不同，旧值会把它意外点亮。

保留的设计结论：**「明天没课」与「课表没加载」必须是两句话**——当时踩过这个坑（见 §10.7 原始实现），
将来重做时别再合并成一个 null 分支。

### 10.8 真机广播测试的一个坑（MIUI Greezer）

`run-as com.lanhang.lite am broadcast` 在**应用处于后台缓存态**时会被 MIUI 拦掉：

```
W BroadcastQueue: Greezer Denial: … need cached broadcast
```

不是我们的代码问题，也不是 receiver 没注册。**先把应用切到前台**再发广播即可。
这条也顺带印证了 §10.5 的结论：同一套冻结机制会推迟真实闹钟的投递。

### 10.9 状态栏「实时提醒」：官方实时动态通了，小米超级岛没通

结论先写：**Android 16 官方「实时动态通知」（Live Updates）在本机可用**，
状态栏会出现「还有 146 分钟上课」的胶囊（HyperOS 把它画成了岛的样子）；
**HyperOS 私有 `miui.focus.param` 这套模板在 HyperOS 3 上不渲染**。

#### 官方路线（默认走这条，所有 Android 16 设备都吃）

- `androidx.core` 1.13.1 → **1.17.0**（`setRequestPromotedOngoing` 1.16 才有，1.13.1 上没有；
  本机 gradle 缓存里已有 1.17.0，离线可构建）；
- Manifest 加 `POST_PROMOTED_NOTIFICATIONS`（普通权限，安装即授予）；
- 课前提醒：`setOngoing(true)` + `setRequestPromotedOngoing(true)` + `setWhen(上课时刻)`
  （胶囊里的倒计时由系统按 `when` 自己算）；不支持时系统忽略 flag，通知照常显示；
- **常驻的代价**：用户滑不掉，必须靠边界闹钟收。上课那一刻收（换课中提醒 / 收掉），
  下课再收一次；再加 `rearm` 里的 `cancelFinishedToday` 兜底（今天已上完的课那条一律收掉），
  防止边界被系统攒批错过时胶囊挂一整天。

#### 关键发现：还要一个 appop

`promotion` 除了普通权限，还受 appop 管：

```
cmd appops get com.lanhang.lite
POST_PROMOTED_NOTIFICATIONS: default; rejectTime=+38s ago     ← 新装是 reject，胶囊不出现
cmd appops set com.lanhang.lite POST_PROMOTED_NOTIFICATIONS allow
POST_PROMOTED_NOTIFICATIONS: allow; time=+3s ago             ← 立刻出现胶囊
```

所以设置页加了一行红字提示（`tvPromoteHint`，只在 API 36+ 且 op 不是 allow 时显示），
点它跳应用通知设置页。判断 op 用 `AppOpsManager.permissionToOp("android.permission.POST_PROMOTED_NOTIFICATIONS")`
现算 —— **SDK 里没有 `OPSTR_POST_PROMOTED_NOTIFICATIONS` 常量**（编译期 Unresolved reference），
硬编码 op 名一旦写错会静默返回 `MODE_ERRORED`。

#### 小米超级岛（HyperOS 私有协议）：**已删除**（2026-10-28 用户决定）

先说结论：**不做了**。`ClassReminderIsland.kt`、设置页那一行、`class_reminder_island` 渠道全部移除
（渠道在 `ensureChannel` 里做了一次性 `deleteNotificationChannel` 清理，本机已确认 `mDeleted=true`）。

保留这段记录，是因为「为什么不该做」比「怎么做」更有价值：

- 属性 `persist.sys.feature.island = 1`、extras 也完整，系统**认了**（`focusType=PARAMS`、
  `canShowFocus: true`），但 HyperOS 3.0.309 的渲染器拿不到内容：
  `requestFocusNotificationView … content: null` → `inflateFinishCallback = false`；
- 私有协议**没有成功回执**：`nm.notify()` 成功 ≠ 岛显示成功，App 无法判断，也就无法降级；
- 官方「实时动态」（上一节）在同一台机器上**能用**，且不挑厂商 —— 没有理由再养一条易碎的私有链路。

协议细节仍留在 `docs/lanhang-miuix-reminder-island-research.md`（含 412 行实现的逐段拆解），
万一将来 HyperOS 2 的设备需要，可以照那份文档重做，别再从头逆向。

## 11. 2026-11-05 重构：稳定事件 ID 与可重建计划

本次对照 Sleepy 的 `CourseNotificationScheduler`、`ReminderRescheduler` 和
`BackgroundReliabilityProbe` 的思路，修正了旧实现中最容易造成「有时通知、有时不通知」的
状态问题：

1. **槽位、通知、上下课边界统一使用稳定 key**：`epochDay-period` 不再使用窗口序号。
   旧实现的上下课边界只按节次分配 requestCode，跨天的同一节次会覆盖彼此；通知 id 也只按
   节次分配，重排时可能把不同日期视为同一条。
2. **计划账本用于全量对账**：`ClassReminderStore.armedSlotKeys` 记录最近一次重排的槽位集合。
   下一次重排先撤销旧集合，再安装新集合；换课表、改提前量、改时区、重启和应用升级都走同一条
   路径。账本只描述“应该清理哪些 PendingIntent”，不作为课程数据来源。
3. **兼容旧版本闹钟**：首次升级会清理旧的窗口序号槽位和旧的按节次边界闹钟，避免老版本
   残留广播继续触发。
4. **边界闹钟随计划一起重建**：不再等课前通知成功后才创建上下课边界。这样进程被杀、通知
   投递失败或设备刚重启时，仍能收起过期的常驻通知并恢复自动勿扰；边界处理本身仍会按最新课表
   二次校验。
5. **通知渠道仍然是“能力闸门”**：通知权限、应用总开关和 `class_reminder` 渠道任何一个
   不可用，都不会排空闹钟；用户意图保留在开关中，恢复权限后由统一 `rearm` 重建。

Sleepy 额外提供了可靠性探测和测试契约；本项目当前不引入新的依赖，而是把可验证状态写入
现有日志（`ClassReminder` / `ClassReminderNotify`），并继续使用开机、应用升级、时间变化、
时区变化和精确闹钟授权广播作为恢复入口。精确闹钟未授权时仍会降级为
`setAndAllowWhileIdle`，系统可能延迟，设置页必须继续明确展示这一能力差异。
