# NexioSchedule 的「切换 tab 振动反馈」实现调研

调研对象：`github.com/HaoZai000/NexioSchedule`（AGPLv3），源码快照在 `.workbuddy/tmp/nexio/`。
考察文件：`ui/theme/Theme.kt`、`ui/activities/main/CourseScheduleAppState.kt`、
`ui/components/LiquidBottomTabs.kt`、`ui/components/ScheduleBottomBar.kt`、
`miuix/.../utils/ScrollEndHaptic.kt`、`androidApp/.../ClassEndEffects.kt`。

---

## 0. 一句话结论

**没有自定义振动波形，也没有 `Vibrator` 调用**——就是一行
`hapticFeedback.performHapticFeedback(HapticFeedbackType.TextHandleMove)`，
外加一个在主题层拦截 `LocalHapticFeedback` 的**全局开关**。

关键不在 API，在三个细节：**只挑最轻的一档触感**、**只在真的换 tab 时震**、**开关做在一处而不是传参到每个调用点**。

---

## 1. 触发点在哪（一个反直觉的位置）

底栏组件 `LiquidBottomTabs.kt` 里**一行振动都没有**。它只做视觉与手势，提交选中时调 `onTabSelected(target)`（:411）。
真正发振动的地方在**宿主的状态持有者**里 —— `CourseScheduleAppState.kt:712`：

```kotlin
val onMainTabSelected: (Int) -> Unit = { index ->
    if (index in 0 until mainPagerPageCount &&
        (index != selectedTab || mainPagerState.currentPage != index)
    ) {
        if (index != selectedTab) {                                   // ← 只在真的换页时震
            hapticFeedback.performHapticFeedback(HapticFeedbackType.TextHandleMove)
        }
        ...
        selectedTab = index
        mainTabAnimation[0] = coroutineScope.launch { mainPagerState.animateMainTabTo(index) }
    }
}
```

三个值得抄的判断：

1. **外层条件**排除「已在目标页」的情况，也排除「pager 正在往同一页滚」的重入。
2. **内层 `index != selectedTab`** 排除「点当前 tab」——否则用户点已选中的 tab 也会震，是最常见的廉价感来源。
3. **振动发生在动画启动之前**（`launch` 之前），即手指抬起那一刻。放到动画结束后再震会明显「迟一拍」。

同一个 state holder 里还有一处同样的触感：`:971` 的边缘长按**连续自动翻页**，每翻一页前震一次。
这是「连续动作每次一步震一下」的用法，和 tab 切换的「落点震一次」不是一回事。

---

## 2. 选的是哪一档触感：最轻的那档

Compose 的 `HapticFeedbackType` 在 1.8 之后从一个「只有长按和文本光标」的简陋枚举扩成了十四档。
Nexio 全仓的使用分布（`ui-shared` + `androidApp`）：

| 类型 | 次数 | 用在哪 |
|---|---|---|
| `Confirm` | 163 | 删除/保存/提交等有结果的确认动作 |
| `VirtualKey` | 25 | 开关切换、列表项点击、烟花爆炸瞬间 |
| `KeyboardTap` | 5 | 输入类 |
| `LongPress` | 5 | 课程卡长按拖拽起手 |
| `TextHandleMove` | 4 处 + 约 30 处 `scrollEndHaptic` 默认值 | **主 tab 切换**、边缘连续翻页、列表滚到边界 |
| `ContextClick` | 1 | 上下文菜单 |
| `SegmentTick` | 1 | 三态复选框 |

**tab 切换用的是 `TextHandleMove`，不是 `VirtualKey` 也不是 `Confirm`。**
这一档对应系统常量 `TEXT_HANDLE_MOVE`（值 9），本意是「文本光标移动」，实际听感是最轻的一下「嗒」。
`VirtualKey`（值 1）更「脆」、`Confirm`（值 16）更「实」，用在后两级会显得底栏很吵。

Compose 类型 → 系统常量 → API 门槛：

| Compose 类型 | 系统常量 | 值 | 最低 API |
|---|---|---|---|
| `LongPress` | `LONG_PRESS` | 0 | 1 |
| `VirtualKey` | `VIRTUAL_KEY` | 1 | 1 |
| `KeyboardTap` | `KEYBOARD_TAP` | 3 | 1 |
| `ContextClick` | `CONTEXT_CLICK` | 6 | 23 |
| `TextHandleMove` | `TEXT_HANDLE_MOVE` | 9 | **27** |
| `Confirm` | `CONFIRM` | 16 | 30 |
| `Reject` | `REJECT` | 17 | 30 |
| `ToggleOn/Off` | `TOGGLE_ON/OFF` | 21/22 | 30 |
| `GestureThresholdActivate` | 同名 | 23 | 34 |
| `SegmentTick` | `SEGMENT_TICK` | 26 | **34** |
| `SegmentFrequentTick` | 同名 | 27 | 34 |

> 低于该 API 时传进去的是一个框架不认识的常量，`performHapticFeedback` 返回 false、**静默无效果**，不会崩。
> 这一点对 minSdk 26 的工程很关键：**语义最贴切的 `SegmentTick` 恰恰门槛最高（API 34）**，
> 拿它做 tab 切换会在 Android 12/13/14 上一片安静。Nexio 选 `TextHandleMove`（API 27）是折中结果。

---

## 3. 全局开关：拦在 `LocalHapticFeedback` 这一层

这是整套实现里最值得抄的设计。它没有在每个调用点传「是否允许振动」的参数，而是在主题层把
`LocalHapticFeedback` **换成一个门控实现**（`Theme.kt:145`）：

```kotlin
val defaultHaptic = LocalHapticFeedback.current
val gatedHaptic = remember(defaultHaptic) {
    object : HapticFeedback {
        override fun performHapticFeedback(hapticFeedbackType: HapticFeedbackType) {
            if (hapticFeedbackEnabled) defaultHaptic.performHapticFeedback(hapticFeedbackType)
        }
    }
}
// 在主题 Provider 里下发
CompositionLocalProvider(LocalHapticFeedback provides gatedHaptic, ...) { ... }
```

配套：

- 开关值存 `app_preferences` 的 `haptic_feedback_enabled`，**默认 true**。
- 用 `registerListener` 监听该 key，改完立刻生效，**不需要重启页面、也不需要重新组合整棵树**（`:126`）。
- 设置项文案：「应用触感反馈 — 点击、滑动、底栏切换等操作的震动反馈」。

好处有两个：① 全 App 任何一处 `LocalHapticFeedback`（包括第三方 Miuix 组件内部的）都自动受控；
② 新增触感点时**不用记得传开关**，漏传也不会造成「关了开关但某处还在震」。

### 非 Composable 回调怎么拿到触感

`onMainTabSelected` 是 state holder 里的普通 lambda，不是 `@Composable`。做法是
**`lateinit var hapticFeedback: HapticFeedback`（`AppState.kt:135`），组装时注入**
`hapticFeedback = LocalHapticFeedback.current`（`CourseScheduleApp.kt:484`）。
注入的是门控后的实例，所以一样受开关控制。

---

## 4. 它没有做的两件事

- **拖动经过中间的 tab 不震**。胶囊从第 1 个拖到第 3 个，中间跨过第 2 个时不 tick，只在落点震一次。
  这是「导航」而非「滑杆」的语义选择——跨格 tick 会像在调音量。
- **没有单独的振动强度/时长配置**。全档位就是系统常量，不碰 `Vibrator` waveform。

唯一用 `Vibrator` 的地方是下课烟花（`ClassEndEffects.kt:37`），而且优先级反过来：
先试 Compose 的 `HapticFeedbackType.VirtualKey`，**拿不到才**回退
`VibrationEffect.startComposition()` + `PRIMITIVE_CLICK`（`areAllPrimitivesSupported` 判断）。
理由是烟花那一下需要确定性手感，系统触感在个别机型上太弱。tab 切换不需要这么重。

---

## 5. 落到 Lanhang Lite 上

### 5.1 现状

- 全仓**零处**触感反馈（`grep -r "Haptic\|performHapticFeedback"` 只有通知渠道的 `enableVibration(true)`）。
- Manifest **没有 `VIBRATE` 权限**——而且**不需要**：`View.performHapticFeedback` 走系统触感通道，
  不是 `Vibrator`，不消耗这个权限。
- Compose BOM `2026.01.01`，`HapticFeedbackType` 的新档位（1.8 起）全部可用。
- 底栏 `LiquidGlassBottomBar.kt` 有**两个**提交点，都得接：
  1. 点按：`LiquidGlassTab(onClick = { latestNavigate(tab) })`（:221）
  2. 拖动落点：`onDragStopped` 里 `if (target != latestSelected()) latestNavigate(tabs[target])`（:167）

两者最终都进 `MainActivity.switchTab()`。注意 `switchTab` 本身**没有**「同 tab 直接返回」的判断，
所以「点当前 tab 也震」这个坑必须在我们这一层挡住。

### 5.2 落地方案（已实施）

在 `LiquidGlassBottomBar` 里加一个**统一提交函数**，两个提交点都走它：

```kotlin
val haptic = LocalHapticFeedback.current
// 点 tab 与拖动落点共用：只在真的换了 tab 时震，点当前 tab 不震
val commitTab = rememberUpdatedState<(Int) -> Unit> { index ->
    if (index != latestSelected()) {
        haptic.performHapticFeedback(HapticFeedbackType.TextHandleMove)
    }
    latestNavigate(latestTabs[index])
}
```

用 `rememberUpdatedState` 而不是普通 lambda，是因为 `DampedDragAnimation` 被
`remember(animationScope, tabWidth, tabsCount, isLtr)` 记住，闭包里捕获的是**首次组合**的实例；
`tabs` 列表若换新实例（哪怕长度相同）就会读到旧值。走 `rememberUpdatedState` 每次组合刷新，避免这类陈旧捕获。

改动量：import 2 行 + 上述 8 行 + 两处调用点替换，**不新增文件、不加权限、不加依赖**。

### 5.3 三种可选的加码（未做，等确认）

| 选项 | 做法 | 建议 |
|---|---|---|
| 拖动跨格 tick | 在 `onDrag` 里比较 `touchState.index` 变化，变了就 `SegmentTick` | 先不做。跨格震动在三个 tab 的底栏上会显得碎 |
| 全局开关 | 照 Theme.kt 的门控写法 + 设置页一行 Switch | 建议后续做。等触感点多了（长按课程卡、下拉刷新、切换周）再上，一处开关统管 |
| 换手感档位 | 把 `TextHandleMove` 换成 `VirtualKey` 或 `Confirm` | 先 `TextHandleMove`。若真机上觉得太轻再升一档 |

### 5.4 风险与注意

- **系统「触感反馈」总开关关掉时，这里一定不震，而且没法绕过**：从 Android 13 起
  `FLAG_IGNORE_GLOBAL_SETTING` 只有特权应用能用。所以不要给用户「强制振动」选项，会骗人。
- **API 26（Android 8.0）上 `TEXT_HANDLE_MOVE` 无效果**（值 9 自 API 27 才有），静默而已，可接受。
- MIUI/HyperOS 的触感强度还受「系统设置 → 声音与触感 → 触感强度」影响，同一份代码在不同机型上手感不同，
  **这是系统级的，不是我们代码的问题**，不要为此写机型分支。
- 别在 `Modifier.clickable` 之外再叠一层 `indication` 触感，会变成双击感。

---

## 6. 待确认

1. 手感档位：`TextHandleMove`（最轻，同 Nexio）／`VirtualKey`（更脆）／`Confirm`（更实）。
2. 拖动跨过中间 tab 要不要 tick。
3. 是否现在就加「应用触感反馈」全局开关（含设置页一行），还是等触感点变多再做。
