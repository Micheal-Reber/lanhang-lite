# 工作圈「个人主页」实现调研

> 调研时间：2026-10-25 · 性质：**只调研，未改动任何业务代码**
> 数据来源：项目内 `decompiled/`（官方「蓝航」App 反编译，`cn.edu.nchu.nahang` + `cn.rongcloud.rce.lib` + `io.rongcloud.moment`）、本仓库现有实现
> 说明：本轮**设备离线（`adb devices` 为空）**，无法拿真机会话打接口，凡标「待实测」的结论都只来自反编译代码，未在真机验证。

---

## 1. 结论（TL;DR）

| 项 | 结论 |
|---|---|
| 官方有没有「个人主页」 | **有**，但是它拆成**两个页面**：① 资料页 `UserDetailActivity`（头像/姓名/学号/学校/邮箱…）②「个人动态」二级页 `PrivateMomentListActivity`（TA 发过的贴文） |
| 从工作圈点头像进去是哪一页 | **资料页**。`MomentTask.setOnMomentClick` → `Intent(action="cn.rongcloud.action.UserDetail", "USER_ID")` → `UserDetailActivity` |
| 贴文从哪进 | 资料页里有一行「个人动态」（`ll_personal_moments`），点它才进 `PrivateMomentListActivity`（`/timeline/{userId}`） |
| 你描述的效果（资料 + 贴文一屏） | 官方**没有做成单页**，是我们可以在蓝航 Lite 上做的整合增强（见 §6） |
| 数据够不够 | 头像/姓名/学号/院系都够；**学校名**要额外取 `company_id`；**邮箱只有 `/staffs/{id}` 有**，且官方对学生视角**会打成 `********`** |
| 本仓库现状 | 头像、昵称**完全没注册点击**（`MomentAdapter` 里没有任何监听）；「个人贴文」能力其实已具备（`MomentsApi.getUserTimeLine`），只是 `MyMomentsActivity` 写死了 `Session.userId` |
| 需新增依赖 | **0 个**，全部走现有 OkHttp + Gson + Coil，符合 AGENTS.md 第 5 节 |
| 主要工作量 | 一个新 Activity（头部资料卡 + 动态列表）、`RceApi` 加 3 个只读接口、隐私掩码规则、`MomentAdapter` 加回调 |

---

## 2. 官方入口链路（代码级）

```
工作圈列表 io.rongcloud.moment.kit.adapter.viewholder.BaseFeedViewHolder:268 / 314
  └─ 头像 ivPortrait、昵称 tvName 分别 setOnClickListener
       → onNameOrPortraitClicked(view, feedBean.getUserId())
PublicMomentListActivity:540  onNameOrPortraitClicked()
  └─ RongMomentKit.getInstance().getOnMomentClick().onClick(view, userId)
        （工作圈 kit 不自己开页面，把「点人」这件事委托给宿主 App）
cn.rongcloud.rce.MomentTask:213  setOnMomentClick(...)
  └─ Intent { action="cn.rongcloud.action.UserDetail", USER_ID=userId }
cn.edu.nchu.nahang.ui.contact.UserDetailActivity
  └─ onCreate: id = intent.getStringExtra(Const.USER_ID)，为空直接 finish()
       └─ UserTask.getStaffInfoFromServer(id) → GET /api/staffs/{id}
UserDetailBaseFragment:415  ← 资料页里「个人动态」那一行
  └─ MomentModule.startPrivateMomentActivity(view, id, null)
       └─ DeepLink: rong://<pkg>.rongcloud.moment/moment/private?USER_ID=xx
            → PrivateMomentListActivity:364 handleCurrentId()
                 └─ RongMomentClient.getUserFeedsFromServer(userId, cursor, 20, ...)
```

两个关键点：

1. **工作圈 kit 与「点人」解耦**：kit 只抛 `userId`，落哪个页面由宿主决定。我们重构后同理——`MomentAdapter` 只需要抛 `userId`，去哪个页面是 Free 的。
2. `PublicHeaderViewHolder`（自己那条封面头像）走的是另一条路：直接 `Class.forName("cn.rongcloud.contact.UserDetailActivity")` + `FROM_MOMENT=true`，本质还是资料页。

---

## 3. 资料页 UI 结构（`UserDetailActivity` + `UserDetailBaseFragment` + `StaffDetailFragment`）

```
┌─ 顶栏（返回 / 本人时右上角「编辑」）───────────────┐
├─ 头部 ─────────────────────────────────────────┤
│   img_user_portrait  大头像                      │
│   tv_show_name       姓名（有 alias 用 alias）    │
│   部门/公司行 + 加好友按钮                        │
├─ 快捷入口 ──────────────────────────────────────┤
│   ll_personal_moments   「个人动态」  ← 进贴文列表 │
├─ 资料行（ListItemTextView，逐行 标题 + 值）───────┤
│   liv_cellphone     手机号                       │
│   liv_phone         电话                         │
│   liv_staff_number  学号 / 工号（标题动态变）      │
│   liv_email         邮箱                         │
├─ 组织信息（按多公司分页 TabCrumbView）────────────┤
│   liv_enterprise_name  企业名（= 学校）           │
│   部门路径（departPath 解码）                     │
│   liv_post             职务                      │
│   liv_orgencode        机构码 / 班级              │
│   liv_teacher_name     班主任                    │
│   liv_counsellor_name  辅导员                    │
│   liv_office_phone / liv_office_place  办公电话/地点│
├─ 操作区 ────────────────────────────────────────┤
│   发消息 / 语音会议 / 电话 / 名片                 │
└─────────────────────────────────────────────────┘
```

字段可见性全部由服务端 flag 控制，见 §4。

---

## 4. 数据来源与隐私规则（这是本次调研最要紧的一节）

### 4.1 接口清单

| 用途 | 接口 | 鉴权 | 说明 |
|---|---|---|---|
| 完整人员资料 | `GET /api/staffs/{id}` | Cookie | 官方 `UserTask.STAFF_INFO`，返回完整 `StaffInfo`（含 `email`、`staff_no`、`portrait_big_url`、`departPath`、`extra`） |
| 批量兜底 | `POST /api/staffs/batch` `{ids:[]}` | Cookie | `/staffs/{id}` 失败时官方自动回退到这个（`UserTask.getStaffInfoAsRestricted`）；**我们已经在用** |
| 隐私权限位 | `GET /api/user/getUserStatusById/{id}` | Cookie | 返回 `PermissonBean.ResultBean`：`friendFlag / groupFlag / headFlag / mailFlag / messageFlag / pinFlag / telFlag / userWorkFlag / hideTelFlag / hideOfficeFlag` |
| 查看者身份 | `GET /api/user/getUserWork` | Cookie | 返回字符串，`"0"` = 学生，其它 = 教职工。官方登录后缓存到 SP，`StaffDetailFragment:321` 读取 |
| 学校（企业）名 | `GET /api/companies/{id}` | Cookie | `CompanyInfo.name`；`id` 取 `staffs/batch` 的 `company_id` |
| 工作圈封面（可选） | `GET /moments/api/setting/{userId}/cover` | authorization | 返回 `{cover:"url"}`，官方只缓存本人，他人基本为空 |
| 某人贴文 id 列表 | `GET /moments/api/timeline/{userId}?from_feed_id=&size=` | authorization | 返回 `{feed_ids:[]}`，官方 20/页 |
| 贴文正文 | `POST /moments/api/feed/batch` `{ids:[]}?with_comments=true&comment_size=50&with_likes=true&like_size=50` | authorization | **本项目已实现** |

> `/staffs/{id}` 的两个失败分支必须照抄，否则整页空：
> - code `10001 NOT_PERMITTED` → 回退 `staffs/batch`
> - code `STAFF_NOT_FOUND` → 查离职/删除表（官方 `t_deleted_user`），前端只需展示「账号已注销」

### 4.2 学号 / 工号 与 掩码矩阵

`StaffDetailFragment:130-205` 的实际逻辑（照抄即可）：

| 查看者 | 目标 `userWorkFlag` | 学号/工号行 | 手机号 | 邮箱 |
|---|---|---|---|---|
| 学生（`userWork=="0"`） | `0`（同为**学生**） | 可见，标题「学号」 | `telFlag!=0` → `********`；`==0` → 明文 | `mailFlag!=0` → `********` 且不可点；`==0` → 明文 |
| 学生 | `!=0`（**教职工**） | **整行隐藏** | 同上 | 同上 |
| 教职工 | `1` | 可见，标题「工号」 | 明文 | 明文 |
| 教职工 | `!=1` | 可见，标题「学号」 | 明文 | 明文 |

**结论：学生之间互看邮箱/手机号，官方就是掩码的**（`mailFlag/telFlag != 0` 时）；学生也**看不到教职工的工号行**。
想看明文，得本人是教职工（`userWork != "0"`）或对方把 `mailFlag` 设成 0。
这一点直接影响需求口径：不能承诺「点进去一定能看到别人邮箱」，只能承诺「有权限就显示明文，没权限显示 `********` 并说明原因」。

### 4.3 各字段最终来源（给实现用）

| 展示项 | 首选来源 | 兜底 | 现状 |
|---|---|---|---|
| 头像 | `staffs/{id}` → `portrait_big_url` | `portrait_url`（batch 就有） | `StaffBrief` 已声明 `portrait_url`，缺 `portrait_big_url` |
| 姓名 | `name` | `Session.name`（仅本人） | 已有 |
| 学号/工号 | `staff_no` | `code` / `Session.username`（仅本人） | 已有（身份码页在用） |
| 学校 | `company_id` → `companies/{id}` → `name` | 常量「南昌大学」 | **缺**，`RceApi` 没有 company 方法 |
| 院系/班级 | `depart_name`；学生可取 `extra` 里的 `org` / `userOrgencode` | 无 | `IdCardActivity.orgName()` 已有按键名探测的解析，可复用 |
| 邮箱 | `staffs/{id}` → `email` | 无 | **缺**，`StaffBrief` 未声明 `email` |
| 职务/职位 | `duty_name` | 无 | 已有（但学生 `duty_name` 常是学号，别当职位用） |
| 贴文 | `/timeline/{uid}` + `/feed/batch` | 无 | **已有**（`MomentsApi.getUserTimeLine`） |

> ⚠️ 待实测：`staffs/batch` 到底带不带 `email`。Gson 会静默丢弃模型里没有的字段，所以现在「看起来没有」不代表服务端不返回。真机连上后先 `POST /api/staffs/batch {"ids":["<某个同学userId>"]}` 看一眼原始 JSON，再决定要不要为邮箱单独打 `/staffs/{id}`。

---

## 5. 本仓库现状盘点

| 能力 | 状态 | 位置 |
|---|---|---|
| 动态列表 / 点赞 / 评论 / 发帖 | 已有 | `moments/MomentsFragment.kt`、`MomentAdapter.kt`、`MomentsApi.kt` |
| 用户信息（姓名/头像/院系） | 已有，全局缓存 | `moments/UserInfoCache.kt`（`staffs/batch` 一次填满） |
| **头像/昵称点击** | **完全没有** | `MomentAdapter.kt:113-176` 的 `bind()` 里没有任何 `setOnClickListener` |
| 某人的时间线 | 已有，但写死自己 | `MomentsApi.getUserTimeLine(userId,…)`；`MyMomentsActivity.kt:144` 传的是 `Session.userId` |
| 「我的动态」页 | 已有（年份分组 + 游标去重 + 空态） | `moments/MyMomentsActivity.kt`（387 行，**可作为新页模板**） |
| 完整人员资料接口 | 缺 | `RceApi` 只有 `staffsBatch()`，没有 `staffs/{id}` |
| 隐私 flag | 缺 | 没有 `getUserStatusById` / `getUserWork` |
| 学校名 | 缺 | `Session.companyId` 有值但没人取过 `companies/{id}` |
| `StaffBrief` 字段 | 不全 | 缺 `email`、`portrait_big_url`、`departPath` |

另外两处细节：

- `MomentAdapter` 目前**评论行整行点是「回复」**（`onReply`），不是进主页。官方在动态详情页里把「评论作者名」单独做成可点（`DetailMomentAdapter:435/443` → 进资料页），正文区域才是回复。建议保持现状（整行回复），暂不给评论作者名加「进主页」，避免同一行两个点击意图打架。
- `MyMomentsActivity` 里有一段防御过滤 `it.user_id == Session.userId`（第 150-152 行），做他人主页时必须换成**目标 userId**，否则整页空白。

---

## 6. 方案设计

### 方案 A：单页合并「资料 + 贴文」（推荐）

一屏到底，符合你说的「点进去能看到头像/学号/姓名/学校/邮箱，还有以前发过的贴文」。

```
MomentProfileActivity（新）
┌─ 顶栏：返回 + 标题「个人主页」/「我的主页」────────┐
│  RecyclerView（ConcatAdapter）                    │
│   ├─ HeaderAdapter（1 条）                        │
│   │    64dp 圆头像｜姓名（title_large）           │
│   │    副标题：学院 · 班级 / 部门 · 职务           │
│   │    ─────────                                  │
│   │    学号      2023xxxxxx                       │
│   │    学校      南昌大学                          │
│   │    邮箱      xxx@stu.nchu.edu.cn / ********   │
│   ├─ YearHeaderAdapter("2026")                    │
│   ├─ MomentAdapter（复用工作圈，onLike/onComment 同源）│
│   ├─ YearHeaderAdapter("2025") …                  │
│   └─ 空态 / 无权限提示                             │
└───────────────────────────────────────────────────┘
```

- **数据流**：进入时并行跑三条只读请求
  1. `staffs/{id}`（失败回退 `staffs/batch`）→ 头像/姓名/学号/邮箱/院系/company_id
  2. `userStatus/{id}` → 掩码 flag（失败则**按最严**处理：邮箱打码）
  3. `companies/{company_id}` → 学校名（失败则不显示该行，不回退成英文/ID）
  然后 `timeline/{id}` + `feed/batch` 分页拉贴文。
- **入口**：`MomentAdapter` 新增构造参数 `onUser: (userId: String) -> Unit`，在 `ivAvatar`、`tvName` 上注册（`tvSub` 不注册，避免误触；两者加 `?attr/selectableItemBackgroundBorderless` 的 ripple）。
- **自己点自己**：仍进同一页面，标题换「我的主页」、跳过掩码（本人字段都是自己的）、顶部不显示「TA 的」字样。是否顺手把 `MyMomentsActivity` 收编进来，见 §8 决策点。
- **动效**（守 AGENTS.md 的 M3 约定）：页面进场 `Motion.fadeThrough()`；头像点击用系统 ripple，不加自定义动画；列表滚动不做共享元素（低端机掉帧风险大）。
- **依赖**：0 新增。

新增/改动清单：

| 文件 | 动作 |
|---|---|
| `moments/MomentProfileActivity.kt` | 新增（主体，套用 `MyMomentsActivity` 的 insets/分页/空态写法） |
| `moments/ProfileHeaderAdapter.kt` | 新增（头部资料卡） |
| `net/Models.kt` | 加 `StaffDetail`（或扩 `StaffBrief` 的 `email`/`portrait_big_url`）、`UserStatus`、`CompanyInfo` |
| `net/RceApi.kt` | 加 `staffInfo(id)`、`userStatus(id)`、`userWork()`、`company(id)` |
| `moments/MomentAdapter.kt` | 加 `onUser` 回调 + 头像/昵称点击 |
| `moments/MomentsFragment.kt` | 传 `onUser` |
| `moments/MyMomentsActivity.kt` | 传 `onUser = {}`（自己列表里点自己不跳，或跳自己主页） |
| `res/layout/activity_moment_profile.xml`、`item_profile_header.xml` | 新增 |
| `res/values/strings.xml` + `values-en/strings.xml` | 约 12 条（标题、学号/学校/邮箱标签、掩码说明、空态、无权限） |
| `AndroidManifest.xml` | 注册 Activity |
| `AGENTS.md` | 补一条：个人主页字段来源固定、掩码必须照 §4.2 |

### 方案 B：照抄官方的两级页面

资料页 + 独立的「TA 的动态」页。优点是和官方一致、每屏信息量小；缺点是要点两次才看到贴文，与你这次的需求描述相反。

### 方案 C：BottomSheet 资料卡

点头像弹半屏卡片（头像/姓名/学号/学校/邮箱 + 「查看全部动态」按钮）。轻，但 `ModalBottomSheet` 在现有 M3 主题下要额外调样式，而且贴文仍要跳页，信息层级反而更绕。

| | A 单页 | B 两级 | C 半屏 |
|---|---|---|---|
| 满足「一屏看到资料+贴文」 | ✅ | ❌ | ❌ |
| 实现工作量 | 中（1 个 Activity + 1 个 Adapter） | 大（2 个 Activity） | 中 |
| 与官方一致性 | 中（整合） | 高 | 低 |
| 长列表性能 | 好（全靠 RecyclerView） | 好 | 一般 |
| 推荐 | **✅** | 备选 | 不建议 |

---

## 7. 风险与坑（按踩坑概率排序）

1. **`/staffs/{id}` 对普通学生可能直接 `10001 NOT_PERMITTED`**。官方就是靠回退 `staffs/batch` 兜住的。不做回退 = 学生视角下整页空白。
2. **邮箱大概率是 `********`**。这不是 bug，是官方隐私策略。UI 必须给出解释文案（如「对方未公开邮箱」），否则用户会以为页面坏了。
3. **`getUserStatusById` 的返回码**：它走的是 OA 自定义接口（`HttpUtils`，`baseUrl` 同域 + Cookie），`{code, result}` 里的 `code` **不一定是 10000**，接入时要先打日志确认真实值，别直接套 `RceApi.execute()` 的 `code == 10000` 判定。
4. **`staffs/batch` 是否带 `email` 未验证**。先实测，能省掉一次 `/staffs/{id}` 就省。
5. **贴文可能 20009（feed_noauth）**：对方设置了动态不可见。要区分「从没发过」（空态）和「无权限看」（提示语），不要统一显示「暂无动态」。
6. **`duty_name` 学生账号常是学号**，不能当「职务」渲染；`IdCardActivity` 的注释里已记过这个坑。
7. **协程取消**：本项目硬约定——Fragment/Activity 协程里 `catch` 到 `isCancellation` 必须 `return@launch`，`loading`/`isRefreshing` 复位放 `finally`，否则退出页面后 `_binding!!` 闪退。新页面照 `MyMomentsActivity` 的写法即可。
8. **HyperOS 装包**：`adb push` 到 `/data/local/tmp/` 再 `pm install -r`，`MSYS_NO_PATHCONV=1` + 源路径写 `E:/...`。
9. **隐私红线**：掩码逻辑在客户端，服务端可能本来就返回明文。**必须**按 §4.2 在前端遮住，不能因为「服务端给了明文」就直接显示——那等于把学校隐私设置绕过去了。

---

## 8. 决策与应用（2026-10-25 22:2x 已定）

用户拍板：

1. **邮箱掩码 → 完全照官方（选项 ①）**：学生视角看别人 `mailFlag != 0` 时显示 `********` 且不可点，不做「隐藏该行」也不给教职工开例外。
2. **页面形态 → 仿官方两级（方案 B）**：`UserProfileActivity`（资料）→ 点「个人动态」进 `MyMomentsActivity`（复用「我的动态」页，传 `EXTRA_USER_ID`）。
3. **「我的动态」入口 → 不合并**：顶栏菜单仍进 `MyMomentsActivity`（自己），个人资料页进同一个 Activity（别人）。

落地情况见本仓库 `moments/UserProfileActivity.kt`、`moments/MyMomentsActivity.kt`、`net/RceApi.kt`（`staffInfo`/`userStatus`/`getUserWork`/`company`）、`net/Models.kt`（`StaffBrief` 扩字段 + `UserStatus`/`CompanyInfo`）。

> 待真机验证（本轮仍无设备）：`/staffs/{id}` 对学生的实际返回码、`getUserStatusById` 的 flag 真实值、学生 `depart_name` 到底给的是学院还是班级。

---

## 9. 验收清单（实现后自检）

- [ ] 工作圈列表点头像 / 昵称 → 进主页；点卡片其它区域行为不变（不误触）
- [ ] 自己的头像点进去 → 标题「我的主页」，无掩码
- [ ] 学生视角看同学：邮箱/手机号显示 `********` 且有说明文案
- [ ] 教师视角（若有测试账号）看学生：邮箱明文
- [ ] `/staffs/{id}` 返回 10001 时自动回退 batch，页面仍有头像/姓名/学号
- [ ] 对方无动态 → 「TA 还没发过动态」；无权限 → 「对方设置了动态不可见」
- [ ] 长列表翻页到底不重复、不无限请求（`seen` + `emptyRows` 逻辑）
- [ ] `python tools/check_strings.py` 中英齐全、`check_locale_wrap.py` 新页面已包裹 `LocaleHelper`
- [ ] `gradle :app:assembleDebug` 通过；真机冷启动不崩、进出页面 10 次无 `_binding` NPE
