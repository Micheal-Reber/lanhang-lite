# Windows 桌面端 UI 规范：与 Win11 完全对齐

> 2026-12-07。约束前提：**不做"像 Windows"的仿制，而是"用 Windows 的方式做"**。
> 这份文档是后续所有界面的判据 —— 评审时逐条对照，不靠感觉。

---

## 0. 什么叫「完全对齐」：四条可验证条件

| # | 条件 | 反例（会被打回） |
|---|---|---|
| 1 | 所有可交互元素都是 **WinUI 3 原生控件**，没有一个是自绘的 | 自绘的按钮、自绘的滚动条、自绘的右键菜单 |
| 2 | 所有颜色来自 **系统 ThemeResource**，仓库里不出现硬编码十六进制 | `Background="#084168"` 这种写死的蓝 |
| 3 | 尺寸 / 圆角 / 字号只取 **Fluent 阶梯值** | 12px 圆角卡片、13px 半粗标题 |
| 4 | 窗口用 **Mica** + `ExtendsContentIntoTitleBar`，标题栏与内容一体 | 系统默认标题栏 + 下方内容"两层皮" |

> 这四条的意义：满足它们，系统主题切换、强调色、高对比度模式、DPI 缩放、键盘导航、读屏软件**全部自动正确**，不需要我们写一行适配代码。自绘替代品永远差一口气，而且每一条都要单独补。

---

## 1. 字体与字号

Windows 用 **Segoe UI Variable**；中文回落到 **Microsoft YaHei UI**。字号阶梯（WinUI 3 内置样式名，直接用，不要自己写 FontSize）：

| 用途 | WinUI 样式 | 字号/行高 | 我们的用法 |
|---|---|---|---|
| 页面大标题 | `TitleLargeTextBlockStyle` | 40 / 52 | 课表页顶部「第 12 周」 |
| 页面标题 | `TitleTextBlockStyle` | 28 / 36 | 各页主标题 |
| 分区标题 | `SubtitleTextBlockStyle` | 20 / 28 | 「今天」「本学期」 |
| 正文 | `BodyTextBlockStyle` | 14 / 20 | 默认一切文字 |
| 正文强调 | `BodyStrongTextBlockStyle` | 14 / 20 (600) | 课程名、按钮文字 |
| 辅助 | `CaptionTextBlockStyle` | 12 / 16 | 教室、时间、说明 |

规则：**不允许出现 13px、15px、17px 这类中间值**。中文在 14px 下 Segoe UI Variable 会自动回退到雅黑，观感与系统设置页一致。

数字（时间列、周次、成绩）使用 `FontFamily="Segoe UI Variable Display"` 并开启 `Typography.NumeralAlignment`，让数字等宽，避免跳动。

---

## 2. 颜色：从 M3 语义 token 映射到 WinUI ThemeResource

现有 Android 端用的是 M3 语义色（`surface` / `on_surface` / `outline_variant`…）。桌面端**一个都不要继承**，全部换成系统资源：

| 现有 M3 token | WinUI 3 资源 | 出现场景 |
|---|---|---|
| `surface` | `SolidBackgroundFillColorBaseBrush` / Mica 透出 | 窗口底色（Mica 时不用填） |
| `surface_container_lowest` | `LayerFillColorDefaultBrush` | 内容区第一层 |
| `surface_container_low` | `CardBackgroundFillColorDefaultBrush` + `CardStrokeColorDefaultBrush` | 课程卡、成绩行、设置卡 |
| `surface_container_high` | `ControlFillColorDefaultBrush` | 输入框、分段控件底 |
| `on_surface` | `TextFillColorPrimaryBrush` | 主文字 |
| `on_surface_variant` | `TextFillColorSecondaryBrush` | 次要文字 |
| `outline` | `ControlStrokeColorDefaultBrush` | 控件描边 |
| `outline_variant` | `DividerStrokeColorDefaultBrush` | 分隔线（1px，不是 0.5dp） |
| `primary`（品牌蓝 #084168） | `AccentFillColorDefaultBrush` | 主按钮、选中态 |

### 2.1 强调色：跟随系统，不写死

WinUI 应用硬编码品牌色会立刻"不像 Windows"——因为系统里的选中条、焦点框、开关全是用户的强调色，硬编码会出现两种蓝打架。

- 默认：**跟随系统强调色**（`AccentFillColorDefaultBrush` 自动取用户设置）。
- 设置页提供「使用校徽蓝」开关，打开后用一个自定义 `ResourceDictionary` 覆盖 `AccentFillColorDefaultBrush` 等 4 个键，其余全部保持系统值。
- 品牌蓝只出现在：应用图标、关于页、课程色板的第一档。

### 2.2 课程色板

课程颜色是**内容**，不是控件色，可以自由。但要满足两条：
- 每个色值同时提供亮/暗两套（暗色下降低 20% 明度、提高 10% 饱和）；
- 只用 `--viz-series` 那一档的 8 种色相，与 M3 的哈希配色一一对应，保证同一个课程名两端同色。

色块用法：**课程卡左侧 3px 竖条 + 卡内 `SubtleFillColorSecondary` 底**，不要整块填满彩色（那是 Android 的做法，在 Windows 上会显得花）。

---

## 3. 圆角 / 间距 / 控件高度

| 项 | 值 | 说明 |
|---|---|---|
| 控件圆角 | **4px**（`ControlCornerRadius`） | 按钮、输入框、卡片内的元素 |
| 容器圆角 | **8px**（`OverlayCornerRadius`） | 卡片、浮出层、对话框 |
| 间距阶梯 | **4 / 8 / 12 / 16 / 24 / 36** | 不允许 10、14、18、20 |
| 标准按钮高 | 32 | `AccentButtonStyle` 同样 32 |
| 输入框高 | 32 | |
| 导航项高 | 36 | NavigationView 默认值，不要覆盖 |
| 标题栏高 | 48 | Win11 标准 |
| 列表行高 | 40（紧凑 32） | 成绩表用 40 |

> 现有 Android 端的 12dp/16dp 圆角、56dp 按钮在这里**全部不适用**。桌面鼠标指针精度更高，控件更小更紧凑才符合本能。

---

## 4. 窗口骨架

```
┌─────────────────────────────────────────────────────────────┐
│ 48px 标题栏：■ 蓝航 Lite        [拖动区]      － □ ✕        │  ← ExtendsContentIntoTitleBar
├────────────┬────────────────────────────────────────────────┤
│ Navigation │                                                │
│  View      │   ScrollViewer（内容区，背景透明让 Mica 透出）   │
│            │                                                │
│ ▸ 课表     │   PageHeader（TitleTextBlock + 说明）           │
│   成绩     │                                                │
│   校园网   │                                                │
│   设置     │                                                │
│            │                                                │
│ [设置齿轮] │                                                │
└────────────┴────────────────────────────────────────────────┘
```

- `SystemBackdrop = new MicaBackdrop()`（Win11 22H2+）；Win10 回退 `DesktopAcrylicBackdrop`，再不行纯色。
- 页面根容器**不设背景色**，否则 Mica 被盖住。内容卡片才有底。
- NavigationView：`PaneDisplayMode="Left"`，默认 `IsPaneOpen="True"`（1180 宽够放），窄窗口自动收成 48px 图标条。
- 窗口默认 **1180×760**，最小 **880×560**（再小课表 7 列会挤）。
- 单实例：第二个实例激活已有窗口，不新开。

---

## 5. 四个页面

### 5.1 课表页（核心）

这是唯一一个"信息密度接近 Android 端"的页面，也是唯一需要认真设计的地方。

**关键决定：每门课是一个 `Button`，不是一个自绘矩形。**

```xml
<Button Style="{StaticResource CourseCardButtonStyle}">
  <!-- 左侧 3px 色条 + 课程名 + 教室 -->
</Button>
```

带来自动收益：悬停高亮、键盘 Tab 可达、Enter 打开详情、焦点框、读屏朗读课程名、`AutomationProperties.Name` 只需补一个。

布局：7 列等宽 `Grid`（周一到周日）+ 左侧 64px 时间列。
- 行高 44（含 4px 间隙），12 节 = 528px，1180×760 窗口一屏能看全。
- 时间列：`08:00`（Caption，次要色）+ 节次号（12px 数字）。
- 今天整列：`SubtleFillColorTertiary` 底 + 列头「周四」加粗。
- 课程卡：8px 圆角、`CardBackgroundFillColorDefaultBrush` 底、左侧 3px 课程色条、课程名 14 BodyStrong、教室 12 Caption 次要色。
- 冲突：卡片右上角 8px 红点（`SystemFillColorCriticalBrush`）+ 悬停 Tooltip 说明与哪门课冲突。

顶部命令区（`CommandBar`，不是自绘工具栏）：
- 左：`‹` `›` 周次切换 + 「第 12 周」+「本周」按钮
- 右：刷新、导出、新建课程（`AccentButtonStyle` 只是 CommandBar 里的主按钮）

**翻周用键盘 ←/→ 和按钮，不做左右滑动**——桌面没有这个手势习惯，触控板横滑留给系统。

空态：`ProgressRing` + 三行灰色骨架条；错误态：`InfoBar`（`Severity="Error"`）+ 重试按钮。

### 5.2 成绩页

- 顶部：学期 `ComboBox`（`IsEditable="False"`）+ 统计（总学分 / 加权均分 / 门数）三张小卡片。
- 列表：`ListView` + 固定表头（`Grid` 三列：课程 / 学分 / 成绩），行高 40，分隔线 `DividerStrokeColorDefaultBrush`。
- 不及格行：成绩文字用 `SystemFillColorCriticalBrush`，**不要给整行加红底**。

### 5.3 校园网

一张大卡片：
- 左：状态点（8px 圆，`SystemFillColorSuccess/Critical`）+「已连接 · 10.74.105.115」+ 在线时长（Caption）。
- 右：「连接 / 断开」主按钮（`AccentButtonStyle`）。
- 下方：账号输入（`TextBox`，带 `Header="学号"`）+ 身份域 `ComboBox`（学生 / 教职工 / 临时）+「记住密码」`CheckBox`。
- 失败：`InfoBar` 显示服务端原文 + 错误码（保留 Android 端那套 E2531/E2533 的判断，文案照搬）。

### 5.4 设置页

用 `CommunityToolkit.WinUI.Controls.SettingsControls` 的 `SettingsCard` / `SettingsExpander` —— 这是 Win11 设置页的**真控件**，不是仿的：

```
外观
 ┌──────────────────────────────────────────┐
 │ 🖌  应用主题        跟随系统        [▾]   │  SettingsCard
 │ 🌈  使用校徽蓝     跟随系统强调色   [○]  │  SettingsCard + ToggleSwitch
 └──────────────────────────────────────────┘
提醒
 │ 🔔  课前提醒       开启             [○]  │
 │ ⏱  提前量          10 分钟          [▾]  │  SettingsExpander
```

图标：`Segoe Fluent Icons` 16px（`<FontIcon Glyph="&#xE790;"/>`），不要自绘矢量图。

---

## 6. 托盘 / 悬浮窗 / 通知

| 能力 | 实现 | 备注 |
|---|---|---|
| 托盘图标 + 右键菜单 | `H.NotifyIcon.WinUI`（NuGet） | WinUI 3 下唯一成熟的托盘库；菜单项用 `MenuFlyout`（原生） |
| 桌面悬浮课表 | `AppWindow` + `WS_EX_TOOLWINDOW` + `IsAlwaysOnTop` | 不显示在任务栏；半透明用 `DesktopAcrylicBackdrop` |
| 课前通知 | `AppNotificationManager`（WindowsAppSDK 1.8 内置） | **未打包应用也能用**，比传统 Win32 Toast 省掉 AUMID 那一堆注册 |
| 开机自启 | `HKCU\...\Run` 或 `StartupTask` | 未打包用注册表更稳 |

悬浮窗形态：280×160，无边框、圆角 8px、置顶、贴右侧；内容 = 「现在 / 下一节」+ 倒计时 + 一条进度条。右键菜单：固定位置 / 隐藏 / 打开主窗口。

---

## 7. 键盘与无障碍

| 键 | 行为 |
|---|---|
| `Ctrl+1..4` | 切到课表 / 成绩 / 校园网 / 设置 |
| `Ctrl+,` | 设置 |
| `F5` / `Ctrl+R` | 刷新当前页 |
| `←` `→` | 课表翻周 |
| `Esc` | 关闭浮层 / 取消编辑 |
| `Tab` | 按视觉顺序移动焦点（NavigationView → 命令栏 → 内容） |

- 所有图标按钮必须有 `ToolTipService.ToolTip` + `AutomationProperties.Name`。
- 课程卡片的 `AutomationProperties.Name` = 「高等数学，周一 1-2 节，A101」。
- 颜色对比度：正文 ≥ 4.5:1（系统 token 自带，只要不自己调色就安全）。

---

## 8. 禁止清单

| 禁止 | 为什么 |
|---|---|
| 自绘滚动条 / 右键菜单 / 对话框 | 系统版本一升级就过时，且不支持触控板惯性 |
| Material 阴影（elevation） | Windows 用 1px 描边 + 层级底色表达层次，不用投影 |
| 圆角 ≥ 12px 的卡片 | Win11 控件 4px、容器 8px，超过就像移动端 |
| 整块彩色卡片 | 内容层不用饱和色，彩色只做 3px 色条 / 小圆点 |
| 底部 Tab / FAB / Snackbar | 这些是移动端范式，桌面用左导航 / CommandBar / InfoBar |
| 自绘"玻璃"模仿 Mica | 直接 `MicaBackdrop`，自绘的模糊不跟随壁纸、不支持省电降级 |
| 自定义窗口边框 | 让系统画，圆角/阴影/贴边都由 DWM 处理 |

---

## 9. 与 Android 端的控件对照

| Android（现有） | Windows（桌面） |
|---|---|
| 底栏 4 Tab | `NavigationView` 左导航 |
| ViewPager2 翻周 | CommandBar 的 ‹ › + 键盘 |
| 自绘课表 GridView | `Grid` + 每课一个 `Button` |
| `SwipeRefreshLayout` | `RefreshContainer` |
| `MaterialCardView` | `Grid` + `CardBackgroundFillColorDefaultBrush` + 8px 圆角 |
| `BottomSheetDialog` | `ContentDialog`（居中）或 `Flyout`（贴边） |
| `Snackbar` / Toast | `InfoBar`（可关闭、可带按钮） |
| `AlertDialog` | `ContentDialog` |
| 自绘扫码页 | `MediaCapture` + 系统相机预览（后期） |
| 通知胶囊 / 小组件 | 悬浮窗 + `AppNotification` |

---

## 10. 验收清单

- [ ] 窗口拖动、双击标题栏最大化、贴边分屏、Aero Snap 全部正常
- [ ] 系统切换亮/暗主题，界面即时跟随，无需重启
- [ ] 系统更换强调色，主按钮/选中条跟随
- [ ] 系统缩放 125% / 150%，课表 7 列不重叠、文字不糊
- [ ] 高对比度模式下所有文字可读
- [ ] 全程只用键盘可完成「翻周 → 打开课程 → 返回」
- [ ] 截图与 Windows 设置页、文件资源管理器并排看，风格一致
