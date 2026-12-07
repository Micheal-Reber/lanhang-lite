# Hoshi Reader Android 设计规范调研与适配建议

调研对象：<https://github.com/HuangAntimony/Hoshi-Reader-Android>
调研时间：2026-10-25（仓库 HEAD，`pushed_at` 2026-10-24）
对照对象：本项目 蓝航Lite（`com.lanhang.lite`，MIT）

> 结论先行：Hoshi 值得抄的不是「Hilt + Compose + Navigation3」那套技术栈，而是它**用文档把「谁拥有什么」钉死**的治理方式、**按角色命名的文件体系**、以及**三条不依赖任何三方库的契约**（UiText 文案引用、SettingsLoadState 加载门槛、Throwable 诊断链）。技术栈部分和本项目「禁止新增依赖 / Compose 只用于两个控件」的红线直接冲突，照搬会翻车。

---

## 一、对象画像

| 维度 | Hoshi Reader | 蓝航Lite |
|---|---|---|
| Kotlin 文件（main） | 415（其中 `features/` 344） | 49 |
| 模块数 | 1 个 `app` 模块（显式声明「One Android app module」） | 1 个 `app` 模块 |
| UI 体系 | 全量 Compose + Material 3 | ViewBinding + Fragment（Compose 仅底栏/FAB） |
| DI | Hilt 2.59.2（`@HiltAndroidApp` + `di/` 4 文件） | 无，23 个 `object` 单例 + `init(context)` |
| 状态层 | 18 个 `@HiltViewModel`，immutable `StateFlow` | 0 个 ViewModel |
| 导航 | Navigation3，sealed `AppRoute` + 每 Tab 独立回退栈 | ViewPager2 + 4 个 Tab 常量 |
| 持久化 | DataStore + Kotlin Serialization/Moshi | SharedPreferences + Gson |
| 测试 | 330 JVM 测试 + 83 仪器测试 + JS 测试 | **0**（无 `src/test`、无 `androidTest`） |
| 文档 | 7 份，各有指定读者与更新触发条件 | `AGENTS.md` 1 份 |
| CI | GitHub Actions：`test lint assembleDebug` + 预览包发布 | 无 |
| 许可 | **GPL-3.0** | MIT |
| 规模 | 12.5 MB 源码，含 Rust/UniFFI、JNI、Media3 | ~1 MB 纯 Kotlin |

规模差 8 倍，这决定了**哪些约定是思想（可移植），哪些是规模产物（不可移植）**。

---

## 二、它实际遵循的约定（附证据）

### 2.1 文档驱动的工程治理：每份文档有「指定读者 + 更新触发条件」

`AGENTS.md:17-26` 是一张表，不是散文：

| 文档 | 读者与职责 | 更新触发 |
| --- | --- | --- |
| `AGENTS.md` | Agent 工作入口、文档治理 | 工作方式/分工变化 |
| `README.md` | 人类的项目介绍 | 用户上手所需信息变化 |
| `docs/ARCHITECTURE.md` | Agent 的代码地图 + 实现契约 | owner / 跨层约束 / 数据契约变化 |
| `docs/VALIDATION.md` | 可复用的测试与避坑方法 | 验证方法变化 |
| `docs/ARCHITECTURE_REFACTORING.md` | 未解决的架构债务 | 新缺口确认或完成 |

配套三条硬规则（`AGENTS.md:30-33`）：
- 优先**原位修订、合并重复、删除失效内容**，不追加"补充说明 V2"。
- 长期信息必须「具体、已验证、可跨会话复用」；单次调查结论留在 PR，**不进文档**。
- 调整结构时同步更新导航与引用。

> 这条最有价值：它把「文档腐化」当成显式敌人，而不是靠自律。

### 2.2 包划分：`features/` = 用户能力，其余顶层包 = 跨功能基础设施

```
moe/antimony/hoshi/
├── features/        344  ← 按用户可感知能力切分（bookshelf/reader/dictionary/anki/tts/sasayaki/sync/...）
├── ui/               16  ← 跨功能 UI 原语（UiText、ErrorDetails、HoshiContainers、theme/）
├── epub/             13  ← 领域模型 + 存储（BookRepository/BookStorage/BookStatisticsStore）
├── navigation/       12  ← 壳层与路由
├── dictionary/        9  ← 原生桥接与查询服务
├── importing/ di/ profiles/ webview/ network/ content/
└── MainActivity.kt / HoshiApplication.kt（根上只留 5 个入口文件）
```

判据很清晰：**用户能说出名字的功能放 `features/`；被两个以上 feature 复用的技术能力放顶层**。`features/` 内部不再分 `ui/data/domain` 三层——它靠文件名后缀表达角色（见下）。

### 2.3 命名风格：文件名 = 类型名 = 角色后缀，禁止泛称

415 个 main 文件的后缀统计：

| 后缀 | 数量 | 含义 |
|---|---|---|
| `View` | 28 | 纯 Composable 页面（`DisplaySettingsView`） |
| `Repository` | 25 | 唯一数据写入口，拥有 IO/DB/网络/阻塞线程边界 |
| `ViewModel` | 18 | `@HiltViewModel` + `StateFlow` |
| `Settings` | 11 | 纯数据类，无行为 |
| `State` / `UiState` | 14 | 单一不可变状态 |
| `Coordinator` | 8 | 串行化多步流程（`SasayakiTranscriptionCoordinator`） |
| `Store` | 6 | 单一持久化介质（`BookStatisticsStore`） |
| `Controller` / `Manager` / `Service` | 18 | 生命周期或系统集成 |
| `Scheduler` / `Gate` / `Lock` / `Registry` / `Tracker` | 11 | 精确到一种并发/时序问题 |

对照几个真实文件名，规则是「**职责名 + 名词后缀**，读文件名就知道它解决什么**问题**」：
`PendingImportGate`（导入互斥）、`BookWorkRegistry`（删除前等待在途工作）、`BookStorageLock`（原子写串行化）、`SyncReloadScheduler`（合并高频变更）、`NonfatalDiagnosticsStore`（有界错误历史）。

**没有 `Util` / `Helper` / `Common` / `Utils.kt`**——415 个文件里一个都没有。

其他约定：
- 可见性默认**收紧**：`internal class BookshelfViewModel`、`internal fun SettingsContent`、`internal fun <T> Flow<T>.settingsLoadState()`。只有跨包契约才 `public`。
- 注释只写**不变量**，不写实现步骤。典型：`/** Only confirmed persisted settings reach the controls inside [content]. */`（`SettingsDetailScaffold.kt:35`）、`/** Only the outside edges are drawn, so adjacent lazy items form one closed group. */`（`HoshiSurfaceRoles.kt:63`）。
- 测试文件名 = `被测类型 + Test`，包路径与生产代码镜像；测试方法名是**完整行为句**：`simplifiedChineseDefinesEveryTranslatableDefaultString`、`translatedResourcesKeepDefaultFormatArguments`（不用反引号）。

### 2.4 分层契约：Repository 拥有 IO，UI 只读不可变状态

`ARCHITECTURE.md:52-54`：

> New dependencies use constructor injection and Hilt modules/qualifiers; ViewModels use `@HiltViewModel`, immutable `StateFlow` state and **state down / events up**. Repositories own file/database/native/network operations and blocking-work dispatcher boundaries.

- `MainActivity` 只有 158 行，不写业务，只做 intent 解析 + 主题 + 把壳挂上（`MainActivity.kt:49-70`）。
- ViewModel 的 `uiState` 是 `StateFlow<XxxUiState>`，对外只读；写入口全是 `fun xxx()`。
- **导航状态用 sealed interface + `@Serializable` 数据类**（`AppRoute.kt`），不是字符串路由；`SettingsDetailSection` 用枚举而不是 Int 常量。
- 每个 Tab 独立回退栈 + `rememberSaveableStateHolderNavEntryDecorator()`（`ARCHITECTURE.md:59-64`）。

### 2.5 错误契约（三条，全部零依赖）

这是我认为**最值得抄**的部分。

1. **`UiText`——文案是资源引用，不是字符串**（`ui/UiText.kt`，46 行）

```kotlin
sealed interface UiText {
    data class Resource(@StringRes val id: Int, val args: List<Any> = emptyList()) : UiText
    data class Plural(@PluralsRes val id: Int, val quantity: Int, val args: List<Any> = emptyList()) : UiText
    data class Literal(val value: String) : UiText          // 外部诊断原文
    data class Joined(val parts: List<UiText>, val separator: String = "\n") : UiText
}
fun UiText.resolve(resources: Resources): String
```

`ARCHITECTURE.md:95-97` 把边界写死了：

> Compose uses `stringResource`/`pluralStringResource`; **non-UI messages use `UiText` or an equivalent resource reference, without retaining a `Context`**. Original external diagnostics retain their actual text.

2. **`withErrorDetails`——可见错误必须同时携带「本地化操作名 + 原始诊断链」**（`ui/ErrorDetails.kt`，33 行）

```kotlin
fun UiText.withErrorDetails(error: Throwable): UiText {
    ErrorDiagnosticEvents.buffer.record(this, error)    // 进运行时历史
    return UiText.Joined(listOf(this, UiText.Literal(error.diagnosticMessage())))
}
fun Throwable.diagnosticMessage(): String = /* 沿 cause 链收集 localizedMessage，去环 */
```

3. **`CancellationException` 必须原样上抛**，不得被 `catch (e: Exception)` 吞成「操作失败」——`diagnosticMessage()` 第一行就是 `if (this is CancellationException) throw this`。

诊断流水线（`ARCHITECTURE.md:105-131`）：`ErrorDiagnosticBuffer`（按 weak identity 去重）→ `NonfatalDiagnosticsLogger`（Application 作用域的 IO 协程消费）→ `NonfatalDiagnosticsStore`（有界 JSON 原子替换）。**UI 侧格式化做零磁盘 IO**，日志组件自身的失败与业务错误隔离。

### 2.6 加载门槛：持久化控件只在 `Loaded` 之后渲染

`SettingsLoadState.kt`（72 行，零依赖）：

```kotlin
sealed interface SettingsLoadState<out T> {
    data object Loading : SettingsLoadState<Nothing>
    data class Loaded<T>(val value: T) : SettingsLoadState<T>
    data class Failed(val message: UiText) : SettingsLoadState<Nothing>
}
```

契约（`ARCHITECTURE.md:69-73`）：

> Persisted controls require a confirmed `SettingsLoadState.Loaded`; **All required sources must load; show Loading or a retryable error beforehand.**

`SettingsDetailScaffold` 强制这个顺序（Loading → Failed+重试 → Loaded 才进 `content`）。它解决的正是「先渲染默认值、再被真实值覆盖」导致的**开关闪烁**。

### 2.7 本地化：双语资源 + 平台 LocaleManager + 自动化守卫

- 可见文案**必须在 `values/strings.xml` 和 `values-zh-rCN/strings.xml` 同时存在**（`ARCHITECTURE.md:93-94`）。
- 语言切换用平台能力（`features/settings/AppLanguage.kt`，44 行）：

```kotlin
enum class AppLanguageMode(val languageTags: String) { System(""), English("en-US"), SimplifiedChinese("zh-CN") }
fun Context.setAppLanguageMode(mode: AppLanguageMode) =   // API 33+ LocaleManager
    getSystemService(LocaleManager::class.java).setApplicationLocales(mode.toLocaleList())
```

配套 `androidResources { generateLocaleConfig = true }`（`app/build.gradle.kts:147-149`），让 App 名称在系统设置里也跟随应用语言。

- **守卫测试**（`app/src/test/.../LocalizationResourceTest.kt`，319 行）用 DOM 解析 XML 断言四件事：
  1. 默认语言每个 `translatable` 字符串在 zh 侧都存在；
  2. `<plurals>` 的 quantity 集合一致；
  3. 翻译后 `%1$s` 等格式参数**不丢失**；
  4. 英文重复字符串必须带 `comment` 区分语境。

  没有这条测试，双语维护必然漂移。

### 2.8 UI 与交互模式

- **页面骨架唯一**：`Scaffold` + `CenterAlignedTopAppBar` + `BackHandler(onClose)`，标题 `FontWeight.SemiBold`，返回图标 `Icons.AutoMirrored.Rounded.ArrowBack`（`SettingsDetailScaffold.kt:93-117`）。
- **设置分组三段式**（`SettingsGroup.kt`，49 行）：`SectionTitle`（`titleMedium` + SemiBold + `onSurfaceVariant`）+ `GroupCard`（`Surface`，圆角 24dp，`tonalElevation = 0.dp`）+ `GroupDivider`（左右 16dp 内缩）。
- **扁平化**：全局 `tonalElevation = 0.dp`、`shadowElevation` 在 e-ink 下强制 0；卡片靠**描边**而非阴影分组。
- **语义色角色表**（`ui/theme/HoshiSurfaceRoles.kt`，80 行）：把 Material 的 30 多个 `surfaceContainer*` 收敛成 12 个有业务含义的槽位——

```kotlin
data class HoshiSurfaceRoles(page, navigation, group, nested, overlay,
                             selected, onSelected, content, muted, divider, outline, outlineContainers)
```

UI 代码里只出现 `hoshiSurfaces.group`，不出现 `surfaceContainerLowest`。这是「**同一语义在不同主题下取哪个色**」的决策集中点，也是本项目 `ScheduleStyle` 已经在做的事，只是没推广到全 App。

- **控件包装而非分叉**：`HoshiAlertDialog` / `HoshiDropdownMenu`（`ui/HoshiContainers.kt`）使用与 Material 相同的签名，只在内部注入本 App 的色与描边策略。调用方无感知，主题策略变更只改一处。
- **样式修饰器化**：`Modifier.hoshiContainerOutline(shape)`、`Modifier.hoshiGroupOutline(first, last, ...)`——「相邻列表项合成一个闭合外框」这种细节被做成了可复用修饰器。
- 图标只用 Material Icons / Material vector / 既有品牌资源（`ARCHITECTURE.md:98-99`）。

### 2.9 验证与提交

`VALIDATION.md` 的核心是**按改动类型的检查矩阵**，而不是「跑全部测试」：

| 改动类型 | 完成检查 |
|---|---|
| 仅文档 | `git diff --check`；核对引用路径与锚点 |
| App 代码/数据/架构 | `./gradlew test` + `assembleDebug` |
| 资源/manifest/UI 接线/打包 | 追加 `./gradlew lint` |
| 可见字符串 | 追加 `LocalizationResourceTest` |
| SDK/ABI/签名/原生打包 | 追加 `assembleRelease` + 检查 APK 内库、版本、签名、commit |

另有两条硬约束：
- 设备测试**不得**用 `connectedAndroidTest`（会重装/清数据），必须 `adb install -r` + 单类单方法；
- 「渲染与延迟结论必须有设备证据」，不许凭构建成功就宣称修好。

提交：Conventional Commits + issue closing keyword；`CHANGELOG.md` 只写**用户可感知**的变化，同一功能合并表述，未发布功能的后续调整并回原条目。

构建侧两个可抄的小约定（`app/build.gradle.kts`）：
- `buildConfigField("String", "BUILD_COMMIT_SHA", ...)` 且用 `require(sha.matches("[0-9a-f]{40}"))` 强制完整 SHA —— 出了问题能定位到确切提交（对应 `BuildCommit.kt`）。
- 发行签名四项环境变量**要么全有、要么全无**，只给一半直接 `throw GradleException`，不给「静默产出未签名包」的机会。

---

## 三、与本项目对照

| 维度 | Hoshi | 本项目现状 | 差距性质 |
|---|---|---|---|
| 文档 owner 归属 | 30+ 行 owner 表，任务→文件→责任 | `AGENTS.md` 有端点、坑、红线，但**没有「改某个功能先读哪里」的索引** | 可补，成本低 |
| 角色命名 | 后缀严格，无 Util/Helper | 大体不错（`ScheduleRepository`/`ScheduleExporter`/`ScheduleStyle`），但 `util/LocaleHelper.kt` 是唯一泛称，且 `util/` 只有 1 个文件 | 小修 |
| 包结构 | `features/` 平铺 + 顶层基础设施 | `schedule/` 10 文件混了 **6 种角色**（Repository/Models/Exporter/Preview/Backdrop+Style/Fragment+Adapter+BackgroundActivity/PeriodClock） | 中型重构，收益中等 |
| 文案边界 | `UiText`，不含 Context | net/repository 层共 6 个文件用 `AppContext.instance.getString(...)` **当场解析** | **该改**，是真实缺陷 |
| 错误诊断 | 可见错误 = 操作名 + 原因链；缓冲+持久化 | `Diagnostics.record` 只落盘、不呈现；`ApiException(code, msg)` 的 msg 常是「网络异常」这类无原因文本 | 该改 |
| 加载状态 | `SettingsLoadState` 三态 + 重试 | 各 Fragment 各自 `try/catch` + `tvEmpty` + `toast`，三处写法不同 | 该统一 |
| 文案守卫 | 319 行单测断言键/参数/复数一致 | **无**（刚做完 200+ 键 i18n，靠人工对齐） | 该补，但受依赖红线约束 |
| 主题角色 | `HoshiSurfaceRoles` 12 槽位 | `ScheduleStyle` 已在课表内做了同类事；全局仍有 17 处硬编码色值 | 部分可行 |
| 测试 | 413 个 | 0 个 | 结构性问题，需先有可测边界 |
| DI | Hilt | 23 个 `object` + `init(context)`，`GradesRepository` 无法在测试里替换 | 受依赖红线限制，只能做半个 |

---

## 四、可以引入的规范，分三级

### A 级：零新增依赖，建议立刻做

#### A1. 在 `AGENTS.md` 增加「owner 索引表」（≤15 行）

现在第 3 节是流水账式文件清单，读完不知道「改课表的周次切换该动哪个文件」。补一张表，每行一句**不变量**：

```markdown
| 我要改… | 先读 | 不可破坏的约束 |
|---|---|---|
| 课表数据来源/周次 | schedule/ScheduleRepository.kt | 唯一写入口；GetSchedule 必须按周请求，不带 week 只返回当前周 |
| 课表视图/网格 | schedule/ScheduleFragment.kt + PeriodClock.kt | 节次时间只能来自 PeriodClock，不得在布局或渲染器里另写一份 |
| 课表样式/背景 | schedule/ScheduleStyle.kt + ScheduleBackdrop.kt | 主题色只在 ScheduleStyle 里按语义取名 |
| 桌面小部件 | widget/ScheduleWidgetData.kt → Renderer | 文案在 Data 层 resolve 为 String 后再进 RemoteViews |
| 网络与登录态 | net/ApiClient.kt + MiniappApi.kt | ldapToken 2h 过期；空 body = 会话失效，只清 miniapp 域 Cookie |
| 工作圈 | net/MomentsApi.kt + moments/ | 成功码是 20000；auth 过期 20003 自动重登一次 |
| 文案/多语言 | res/values*/strings.xml | 两个语言文件必须键集一致、占位符一致 |
```

价值：接续会话时不用重读 49 个文件；也避免「同一份约束在两处描述不一致」（上次「Compose 只用于 2 个文件」实际是 8 个文件，就是没有单一出处的后果）。

#### A2. `TextRef` 取代「在 net 层 getString」——对应 Hoshi 的 `UiText`

**现状**（真实代码）：

```kotlin
// ScheduleRepository.kt:68
throw ApiException(-1, AppContext.instance.getString(R.string.error_schedule_login))
```

四个问题：① 语言在**抛出那一刻**被固化，异常被缓存/延迟展示时语言是旧的；② `net/` 层被迫依赖 `R` 和全局 `AppContext`，无法脱离 Android 单测；③ `AppContext` 未初始化时直接 NPE；④ 与 Hoshi 的「non-UI 不得持有 Context」正好相反。

**改法**（约 40 行，`core/TextRef.kt`，零依赖）：

```kotlin
sealed interface TextRef {
    data class Res(@StringRes val id: Int, val args: List<Any> = emptyList()) : TextRef
    data class Raw(val text: String) : TextRef          // 服务端 msg / 异常原文，不翻译
    data class Joined(val parts: List<TextRef>) : TextRef
}
fun TextRef.resolve(ctx: Context): String
```

`ApiException(code, TextRef)`；UI 层（Fragment/toast/dialog）第一次接触 Context 时才 `resolve`。改动面：`net/{MinippApi,MomentsApi,RceApi}.kt`、`{schedule/ScheduleRepository,grades/GradesRepository,moments/MomentImageUploader}.kt`，共约 20 处。
**收益**：删掉 net 层对 `R`/`AppContext` 的 6 处依赖，为将来加纯 JVM 测试打开通道。

#### A3. `LoadState<T>` 统一三态与重试——对应 `SettingsLoadState`

**现状**：`GradesFragment` 三处 `binding.tvEmpty.text = getString(...)` + `toast(...)`；`ScheduleFragment` 用自己的空态；`MomentsFragment` 又是另一套（还区分 `reset`）。同一件事三种写法，且 toast 与空态文案重复。

**改法**（约 50 行）：

```kotlin
sealed interface LoadState<out T> {
    data object Loading : LoadState<Nothing>
    data class Ready<T>(val value: T) : LoadState<T>
    data class Failed(val message: TextRef, val cause: Throwable?) : LoadState<Nothing>
}
fun <T> LoadState<T>.render(empty: TextView, error: TextView?, retry: () -> Unit) { … }
```

落到 `ScheduleFragment` / `GradesFragment` / `MomentsFragment` 各一个 `apply(loadState)`。顺带解决现在「首屏加载中没有任何视觉反馈」的问题。

#### A4. 文案守卫脚本（替代 `LocalizationResourceTest`，绕开依赖红线）

**为什么不用 JUnit**：`AGENTS.md` 第 5 节禁止新增依赖，`junit` 也算新依赖。等价方案：`tools/check_strings.py`（纯标准库 `xml.etree`），校验四项：

1. `values/` 与 `values-en/` 的 `<string name>` 集合完全一致（双向差集）；
2. 同名条目的 `%1$s` / `%1$d` **数量与类型**一致（用正则抽格式化占位符）；
3. `<plurals>` 的 `quantity` 集合一致；
4. `translatable="false"` 的条目在两侧都存在且值相同；
5. 无 `R.string.*` 引用指向不存在的键（扫 Kotlin + 布局里的 `@string/`）。

接进 `AGENTS.md`：**「改动任何 `res/values*` 后必须跑 `python tools/check_strings.py`」**。
这一条现在最急——上一轮 i18n 一次改了两百多个键，全靠人工对齐，而 Android 对缺失键的降级是静默回退到默认语言，线上不会报错，只会出现中英混杂。

#### A5. 错误呈现：可见错误要带原因链

**现状**：`Diagnostics.record(ctx, "工作圈加载", e)` 只落盘，用户看到的是「加载失败：网络异常」。用户/share 诊断日志这两件事是断开的。

**改法**：加 `Throwable.diagnosticMessage()`（沿 cause 链、去环、`CancellationException` 原样抛出），失败态文案 = `TextRef.Joined(操作名, Raw(diagnosticMessage()))`；诊断弹窗里展示完整链，`Diagnostics.report` 保持现状。这样「用户截图就能定位」而不必让用户导日志。

#### A6. 小修：命名与可见性

- `util/LocaleHelper.kt` → 并入 `session/`（项目里只有一个 `util` 文件，属 Hoshi 明确避免的「垃圾桶包」）；
- `object` 内部成员默认 `private`，工具函数 `internal`；
- `MainActivity` 里的 `TAB_SCHEDULE/TAB_GRADES/...` 常量 → `enum class MainTab`（对应 Hoshi 用枚举而非 Int 表达路由身份）。

### B 级：需要结构调整，择机做

#### B1. `schedule/` 包内按角色分子目录（**不要**照搬 `features/` 平铺）

建议按「角色」而非「功能」拆，因为本项目 10 个文件按功能拆只剩 1 个：

```
schedule/
├── data/    ScheduleRepository.kt, ScheduleModels.kt, PeriodClock.kt
├── ui/      ScheduleFragment.kt, ScheduleAdapter.kt, SchedulePreview.kt, ScheduleBackgroundActivity.kt
├── style/   ScheduleStyle.kt, ScheduleBackdrop.kt
└── export/  ScheduleExporter.kt
```

判断标准：Hoshi 344 个 feature 文件必须靠 `features/` 分包才能导航；本项目 10 个文件再加层级只会增加 import 噪音。**借它的判据，不借它的粒度。**

#### B2. 单一写入者契约（写进 `AGENTS.md`）

现在 `ScheduleWidgetData` 与 `ScheduleRepository` 都通过 `AppContext` 全局域取数。明确：**课表数据的唯一写入者是 `ScheduleRepository`，widget / 导出 / 预览一律只读缓存快照**。这条能防止「小部件自己算了一遍周次」这类双源漂移（Hoshi 的 `BookStatisticsStore` 就是同一角色的正例）。

#### B3. 可测边界：先做注入点，不引 DI 框架

可行且不违反红线的一半是**构造注入**：给 `ScheduleRepository.init(appContext, fetcher: suspend (Int) -> String = MiniappApi::getScheduleRaw)` 留一个默认参数。这样 `isWeekValid`、`mergeCourses`、`ScheduleExporter.buildIcs` 这些纯逻辑就能在不联网的情况下被验证。Hilt 那套（`@HiltViewModel`、`di/` 模块、qualifier）在 49 文件规模 + 禁止新增依赖的前提下**不引入**。

#### B4. 主题色收敛（部分可行）

- RemoteViews（`widget_schedule_*.xml`）里的 12 处字面色值**是合理的**——RemoteViews 不支持 `?attr`，只能给调色板常量；但应改名进 `colors.xml`（`widget_text_primary` / `widget_accent`），而不是散在布局里。
- 非 RemoteViews 的硬编码（`dialog_course_detail.xml:17`、`item_lesson_row.xml` 三处 `#FFFFFF`）应改 `?attr/colorOnPrimary`。
- Compose 侧不引入 `HoshiSurfaceRoles` 那套（Compose 只用于两个控件，投入产出比为负）；但 `ScheduleStyle` 可以补一段 KDoc 说明「语义槽位」约定，避免新代码直接写 `Color(0xFF...)`。

#### B5. `CHANGELOG.md` + 提交规范

`AGENTS.md` 已有「每次功能实现完必须安装」这类流程红线，但没有变更记录。建议 `CHANGELOG.md` 只写用户可感知变化，`[Unreleased]` 累积；提交信息用 `feat/fix/docs/chore:` 前缀。成本极低，收益是「用户反馈的 bug 能立刻对应到版本」。

#### B6. 债务清单（对应 `ARCHITECTURE_REFACTORING.md`）

在 `AGENTS.md` 末尾加一节「已知债务」，只记**影响后续决策**的项（Hoshi 明确要求完成项移出队列）：
- Compose 实际落在 8 个文件而非 2 个；
- 无任何自动化测试；
- 23 个 `object` 单例导致不可替换依赖；
- `net/` 层持有 `R`/`AppContext`（A2 完成后移除）。

### C 级：明确不建议照搬

| 项 | 不采纳的理由 |
|---|---|
| Hilt / DataStore / Navigation3 / Kotlin Serialization / Moshi | 撞「禁止新增第三方依赖」红线；49 文件规模用不上。**要抄的是「Repository 唯一写入口」这个约束，不是容器本身。** |
| 全量 Compose + Material3 重写 | 撞「Compose 只用于液态玻璃底栏/FAB」红线；现有 ViewBinding + XML 体系运作正常。 |
| `features/` 344 文件级平铺 | 规模不匹配，见 B1。 |
| 330 单测 + 83 仪器测试的「体系」 | 那是人力与 CI 基建的产物，不是规范。应先有 A2/A3 的可测边界，再补 3~5 个纯函数测试；且**加 `junit` 需要你先批准**。 |
| 无障碍「仅在用户明确要求时处理」（`ARCHITECTURE.md:100-103`） | 这是 Hoshi 针对个人项目的取舍，不建议移植。蓝航Lite 面向全校师生，`contentDescription` 应默认正确（现有代码已在做，保持即可）。 |
| Rust/UniFFI、WorkManager、Media3、Google Drive 同步 | 领域无关。 |
| `lint { disable += "DirectSystemCurrentTimeMillisUsage" }` | 它全局关掉了一条有用的检查。真要关，必须带注释说明原因——这正是它没做的事。 |

---

## 五、适配时的注意事项

1. **许可证是硬约束（最重要）**
   Hoshi 是 **GPL-3.0**，本项目是 **MIT**。可以借鉴约定与表述，**不能复制源码、asset JS/CSS、甚至大段注释**——GPL 有传染性，一旦并入，整个 App 必须改为 GPL-3.0 并公开全部源码。本报告所有建议均为「重写约定」，不涉及其实现代码。

2. **不要新建第二套文档体系**
   本项目已有 `AGENTS.md` 承担同样角色。Hoshi 的文档之所以有效，是因为**同一事实只有一个出处**。正确做法是把可采纳的条款合并进 `AGENTS.md` 对应小节（owner 表进第 3 节，文案/加载/错误契约进第 5 节），而不是并列一份 `ARCHITECTURE.md`——否则两份描述漂移的速度比你维护的速度快。

3. **文档体量要按规模缩放**
   `ARCHITECTURE.md` 能维持 273 行，是因为 415 文件的项目必须靠它导航、且有 CI 兜底。本项目若照抄 270 行，两周就过期。建议 owner 表 ≤15 行、每条只写**不变量**（一句话），细节留在代码 KDoc 里。

4. **`TextRef` 的连带影响**
   仓库层持有 `R.string.*` 的 int 意味着仍依赖 `R`。本项目单模块，无问题；若将来拆 `core` / `feature` 模块，`TextRef` 必须下沉到无资源模块（改用字符串键或资源 ID 映射表）。现在做 A2 时预留：`TextRef.Res(id: Int)` 与 `TextRef.Key(name: String)` 二选一，别两套并存。

5. **RemoteViews 会打破 A2 的分层**
   小部件文案必须在 `ScheduleWidgetData` 构建快照时就 `resolve` 成 `String`（现有代码已如此），**不能**把 `TextRef` 传进 Renderer。同时注意：AppWidget 的 `context` 来自宿主（桌面），不走你 `AppLanguage` 的 Context wrap —— 语言切换后**必须显式调 `ScheduleWidgetUpdater.updateAll()`**，否则小部件停留在旧语言。

6. **语言机制别轻易推翻现有实现**
   你们现在的 `LocaleHelper` + Context wrap 是**刻意规避** per-app locale 的 Activity 重启黑帧（`AppLanguage.kt` 注释里写明了）。Hoshi 走的是平台 `LocaleManager`（API 33+），好处是系统设置里能看到、App 名也跟着变、RemoteViews 一并生效，代价就是那次重建。这是**取舍不是优劣**：若坚持现在的方案，就必须自行承担第 5 条的「widget 语言要手动刷新」；若改成 `LocaleManager` + `generateLocaleConfig`，则要做一次黑帧接受度评估。两者不要混用（你们 `App.kt` 里已经在清理系统侧残留 locale，说明混用会打架）。

7. **`CancellationException` 要穿透**
   A5 的 `diagnosticMessage()` 必须首行 `throw`；同时检查现有 `catch (e: Exception)` 是否把协程取消吞成了「加载失败」——`GradesFragment` / `MomentsFragment` 都有 `catch (e: Exception)`，Fragment 销毁时的取消会误报 toast。

8. **守卫脚本要进流程，否则等于没写**
   `tools/check_strings.py` 若只存在不执行，两周后必然失效。最小闭环：`AGENTS.md` 红线 + 你每次让我改文案时我自动跑。

9. **测试依赖需要你拍板**
   A4 用 Python 绕开了 JUnit；若后续要做 A2/B3 的纯 JVM 单测，需要加 `testImplementation("junit:junit:4.13.2")`。按红线，这必须你明确同意后才能加。

---

## 六、建议的落地顺序

| 顺序 | 事项 | 预计改动量 | 前置 |
|---|---|---|---|
| 1 | A4 文案守卫脚本 | 1 个新文件 + `AGENTS.md` 一行 | 无（当前 i18n 改动最需要它） |
| 2 | A1 owner 索引表 | 仅 `AGENTS.md` | 无 |
| 3 | A2 `TextRef` + net 层去 `AppContext` | 2 新 + 6 改，约 20 处调用 | 无 |
| 4 | A3 `LoadState` 统一三态 | 2 新 + 3 个 Fragment 改 | 建议在 A2 之后（错误态要复用 `TextRef`） |
| 5 | A5 错误原因链 + 可见化 | 1 新 + `Diagnostics` 小改 | A2 |
| 6 | A6 命名/可见性/枚举 | 小 | 无 |
| 7 | B2 单一写入者契约 + B6 债务清单 | 仅文档 | A1 |
| 8 | B1 `schedule/` 角色子目录 | 10 文件移动 + import 调整 | 需在无并行开发的时段做 |
| 9 | B5 `CHANGELOG.md` | 1 新文件 | 无 |

前 5 项零依赖、互不阻塞，一个工作日内可完成，且直接对应本项目当前最痛的三处：**i18n 无守卫、net 层绑死 Context/语言、错误信息无法定位**。

---

## 七、落地状态（2026-10-25 实施）

| 项 | 状态 | 落地位置 |
|---|---|---|
| A4 文案守卫 | ✅ 完成 | `tools/check_strings.py`（4 类故障已做反向验证命中）；`AGENTS.md` 第 5 节红线 |
| A1 owner 索引表 | ✅ 完成 | `AGENTS.md` 3.1（13 行，每条一句不变量）；3.2 目录清单同步了 15 个过期/缺失条目 |
| A2 `TextRef` | ✅ 完成 | `core/TextRef.kt`、`core/ApiException.kt`；`net/`+仓库层 6 个文件全部去掉 `getString`（20 处） |
| A5 错误原因链 | ✅ 完成 | `core/Errors.kt`（`diagnosticMessage`/`userMessage`/`isCancellation`）；UI 层 17 处 `e.message` 全部改掉 |
| A3 `LoadState` | ⚠️ 部分 | `core/LoadState.kt` + `GradesFragment.renderScores()`；Moments/Schedule 未套用（见下方说明） |
| A6 命名/可见性 | ⚠️ 部分 | `util/LocaleHelper` → `core/LocaleHelper`（`util/` 包已删）；`MainTab` 枚举未做 |
| B 级各项 | ⏸ 未做 | `schedule/` 角色子目录、CHANGELOG 属结构调整，等有测试兜底 |

**未按原计划做的两处，及原因：**

1. **`LoadState` 没有强行铺满四个页面**。`ScheduleFragment` 的设计是「有缓存先渲染缓存」（离线可用），`MomentsFragment` 是分页 + 本地乐观更新（点赞/评论直接改 item），套三态状态机会把「缓存在手」和「数据未确认」混为一谈，反而更容易出 bug。所以只在 `GradesFragment`（纯「加载一整个列表」）落地，其余保留原逻辑，但**失败/空态渲染已统一走 `ui/UiStates.kt`**——真正重复的那部分消掉了，没有被抽象的部分是刻意的。

2. **`MainTab` 枚举未改**。`MainActivity` 的 `TAB_*` 整数与 `mutableIntStateOf` / `onSaveInstanceState` 绑定，改动面覆盖 Tab 恢复逻辑，收益（类型安全）与风险不匹配，留作后续。

**过程中额外发现并修掉的真问题：**

- `AGENTS.md` 第 3 节已过期：`ScheduleAdapter.kt` 文件早已不存在、`DayItem` 无定义、节次时间表仍写「硬编码」而实际已归 `PeriodClock`。已按实际文件重写。
- 节次时间表实际有 **2 份活副本**（`ScheduleFragment.renderGrid` 的 `periodTimes` map、`ScheduleExporter.periodTimes` list），正是 `PeriodClock` KDoc 里写的「历史上有 3 份」。已全部改为从 `PeriodClock.rangeText/startText/endText` 取，`PeriodClock` 补了 `startText`/`endText` 两个入口。
