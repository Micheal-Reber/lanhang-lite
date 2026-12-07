# 动效合规审计与优化方案（Material Design 3 Motion）

- 审计日期：2026-10-25
- 审计范围：`app/src/main/` 全量（58 个 Kotlin 文件 + 全部 res），**只读调研，未改任何代码**
- 审计基准：Material Design 3 Motion 官方 token（MDC 1.12.0 默认值）+ 本项目 AGENTS.md 第 5 节「界面规范统一 Material Design 3」
- 结论速览：**MDC 官方组件内置动画全部合规；真正的缺口在「自研/散写的动效」——3 处不合规、6 处规范场景缺失、1 套治理机制缺位。**

---

## 1. 审计基准：M3 Motion 官方 token

项目 `themes.xml` 没有覆写任何 `motionEasing*` / `motionDuration*` 属性，即 **MDC 1.12.0 的主题默认值就是审计基准**。官方默认值如下：

### 1.1 时长 token（ms）

| Token | 值 | 典型用途 |
|---|---|---|
| short1 | 50 | 微交互（如选中态） |
| short2 | 100 | 简单状态切换 |
| short3 | 150 | 小组件出现（checkbox/switch） |
| short4 | 200 | 小范围展开/收起、fade |
| medium1 | 250 | 面板展开、标准进入/退出 |
| medium2 | 300 | 卡片展开、标准转场 |
| medium3 | 350 | 复杂动画 |
| medium4 | 400 | 页面级转场 |
| long1–long4 | 450–600 | 大面积/强调动画 |
| extraLong1–4 | 700–1000 | 极少使用 |

### 1.2 缓动 token（cubic-bezier）

| Token | 曲线 | 用途 |
|---|---|---|
| standard | (0.2, 0, 0, 1) | 不离开屏幕的工具型动画 |
| standardDecelerate | (0, 0, 0, 1) | 进入屏幕 |
| standardAccelerate | (0.3, 0, 1, 1) | 退出屏幕 |
| emphasized | path M0,0 C0.05,0,0.133,0.06,0.167,0.4 C0.208,0.82,0.25,1,1,1 | M3 标志性曲线 |
| emphasizedDecelerate | (0.05, 0.7, 0.1, 1) | 进入屏幕（表达型） |
| emphasizedAccelerate | (0.3, 0, 0.8, 0.15) | 退出屏幕（表达型） |

### 1.3 交互状态层（按下反馈的规范主体）

| 状态 | 叠加层不透明度 |
|---|---|
| hover / focus / press | +8% / +10% / +10%（on 色叠在容器上） |
| drag | +16% |

> 注意：M3 的「按下」反馈**主体是 state layer 颜色叠加，不是缩放**；FAB 规范原文只规定「入场时从中心点向外展开」（When a FAB animates on screen, it expands outward from a central point）。

### 1.4 转场模式

| 模式 | 参数 | 适用 |
|---|---|---|
| fade | short4 200ms + standard | 元素出现/消失 |
| **fade through** | 出 90ms + 入 210ms（emphasizedDecelerate） | **同级/无关联目的地切换** |
| **shared axis** | 30dp 位移 + medium1~2 + emphasized | 有空间关系的导航（左右翻页） |
| **container transform** | medium2 300ms + emphasized | 缩略图 → 全屏这类「元素变成新页面」 |

---

## 2. 全量动效清单与判定

### 2.1 合规项（无需改动）

| # | 位置 | 实现 | 判定依据 |
|---|---|---|---|
| 1 | `showWeekPicker()` / 课程详情 / 导出 / 登出对话框 | MDC `BottomSheetDialog`、`MaterialAlertDialogBuilder` | 未覆写主题 → 走官方默认动效 |
| 2 | 三页 `SwipeRefreshLayout` | MDC 默认下拉圈 | 官方默认 |
| 3 | 全部 `MaterialButton` / `Chip` / `IconButton` | MDC ripple + state layer | 官方默认（AGENTS.md 第 5 节已完成 M3 化） |
| 4 | `ImagePreviewActivity` 关闭 | 系统 `fade_in/fade_out` | ≈ short4 + standard，合规 |
| 5 | Coil `crossfade(150)` ×2 | short3 | 合规 |
| 6 | RecyclerView 未关闭 itemAnimator | `DefaultItemAnimator` 默认 | 合规 |
| 7 | `CircularProgressIndicator` 本身 | M3 组件，自带 show/hide 动画 | 合规（但被 §2.2 #1 绕过） |

### 2.2 不合规项（3 处，参数/用法违反规范）

| # | 位置 | 现状 | 违反点 | 规范值 |
|---|---|---|---|---|
| 1 | `ScheduleFragment.kt:267/311`（progress）、`:309/499`（tvEmpty） | `visibility = VISIBLE/GONE` 直接切 | `CircularProgressIndicator` 的 `show()/hide()` 自带 fade+scale 过渡，直改 visibility **绕过 M3 内置动效**；空态 TextView 无任何过渡 | 进度圈用 `show()/hide()`；空态 fade 200ms standard |
| 2 | `LiquidGlassFab.kt:56-60` | 按下 `scale → 0.92`，`spring(dampingRatio=0.45, stiffness=900f)` | ① 0.92 幅度远超 M3 表达；② dampingRatio 0.45 是**明显欠阻尼回弹**，M3 指南明确「避免强烈弹跳」；③ 按下反馈主体应为 state layer 而非缩放 | 缩放 ≤0.96 + 临界阻尼（dampingRatio=1）或纯 state layer |
| 3 | `ZoomImageView.kt:118-129` | 双击缩放 `duration=220` + `DecelerateInterpolator` | `DecelerateInterpolator` 是 Framework 遗留曲线，**不在 M3 easing 集**；220ms 落在 token 缝隙里（short4 与 medium1 之间） | `FastOutSlowInInterpolator`（≈ emphasizedDecelerate）+ 300ms（medium2） |

### 2.3 规范场景缺失项（6 处，规范要求做而没做）

| # | 场景 | 位置 | 规范模式 | 缺失表现 |
|---|---|---|---|---|
| 1 | **Tab 切换** | `MainActivity.kt:213-263` | fade through | `tx.hide().show()` + `commitNow()`，四个 Tab 之间**零过渡**，内容硬跳 |
| 2 | **周次翻页（‹ ›）** | `ScheduleFragment.kt:317-322` → `renderAll()` → `removeAllViews`（:427-428、:573-575） | shared axis X | 整周课表 `removeAllViews` 后重建，**瞬间替换**；左右翻页按钮的语义正是 shared axis 的典型场景 |
| 3 | **周视图/网格视图切换** | `ScheduleFragment.kt:410-414` | fade through | `contentWeek/contentGrid` 直接 `GONE/VISIBLE` 硬切 |
| 4 | **图片预览进入** | `ImagePreviewActivity.kt`（enter 无动画，仅 exit 有 fade） | container transform | 从工作圈缩略图点开全屏无放大过渡，与「元素变成新页面」的规范场景完全对应 |
| 5 | **周次面板打开定位** | `ScheduleFragment.kt:397-400` | 平滑滚动 | `scroll.scrollTo(...)` 瞬移到当前周，面板弹出和跳位同时发生，显得突兀 |
| 6 | **更换课表背景图** | `ScheduleBackdrop.kt:181` | crossfade | `crossfade(false)` 显式关闭，选完新背景图**硬替换** |

### 2.4 反馈体系缺口

- **Toast × 15 处**（ScheduleFragment、ScheduleBackgroundActivity、GradesFragment、SettingsFragment ×6、MomentsFragment、MyMomentsActivity、PublishMomentActivity、LoginActivity）：系统 Toast 无 M3 样式、无滑入动效、无 action。M3 对应组件是 **Snackbar**（自带 150ms 进 / 75ms 出）。当前全项目**无 CoordinatorLayout**，是落地 Snackbar 的前置成本。

### 2.5 治理机制缺位

1. **无 motion token 单一来源**：项目对颜色/字号/圆角/间距已有 `dimens.xml` token 体系并有守卫脚本，唯独动效参数全部散写在各文件里（220、150、300、0.92、spring 五组…），改一处不会同步其它处。
2. **无守卫脚本**：`tools/` 已有 `check_strings.py` / `check_locale_wrap.py`，缺 `check_motion.py`。
3. **无障碍「移除动画」偏好未验证**：View 层 `ValueAnimator/ObjectAnimator` 自动遵守系统 `animatorDurationScale=0`；但液态玻璃用的是 Compose `Animatable`（`withFrameNanos` 驱动，不经过系统 animator 通道），**需要真机验证**系统关闭动画后玻璃动效是否静止。

### 2.6 液态玻璃（豁免区，仅记录不改）

`LiquidGlassBottomBar.kt`、`liquid/DampedDragAnimation.kt`、`liquid/InteractiveHighlight.kt`、`liquid/DockTouchState.kt`、`liquid/DragGestureInspector.kt` 一整套照抄 PocketDiary 参考设计，AGENTS.md 第 5 节明确「Compose 液态玻璃底栏不在收敛范围」。内部参数（`spring(1f,1000f)` / `EaseOut` / 500ms settle 轮询）自洽，**不建议动**；仅 FAB 按下参数见 §2.2 #2。

---

## 3. 优化方案

### P0 — 规范硬伤（3 项，合计 <100 行，无新依赖）

#### P0-1　Tab 切换补 fade through
- **落点**：`MainActivity.switchTab()` + 新建 `res/anim/fade_through_enter.xml`
- **约束**：不能把 `commitNow()` 改成 `commit()` —— commitNow 是为了玻璃底栏 backdrop 当帧采样干净（见 MainActivity.kt:251-252 注释），FragmentTransaction 的 `setTransition` 在 commitNow 下也不播放。
- **方案**：`commitNow()` 之后对目标 fragment 的根 view 播一个 View 动画：
  ```xml
  <!-- res/anim/fade_through_enter.xml：出 90ms 已由硬切承担，这里做「入 210ms」 -->
  <alpha xmlns:android="http://schemas.android.com/apk/res/android"
      android:interpolator="@android:anim/overshoot_interpolator" <!-- 占位，实际见下 -->
      android:fromAlpha="0.0" android:toAlpha="1.0"
      android:duration="210" />
  ```
  interpolator 用新建的 `res/interpolator/m3_emphasized_decelerate.xml`（path 0.05,0.7,0.1,1，见 P2-1 的 token 化）。
- **备选（更轻）**：只对 `fragmentContainer` 做 `animate().alpha(0f→1f).setDuration(210)`，动画结束后 alpha 置回 1。不动 XML。
- **验收**：连续切换 4 个 Tab，内容不再硬跳；玻璃底栏 backdrop 无上一页残影（回归 commitNow 的采样问题）。

#### P0-2　进度圈/空态改用带过渡的 API
- `ScheduleFragment.kt:267/311`：`progress.visibility = View.VISIBLE` → `progress.show()`；`GONE` → `progress.hide()`。M3 `CircularProgressIndicator` 的 `show()/hide()` 自带 fade + scale，一行换一行。
- `tvEmpty`（:309、:499 及 GradesFragment/MomentsFragment 同类）：改可见性前 `TransitionManager.beginDelayedTransition(root as ViewGroup, Fade().apply { duration = 200 })`，或直接对 TextView 播 200ms fade。注意 `beginDelayedTransition` 对 Fragment `hide/show` 无效，但这两处都是同页内的可见性切换，可用。
- **验收**：首载课表时进度圈是淡入淡出而非闪现；空态文案柔和出现。

#### P0-3　FAB 按下参数收敛
- `LiquidGlassFab.kt:56-60`：`if (pressed) 0.92f else 1f` → `0.96f`；`spring(dampingRatio = 0.45f, stiffness = 900f)` → `spring(dampingRatio = 1f, stiffness = 1500f)`（临界阻尼，无回弹、起步更快）。
- 可选增强：若要更贴 M3，给 FAB 补一个入场动画（`scale 0→1 + alpha`，medium2 emphasizedDecelerate，从中心点展开）——当前 FAB 常驻无入场，属于规范场景缺失，可并入本项。

### P1 — 体验缺口（4 项）

#### P1-1　周次翻页 + 视图切换过渡
- **落点**：`ScheduleFragment.switchWeek()/switchView()`，动画挂在**外层容器**（`contentGrid` / `contentWeek`）上，不要挂在 `gridScroll`（NestedScrollView，位移会与滚动裁剪互相干扰）。
- **简化版（推荐先做）**：fade through —— 旧内容 alpha 1→0（90ms）→ `renderAll()` → 新内容 alpha 0→1（210ms，emphasizedDecelerate）。课表块数量多，淡入淡出比位移安全。
- **完整版**：左右翻页按钮触发 shared axis X —— 容器 `translationX` ±30dp + alpha 同步进出（300ms emphasized；前进用 emphasizedDecelerate 入、emphasizedAccelerate 出）。周次面板跳周、切 Tab 回当前周仍用 fade through。
- **实现要点**：加 `animatingWeek` 标志防重入（动画中再点 ‹ › 直接取消当前动画并立即重建）；`ensureWeekData()` 的异步补拉与动画解耦，数据后到只重渲染不重播动画。

#### P1-2　双击缩放参数 token 化
- `ZoomImageView.kt:118-129`：`DecelerateInterpolator()` → `FastOutSlowInInterpolator()`（Framework 内置，API 21+，≈ emphasizedDecelerate）；`duration = 220` → `300`。
- 顺手：`MAX_SCALE = 8f` 的捏合上限与双击 2.5x 手感偏差较大，可评估降到 4x（非动效问题，仅备注）。

#### P1-3　周次面板平滑定位
- `ScheduleFragment.kt:397-400`：`scroll.scrollTo(0, ...)` → `scroll.smoothScrollTo(0, ...)`（NestedScrollView 有该方法）。面板展开动画（M3 BottomSheet 默认 ~300ms）与列表滚动同时进行，观感从「跳位」变「滑到位」。

#### P1-4　图片预览 container transform + 背景 crossfade
- `ImagePreviewActivity`：进入时从缩略图 bounds 放大到全屏（`PublishMomentActivity` 已有 `ActivityResultLauncher` 模式可参考）。需要 `MomentAdapter` 点击时把缩略图的 `getBoundsInWindow` 通过 Intent 传进来，预览页首帧把 ZoomImageView 放到该 bounds 再动画到全屏（300ms emphasized）。退出已有 fade 保底，可后续再做「缩回缩略图」。
- `ScheduleBackdrop.kt:181`：`crossfade(false)` → `crossfade(true)`（默认 300ms，接近 medium2），换背景图不再硬闪。**一行改动，收益立竿见影。**

### P2 — 治理与反馈体系（3 项）

#### P2-1　建立 motion token 单一来源
- 新建 `res/values/motion.xml`：`<integer name="motion_short4">200</integer>` … `motion_medium2` 等 6~8 个常用档；新建 `res/interpolator/` 放 `m3_emphasized_decelerate.xml` / `m3_emphasized.xml` / `m3_standard.xml`（path 形式）。
- 约定（写入 AGENTS.md 第 5 节）：动效时长一律 `@integer/motion_*`，缓动一律 `@interpolator/m3_*`；**液态玻璃目录豁免**（其 spring 参数与 token 体系不同维度）。

#### P2-2　Toast → Snackbar（按频次分批）
- 现状无 CoordinatorLayout。两条路：
  - a) **推荐**：高频 3 处（MomentsFragment 加载失败、ScheduleFragment 刷新失败、PublishMoment 发表结果）把各自根布局包一层 `CoordinatorLayout`，用 `Snackbar.make(...)`，并给 FAB 加 `anchorId` 防遮挡；
  - b) 其余维持 Toast，但收敛为统一的 `toast()` 出口（已有，见 `core/Errors.kt` 链）。
- Snackbar 自带 150ms 进 / 75ms 出，反馈动效随组件一起规范。

#### P2-3　守卫脚本 + 无障碍验证 + 窗口转场
- `tools/check_motion.py`（仿 `check_strings.py`，纯标准库）：扫描 `duration = <数字>`、`tween(<数字>`、`spring(`、`Interpolator(`、`crossfade(false)`，白名单仅 `ui/navigation/liquid/`、`moments/LiquidGlassFab.kt`（P0-3 收敛后应只剩 liquid/）。
- 真机验证：开发者选项「动画程序时长缩放」关到 0，确认 ① View 层动画静止；② 液态玻璃的 Compose 动画行为（若仍播放，在 `DampedDragAnimation.animateValue` 入口读 `Settings.Global.ANIMATOR_DURATION_SCALE`，为 0 时直接 `snapTo` 终值）。
- 窗口级：`themes.xml` 增加 `android:windowAnimationStyle`（300ms emphasized 的自定义 style），统一 8 个 Activity 的转场曲线，顺带缓解语言切换 `recreate()` 的硬闪。

---

## 4. 落地顺序建议

| 批次 | 内容 | 规模 | 风险 |
|---|---|---|---|
| 第一批 | P0-1 Tab fade through、P0-2 进度圈/空态、P0-3 FAB 参数 | 3 文件 + 2 个新资源 | 极低，全部是叠加动效，不动数据流 |
| 第二批 | P1-3 面板 smoothScroll、P1-4 背景 crossfade | 2 行 | 无 |
| 第三批 | P1-1 周次/视图过渡、P1-2 缩放参数 | 1 文件，~60 行 | 中：需防重入，务必回归「切 Tab 回当前周」与玻璃底栏采样 |
| 第四批 | P1-4 图片 container transform | 2 文件 | 中：依赖缩略图 bounds，需真机验 |
| 第五批 | P2 治理三件套 | 新脚本 + 主题 1 行 | 低 |

**验收方式**（按 AGENTS.md 分工）：agent 侧构建 + 安装 + 冷启动/logcat 无崩溃；滑动、点击、目视动效由用户执行反馈。

---

## 5. 一页结论

- 项目对 M3 的收敛是**颜色/字阶/组件**层面的，且做得相当彻底（token 化 + 守卫脚本 + 白名单豁免）；**动效（Motion）是唯一没有 token 化、没有守卫的规范域**。
- 官方组件该给的都给了（BottomSheet/Dialog/ripple/SwipeRefresh/CircularProgressIndicator）；失分集中在「自己写的过渡」：**Tab 切换、周次翻页、视图切换三大日常操作零动画**，加上进度圈/空态绕过内置动画、FAB 欠阻尼回弹两个参数问题。
- 投入产出最高的是第一批 + 第二批：约 5 行改动换来日常最高频的三个交互（切 Tab、刷新反馈、换背景）全部有过渡。
