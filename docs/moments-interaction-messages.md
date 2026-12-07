# 工作圈互动消息与提醒（实现说明）

> 2026-10-27 实现。对应官方 `MomentHistoryMsgActivity`（「消息」页）+ 本地系统通知。
> 协议用真机 Cookie 在 PC 上逐条 curl 验证过（返回体见文末）。

## 1. 协议

| 用途 | 请求 | 返回 |
|---|---|---|
| 互动历史（倒序） | `GET /moments/api/message/history?from_message_id=&size=20` | `result` 是**裸数组** |
| 服务端未读 | `GET /moments/api/message/unread` | 同一结构，只含未读那批 |
| 关联动态摘要 | `POST /moments/api/feed/batch?with_comments=..` | 复用既有 `getFeeds` |

单条记录：

```json
{ "type": 2, "status": 0, "message_id": "MstSWf_kR10qKjVqSPP3nk",
  "feed_id": "rZLMSuIoScoogAi1M1byOc", "user_id": "FbASW__DQAIuck-xAnxD0w",
  "create_dt": 1793075925911 }
```

- `type`：**1 = 评论，2 = 赞**；评论才有 `comment_content`、`reply_to`
- `result` 是数组不是 `{data:[...]}`，所以反序列化用 `Array<T>`
- `status` 实测恒为 0，未参与判断

### 1.1 只保留与我有关的互动（重要）

服务端的消息**不只是我的动态收到的互动**。只要我赞过（或评论过）某条动态，
那条动态后续的赞和评论也会推给我，相当于「自动关注了这条动态」。

2026-10-27 用真机数据统计：一页 20 条里，**15 条是别人的动态上的互动**（9 个赞 + 6 条评论），
只有 5 条真正落在我自己发的动态上。用户明确要求去掉这类提醒。

判定（`MomentMessageFilter`）：

| 情况 | 是否提醒 |
|---|---|
| 动态作者是**我**（别人赞或评论我的动态） | ✅ |
| 评论且 `reply_to == 我的 userId`（别人回复我的评论） | ✅ |
| 别人动态上的赞 / 评论（虽然我赞过那条动态） | ❌ |
| `user_id == 我`（自己的操作） | ❌ |
| 动态取不到（已删/不可见）且不是回复我 | ❌ |

关键点：

- `reply_to` 是**被回复者的用户 id**，不是 `comment_id`（发评论时传的就是 `replyToUserId`）
- 判据是**动态作者**，不是「我有没有赞过它」；作者是我照样提醒，哪怕我没赞过自己的动态
- 要判作者就必须批量取一次 `/feed/batch`（与摘要同一份结果，不额外请求）
- 取失败（网络/会话）**原样放行**，不因抖动把列表清空；但**通知**那条路相反 ——
  取不到作者就整轮跳过且不记「已通知」，下一轮再判，既不误弹也不漏弹
- 列表分页游标必须取**原始**最后一条的 `message_id`：整页被滤光时若用过滤后列表取游标，
  会一直重复请求同一页；且整页为空时要继续往前翻，否则列表滑不动、卡在空屏

## 2. 文件清单

新增：

| 文件 | 职责 |
|---|---|
| `moments/MomentMessagesActivity.kt` | 消息中心：筛选（全部/评论/赞）、未读点、长按切换已读、全部已读、下拉刷新 + 游标分页、通知权限引导 |
| `moments/MomentMessageAdapter.kt` | 单行渲染（头像/姓名/动作/相对时间/评论内容/动态摘要/未读点） |
| `moments/MomentMessageFilter.kt` | 「是否与我有关」判定（我的动态 / 回复我的评论），列表与通知共用 |
| `moments/MomentDetailActivity.kt` | 单条动态详情（`GET /feed/{id}`），复用 `MomentAdapter` 的全部交互 |
| `moments/MomentUnread.kt` | 未读数的唯一口径（`/message/unread` ∩ 与我有关 ∩ 本地未读），顶栏红点与通知前判定共用 |
| `moments/MomentMessageStore.kt` | 本地状态：已读集合、已通知基线、是否申请过通知权限 |
| `moments/MomentNotify.kt` | 通知渠道 / 权限判断 / 发通知 / 点击跳转（TaskStackBuilder） |
| `moments/MomentMessageWatcher.kt` | AlarmManager 15 分钟心跳 + 查未读 + 判相关性 + 去重后弹通知 |
| `moments/MomentMessageReceiver.kt` | 收心跳与开机广播，`goAsync()` 包协程执行检查 |
| `res/layout/activity_moment_messages.xml` / `item_moment_message.xml` / `activity_moment_detail.xml` | 三个页面的布局 |
| `res/menu/menu_moment_messages.xml` | 「全部已读」 |
| `res/drawable/ic_notifications.xml` / `bg_unread_dot.xml` | 消息图标 / 未读点 |

修改：

| 文件 | 改动 |
|---|---|
| `moments/MomentModels.kt` | 新增 `InteractionMessage` |
| `net/MomentsApi.kt` | 新增 `getHistoryMessages` / `getUnreadMessages` / `MESSAGE_PAGE_SIZE` |
| `ui/MainActivity.kt` | 顶栏「消息」入口（仅工作圈 Tab）、`onResume` 排心跳、登出清通知与本地状态、建通知渠道 |
| `App.kt` | `MomentMessageStore.init` |
| `AndroidManifest.xml` | `POST_NOTIFICATIONS` 权限、两个 Activity、心跳/开机广播接收器 |
| `res/menu/menu_main.xml` | `action_moments_messages` |
| `values/strings.xml`、`values-en/strings.xml` | 新增 40 条文案（中英一致） |
| `values/dimens.xml` | `badge_dot` 8dp |

## 3. 关键流程

### 3.1 打开消息中心

```
MainActivity 顶栏「消息」(仅工作圈 Tab 可见)
  → MomentMessagesActivity.onCreate
      ├─ 建 3 个筛选 chip（复用 item_term_chip.xml 的 M3 filter chip 样式）
      ├─ load(reset=true)：IO 线程里
      │     getHistoryMessages(游标) → feed/batch 取摘要 → UserInfoCache.resolve → getUnreadMessages
      └─ maybeAskNotifyPermission()：13+ 且从未申请过 → 弹系统权限框
```

未读判定：`id ∈ 服务端未读 && id ∉ 本地已读`；服务端未读请求失败时退化为 `id ∉ 本地已读`
（断网不该把一屏红点全抹掉）。

### 3.2 已读切换

- 点某行 → **先**标已读（红点不跟着进详情）→ `MomentDetailActivity`
- 长按某行 → 直接切换已读/未读，toast 确认
- 顶栏「全部已读」→ 当前列表所有 id 写入本地集合，菜单项随即隐藏

**为什么已读在本地**：服务端有已读概念（`/message/unread` 只回未读），但官方「已读」是清本地库，
反编译里没有可验证的写接口；猜错会把记录从服务端历史里抹掉 → 消息直接丢。
代价：换设备后已读状态不同步（可接受）。

### 3.3 系统提醒（**不是推送**）

```
AlarmManager(ELAPSED_REALTIME, +15min) → MomentMessageReceiver
  → goAsync() + IO 协程 → MomentMessageWatcher.checkAndNotify
      ├─ getUnreadMessages()
      ├─ 首次：只把当前未读记为基线（不补弹历史）
      ├─ 与本地「已通知」集合比对求 diff（此时还没记账）
      ├─ feed/batch 取这批消息的动态作者 → MomentMessageFilter 只留「我的动态/回复我」
      │    └─ 作者取不到 → 整轮跳过、不记已通知，下一轮再判
      ├─ 记本次全部为已通知（含被过滤掉的，避免每轮重算）
      ├─ 正在看消息列表（messagesVisible）/ 没有通知权限 → 只记账不弹
      └─ 1 条：标题「张三 赞了/评论了你的动态」，正文=评论内容或动态摘要，点击进详情
         ≥2 条：标题「工作圈有 N 条新互动」，正文列 3 个人名，点击进消息中心
  → 无论成败都 arm() 排下一次（心跳不能断）
```

口径必须对外说清：这是**本地通知 + 轮询**。App 被冻结/强制停止、深度 Doze 时会延迟或没有提醒；
真推送需要厂商通道或常驻长连接，本项目都没有。15 分钟是 AlarmManager 非精确闹钟的实际下限。

### 3.4 顶栏铃铛的未读红点

铃铛只在工作圈 Tab 出现，红点跟着它走：

```
onResume / 切到工作圈 Tab → refreshUnreadBadge()（45 秒节流）
  → MomentUnread.count()（/message/unread → 批量取作者 → 过滤 → 扣本地已读）
      ├─ 返回数字 → 更新 BadgeDrawable
      └─ 返回 null（网络/会话/作者取不到）→ 保持原状，不把红点抹掉
```

几个实现上的坑：

- **红点挂在菜单项的 action view 上**，而那个 view 由菜单 presenter 创建、`MenuItem.actionView` 为 null，
  要按 `findViewById(菜单项id)` 找；找不到就下一帧重试（最多 3 次）
- `BadgeUtils.attachBadgeDrawable(badge, toolbar, menuItemId)` 找不到锚点**只打警告不抛异常**，
  失败是无声的 —— 所以自己拿 view 当锚点，别用那个重载
- 菜单重建（`invalidateOptionsMenu`，切 Tab/进退二级页都会触发）会换掉 action view，
  旧红点随之消失 → 每次 `onPrepareOptionsMenu` 都重挂
- 铃铛在工作圈之外的 Tab 是隐藏的，那时没有 view 可挂，直接跳过
- 数字取的是**过滤后**的未读数，和列表口径一致；服务端的未读计数（`/message/unread_count`）含噪音，不能用

### 3.5 通知权限的三种场景

| 场景 | 表现 |
|---|---|
| 从未申请 | 首次进消息中心自动弹一次系统框；拒绝后记 `notifyAsked`，不再自动弹 |
| 被拒但仍可再问（`shouldShowRequestPermissionRationale=true`） | 顶部提示条常驻，点「开启」再次申请 |
| 拒绝且不再询问 / 13 以下在设置里关了通知 | 提示条常驻，点「开启」跳系统通知设置页（`ACTION_APP_NOTIFICATION_SETTINGS`，失败退 `ACTION_APPLICATION_DETAILS_SETTINGS`） |
| 已授权 | 提示条隐藏 |

未授权不影响任何主流程：消息中心照常可用，只是不弹通知；`MomentNotify.show` 内部再兜一层 `hasPermission`。

## 4. 已知边界

- 消息中心只在收到互动时才有内容；**自己赞/评自己不会产生消息**（服务端只在「别人对你」时写记录）。
- 列表与通知都过滤掉了「我赞过的别人的动态」上的互动（见 §1.1），所以**消息数会明显少于官方客户端**——
  官方把这类互动也列在消息页里，这是本 App 的刻意差异。
- 被过滤的消息仍留在服务端历史里，本机不显示；服务端未读计数（若有）也不因此变化。
- 首次安装后的第一次检查只建基线，因此刚装好不会补弹历史提醒。
- 通知只保留一条（固定 id，后覆盖前），避免连点时刷屏。
- R8：模型在 `com.lanhang.lite.moments` 包下，`proguard-rules.pro` 已有 `-keep class com.lanhang.lite.moments.** { *; }`，
  新增类自动覆盖，不需要再改规则。

## 5. 实测返回（2026-10-27，PC 上带真机 Cookie）

```
GET /message/history?from_message_id=&size=5
{
  "code" : 20000,
  "result" : [ { "type" : 2, "status" : 0, "message_id" : "MstSWf_kR10qKjVqSPP3nk",
                 "feed_id" : "rZLMSuIoScoogAi1M1byOc", "user_id" : "FbASW__DQAIuck-xAnxD0w",
                 "create_dt" : 1793075925911 },
               { "type" : 1, ..., "comment_content" : "牛大了", "reply_to" : "" } ]
}
GET /message/unread        → { "code": 20000, "result": [ ] }
GET /message/unread_count  → { "code": 20000, "result": { "count": 0 } }
```
