# 私信「好友 / 加好友 / 新朋友申请」实现调研

> 调研时间：2026-11-12 · 性质：调研 + **P0/P1 已实现**（P2 未做）
> 数据来源：项目内 `decompiled/`（官方「蓝航」`cn.edu.nchu.nahang` + RCE SDK `cn.rongcloud.rce.lib` + IMLib `im_lib-2.9.24-patched.aar` 反编译）、本仓库现有实现
> 说明：调研阶段设备离线，凡标「待实测」的只来自反编译代码；**§8 已在设备在线后逐条实测回填**（真机会话打的接口，结论以 §8 为准）。

---

## 1. 结论（TL;DR）

| 项 | 结论 |
|---|---|
| 官方有没有好友体系 | **有，且是完整一套**：好友列表、新朋友申请、同意/拒绝、删除、按手机号/学号搜索加好友、申请未读角标 |
| 我们私信版缺什么 | **整块全缺**。`app/src/im/` 里 8 个文件、`grep friend` = 0 命中；`engine` 的 `RceApi` 也没有任何 `/friends` 接口 |
| 「有人加我我看不到」的根因 | 申请是**服务端数据 + IM 自定义消息**两条路，我们两条都没接：① 从不请求 `GET /friends/request_list`，② `RCE:ContactNtfy` 消息没注册类型，payload 直接被 IMLib 丢成 `UnknownMessage` |
| 申请走 HTTP 还是 IM | **两条都走**。权威数据在 HTTP（`/friends/request_list`）；IM 的 `RCE:ContactNtfy` 只是「有新申请/对方同意了」的**即时触发器**（官方收到后也是回头去拉 request_list） |
| 接口在哪个域名 | **主 API `https://nginx-1.app.nchu.edu.cn/api`**（与登录、`/staffs/search` 同一个 base，只要 `RCESESSIONID` Cookie，**不需要** `Token/Version/DeviceID` 头） |
| 成功码 / 信封 | `{"code":10000,"msg":...,"result":...}`，与我们现有 `ApiResponse` 完全一致；错误码 `RceErrorCode.valueOf(code, msg)`，未知码原样回传 |
| 新增依赖 | **0 个**：OkHttp + Gson + IMLib（已在）+ 现有 `AvatarView` / `UserInfoCache` |
| 只读查询能否先上 | 能。**P0 = 只读申请列表 + 角标**，不碰 IM 消息层，不改 `ImClient` 收消息逻辑，风险最低 |
| 主要工作量 | `RceApi` 加 5 个接口 + 1 个 models 文件 + 「新朋友」页 + 私信列表顶栏入口 + 个人主页「加好友/删除好友」行 |

---

## 2. 官方功能全貌（代码级）

### 2.1 入口链路

```
① 会话列表（聊天 Tab）右上角「更多」OptionMenu
     MainActivity$18.onClick → R.id.menuItemAddFriend
        → SearchFriendActivity（搜手机号 → 搜学号 → 资料页 → 加好友）
        （通讯录 Tab 上点则是直接 SearchFriendActivity，MainActivity:857）

② 通讯录 → 「好友」分组 FriendListFragment
     ├─ 顶部「新朋友」行 newFriendLayout + 未读角标 tv_friend_request_remind
     │     → NewFriendsListActivity（申请列表，同意/超时/已同意）
     └─ 下面是好友列表（t_friends），点人 → UserDetailActivity

③ 资料页 UserDetailActivity / UserDetailBaseFragment
     btFriend 按钮三态：
       · 不是好友、无申请      → 「加好友」→ InviteFriendActivity（验证语编辑页）
       · 对方申请了我（state=INVITED）→ 「同意申请」→ acceptRequest()
       · 是好友                → SetUserProfileActivity 里显示「删除好友」（二次确认）
     按钮显隐另受 GET /user/getUserStatusById/{id} 的 friendFlag 影响（语义待实测）
```

### 2.2 申请未读角标怎么算的

- `FriendTask.getRequestUnReadCountFromDb()`：本地表 `t_friend_request` 里 `read_state = 0` 的行数。
- `MainActivity:570` 会话列表通讯录 Tab 上显示该数字；`FriendListFragment:50` 新朋友行上也显示。
- 打开 `NewFriendsListActivity` 立刻 `clearFriendRequestUnreadCount(null)` → `PUT /friends/clear_unread` + 本地把 `read_state` 全置 1。
- **`read_state` 是服务端字段**（响应里就带），所以我们在服务端口径上就能算未读，**不需要自建本地表**。

---

## 3. 接口契约（`cn.rongcloud.rce.lib.FriendTask` 全量提取）

Base = `eABConfig.getAppServer()`（= 主 API `/api`）。佐证：`FRIEND_SEARCH = "/user/search/mobile"`、`FRIEND_KEYWORD_SEARCH = "/staffs/search"` 与我们已实现的成员录接口**同路径**。
传输：纯 OkHttp + CookieJar，**无任何自定义头**；`post(path, Map)` 走 **JSON body**（`gson.toJson(map)`），不是表单。

| 方法 | 路径 | body / query | 响应 `result` |
|---|---|---|---|
| GET | `/friends?version={n}` | `n` = 本地版本号，**传 0 拿全量（待实测）** | `{"data":[FriendInfo],"version":n}` |
| GET | `/friends/request_list?version={n}` | 同上 | `{"data":[FriendRequestInfo],"version":n}` |
| POST | `/friends/invite` | `{"id":"<对方uid>","content":"<验证语>"}` | `GsonBaseInfo` |
| POST | `/friends/accept/{requestId}` | **空 body**（`post(path, null)` → `""`） | `GsonBaseInfo` |
| DELETE | `/friends/{uid}` | — | `GsonBaseInfo` |
| DELETE | `/friends/request_list/{requestId}` | — | `GsonBaseInfo` |
| PUT | `/friends/clear_unread` | `""`（空 JSON） | `GsonBaseInfo` |
| POST | `/user/search/mobile` | `{"user_type":[0,1],"keywords":["<手机号>"]}` | `[FriendInfo]`（直接数组） |
| POST | `/staffs/search` | `{"keywords":["<学号>"],"with_orgs":"0","type":1}` | `[FriendInfo]` |

> ⚠️ 后两个搜索接口与**成员录的 `searchStaff` / `searchStaffByMobile` 完全同路径同 body**，只是官方拿它当「加好友前的查人」。我们**不用重复实现**，直接复用 `RceApi.searchMembers()` 即可。

### 3.1 字段（Gson 按**原样 snake_case** 映射，官方 model 上没有 `@SerializedName`）

`FriendInfo`（好友 / 搜索结果）：
```
id  name  portrait_url  tel  user_type  is_both_friend  create_dt  update_dt
```

`FriendRequestInfo`（申请记录）：
```
uid  requestId  state  content  read_state  user_type  create_dt  update_dt
name  portrait_url
```
外层信封 `{"data":[...],"version":N}`（`InternalFriendRequestInfo` / `InternalFriendsInfo` 都是 `@SerializedName("data")` + `version`）。

### 3.2 `FriendStatus` 状态机（`cn.rongcloud.rce.lib.model.FriendStatus`）

| 值 | 名 | 含义 | 官方怎么处理 |
|---|---|---|---|
| 0 | `INVITE` | **我发出**的邀请（等待对方） | 本地**不入库**（`saveFriendRequest` 跳过 0 和 3）；列表 SQL 只查 1/2/4 |
| 1 | `INVITED` | **别人请求我**，待我处理 | 列表里显示「同意」按钮 |
| 2 | `ACCEPT` | 我已同意 | 显示「已同意」（灰字，不可点） |
| 3 | `ACCEPTED` | 对方接受了（我这侧的终态） | 不入库 |
| 4 | `TIME_OUT` | 申请超时 | 显示「已超时」（灰字，不可点） |

**同意失败的分支**：`RceErrorCode.FRIEND_REQUEST_TIMEOUT` → 把状态改成 `TIME_OUT` 并提示「申请已超时」；其它错误统一「操作失败」。
**重复邀请**：`FRIEND_ALREADY_CREATED`（"friendship is created"）→ 官方顺手 `getFriendInfoFromServer` 刷新关系，然后仍回调失败（UI 上表现为「已经是好友」）。

错误码常量（`RceErrorCode.java:120-124`，`ErrorCode.MSP_ERROR_*` 的具体数值本仓库反编译里没有该类，**数值待实测**）：
`FRIEND_CAN_NOT_ADD_SELF` / `FRIEND_REQUEST_NOT_EXIST` / `FRIEND_NOT_FOUND` / `FRIEND_REQUEST_TIMEOUT` / `FRIEND_ALREADY_CREATED`。

> 实现建议：**不要按数值分支**（数值拿不到），改成「拿到什么 msg 就显示什么 + 只认 `code != 10000`」，超时与否以服务端 msg 为准（`RceErrorCode.valueOf(code, msg)` 会把服务端 msg 覆盖进去）。

### 3.3 验证语（邀请内容）

`InviteFriendActivity:45` 默认值 = `String.format(getString(R.string.rce_i_am), 我的名字)`，即「我是 XXX」，可编辑、可清空；`content` 会出现在对方资料页的申请卡片里（`tvFriendRequestContent`）。**服务端允许空字符串**（官方没做非空校验）。

---

## 4. IM 消息层：`RCE:ContactNtfy`（这是「看不到」的第二半）

### 4.1 消息定义

`cn.rongcloud.rce.lib.message.FriendNotificationMessage`：
```java
@MessageTag(flag = 0, value = "RCE:ContactNtfy")
public class FriendNotificationMessage extends MessageContent {
    // JSON: { "actionType": int, "operator": {"userId","name"},
    //                              "target":  {"userId","name"}, "data": string }
    enum FriendActionType { ACTION_ADD(1), ACTION_ACCEPT(2), ACTION_REJECT(3), ACTION_DELETE(4) }
}
```

官方 `FriendTask.onInit` 注册了一个 `ReceiveMessageRouter`，收到后：

| action | 官方动作 |
|---|---|
| `ACTION_ADD`(1) | `getFriendsRequestList()` 重拉申请 → 角标 +1；**不插气泡** |
| `ACTION_ACCEPT`(2) | 把对方加进好友缓存、重拉申请、**往会话插一条系统通知气泡**（「你已同意 X 的好友申请」/「X 同意了你的好友申请」） |
| `ACTION_DELETE`(3) | 本地删好友 + 删会话（仅当 operator 是我） |

**关键点**：官方收到后**也不是直接用消息内容**，而是回头拉 `GET /friends/request_list`。所以消息只是触发器，HTTP 才是权威。

### 4.2 我们现在的后果（实测反编译 IMLib 得出）

- `im_lib-2.9.24.aar` 里**没有** `FriendNotificationMessage`（那是 RCE SDK 的类，不在 aar 里），`io.rong.*` 也没有 `register` 之外的扩展点。
- IMLib 的 `NativeClient.renderMessageContent()` 对**未注册 objectName** 返回 `io.rong.imlib.model.UnknownMessage`，而 `UnknownMessage` 的 `encode()` 返回 `new byte[0]`、构造函数**不保留字节** → **payload 直接丢失，拿不回来**。
- 于是我们 `ImClient.installListeners()` 里：
  - `toImMessage()` 对未知 content 走 `else -> return null` → 不会渲染气泡（好事）；
  - 但 `refreshConversations()` 和 `notifyMessage()` **照样执行** → 可能出现**一条空预览的会话行 + 一条「[消息]」系统通知**（待真机确认，也可能服务端没发）。
- **注册是可行的**：`io.rong.imlib.RongIMClient.registerMessageType(Class<? extends MessageContent>)` 是 **public static**，不需要 imkit；只要写一个带 `@MessageTag(value="RCE:ContactNtfy")` + `public X(byte[])` 构造的类，在 `init` 前调用即可（它会进 `mRegCache`，连接后补注册到 `IHandler`）。
  - ⚠️ 这属于「接 SDK 自定义消息」，代码必须放 `src/im/`（`src/main` 不许出现 `io.rong.*`，见 AGENTS 第 5 节）。

### 4.3 两条路怎么选

| 方案 | 优点 | 缺点 |
|---|---|---|
| **A. 只拉 HTTP（推荐 P0）** | 不碰消息层、不注册类型、不改 `ImClient` 收消息；随时可上 | 不是实时——进私信页/前台时才刷新 |
| B. A + 注册 `RCE:ContactNtfy` | 实时角标；顺手消掉「空会话行 / [消息] 通知」这个潜在 bug | 要写一个 MessageContent + 注册时机 + 处理三种 action；还要在 listener 里把这类消息**消费掉**（`return true`），别让它落进会话列表 |
| C. 后台轮询 | — | 违反 AGENTS「不做后台保活/轮询」红线，**不做** |

> **2026-11-12 结论：A 已随 P0 落地，B 随 P2 落地。** 用户随后反馈的两个通知问题
> （「莫名多一条点进去空白的新私信」「好友申请与普通私信长得一样」）正是 §4.2 那条
> 「`refreshConversations()` + `notifyMessage()` 照样执行」的后果，P2 一并修掉了。

### 4.4 P2 实际落地口径（2026-11-12）

- `ContactNtfyMessage` 放 `app/src/im/.../im/`，`@MessageTag(flag = 0, value = "RCE:ContactNtfy")`，
  解析 `actionType/operator/target/data`（`userId`/`name` 与官方 `RongLibConst.KEY_USERID`、
  `UserData.NAME_KEY` 一致）；`encode()` 吐回原始字节，带 `CREATOR`（`:ipc` 是另一进程，要过 Parcel）。
- 注册在 `ImClient.startSdk` 里、`RongIMClient.init` **之前**，且**单独 catch** ——
  注册失败只是退化成「读不出事件内容」，不能连 SDK 都不起（此时走 `handleFriendNotify` 里的 HTTP 兜底）。
- `installListeners` 三分类：
  1. **好友事件** → `handleFriendNotify` 消费（不进气泡 / 不刷会话 / 不弹私信通知）；
  2. **`toImMessage()` 返回 null 的一切**（语音、官方「同意好友」插的系统气泡、没注册成功的自定义消息）
     → **静默跳过，不 refresh 不 notify**。这是「空白新私信」的根治点：既然气泡里根本展示不出来，
     弹通知只是把人引到空处；
  3. 正常文本/图片 → 原样走气泡 + 会话刷新 + 私信通知。
- 通知侧：新增独立渠道 `im_friend_request`（`ImNotify.CHANNEL_FRIEND_ID`）、人形图标 `ic_person`、
  固定通知 id `6900`（避开会话 id 的 4800..6847 区间），点击进 `ImNewFriendsActivity`
  （`TaskStackBuilder` 垫 `MainActivity`）。文案 7 条中英双份。
- 页面侧：`ImNewFriendsActivity` 在 `onResume` 置 `ImClient.newFriendsVisible = true` +
  `ImNotify.cancelFriend()` + 挂 friend observer（来事件当场重拉）；`ImConversationsActivity`
  挂同一个 observer 刷新副标题数字。**仍然不轮询**。

---

## 5. 本仓库现状与缺口（**2026-11-12 P0/P1 落地后已全部补齐，下表保留原始缺口描述**）

| 环节 | 现状 | 缺口 |
|---|---|---|
| `RceApi`（`engine/src/main/java/com/lanhang/lite/net/RceApi.kt`） | 有 login / staffs / departments / searchMembers / myGroupsRaw… | **0 个 `/friends` 接口**（含 `delete` 助手：现有只有 `get` / `post`，要补 `delete` / `put`） |
| 模型 | `Models.kt` 有 `StaffBrief`、`ApiResponse` | 缺 `FriendInfo` / `FriendRequestInfo` / `FriendRequestListResult` |
| 私信 UI（`app/src/im/`） | `ImConversationsActivity` 顶栏菜单只有「加入群聊 / 刷新」 | 缺「新朋友」入口 + 未读角标；缺申请列表页 |
| 聊天 / 资料 | `UserProfileActivity` 已有「发私信」行（`cardMessage`） | 缺「加好友 / 已是好友 / 同意申请 / 删除好友」行 |
| `ImClient` | 收消息只认 Text/Image/File/Location | 未注册 `RCE:ContactNtfy`，未消费 |
| 通知 | `ImNotify` 一条会话一条通知 | 申请本身要不要系统通知（P2） |
| 字符串 | im 文案在 `src/main/res/values/strings.xml`（`check_strings.py` 只扫 main） | 新增键要中英双份 |

---

## 6. 实现方案（分阶段）

### P0 —— 「能看到别人加我」（最小可用）✅ 2026-11-12 已实现

1. `engine/.../net/RceApi.kt`
   - 补 `private inline fun <reified T> delete(path)` / `put(path, body)`（照抄现有 `get`/`post` 的信封处理）。
   - `friendRequests(version: Long = 0)` → `GET /friends/request_list?version=` → `FriendRequestListResult`。
   - `acceptFriend(requestId: String)` → `POST /friends/accept/{id}`。
   - `clearFriendUnread()` → `PUT /friends/clear_unread`。
   - `friends(version: Long = 0)` → `GET /friends?version=`（好友列表，给资料页/列表用）。
   - `deleteFriend(uid)` / `deleteFriendRequest(requestId)`（P1 需要）。
   - `inviteFriend(id, content)` → `POST /friends/invite`。
2. 新增 `engine/.../net/FriendModels.kt`（或并进 `Models.kt`）：字段按 §3.1 **原样 snake_case**，`state`/`read_state` 用 `Int`，枚举转换放 UI 层。
3. 新页面 `app/src/im/java/com/lanhang/lite/im/ImNewFriendsActivity` + `activity_im_new_friends.xml` / `item_im_friend_request.xml`：
   - 头像 `AvatarView.bind(name, portrait_url, portrait_big_url)`、姓名、验证语 `content`；
   - 行内按钮按 §3.2 状态机：`INVITED(1)` →「同意」实心按钮；`TIME_OUT(4)` →「已超时」灰字；其余 →「已同意」灰字；
   - 点行 → `UserProfileActivity`（`EXTRA_USER_ID`）；
   - 空态复用 `ui/UiStates.kt` 的 `showEmpty`。
4. 入口：`ImConversationsActivity` 顶栏菜单加 `action_im_new_friends`（**不要往成员录加**，AGENTS 红线）+ 打开页面时拉一次并 `clearFriendUnread()`。
5. 未读角标：进私信页时 `friendRequests()` 里数 `state == 1 && read_state == 0`，菜单项标题前带数字或用 `MenuItem` 角标。
   - **不做本地表**：`read_state` 服务端就有，我们没有官方那套 `t_friend_request` 同步/版本机制，自建只会两处对不上。

### P1 —— 「能加好友 / 能删好友」✅ 2026-11-12 已实现（搜索加好友复用成员录，未新建搜索页）

1. `UserProfileActivity` 在 `cardMessage`（发私信）旁加一行，文案随关系变：
   - 无关系 →「加好友」→ 打开验证语输入（`MaterialAlertDialogBuilder` + `EditText`，默认「我是〈我名字〉」，官方默认文案同款）→ `inviteFriend`；
   - 对方申请我（`state==1`）→「同意 TA 的申请」→ `acceptFriend`；
   - 是好友 →「删除好友」→ **二次确认**（AGENTS：破坏性操作必须确认）→ `deleteFriend`；
   - 我已发出申请 →「等待对方同意」（置灰）。
   - 关系判定：先 `friends()` 全量（我们没有官方的本地 `t_friends` 缓存），失败时按「拿不到就当不是好友」处理，**不要反向当成是好友**。
2. 搜索加好友：复用 `RceApi.searchMembers()`（与官方同路径），结果行点进去就是 `UserProfileActivity` —— **不新建搜索页**。
3. `ImClient` 收到 `ACTION_ACCEPT` 时刷新关系（P2 注册消息后才拿得到，P1 先靠进页面刷新）。

### P2 —— 实时性 + 消息层收口 ✅ 2026-11-12 已实现（含通知两个问题的修复）

1. `src/im/` 新增 `ContactNtfyMessage.kt`：`@MessageTag(flag = 0, value = "RCE:ContactNtfy")` + `public constructor(byte[])` 解析 `{actionType, operator, target, data}`，带 `CREATOR`。✅
2. `ImClient.startSdk` 里 `RongIMClient.init` **之前**调 `RongIMClient.registerMessageType(ContactNtfyMessage::class.java)`（单独 catch，注册失败不连累 init）。✅
3. `installListeners()` 开头识别该类型并**消费掉（return true），不落会话、不弹私信通知**：
   - `ACTION_ADD`（target 是我）→ 弹「好友申请」通知「X 请求加你为好友」；
   - `ACTION_ACCEPT`（operator 不是我）→ 弹「X 同意了你的好友申请」；我同意对方时不弹（不插气泡，对齐官方那步我们不做）；
   - `ACTION_REJECT` / `ACTION_DELETE` → 静默；
   - 四种 action 都回调 `ImClient.notifyFriendsChanged()`，刷新私信页副标题与新朋友页列表。✅
   - 读不出内容（注册失败 → `UnknownMessage`）→ HTTP `friendRequests()` 兜底：只有存在未读待处理申请才弹通用提示。✅
4. 修掉「未知消息也会 `refreshConversations()` + `notifyMessage()`」的脏数据：**`toImMessage()` 返回 null 的一律静默**（这是「空白新私信」的根治点）。✅

### 不做（红线）

- 不做后台轮询 / 保活 / JobScheduler（AGENTS 校园网那节同一原则）。
- 不为好友功能引任何新库。
- 不动 `src/main` 的 `io.rong.*` 边界；新代码全在 `src/im/`（P0 的页面也在 `src/im/`，lite 变体不编译）。
- 成员录里**不加**好友入口（2026-10-31 用户已明确要求）。
- 底栏四 Tab **不加**第五个（玻璃底栏已冻结）。

---

## 7. 涉及文件清单

| 层 | 文件 | 动作 | 状态 |
|---|---|---|---|
| engine | `net/RceApi.kt` | +`delete`/`put` 助手、+6 个 `/friends` 接口 | ✅ |
| engine | `net/Models.kt` | `FriendInfo` / `FriendRequestInfo` / `FriendRequestListResult` / `FriendListResult`（**并进 Models.kt，没另开文件**） | ✅ |
| app/src/im | `im/ImNewFriendsActivity.kt`（新） | 申请列表页 | ✅ |
| app/src/im | `im/ImConversationsActivity.kt` | 顶栏菜单加入口 + 副标题未读数 | ✅ |
| app/src/im | `im/ContactNtfyMessage.kt`（新，P2） | 自定义消息类型 `RCE:ContactNtfy` | ✅ |
| app/src/im | `im/ImClient.kt` | P2：init 前注册类型 + 三分类消费 + friend observer / `newFriendsVisible` | ✅ |
| app/src/im | `im/ImNotify.kt` | 好友申请独立渠道 `im_friend_request` + `showFriendRequest` / `cancelFriend` | ✅ |
| app/src/im | `im/ImNewFriendsActivity.kt` | 前台标记 + 取消好友通知 + 挂 observer；`intentOf` 给通知复用 | ✅ |
| app/src/im | `im/ImConversationsActivity.kt` | 挂 friend observer 刷新副标题数字 | ✅ |
| app/src/im | `im/ImDebugReceiver.kt` | +`DEBUG_FRIEND_NOTIFY` 调试动作（验渠道/图标/点击去处） | ✅ |
| app/src/main | `moments/UserProfileActivity.kt` | 加好友/同意/删除好友行（`cardFriend`） | ✅ |
| app/src/im | `res/layout/activity_im_new_friends.xml`、`item_im_friend_request.xml`（新） | 版式（M3 token，见 AGENTS 第 5 节） | ✅ |
| app/src/main | `res/values/strings.xml`、`res/values-en/strings.xml` | 新文案 20 条，`check_strings.py` 通过 | ✅ |
| app/src/im | `AndroidManifest.xml` | 注册新 Activity | ✅ |

---

## 8. 真机实测结论（2026-11-12，设备在线后逐条打完）

取数方式（本机可复现）：
```powershell
& "E:\dev\android-sdk\platform-tools\adb.exe" shell run-as com.lanhang.lite.im cat shared_prefs/lanhang_cookies.xml
# 用里面的 RCESESSIONID 打 https://nginx-1.app.nchu.edu.cn/api/...
# 必须 curl.exe -b "RCESESSIONID=..."（PowerShell -Headers Cookie 会被丢掉，实测踩过）
```
响应落在 `.workbuddy/tmp/dumps/`，**不进仓库根目录**；文档/注释里真实姓名学号一律写 `<学号>`、`某同学`（AGENTS 第 5 节）。

| # | 待验证项 | 实测结论 |
|---|---|---|
| 1 | `GET /friends/request_list?version=0` | ✅ `code=10000`，信封就是 `result.data[]` + `result.version`。**`version=0`（或不带参数）返回全量**；传服务端当前版本（如 `version=22`）回 `10007 not modified`，传 `version=21` 又回全量 → 我们永远传 0，不维护本地版本号。实测 9 条，`state ∈ {0,2,3,4}` |
| 2 | `GET /friends?version=0` | ✅ 同上信封，实测 6 个好友；字段含 `is_both_friend`（单向/双向），`version` 语义同上 |
| 3 | `POST /friends/invite` | ✅ **必须 JSON** `{"id":<uid>,"content":"..."}`。空对象 `{}` → `10402`；假 uid / 加自己 / 已是好友 → `10003`。**空 `content` 没测**（没敢对真人发），实现允许空串、服务端侧不校验非空的证据来自官方 UI 也没校验 |
| 4 | `POST /friends/accept/{requestId}` 空 body | ✅ 被接受（不回参数错误）。不存在/已处理的 requestId → `10401 request not exist` |
| 5 | 错误码数值 | ❌ **拿不到**：`ErrorCode.MSP_ERROR_*` 类不在反编译产物里。实测到的只有 `10401`(request not exist)、`10402`(参数/好友不存在)、`10003`、`10007`、`10010`(方法不允许)、`10402`。**实现不按数值分支**，只认 `code == 10000` + 服务端 `msg` |
| 6 | `PUT /friends/clear_unread` | ✅ **必须 PUT + JSON `{}`**（无 body 也行）→ `10000`；`Content-Type: application/x-www-form-urlencoded` → `10003`；`GET` → `10010`。置已读后 `read_state` 由服务端翻 1（列表下次拉取即反映，我们不缓存） |
| 7 | `DELETE /friends/{uid}` | ✅ 假 uid → `10402 friend not found`（**不是 10000**，删除是真操作要确认）。`DELETE /friends/request_list/{id}` 回 `10000`（幂等、语义未验证）→ **不暴露给 UI** |
| 8 | `getUserStatusById` 的 `friendFlag` | ⏸ 未测（需要真人关系），当前实现**不读它**，好友关系一律从 `friends()` + `request_list` 现算 |
| 9 | 收到 `RCE:ContactNtfy` 的副作用 | ✅ P2 已实现（2026-11-12）：注册 → 消费 → 弹「好友申请」通知；**端到端仍需真人发一条申请来验**（见下） |
| 10 | `registerMessageType` 在无 imkit 工程里是否生效 | ⏳ 已按字节码确认可行（`mRegCache` 在 `init` 时 flush 给 `IHandler`，`init` 之后调也走 `mLibHandler` 直通）；**真机日志待验**：`adb logcat -s LanhangIM` 看 `friend notify action=N` 还是 `friend notify not decoded` |

**仍需真人配合才能验的两处**：① 「同意」按钮的**成功**路径（账号当前无 `state=1` 记录，只有别人发一条申请过来才能测）；② 私信顶栏那个「N 条好友申请」副标题出现（同理，要有一条未读的待处理申请）。

### 8.1 实现时踩到的坑（回填给后来者）

- **`version` 参数别传当前值**：服务端拿它做增量比对，回 `10007 not modified` 看着像错误，其实是「没变化」。我们没有本地版本号，`version=0` 一把梭。
- **`FriendListResult<T>` 泛型信封别用**：Gson 解 `List<T>` 里的类型变量要靠 `TypeToken` 逐层推，解不开就是「不报错、data 恒为空」。改成两个具体类 `FriendRequestListResult` / `FriendListResult`。
- **KDoc 里写 `` `/staffs/*` `` 会炸**：`/*` 开了嵌套块注释，Kotlin 一路吃到文件尾报 `Unclosed comment`。注释里带路径通配符要避开 `/*` 连写。
