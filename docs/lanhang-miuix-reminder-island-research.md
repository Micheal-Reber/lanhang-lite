# Lanhang-Lite-Miuix 的上课提醒与「灵动岛」调研

调研对象：`github.com/Nuclear-Potatoes/lanhang-lite-miuix`（**MIT**），本地快照
`.workbuddy/tmp/miuix/`，最近提交 `49e7672 feat(1.1.3) … 上课提醒复刻 Nexio 全套`。
考察文件：`schedule/ClassReminder.kt`(554)、`ClassReminderIsland.kt`(412)、
`ClassReminderPlan.kt`(127)、`ClassReminderStore.kt`(165)、`ClassDnd.kt`(72)、
`ClassReminderScreen.kt`(717)、`AndroidManifest.xml`、`AGENTS.md §32–33`、`VERSION.md`。

---

> **后续（2026-10-28）**：本文的岛已经被实现并**再次移除**。
> 真机实测 HyperOS 3.0.309 不渲染这套模板（`content: null` / `inflate=false`），
> 而官方「实时动态」在同机可用且不挑厂商，所以最终只保留官方那条。
> 本文保留作协议档案，不再代表当前实现。

## 0. 一句话结论

这个仓库是**我们项目的 Compose/Miuix 重写分支**（`com.lanhang.miuix`，AGENTS.md 的行文、
`PeriodClock`、窗口预排 + 全量对账都是同一套血脉），它把 Nexio 的「超级岛 + 课中提醒 +
次日提醒 + 上课勿扰」整套搬了进来。

对我们有两条实质价值：

1. **许可证障碍消失**。Nexio 是 AGPLv3，只能借鉴字段、不能抄代码；这份是 **MIT**，
   `ClassReminderIsland.kt`（412 行）可以直接搬过来改。
2. **协议本身已三方互验**。它的字段与我们 2026-10-27 那份 Nexio 调研逐项对得上
   （`templateNo:2` / `timerInfo.timerType:-1` / `islandTimeout:3600` / `enableFloat`…），
   说明这套私有 extras 至少跨两个 App、跨两个 HyperOS 版本是稳的。

但**「能抄」不等于「该做」**——第 5 节给出顺序建议。另外它同样**没有**解决我们昨天定位到的
「闹钟晚到 7 分钟」问题（见 4.3），这一点不能指望它。

---

## 1. 它比我们现在多做了什么

| 能力 | 我们（lanhang-lite 0.6.0） | 它（1.1.3） |
|---|---|---|
| 课前提醒 | ✅ 窗口预排 + 全量对账 | ✅ 同一套（同源） |
| 提前量选项 | 0/5/10/15/20/30 | 加 **45/60** |
| 测试提醒 | 立即（`notifyTest`）+ 60 秒后（走真闹钟） | **只有立即**，理由：60 秒那个「点完没反应，像坏了」 |
| 上课那一刻 | ❌ 无 | ✅ 边界闹钟 → 岛切「已上课」/ 发课中通知 |
| 下课那一刻 | ❌ 无 | ✅ 边界闹钟 → 收岛 / 恢复勿扰 / 撤课中通知 |
| 课中提醒 | ❌ | ✅ 全程 or 距下课 5/10/15 分钟开始 |
| 次日课程提醒 | ❌ | ✅ 每晚 19–23 点整点，播报第二天第一节 |
| 上课自动勿扰 | ❌ | ✅ 三档（ALARMS / PRIORITY / NONE），记原档位、下课恢复 |
| 超级岛 | ❌ | ✅ 课前倒计时 → 已上课 → 下课收起 |
| 权限自检 | 通知 / 精确闹钟 / 电池优化 | 通知 / 精确闹钟 / **勿扰** / 电池优化 |

它自己明确「不移植」的东西（`AGENTS.md §33.4`，态度值得学）：假日数据、分享卡片、Shizuku 提权、
AI 精简、教室标签——理由统一是「没有真实数据源，做出来就是假功能」。

---

## 2. 「灵动岛」到底怎么发出来的

**没有任何 SDK、没有自绘**。一条普通 `Notification`，在 extras 里塞两样东西，
HyperOS 收到后自己用岛渲染：

```kotlin
notification.extras.putString("miui.focus.param", json)          // 卡片内容 + 倒计时 + 模板
// 以及 build 之前：
builder.addExtras(Bundle().apply {
    putBundle("miui.focus.pics", Bundle().apply {
        putParcelable("miui.focus.pic_app_icon", icon)
        putParcelable("miui.focus.pic_app_icon_dark", icon)
        putParcelable("miui.focus.pic_small", icon)
        putParcelable("miui.focus.pic_small_dark", icon)
    })
})
```

JSON 里的 `"pic": "miui.focus.pic_small"` 就是**按上面这几个 key 去 Bundle 里取图**的。

`miui.focus.param` 的骨架（`ClassReminderIsland.buildParams`）：

| 段 | 字段 | 我们该照抄的值 |
|---|---|---|
| 顶层 | `business` / `protocol` | `"course_reminder"` / `1`；官方必填的运营标识 |
| | `enableFloat` | 课前 `true`（弹悬浮胶囊），课中 `false` |
| | `islandFirstFloat` | 课前 `false`、课中 `true`（先更新岛、不打扰） |
| | `updatable` / `sequence` | `true`；`AtomicLong` 单调递增，重启后不乱序 |
| | `aodTitle` | 息屏显示用的短标题（可关，见 §3.3） |
| `baseInfo` | `type:2`、`title`、`content`、`showDivider` | 卡片正文；配色是**硬编码 hex**（含 `*Dark` 两套） |
| `hintInfo` | `type:2`、`timerInfo`、`subTitle` | 倒计时区；`subTitle` 放教室 |
| `param_island` | `islandProperty:1`、`islandTimeout:3600` | 一小时兜底自动收起 |
| 大岛 `bigIslandArea` | `templateNo:2`、`imageTextInfoLeft`、`sameWidthDigitInfo` | 左侧文字 + 右侧等宽倒计时 |
| 小岛 `smallIslandArea` | `picInfo{pic, picDark}` | 缩略态只放图标 |

**倒计时不自己刷**：

```json
"timerInfo": { "timerType": -1, "timerWhen": <上课毫秒>, "timerTotal": 0, "timerSystemCurrent": <当前毫秒> }
```

`timerType:-1` + `timerWhen` 交给系统 Chronometer，App 只需在状态变化时推一次。
正计时用 `timerType:0`。这条我们旧调研里也验证过，字段完全一致。

---

## 3. 三个必须照抄的「坑」

### 3.1 课前 / 课中必须是**两个通知 id**

`ID_COUNTDOWN = 5003`、`ID_STARTED = 5004`。原因写在注释里：**同 id 更新时岛框架当成静默替换，
Chronometer 会卡在 00:00**。所以「已上课」不是改课前那条，而是发新的、再把旧的 cancel 掉。

### 3.2 支持判定只能靠反射读系统属性

```kotlin
Class.forName("android.os.SystemProperties")
    .getMethod("getBoolean", String::class.java, Boolean::class.javaPrimitiveType)
    .invoke(null, "persist.sys.feature.island", false) as Boolean
```

读不到就 `false`，一律 `runCatching` —— **不支持时整条链路回落到普通通知，绝不因此丢提醒**。
回调接口是 `notifyPreClass(...): Boolean`（true = 岛已发，false = 调用方自己发普通通知）。

**本机实测**（Redmi K60 至尊版 / HyperOS 3.0 / V816 / Android 16 / SDK 36）：
`persist.sys.feature.island = 1` → 这条路在我们的目标机型上**是可见的**，不是空谈。

### 3.3 缩略态 / 息屏标题是「确定性精简」，不是 AI

`aodOf()` 把「综合楼南310」→「综南310」：把「教学楼/综合楼/实验楼/图书馆/体育馆/阶梯教室/
多媒体教室/教室」各自取首个字、去掉 `-`、`栋`、空格，再取前 6 个字。四档口径
（原始 / 精简地点 / 精简课程 / 两者）纯规则、可复现。**不要换成模型生成**——既不稳定也没必要。

---

## 4. 调度层：和我们同源，但有两处值得讨论

### 4.1 一样的部分

窗口预排（7 天、`MAX_SLOTS=64`）+ 全量对账 + 每日 00:05 重同步 + `epochDay-节次` 作 key +
`MY_PACKAGE_REPLACED` 自愈——都跟我们 0.6.0 的做法一致，说明这套结构经受住了第二个人的重写。

### 4.2 不一样的两处

- **周次算法**：它用「本周一 + delta 周」现算（`ChronoUnit.WEEKS.between(todayMonday, date.with(MONDAY))`），
  我们走 `ScheduleWeek.rawWeekOf`（学期外返回 null）。我们的更直白，能直接判假期；它的
  `semesterWeekOf` 也做了 `null` 边界，两者等价，**不必改**。
- **边界闹钟的码段**：槽位 5000、上下课 5300、课中 5600、次日 5450。我们要加的话，
  5300/5600/5450 这三段在我们这边还空着，可以直接沿用（小组件 4500/4510、互动消息 4610、
  提醒自身 4899/4900 已占）。

### 4.3 它**没有**解决的事（我们踩到过）

`handleAlarm` 里同样是「已经上课就丢弃」：

```kotlin
if (advance > 0 && now >= slot.startAt) { Log.d(TAG, "skip late alarm"); return }
```

所以昨天我们实测的「设 15 分钟、07:51:49 才投递」（ROM 冻结后台应用）在它这里**一样会发生**，
而且它连日志都不记延迟。另外它有「电池优化」检查行，但只用
`ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS`（跳到列表页），没有 `ACTION_REQUEST_IGNORE_…`
的按应用申请——比我们现在的红字警示还弱一档。

**结论：这一块别学它，保留我们自己的做法。**

---

## 5. 我们该拿什么、按什么顺序拿

把三份调研摆在一起（本次 / Nexio 私有协议 / PocketDiary 官方 Live Updates）：

| 层 | 内容 | 成本 | 判断 |
|---|---|---|---|
| 一 | 现有普通通知提醒 | 已有 | — |
| 二 | Android 16 官方 Live Updates（`setRequestPromotedOngoing` + `setWhen`） | ~60 行 | **先做这个**：官方 API、坏了自动退化、不需要判断机型 |
| 三 | 边界闹钟 + 课中提醒 + 次日提醒 + 上课勿扰 | 中（~400 行，但**所有机型都有用**） | **第二优先**，与岛无关 |
| 四 | HyperOS 超级岛（`miui.focus.param`） | 低（MIT 代码可整段搬） | 第三；只在 `persist.sys.feature.island=1` 的机器可见 |

理由：

- **三层里只有第三层是「所有用户都感知得到」的**。岛再好看也只覆盖小米 HyperOS 2+，
  而课中/次日/勿扰在任何安卓上都能用。
- 岛的**实现成本**因为它变成 MIT 而大幅下降，但**维护成本**没变：私有协议、字段随版本漂、
  没有文档。它自己的 AGENTS.md 都写「真机验证过的写法，**不要『优化』**」，等于承认这是易碎品。
- 层二和层四不冲突但**不要同时上**：两条都往同一条通知上加东西，出问题无法分清是谁的锅。
  建议先上官方层二，观察一个版本，再决定要不要为小米单独开一条。

真要动层四时，**直接搬 `ClassReminderIsland.kt` 的结构**（JSON 拼装与 `post()` 分开、
`isSupported()` 前置、失败回落），只把课名/教室/节次的取值换成我们的 `Slot`。

---

## 6. 风险清单

1. **私有协议跨版本**：`templateNo:2` 这套在 V816 上成立，别的 HyperOS 版本没有样本。
   缓解：`isSupported()` 只判属性、不判版本；岛发失败 `runCatching` 后回落普通通知。
2. **岛整节课挂着**：它默认「课中提醒全程」，岛会从上课挂到下课（`islandTimeout` 兜底 1 小时）。
   这跟 Android 官方对 Live Updates 的「别做 ambient」精神相反。若我们做，默认应当更保守
   （课前 15 分钟 → 上课即收起，或课中只在「距下课 N 分钟」时出现）。
3. **勿扰权限是敏感项**：`ACCESS_NOTIFICATION_POLICY` 只能用户手动授予，且一旦授予，
   App 可以静音一切通知。我们目前没有这个权限，加之前要想清楚文案与边界（只在上课区间内生效、
   下课必恢复、失败不假装成功）。
4. **不要复制它的设置项数量**：它现在有 8 个提醒相关开关（提前量/岛样式/左侧内容/课中右侧/
   息屏/缩略态/课中时机/次日时间/勿扰档位）。我们目前的页面只有一屏，加功能前先想清楚层级。

---

## 7. 待确认

1. 层二（`POST_PROMOTED_NOTIFICATIONS`）在本机 Android 16 上是否真的能出芯片——需要一次真机试验，
   我们的 `targetSdk 35` 不影响（PocketDiary 也是 35）。
2. 用户是否需要「课中提醒 / 次日提醒 / 上课勿扰」这三个功能——它们比岛更实用，但要占设置项。
3. 若要做层四，是否接受「只有小米用户看得见」的差异化（我们的用户群体几乎全是小米/红米，
   从本机与既有调研看，这个前提大体成立）。
