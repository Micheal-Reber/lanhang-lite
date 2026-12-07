# 桌面端开发约定

> 2026-12-07 起生效。这份文档是**判据**，不是建议 —— 评审时逐条对照。
> 界面视觉与交互的判据在 [`windows-ui-spec.md`](windows-ui-spec.md)，这里管的是技术与工程规范。

## 1. 技术栈（不得擅自更换）

C# / .NET 8 / WinUI 3 / Windows App SDK / XAML / MVVM / CommunityToolkit.Mvvm / Microsoft.Extensions.DependencyInjection。

禁止：Electron、React/Vue、HTML 界面、WebView 冒充整个应用、自绘控件模仿原生控件。
**例外**：显示第三方 H5 页面时用 WebView 是正当用途（目前没做，计划走系统浏览器）。

SQLite：**暂不引入**。课表缓存是「按周的 JSON 文件」，登录态是键值 JSON，都不需要关系库。
真到了需要（比如离线检索全部课程/成绩）再引，不要为"规范里提到了"而提前引。

## 2. 分层

```
Lanhang.Core/            协议与规则，零 UI 依赖，可被测试与自测程序复用
  Models/                与服务端一一对应的数据模型（中文键用 JsonPropertyName 钉死）
  Repositories/          数据访问：课表仓储（按周缓存）、成绩仓储
  Services/              网络、Cookie、RSA、JWT、会话、存储、认证业务
  Domain/                纯规则：PeriodClock（作息）、ScheduleWeek（周次推算）、DayCourses（合并）
Lanhang.Desktop/         WinUI 3 应用
  Views/                 XAML + 极薄 code-behind
  ViewModels/            界面状态与交互逻辑（ObservableObject / RelayCommand）
  Services/              桌面专属：托盘、通知、提醒、主题、开机自启、导航
  Helpers/               纯 View 层的复用代码（课表网格绘制）
  Converters/            IValueConverter
  Resources/             样式与主题（全应用唯一收口处）
  Assets/                图标（由 tools/make-icon.py 生成）
Lanhang.Tests/           xunit 单元测试（纯逻辑）
Lanhang.SelfTest/        联网冒烟测试（需要真实网络，不进 CI）
```

`Domain/` 是刻意加的：纯规则既不属于 Models（数据形状），也不属于 Services（副作用），
塞进任何一边都会让那条边界变模糊。

## 3. MVVM 边界

| 允许 | 不允许 |
|---|---|
| View 创建控件、设 Grid 坐标、处理 PasswordBox 明文 | View 里发请求、算周次、拼错误文案 |
| View 把控件事件转成 ViewModel 的命令/属性赋值 | ViewModel 引用 `Button`/`Grid` 等控件类型 |
| ViewModel 通过事件通知 View「该重画了」 | ViewModel 直接操作 `GridHost.Children` |
| Service 里做业务（认证、提醒调度） | 业务逻辑塞进 `MainWindow.xaml.cs` |

判断标准：**删掉 XAML 后，这个类还能不能编译**。ViewModel 必须能。

课表网格是唯一例外：它必须创建控件，所以放在 `Helpers/ScheduleGridRenderer`，
输入是 `IReadOnlyList<IReadOnlyList<Block>>`（Domain 的产物），不带任何业务判断。

## 4. 依赖注入

- 组合根只有一个：`App.ConfigureServices`。
- core 的注册写在 `Lanhang.Core/LanhangServiceCollectionExtensions.AddLanhangCore(root)`，
  桌面端、自测、单测共用，避免三处走样。
- 页面通过**构造函数**拿 ViewModel；`NavigationService` 用「从容器取实例 → 赋给 Frame.Content」，
  因为 `Frame.Navigate(typeof(Page))` 要求无参构造，与注入冲突。
- 生命周期：服务与 ViewModel 的容器均用 Singleton/Transient 明确区分；
  ViewModel 是 Transient（每次进页面一个新实例），避免上一次的加载状态残留。

## 5. 异步与异常

- 网络一律 `async/await` + `CancellationToken` 透传；`ConfigureAwait(false)` 只用在 core 里。
- 预期内的失败（业务码、网络不通）**不抛到 UI 线程**：Service 返回可展示的文案，
  或 Repository 抛 `ApiException` 由 ViewModel 捕获转成 `ErrorMessage`。
- `async void` 只允许出现在事件处理器，且必须自带 try/catch 或调用已知安全的命令。
- 所有 `InfoBar` 的错误文案必须能说清「发生了什么 + 怎么办」，不要只显示异常类型。

### 5.1 启动失败必须"看得见"

未打包 WinUI 应用在 `OnLaunched` 里抛异常时，**进程会继续跑、窗口一个都不建**，
用户看到的只有「双击没反应」。所以：

1. `OnLaunched` 全体包 try/catch；
2. 异常写 `%LOCALAPPDATA%\LanhangLite\crash.log`（`CrashLog.Write`）；
3. 同时弹原生 `MessageBox`（此时 XAML 还不一定可用），把堆栈路径写进弹窗；
4. `Application.UnhandledException` / `AppDomain.UnhandledException` /
   `TaskScheduler.UnobservedTaskException` 三条路径都要接。

排查口径：**进程在 ≠ 启动成功**。判断必须看 `MainWindowHandle != 0` 且标题正确，
只看「8 秒没退出」会被这种静默失败骗过去（2026-12-07 就发生过一次）。

**弹窗标题必须与主窗口标题不同**（用「蓝航 Lite · 启动失败」）。曾经把 MessageBox 的
caption 也写成「蓝航 Lite」，结果自检把错误弹窗当成了主窗口 —— 检测通过、实际没启动。

### 5.2 发布包必须自带 XAML 编译产物

`dotnet publish` **不会**复制 `*.xbf` 与 `resources.pri`。缺了它们，
`MainWindow.InitializeComponent()` 会抛 `XamlParseException`，表现是弹窗或「进程在、无窗口」。
`publish.sh` 因此在 publish 之后从 Release 的 build 输出补齐，并断言 xbf 数量 > 0，
不满足就直接失败，不交打不开的包。

验证一条发布包能不能跑，必须**跑一次**并满足三条：进程未退出、`MainWindowTitle == "蓝航 Lite"`、
`%LOCALAPPDATA%\LanhangLite\crash.log` 没有新增记录。

### 5.2 DI 能解析什么，不能解析什么

容器只会解析**注册过的服务类型**。构造函数里出现这些类型必须显式给工厂，否则是
运行时 `InvalidOperationException`（编译期查不出来）：

| 类型 | 例子 | 处理 |
|---|---|---|
| `Func<T>` / `Action` | `ScheduleWeek(Session, Func<long> cacheLastModified)` | `AddSingleton(sp => new X(...))` |
| 基本类型 | `string rootDir`、`int port` | 包成 `StoragePaths` 这类配置对象 |
| 带默认值的可选参数 | `ctor(string? root = null)` | 不能依赖默认值，容器会当作必填 |

实际踩过：`services.AddSingleton<ScheduleWeek>()` 在启动时炸掉，
因为 `Func<long>` 解析不出来 —— 整个应用表现为「打不开」。

## 6. 资源与主题

- 颜色**只能**用系统 ThemeResource（`TextFillColorPrimaryBrush`、`CardBackgroundFillColorDefaultBrush` 等），
  仓库里不出现十六进制颜色（课程色板除外，那是内容色）。
- 字号只用 Caption / Body / BodyStrong / Subtitle / Title / TitleLarge；圆角只用 4 / 8。
- 样式集中在 `Resources/Styles.xaml`，页面里不写内联 Style。
- 主题切换入口只有 `ThemeService.Apply()`，不要在别处改 `RequestedTheme`。

## 7. 质量门槛

提交前必须全绿：

```bash
DOTNET=E:/dev/dotnet8/dotnet.exe
$DOTNET build desktop/LanhangLite.Desktop.sln -c Debug     # 0 error
$DOTNET test desktop/src/Lanhang.Tests                     # 49 passed
$DOTNET run --project desktop/src/Lanhang.SelfTest         # 联网三项 PASS
```

冷启动检查（崩溃即失败）：启动后 8 秒内进程不得退出；因为 Git Bash 对 GUI 进程的退出码不可靠，
判断要以 PowerShell 的 `Start-Process + WaitForExit` 为准。

## 8. 已知偏差（有意为之，改前先讨论）

| 偏差 | 理由 |
|---|---|
| 标题栏自绘（`ExtendsContentIntoTitleBar` + 48px 条） | Win11 现代应用（设置、资源管理器、Terminal）都这么做；系统按钮仍由 Windows 绘制，Snap 布局、双击最大化、拖拽都保留。**不是**自绘按钮。
| 托盘图标手写 `Shell_NotifyIcon` | H.NotifyIcon 之类要跟 WinAppSDK/WinRT.Runtime 版本对齐（已被 SettingsCard 坑过一次）；user32 无版本风险。
| 设置行手写（不用 CommunityToolkit SettingsCard） | 8.3 依赖 WinRT.Runtime 2.2，与 WinAppSDK 1.8 的 2.1 冲突（CS1705）。
| `WindowsSdkPackageVersion` 手动指定 10.0.26100.56 | CommunityToolkit.Mvvm 8.4 的硬要求；SDK 8.0.404 自带的投影包版本更低。

## 9. 不允许做的事

- 不留没有说明的 TODO。要么做完，要么在文档里登记为「未实现」并写清原因。
- 不删已有功能。校园网页是**占位**不是删功能：控件禁用 + 明示"尚未接通"。
- 不用假数据冒充实现。`SampleData` 已删除；所有列表都走真实仓储。
- 不在 ViewModel 里 `App.Services.GetRequiredService`（服务定位器）——需要什么就在构造函数里声明。
