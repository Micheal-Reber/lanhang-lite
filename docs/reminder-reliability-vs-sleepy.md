# 课程提醒「不点开 App 就不弹通知」问题 × 与 Sleepy 的差异调研

- 日期：2026-11-10
- 起因：用户反馈「我这个软件每次不点开，就没有办法弹出上课通知」，要求对比 `github.com/lingion/sleepy` 给出调研报告。
- 调研方法：通读本项目 `reminder/` 全部源码与 `AndroidManifest.xml`；抓取 Sleepy main 分支源码
  （`CourseNotificationScheduler.kt`、`SleepyApp.kt`、`MainActivity.kt`、`WidgetUpdateWorker.kt`、
  `BackgroundReliabilityProbe.kt`、`ReminderRescheduler.kt`、`BatteryOptimizationIntents.kt`、
  `AndroidManifest.xml`、`FAQ.md`、`docs/architecture/migration-cource-reminder-reliability.md`）；
  对照 Android 官方文档：
  - 后台启动前台服务限制与豁免 <https://developer.android.com/develop/background-work/services/fgs/restrictions-bg-start>
  - 电源管理资源限额（**应用待机分桶对闹钟的限流表**）<https://developer.android.com/topic/performance/power/power-details>
  - 应用待机分桶 <https://developer.android.com/topic/performance/appstandby>
  - Doze 与 App Standby <https://developer.android.com/training/monitoring-device-state/doze-standby>
  - 广播 `exported` 语义 / `AlarmManager.setExactAndAllowWhileIdle` 的 FGS 豁免
- 局限：本次调研时 `adb devices` 为空，**没有真机实测数据**，根因部分是「代码事实 + 待验证假设」，
  §6 给出拿到设备后的验证步骤。

---

## 0. 结论速览

1. **调度骨架几乎一比一**。本项目 `reminder/` 本就是按 Sleepy 移植的：同样的请求码（1/2/3）、同样的
   「未来 7 天预排 + 每天 00:05 全窗口重同步」、同样的闹钟账本、同样的精确闹钟降级、同样的可靠性探针、
   同样的厂商省电页候选链。**差异不在调度算法。**
2. **Sleepy 没有根治这个问题**。它仓库里的 `docs/architecture/migration-cource-reminder-reliability.md`
   （2026-09-22）就是针对「App 不在前台时提醒不响」的调查文档，状态写着
   **「调查完成，待用户审阅；本文件不授权修改产品代码」** —— 方案（六阶段双轨迁移）尚未实施。
   所以「换成 Sleepy 就好了」不成立：Sleepy 的强项是**证据与引导**（探针、日志、厂商电池页、
   15 分钟周期唤醒），不是调度方案本身。
   它把问题拆成「**时间可靠性**（闹钟到底有没有被系统派发）」与「**展示可靠性**（派发了有没有显示）」，
   这个拆法本报告直接沿用。
3. **「点开 App」这一个动作在本项目里同时改变了 6 件事**（§1.1 表）。这 6 件事就是 6 条候选根因，
   任何一条被修好，症状就消失。真实根因大概率是其中 1–2 条的组合，而不是单一缺陷。
4. 有一个本项目特有的**自愈结构**：进程被闹钟拉起时，`App.onCreate` 会无条件全量重排
   （`App.kt:63 ReminderScheduler.scheduleAll()`）。所以「**只要还有一颗闹钟响过，7 天窗口就会被续上**」；
   反过来，**一旦一颗闹钟都不剩（force-stop / 重启没收到 BOOT / 排期整体失败），就再没有任何东西能自愈，
   只有用户点开 App 才恢复** —— 这正是用户描述的现象。
5. 🔴 **本次核对官方文档后新增的最值得注意的一条：Android「应用待机分桶」会直接给闹钟限流。**
   官方《Power management resource limits》的闹钟列写得很直白：
   `rare` 桶 **每小时最多 1 个闹钟**、`restricted` 桶 **每天只放行 1 个闹钟**（精确/非精确都算在这 1 个里）。
   本项目一天的 PendingIntent 数量是「每节课 1 颗（常常 6–10 颗）+ 今日摘要 + 明日预告 + 00:05 重同步」，
   **一旦下沉到 rare/restricted，绝大部分课前闹钟根本不会被系统派发** —— 而「启动 Activity」正是官方列出的
   把 App 拉回 `active` 桶的动作之一。这与「不点开就不响」在机制上完全对得上。
   官方同时写明：**用户手动放开电池优化会覆盖待机分桶的限制**，也就是我们可靠性卡里已经有的那条
   「电池优化白名单」—— 它可能是本问题性价比最高的一条用户侧解法。
   （次要但同向：`rare`/`restricted` 桶**网络也是 Disabled**，会让 §4-H2 的跨周课表补拉一起失败。）
6. **最短验证路径**：连上设备、**不打开 App**，先跑
   `adb shell am get-standby-bucket com.lanhang.lite`，再跑
   `adb shell dumpsys alarm | findstr lanhang`（§6）。
   两条命令就能把问题切成「分桶限流 / 没排上」与「排了但没响/没显示」两半。

---

## 1. 本项目提醒链路（代码事实）

| 环节 | 实现 | 位置 |
|---|---|---|
| 全量重排入口 ① | **每次进程冷启动** `scheduleAll()` | `App.kt:63` |
| 全量重排入口 ② | 开机 / 应用更新 `BootReceiver`（`exported="false"`，`BOOT_COMPLETED`+`MY_PACKAGE_REPLACED`） | `ReminderScheduler.kt:436`、manifest:324 |
| 全量重排入口 ③ | 课表刷新 / 提醒设置改动 → 300ms 防抖枢纽 | `ReminderRescheduler.kt`、`ScheduleRepository.kt:127` |
| 每日重同步 | 00:05 `setRepeating`（非精确）→ `BeforeClassScheduleReceiver`（goAsync） | `ReminderScheduler.kt:145/367` |
| 每日摘要 / 明日预告 | `setRepeating`（非精确），receiver 均 `goAsync` | 同上 `scheduleDailyAlarm` |
| 课前提醒 | 未来 7 天逐节 `setExactAndAllowWhileIdle`；无精确权限降级 `setAndAllowWhileIdle` | `ReminderScheduler.kt:197` |
| 闹钟账本 | `lanhang_alarm_ledger`（独立 SP，按「日期+起始节次」派生 requestCode） | `ReminderPrefs` / `armedKey` |
| 触发落地 | `BeforeClassNotifyReceiver`：**流体云模式** → `startForegroundService`，`catch(Throwable){}` 后直接 `return`；**横幅模式** → `ReminderNotify.sendBeforeClassBanner`（HIGH 渠道） | `ReminderScheduler.kt:387` |
| 排钟所需数据 | `ReminderData.ensureWeeksCovered(7)` → `ScheduleRepository.refresh(week)` → **需要网络 + miniapp 握手**，失败 `runCatching` 静默吞掉 | `ReminderData.kt:119` |
| **撤闹钟的自毁路径** | `resyncBeforeClassLocked` 第 192 行 `(previous + window).filterNot { it in desired }`：**加载不到数据的那些天，会把上一次已经排好的闹钟主动撤销**（`desired` 为空 → `previous` 全灭）。所以「课表读不出来」不是「少排几颗」，而是「把已有的也删掉」 | `ReminderScheduler.kt:192` |
| 回前台 | `MainActivity.onResume` → `reconcileFluidCloud()`（**点开 App 会立刻补出流体云卡片**） | `MainActivity.kt:702` |
| 时区/系统时间变化 | manifest **未注册** `ACTION_TIME_SET` / `ACTION_TIMEZONE_CHANGED`（Sleepy 的迁移文档把「时间/时区变化」列为幂等重排时机之一） | manifest:324-331 |
| 可靠性探针 | 通知权限 / 精确闹钟 / 电池白名单 / 小组件 / promoted，五行可点直达设置；厂商省电页候选链 | `ReminderReliability.kt`、`VendorLiveNotificationAdapters.kt:182` |
| 观测 | `reminder/` 包内**除厂商探针外零日志**（排钟、触发、投递全不可见）。唯一一条 `Log.d` 在 `FluidCloudService`，而诊断页的 logcat 采集是 `*:W`（**D 级采不到**）→ 现状等于全盲 | grep 结果、`Diagnostics.kt:84` |

### 1.1 「点开 App」到底改变了什么（症状的 6 个候选根因）

| # | 点开之后发生的事 | 不点开时的后果（对应假设） |
|---|---|---|
| 1 | `App.onCreate` → `ReminderScheduler.scheduleAll()` 全量重排 7 天窗口 + 每日/00:05 闹钟 | 排面已被清空/过期且没有任何自愈路径 → **H1** |
| 2 | 课表页有网 → `ensureWeeksCovered` 补拉到下一周 `schedule_w(N+1).json` | 跨周那几天 `coursesOn()` 返回空 → 闹钟被撤且不补 → **H2** |
| 3 | 进程启动 + Activity 可见 → 应用待机分桶回升到 `active` | 分桶沉到 `rare`/`restricted` → 闹钟被系统限流到 1/h、1/天 → **H0（新）** |
| 4 | `MainActivity.onResume` → `reconcileFluidCloud()`（前台允许启动 FGS） | 后台起 FGS 被拒且**没有横幅兜底** → **H3** |
| 5 | 从通知点进来 / 手动操作 → 通知权限与渠道被重新确认 | 权限/渠道被系统回收而无人察觉 → **H4** |
| 6 | 用户顺手清了后台/重启过 → `BootReceiver` 才有机会重建闹钟 | 重启后 `BOOT_COMPLETED` 没到 → **H7** |

---

## 2. Sleepy 对应实现（代码事实）

| 环节 | Sleepy 的做法 |
|---|---|
| 调度骨架 | 与本项目同款：RC 1/2/3、7 天窗口、00:05 重同步、账本 `sleepy_alarm_ledger`（**独立文件，刻意不参与云备份**）、`setExactAndAllowWhileIdle` 同款降级（`CourseNotificationScheduler.kt`） |
| 排钟数据源 | **Room 本地库**（`AndroidBeforeClassDataSource`）→ 排钟**零网络依赖** |
| 业务策略 | 节假日/调休 `HolidayReminderPolicyAdapter.decide()` 决定当天是否提醒；**多课表逐表提醒开关**（`resolveReminderTables()`）；触发时二次校验课表仍存在且开启 |
| requestCode | `RC_BEFORE_CLASS_BASE + courseId`（**一门课一颗**，跨周复用、只保留最早一次）；本项目是「日期+节次」→ 每周各一颗 |
| 冷启动 | `SleepyApp.onCreate` **不直接 scheduleAll**（只注册防抖枢纽、回前台对账流体云/勿扰、`WidgetUpdater.schedule`）；`MainActivity.onCreate` 也不排钟 |
| 周期后台唤醒 | **WorkManager `WidgetUpdateWorker`，每 15 分钟**：刷小组件 + `ensureActiveFluidCloud()`（`WidgetUpdateWorker.kt`）。本项目 **0 个周期后台任务** |
| 开机恢复 | `BootReceiver` **`exported="true"`**，动作同为 `BOOT_COMPLETED`+`MY_PACKAGE_REPLACED`；顺带无条件重排勿扰与课程边界闹钟 |
| 可靠性 | `BackgroundReliabilityProbe`（多一个厂商实时卡片三态 `VendorCapabilityState`）+ `BatteryOptimizationIntents`（厂商省电页候选链，本项目已移植同款） |
| 观测 | `BeforeClassNotifyReceiver` 有 `Log.w/d`（权限被拒、开关关闭、流体课表不匹配、FGS 启动失败）；迁移文档规划了完整事件链（expectedAt/receiverAt/notifyAt/vendor/fallbackUsed…） |
| 通知 | `Application.onCreate` 会先 `cancel` 上一条课前通知；每日摘要带 `setTimeoutAfter` 到次日零点 |
| 官方口径 | FAQ：「提醒在设备本地用 AlarmManager 调度……**通知、精确闹钟权限和省电策略仍可能影响送达**」 |
| 关键状态 | `docs/architecture/migration-cource-reminder-reliability.md`：**调查完成、待审阅、未授权改代码**；明确把问题拆成「时间可靠性」与「展示可靠性」，提出 19 条能力账本 + 六阶段迁移，**尚未实施** |

---

## 3. 差异清单

### A. 会直接影响「不点开就不响」的架构差异

| # | 差异 | 本项目 | Sleepy | 影响 |
|---|---|---|---|---|
| A1 | **排钟的数据来源** | 按周服务端缓存，跨周必须在后台联网补拉 `schedule_w(N+1).json`（要 miniapp 握手 + ldapToken + Cookie），失败静默 | Room 本地库，离线即可排满 | 本项目**跨周/补拉失败那一整周可能没有闹钟**，点开 App 立即补上 → 与症状高度吻合 |
| A2 | **周期性后台唤醒** | 无任何周期任务（更新检查也刻意改成「打开 App 时查」） | WorkManager 每 15 分钟（刷 widget + 流体云状态对账）+ 系统 widget 周期更新 | Sleepy 进程被杀后仍会被周期拉起；本项目**除了闹钟与用户点开，没有任何自启路径** |
| A3 | **冷启动行为** | `App.onCreate` 无条件全量重排 | 冷启动不排钟（只做状态对账） | 本项目的「点开就好」就来自这里；同时也是唯一的兜底恢复点 |
| A4 | **流体云失败的降级** | `startForegroundService` 失败被 `catch(Throwable){}` 吞掉，**直接 return，没有横幅兜底** | 同样无兜底（无 try/catch，抛异常=这次提醒丢失），但有 15 分钟 worker 反复 reconcile | 后台启动前台服务受限时本项目**静默什么都不显示**；用户点开 App 走 `onResume` 对账（前台允许）→ 立刻出现。**注意官方口径**：`setExactAndAllowWhileIdle` 触发的接收器启动 FGS **属于官方豁免**（"Alarms scheduled via this API will be allowed to start a foreground service even if the app is in the background"），所以**精确闹钟权限正常时这条在原生 Android 上不成立**；真正会踩中的是：① 精确闹钟权限被收回 → 降级成 `setAndAllowWhileIdle`（**非精确，不在豁免内**）；② OEM 未实现该豁免。**但无论哪种，都没有横幅兜底，这是确定的缺陷** |
| A5 | **可观测性** | `reminder/` 链路零日志 | 接收器有日志 + 规划中的结构化事件链 | 出问题只能猜；Sleepy 的做法是先让链路可证明 |
| A6 | **闹钟的自我撤销** | 数据加载失败的那些天，会把**上一次已经排好的**闹钟一并 cancel（`ReminderScheduler.kt:192`），然后把账本写成空 | 以 Room 本地库为源，排钟路径上没有「联网失败」这一态 | 本项目把「课表读不出来」从**少排几颗**放大成**清空已有排面**；补拉失败一次，接下来 7 天窗口就空了，直到下次点开 App |
| A7 | **系统级闹钟限流（待机分桶）** | 无任何对策（可靠性卡里有电池白名单入口，但没有分桶探针、也没有把两者关联起来） | 同样没有分桶对策（其 15 分钟 WorkManager 周期任务会顺带把进程拉活，**间接**改善分桶） | 官方限流表：`rare` 1 个/小时、`restricted` **1 个/天**。本项目一天 8–12 个 PendingIntent，分桶一沉就全军覆没；打开 Activity 拉回 `active` 后立刻恢复 |

### B. 本项目比 Sleepy 更好的地方

- **B1 `goAsync` 覆盖更全**：每日摘要 / 明日预告 / 00:05 重同步三个 receiver 都用 `goAsync`；
  Sleepy 的 `DailyNotifyReceiver`/`TomorrowNotifyReceiver` 是 fire-and-forget 协程，它自己的迁移文档
  把这条列为风险（「广播生命周期结束后工作可能被中止」）。
- **B2 冷启动必排 + 幂等账本**：进程一旦被任何原因拉起就自动修复排面，Sleepy 没有这个自愈。
- **B3 `BootReceiver` 用 `exported="false"`**：暴露面更小，且**系统广播仍会送达**
  （Android 文档：`false` 时仍可接收来自系统、同应用、同 UID 的广播）；Sleepy 写的是 `true`。
  两者功能等价，本项目写法更安全 —— 也说明**「收不到开机广播」不是 exported 写错导致的**。
- **B4 不做后台周期轮询**：对齐 AGENTS「不做打开 App 自动认证、不做后台保活」的取舍，更省电；
  代价就是 A2。

### C. 功能差异（与本 bug 无直接关系）

节假日/调休提醒策略、多课表逐表提醒开关与合并摘要、每日议程页、课前分钟 1–999 自由输入、
调课影响提醒、**JUnit 单测**（Sleepy 有 `CourseNotificationSchedulerTest` 等，本项目 0 测试）。

### D. 许可风险（必须单独提）

Sleepy 是 **GPL-3.0**，本项目 `LICENSE` 是 MIT。AGENTS §5「GPL/AGPL 一律不用」是针对依赖的，
但**逐行移植 GPL 代码进 MIT 仓同样会带来传染性风险**（本仓 `reminder/` 已经是移植产物）。
后续修复建议**只对齐行为、独立实现**，不要再继续逐行搬运。

---

## 4. 根因假设（按可能性排序）

> 前提：用户已经打开过提醒页、开关是开的、通知权限已授（否则「点开也不会响」）。

### H0 应用待机分桶把闹钟限流掉了（本次新增，与症状吻合度最高）
- 机制：官方《Power management resource limits》按「应用待机分桶」限制**闹钟派发频率**——
  `frequent` 及更靠后的桶都有额度上限，`rare` **每小时最多 1 个**，`restricted`（Android 12+ 新增）**每天只放行 1 个**，
  且这 1 个**精确或非精确都算**；同时 `rare`/`restricted` 的**网络也是 Disabled**（会连带打掉 H2 的补拉）。
  这些限制**只在电池供电时生效**。
  本项目一天要排：每节课 1 颗（常 6–10 颗）+ 今日摘要 + 明日预告 + 00:05 重同步 ≈ **10 个 PendingIntent**，
  分桶一沉，绝大多数课前闹钟**根本没被系统派发**（不是迟到，是不发）。
  官方列出的**升桶动作**里就有「Launches an activity」—— 用户一打开 App，分桶回 `active`，闹钟立刻恢复正常，
  **正好解释「不点开就不响」**。
- 为什么本项目比 Sleepy 更容易中：Sleepy 的 15 分钟 `WidgetUpdateWorker` 会周期性把进程拉活，
  对分桶有**间接**的抑制作用；本项目刻意不做周期后台任务（AGENTS 的取舍），代价就是分桶完全靠用户点开。
- 佐证：官方写明「用户手动放开电池优化会覆盖待机分桶限制」—— 我们可靠性卡里那条电池白名单就是这条的入口，
  但**现在没有文案告诉用户它同时解决的是「闹钟不发」**。
- 验证（**全程不要点开 App**）：
  ```powershell
  adb shell am get-standby-bucket com.lanhang.lite   # rare / restricted = 假设成立
  adb shell dumpsys deviceidle | findstr -i lanhang  # 是否已入电池白名单
  adb shell dumpsys alarm | findstr /i lanhang        # 分桶限流时会看到「只有 1 个」
  ```
  对照组：**点开一次 App 再跑一遍**，`dumpsys alarm` 里课前闹魂数量应从个位数变回 8+ 颗、bucket 变 `active`。

### H1 闹钟根本不在系统里（次可能）
- 机制：HyperOS 清后台/强停、重启后 `BOOT_COMPLETED` 被拦（小米默认限制自启动）、或 00:05 重同步
  一次都没成功过 → 7 天窗口到期后排面为空；本项目唯一「必然重排」的时机是进程启动，于是只有点开才恢复。
- 佐证：这与 §0.4 的自愈结构完全一致。
- 验证（**全程不要点开 App**）：
  ```powershell
  adb shell dumpsys alarm | findstr /i lanhang        # 有没有排期、什么时间
  adb shell am get-standby-bucket com.lanhang.lite    # 必须是 active/working_set，否则先按 H0 处理
  adb shell dumpsys deviceidle | findstr -i lanhang   # 是否在白名单
  ```
  没有 `BeforeClassNotifyReceiver` 的排期 = 假设成立 → 走 §5 P0/P1。

### H2 跨周课表补拉失败（结构性，Sleepy 没有这个问题）
- 机制：00:05 在后台补拉下一周课表需要网络 + miniapp 握手（ldapToken 约 2h 过期、`_uuid` 只在内存），
  `ensureWeeksCovered` 失败被 `runCatching` 吞掉 → 下一周整周 `coursesOn()` 返回空 →
  **`ReminderScheduler.kt:192` 把上一次排好的那些天的闹钟主动撤销**（不只是「少排几颗」）→
  用户点开 App 触发 `App.onCreate` 排钟 + 课表刷新 → 又好了。
  **症状是「每周固定复现几天」而不是「永远不响」**。
- 放大器：H0 的 `rare`/`restricted` 分桶**网络是 Disabled**，会让这条补拉在最需要它的时候必然失败。
- 验证：
  ```powershell
  adb shell run-as com.lanhang.lite ls files          # 看 schedule_w*.json 有没有下一周的
  adb logcat -s ScheduleRepository MiniappApi          # 补拉是否报错（当前 reminder 链路无日志）
  adb shell run-as com.lanhang.lite cat shared_prefs/lanhang_alarm_ledger.xml   # 账本是不是空的
  ```

### H3 提醒形态选了「流体云」，后台 FGS 启动被拒
- 机制：Android 12+ 后台启动前台服务受限；异常被吞、且**不回退横幅** → 什么都没有。
  用户点开 App 走 `onResume → reconcileFluidCloud()`（前台允许）→ 卡片立刻出现。
- ⚠️ **官方口径修正（本次核对文档后）**：`setExactAndAllowWhileIdle` 触发的接收器启动 FGS
  **属于官方豁免**，原生 Android 上「闹钟一响就 `ForegroundServiceStartNotAllowedException`」**通常不成立**。
  真正会踩中的只有两种：① 精确闹钟权限被收回 → 降级 `setAndAllowWhileIdle`（**非精确，不在豁免内**）；
  ② OEM 未实现该豁免（国产 ROM 常见）。
  **但无论哪种，缺横幅兜底是确定的缺陷**，这条仍然该修。
- 验证：提醒页确认形态；`adb shell appops get com.lanhang.lite SCHEDULE_EXACT_ALARM`；
  `adb logcat -d | findstr /i "ForegroundServiceStartNotAllowed"`；
  设置页「测试投放」在后台能否复现。

### H4 通知被勿扰 / 渠道 / 展示层吞掉
- 机制：「上课自动勿扰」进/出配对闹钟缺一颗时可能卡在开；或渠道被用户关掉。
- 验证：
  ```powershell
  adb shell settings get global zen_mode
  adb shell dumpsys notification --noredact | findstr /i lanhang
  ```
  注意区分：`dumpsys alarm` 有排期、`dumpsys notification` 没有记录 = 投递层；有记录但不可见 = 展示层。

### H5 精确闹钟权限被收回
- 降级 `setAndAllowWhileIdle` 仍能穿透 Doze，但排期可能合批推迟。
- 验证：`adb shell appops get com.lanhang.lite SCHEDULE_EXACT_ALARM`

### H6 Doze 让 `setRepeating` 一直被延后（已由官方文档确认机制）
- 官方 Doze 文档：Doze 会「**defer standard AlarmManager alarms**」，只有 `setAndAllowWhileIdle` /
  `setExactAndAllowWhileIdle` / `setAlarmClock` 能在 Doze 里发；而 `setRepeating`（本项目的 00:05 重同步、
  今日摘要、明日预告）**属于标准闹钟** → 熄屏过夜时会被推迟到维护窗口，甚至整个早上都不发。
- 次因但会自我放大：课前闹钟是 `setExactAndAllowWhileIdle`，不依赖 00:05 才存在；
  但 **00:05 是唯一的窗口续期路径**，它一直被推迟 → 7 天窗口到期后没有新闹钟接上 → 恶化成 H1/H2。
- 验证：`adb shell dumpsys alarm | findstr -A6 BeforeClassSchedule` 看 `when=` 与 `repeatInterval`；
  早上 00:05 之后立刻查，看它有没有被顺延。

### H7 小米不投 `BOOT_COMPLETED`
- 重启后必须点开一次。验证：重启后立刻 `dumpsys alarm`（别先开 App）。

**需要你确认的四件事**（决定优先查哪条）：
1. 提醒形态是**横幅**还是**流体云**？（默认横幅）
2. 现象是**所有提醒都不响**，还是**每周跨周那几天不响**？
3. 复现条件是**清后台/重启之后**，还是**一直待在后台也这样**？
4. 「设置 → 上课提醒 → 后台可靠性」那几行现在**是不是全绿**？尤其「电池优化白名单」那条
   （它同时决定 H0 分桶与 H1 Doze 白名单，是唯一一条用户自己就能改的）。

---

## 5. 修复建议

### P0（不新增依赖，可直接做）
1. **给提醒链路埋点**：排钟成功（数量/时间范围）、排钟失败、receiver 进入、notify 投递、FGS 失败
   写入 `diagnostics.log`（沿用脱敏约定）。这是把「猜」变成「看」的唯一手段，
   对应 Sleepy 迁移文档的「阶段 0：建立基线」。
   ⚠️ **落点要选对**：诊断页采集的 logcat 是 `logcat -d --pid=… -t 500 *:W`（`Diagnostics.kt:84`），
   **D 级采不到**；`FluidCloudService` 现有那条 `Log.d` 因此是死的。要么写 `Log.w`，要么直接 append 到
   `diagnostics.log`。
2. **流体云失败必须回退横幅**：`startForegroundService` 的 catch 里继续走 banner 分支，
   而不是静默 `return`；并把失败原因记进诊断。这是 Sleepy 迁移文档「标准通知永远可用 / 增强失败立即回退」
   那条硬约束，两边目前都没做到。
3. **00:05 改成自续期一次性精确闹钟**（排完明天自己再排一颗 `setExactAndAllowWhileIdle`），
   摆脱 `setRepeating` 属于「标准闹钟」、在 Doze 下被无限推迟的天花板（H6）；仍不新增权限
   （无精确权限时照旧降级）。每日摘要/明日预告同理可顺带评估。
4. **补拉失败可见化**：连续两次跨周补拉失败 → 提醒页可靠性卡出红条「课表未同步，跨周提醒可能缺失」。
   同时**撤销逻辑要留一手**：数据加载失败的那些天不要 cancel 已有闹钟（`ReminderScheduler.kt:192`），
   保留旧排面直到确认新数据可用 —— 现在是「读不出来就清空」。
5. **把「电池优化白名单」的文案说清楚**：官方写明**用户手动放开电池优化会覆盖待机分桶限制**，
   这一条同时对付 H0（分桶限流）与 H1（Doze 白名单）。现在可靠性卡只把它列成五行之一，
   应该在**整页置顶**并写明「不开 = 闹钟会被系统限流到每小时/每天 1 个」。
6. **打开 App 时主动对账**：冷启动已有 `scheduleAll()`，再加一条「账本为空且开关是开的」告警提示，
   避免用户在毫无提示的情况下整周收不到。

### P1（需要你点头）
7. **可靠性探针加一行「应用待机分桶」**：`UsageStatsManager.getAppStandbyBucket()` 读本包**不需要
   `PACKAGE_USAGE_STATS` 权限**（API 28+，minSdk 26 需加版本判断），把 `rare`/`restricted` 直接翻成人话
   「系统已把你的闹钟限流到每小时 1 个 / 每天 1 个」。这是 H0 唯一能在 App 内自证的手段，
   也是把「点开才响」变成「用户看得见原因」的一步。
8. **引入 `androidx.work:work-runtime` 做低频健康检查**（每日 1 次：校验账本、补拉下周课表、
   检查精确闹钟/通知权限；外加每周 1 次跨周预拉）。
   - 按 AGENTS §5 属**新增依赖**，须你明确同意：官方 Jetpack（不算第三方）、Apache-2.0、
     体积约几百 KB、minSdk 26 无冲突。
   - 语义对齐 Sleepy 的 15 分钟 worker，但**频率低得多**（它 15 分钟一次明显偏密，
     它自己的迁移文档也在质疑这个功耗）。**副作用是周期任务会把进程拉活，对 H0 分桶有间接抑制** ——
     这是它除了「补拉课表」之外的第二重价值。
   - 若你维持「不引 WorkManager」的取舍，替代方案是用现有的 00:05 闹钟自续期 + 更早的窗口（7→14 天）。
9. **厂商「自启动管理」引导**：现在只有电池白名单厂商页，缺 HyperOS/MIUI 自启动、
   后台弹出界面这两个开关的入口与文案（H1/H7 的直接对策）。
10. **开机后自检**：BOOT 后 `dumpsys` 校验不到预期闹钟就重排，并补 `QUICKBOOT_POWERON` 等厂商 action；
    顺带补 `ACTION_TIME_SET` / `ACTION_TIMEZONE_CHANGED` 两个重排时机。

### P2（需要你拍板，涉及既有红线）
11. **错过提醒的补发**：Sleepy 明确排除不做，我们也没有；做之前要确认产品语义。
12. **可靠性状态条**：把探针结果收敛成提醒页顶部一条状态（缺什么直接说、点一下去补）。
13. **单测**：`armedKey` / `resyncBeforeClass` 的 diff / `PeriodClock` 都是纯函数，
    加 `testImplementation(junit)` 需按 AGENTS 批准依赖。

### 实施状态（2026-11-09）
- ✅ **P0-1～P0-6 全部完成**（埋点 `ReminderLog` → `diagnostics.log`；流体云失败回退横幅；
  三类闹钟改自续期一次性 `setExactAndAllowWhileIdle`；撤销留一手续 `unknownDates`/`dateOfCode`；
  电池白名单置顶红条 + 分桶文案；`scheduleLooksLost()` 丢排钟告警）。
- ✅ **P1-7 完成**（`UsageStatsManager.appStandbyBucket`，API 28+ 才显示该行）。
- ⚠️ **P1-10 部分完成**：补了 `TIME_SET` / `TIMEZONE_CHANGED` 重排；`QUICKBOOT_POWERON`
  与「BOOT 后 dumpsys 自检」未做。
- ❌ 未做：P1-8（WorkManager，需批依赖）、P1-9（厂商自启动引导）、P2-11/12/13。

真机实测（2026-11-09，HyperOS）：`am get-standby-bucket` = **5（EXEMPTED，不受限流）**；
`dumpsys alarm` 里四个 receiver 全部 `repeatInterval=0` + `exactAllowReason=policy_permission`
（= 已是自续期精确闹钟，不再是 `setRepeating`）；`diagnostics.log` 出现
`arm-daily / arm-resync / arm-before-class / resync | covered=true unknown=0`。

### 许可
以上修复**只对齐行为、不搬运 Sleepy 代码**（GPL-3.0 vs 本仓 MIT）。

---

## 6. 验证命令清单（设备连上，全程不要点开 App）

```powershell
$adb = "E:\dev\android-sdk\platform-tools\adb.exe"
$pkg = "com.lanhang.lite"

# ★ 0) 分桶：H0 的分水岭，先跑这条
& $adb shell am get-standby-bucket $pkg      # rare / restricted → 闹钟被限流到 1/h 或 1/天

# ★ 1) 排面：有没有闹钟、几颗、什么时候响 —— 第二条分水岭
& $adb shell dumpsys alarm | findstr /i lanhang
#    正常：8+ 颗 BeforeClassNotifyReceiver + 1 颗 BeforeClassSchedule + 每日摘要
#    只剩 1 颗 → H0 分桶限流；0 颗 → H1/H2/H7 排钟侧

# 2) 精确闹钟授权 / Doze 白名单
& $adb shell appops get $pkg SCHEDULE_EXACT_ALARM
& $adb shell dumpsys deviceidle | findstr -i $pkg

# 3) 通知是「没投递」还是「投了看不见」
& $adb shell dumpsys notification --noredact | findstr /i lanhang

# 4) 勿扰是否卡住
& $adb shell settings get global zen_mode

# 5) 触发链路（H3/H4 关键字）
& $adb logcat -d | findstr /i "BeforeClassNotify ForegroundServiceStartNotAllowed FluidCloud ReminderScheduler"

# 6) 跨周课表有没有补上 + 闹钟账本还剩多少
& $adb shell run-as $pkg ls files
& $adb shell run-as $pkg cat shared_prefs/lanhang_alarm_ledger.xml
```

**对照实验（最有说服力的一步）**：上面 0/1 跑完记下数字 → **点开一次 App** → 再跑一遍 0/1。
若 bucket 从 `rare/restricted` 变 `active`、闹钟从 1 颗变 8+ 颗，H0 直接坐实。

判定树：
- **bucket = rare/restricted** → H0：先做 P0-5（电池白名单置顶 + 文案）与 P1-7（分桶探针）。
- **bucket 正常但没有排期** → H1/H2/H7（排钟侧）：看账本与 `schedule_w*.json`，走 P0-1 埋点、P0-4 撤销留一手。
- **有排期但到点没记录** → 投递侧（force-stop / standby / Doze；对照 `dumpsys alarm` 的 `when=` 是否被顺延 → H6）。
- **有通知记录但看不见** → 展示侧（渠道 / 勿扰 / 厂商拦截）。
- **`dumpsys alarm` 只剩 1 颗且不在 rare/restricted** → 检查是不是刚被 `resyncBeforeClassLocked:192` 撤掉
  （`lanhang_alarm_ledger.xml` 会是空的）→ H2。

---

## 7. 与 Sleepy 的一致性核对表（可当回归清单）

| 检查项 | 本项目 | Sleepy |
|---|---|---|
| 7 天预排 + 00:05 重同步 | ✅ | ✅ |
| 精确闹钟降级 `setAndAllowWhileIdle` | ✅ | ✅ |
| 闹钟账本独立持久化 | ✅ `lanhang_alarm_ledger` | ✅ `sleepy_alarm_ledger` |
| 开机/更新重排 | ✅ | ✅ |
| 可靠性探针（通知/精确闹钟/电池/小组件/promoted） | ✅ | ✅（多厂商三态） |
| 厂商省电页候选链 | ✅ | ✅ |
| `goAsync` 覆盖每日与重同步 receiver | ✅ | ❌（其文档自列为风险） |
| 冷启动全量重排 | ✅ | ❌ |
| 周期性后台唤醒（WorkManager） | ❌ | ✅ 15min（副作用：间接抑制待机分桶下沉） |
| 排钟零网络依赖（本地库） | ❌ | ✅ |
| 应用待机分桶限流的对策 | ❌ | ❌（靠 15min worker 间接缓解） |
| 数据加载失败时撤销已有闹钟 | ⚠️ 会（`ReminderScheduler.kt:192`） | 本地库，无此路径 |
| `setRepeating` 的 00:05/每日摘要换自续期精确闹钟 | ❌ | ❌（同一债务） |
| 节假日/调休提醒策略 | ❌ | ✅ |
| 多课表逐表提醒 | ❌ | ✅ |
| FGS 失败回退标准通知 | ❌ | ❌（两者都缺，属共性债务） |
| 链路日志/事件账本 | ❌ | 部分日志 + 规划中方案 |
| 单元测试 | ❌ | ✅ |
