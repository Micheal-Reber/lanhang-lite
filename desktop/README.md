# 蓝航 Lite · Windows 桌面端

WinUI 3（C# / .NET 8）原生桌面客户端，MVVM + 依赖注入。
界面判据见 [`../docs/windows-ui-spec.md`](../docs/windows-ui-spec.md)，
技术规范见 [`../docs/windows-dev-conventions.md`](../docs/windows-dev-conventions.md)，
选型取舍见 [`../docs/windows-port-research.md`](../docs/windows-port-research.md)。

## 结构

```
desktop/
  LanhangLite.Desktop.sln
  publish.sh                 # 发布成可整目录分发的自包含版本
  tools/make-icon.py         # 由一张方形 PNG 生成 app.ico + 标题栏位图
  src/
    Lanhang.Core/            # 协议 + 规则，零 UI 依赖
      Models/                # 服务端模型（中文键用 JsonPropertyName 钉死）
      Repositories/          # 课表仓储（按周缓存）、成绩仓储
      Services/              # HttpClient、CookieJar、RSA、JWT、会话、存储、认证
      Domain/                # 纯规则：PeriodClock、ScheduleWeek、DayCourses
    Lanhang.Desktop/         # WinUI 3 应用
      Views/                 # XAML + 极薄 code-behind
      ViewModels/            # 界面状态与交互（ObservableObject / RelayCommand）
      Services/              # 托盘、通知、提醒、主题、自启、导航
      Helpers/               # 课表网格绘制（纯 View 层复用）
      Converters/            # 值转换器
      Resources/Styles.xaml  # 全应用唯一的样式收口处
      Assets/                # app.ico + app-{32,64,256}.png（tools/make-icon.py 生成）
    Lanhang.Tests/           # xunit 单元测试（纯逻辑，49 项）
    Lanhang.SelfTest/        # 联网冒烟测试（需要真实网络，不进 CI）
```

## 构建

本机 SDK 在 `E:\dev\dotnet8`（这台机器原本只装了运行时）：

```bash
DOTNET=E:/dev/dotnet8/dotnet.exe

# 编译
$DOTNET build desktop/LanhangLite.Desktop.sln -c Debug

# 运行
$DOTNET run --project desktop/src/Lanhang.Desktop

# 单元测试（纯逻辑，不需要网络和账号）
$DOTNET test desktop/src/Lanhang.Tests

# 联网冒烟（会真的请求一次 configuration/all）
$DOTNET run --project desktop/src/Lanhang.SelfTest

# 发布（自带 .NET 与 Windows App SDK，约 210MB；框架依赖版约 139MB）
bash desktop/publish.sh
```

> 发布脚本刻意不删旧目录（每次输出到 `dist/<时间戳>/`），出错时能回滚上一个版本。

## 已实现

- 登录（RSA/PKCS#1 加密密码）、登录态持久化、退出登录
- 课表：7×12 网格、今天整列着色、连堂合并、单双周过滤、按周缓存、翻周、刷新
- 成绩：学期切换、统计（总学分 / 加权均分 / 门数）、不及格不铺红底
- **校园网认证**：深澜 5.2 原生协议（ac_id / 身份域探测 → get_challenge → srun_portal），
  含 XXTEA 变体与自定义 base64；密码用 Windows DPAPI 加密保存；支持查询在线状态与下线
- 课前提醒：托盘常驻轮询，学期外不响，睡眠唤醒后只补 5 分钟内的
- 托盘图标 + 原生右键菜单、关闭收进托盘、开机自启（HKCU Run 键）
- Mica / Acrylic 回退、自绘 48px 标题栏、亮暗跟随系统、系统强调色
- 设置页：主题、提醒开关与提前量、托盘行为、自启动、账号

## 未实现（下一步）

| 项 | 说明 |
|---|---|
| 办事大厅 / 赣青二课 | 计划用系统浏览器打开（内嵌 WebView2 要多写约 300 行 COM 包装，见规范 §6.3） |
| 桌面悬浮课表 | 规范 §6 已设计（AppWindow + 置顶 + Acrylic），未开始 |
| 自建课程 / 导出 .ics / .csv | core 里的 `Block`/`DayCourses` 已支持额外课程层，UI 与导出器未做 |
| 工作圈 | ✅ 已全量复刻（见下方「工作圈」小节） |
| 私信 IM | 不做（融云无桌面端 SDK） |

> ⚠️ 校园网认证的**加密与解析有单测**（MD5/SHA1/HMAC-MD5 公开向量、XXTEA 长度关系、
> 身份域下拉解析），但**四步握手只能在校园网内验证**。校外环境下页面会正常显示
> 「未连接校园网」，这不是 bug。

## 工作圈

对照 Android 端 `app/src/main/java/com/lanhang/lite/moments`（7,203 行）逐项复刻：

| 能力 | 实现 |
|---|---|
| 时间线 | `GET /moments/api/timeline` → `result.feed_ids`；**必须带 Authorization**，否则 20008 |
| 卡片 | 头像（`/staffs/batch` 的 `portrait_url`，缩略图优先）、正文、图片九宫格、点赞人、评论（含「回复 某某」） |
| 无限滚动 | 从可视树找 ListView 内部 ScrollViewer，距底部 240px 预取下一页 |
| 图片查看 | ScrollViewer `ZoomMode`（Ctrl+滚轮 / 触控板捏合） |
| 个人主页 / 我的动态 | `MomentProfileDialog`；`GET /timeline/{userId}` |
| 发布 | 文本 + 最多 9 图；压缩用 WinRT `BitmapEncoder`；上传 `get_image_token` + multipart |
| 互动消息 | `GET /message/history`、`/message/unread`（**裸数组**）；按钮显示未读数 |
| 过滤 | 广告档 + 自定义词 + 屏蔽某人；判定顺序：屏蔽 → 自己 → 失物豁免 → 关键词 |
| 搜索 | 服务端无搜索接口，翻时间线 + 本地匹配，显示「已翻 N 条」并支持再往前翻 |
| 详情 | 单条动态就地展开、评论、点赞 |

> 两处只有桌面端才有的取舍：个人主页/详情/搜索/过滤都用 **Dialog** 而不是新页面 ——
> 主导航是扁平的（没有返回栈），Dialog 天然能回到原来的滚动位置。

## 几个刻意的实现选择

- **Cookie 自己管**，不用 `CookieContainer`：需要「只清 miniapp 域、保留 RCESESSIONID」，
  且要明文落盘以便排查。匹配规则照抄 RFC6265（domain / path / secure）。
- **手动处理重定向**：握手靠 302 从 `go.nchu.edu.cn` 跳到 miniapp，而 `Set-Cookie`
  出现在中间那一跳上；交给 `HttpClientHandler` 自动跳转就看不到它了。
- **不引 CommunityToolkit 的 SettingsCard**：8.3 依赖 WinRT.Runtime 2.2，与 WindowsAppSDK 1.8
  的 2.1 冲突（CS1705），且它的程序集只提供 `net8.0-windows10.0.26100`。用 `SettingsRowStyle`
  手写等价行，视觉相同。
- **托盘手写 Shell_NotifyIcon**，不引托盘库：同上是版本耦合问题，而 user32 没有版本风险。

## 图标

`src/Lanhang.Desktop/Assets/` 由 `tools/make-icon.py` 从一张方形 PNG 生成，**不要手工改**：

```bash
python desktop/tools/make-icon.py "路径/logo.png"
```

- `app.ico`：9 档尺寸（16/20/24/32/40/48/64/128/256）。csproj 的 `ApplicationIcon` 把它内嵌进 exe，
  任务栏、Alt+Tab、资源管理器预览都读它。
- `app-{32,64,256}.png`：标题栏与登录页用（XAML 的 `Image` 不认 ico）。

两个刻意的处理：

1. **小尺寸单独裁切**。原图标志四周留白多，直接缩到 16px 会糊成一团。所以 16/20/24 三档从
   「主体外框再留 12% 边」的紧凑画布渲染，大尺寸保持原构图。
2. **ICO 容器手写**。Pillow 的 `sizes=` 只会对同一张图反复缩放，拿不到「每档不同裁切」的效果，
   所以自己拼 ICONDIR + 每档 PNG（Win10/11 认）。

托盘图标走 `Assets/app.ico` 并按 `SM_CXSMICON` 取尺寸（150% 缩放要 24px，直接缩最大图标会糊），
取不到才回退到从 exe 提取。

## 数据位置
`%LOCALAPPDATA%\LanhangLite\`

- `store.json`：登录态、设置、已弹出的提醒标记
- `cookies.json`：Cookie（明文，与本机登录会话等价，勿外传）
- `cache/schedule_*.json`：课表按周缓存

删掉整个目录等于恢复出厂。**不要**在公开仓库或截图里带上这个目录的内容。
