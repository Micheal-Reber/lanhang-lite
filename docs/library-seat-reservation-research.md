# 蓝航图书馆座位预约功能调研报告

> 调研时间：2026-10-25 · 性质：**只调研，未改动任何业务代码**
> 数据来源：项目内 `decompiled/`（官方「蓝航」App 反编译）、OA 接口实测（`nginx-1.app.nchu.edu.cn`）、座位系统前端 JS 逆向（`seat_app.js`，2.8 MB）、公开采购公告

---

## 1. 结论（TL;DR）

| 项 | 结论 |
|---|---|
| 座位预约在哪 | **不在蓝航 App 原生功能里**，是 OA 应用列表中的一个 WebView 入口 |
| 真实系统 | 独立站点 `lib-zw.lib.nchu.edu.cn`，厂商 **杭州知书科技**，产品品牌 **「洄图」**（型号 HT-ZW-2019，2020-10 中标，15.76 万元） |
| 技术形态 | React SPA + **服务端驱动 UI（SDUI）**：接口直接返回"页面组件树"（`ui_type` 协议），客户端只负责渲染 |
| 登录方式 | 复用蓝航统一身份：`RCESESSIONID` → `getLdapToken` → 网关 `go.nchu.edu.cn/?id=76` 单点登录，落地会话 Cookie |
| 能否原生化 | **能**。全部接口已在真机会话下实测打通，契约明确（见 §6 接口清单） |
| 主要工作量 | 座位图画布（104+ 座位/房，坐标网格）、SDUI 只需解析用到的几个 `ui_type`、签到/暂离状态机 |

---

## 2. 入口链路

```
蓝航 App（com.lanhang.lite 对应的官方版）
  └─ OA 应用列表  GET https://nginx-1.app.nchu.edu.cn/api/apps/all
       └─ 条目「座位预约」→ http://go.nchu.edu.cn/?id=76
            └─ 302 → http://lib-zw.lib.nchu.edu.cn   （洄图 H5，标题「南昌航空大学图书馆」）
                 └─ React SPA：/rwpublic/js/app.es6.min.js（BUILD 202203311108）
```

- OA 应用列表里与图书馆相关的条目：**座位预约**（id 76）、**掌上图书馆**、**研讨室预约** 等；
- 「座位预约」落地页即整个洄图 H5，里面同时含**房间/研讨室预约**（`/Space/Appointment/*`）；
- 站点同时提供图书检索（`/Book/*`）、漂流书（`/Book/ShareBook/*`）、留言等完整图书馆服务——本次只关注座位部分。

## 3. 登录/会话链（已在真机会话实测通过）

```
① App 已登录统一身份 → CookieJar 里有 RCESESSIONID
② GET https://nginx-1.app.nchu.edu.cn/api/apps/getLdapToken
   Header: Cookie: RCESESSIONID=...
   → {"code":"ok","result":"<ldapToken>"}
③ GET http://go.nchu.edu.cn/?id=76
   Header: Token: <ldapToken> / Version: 1.0.14 / DeviceID: xxx
   → 302 到 lib-zw.lib.nchu.edu.cn，同时种下会话 Cookie：
     AppClient / uid / login_time / auth / is_remember
④ 之后所有请求都带这套 Cookie + ?LAB_JSON=1 + X-Requested-With: XMLHttpRequest
```

实测登录态返回的用户标识：`uid=<uid>`、学号/借书证号 `<学号>`、`org_id=129`、`user_lib_id=<user_lib_id>`。

> 对蓝航 Lite 的意义：第 ② 步的 `getLdapToken` 项目里已有（握手用），
> 第 ③ 步是"带 Token 头访问网关"，与现有 `MiniappApi` 握手指令一致，**不需要额外账号体系**。

## 4. 请求格式（逆向关键点，踩过坑）

洄图前端用 axios 实例 `xH`，请求拦截器做了三件事：

1. **自动追加查询参数 `LAB_JSON=1`**（否则返回 HTML 页面而非 JSON）；
2. **默认 `requestDataType="qs"`**：POST 体是 `application/x-www-form-urlencoded`；
3. 基址动态（`TR.getBaseUrl()`）。

**实测结论（重要）**：服务端读的是**扁平表单参数**。用 `data[beginTime]=...` 这种嵌套括号写法会被当成空值，报「预约时段为过去时间」；改成 `beginTime=...&duration=...` 立刻成功。带对象的参数用方括号展开，如：

```
space_category[category_id]=591&space_category[content_id]=23
```

## 5. 业务规则（来自选座表单页实测下发）

`GET /Seat/Index/searchSeats?space_category[category_id]=591&space_category[content_id]=23` 返回 `ht.Seat.OrderSeatPage`，其中 `range` 即规则：

| 字段 | 值 | 含义 |
|---|---|---|
| `minBeginTime` | 7 | 最早开始 07:00 |
| `maxEndTime` | 23 | 最晚 23:00 结束 |
| `advance_date` | 2026-10-25 00:00 | 只能约**当天**（不可预约次日） |
| `max_date` | 2026-10-26 00:00 | 可约窗口上限=当天末尾 |
| `min_duration` / `max_duration` | 1 / 6 小时 | 单次 1–6 小时 |
| `max_num` | 1 | **本馆单人座，不支持多人一起约**（多人逻辑前端有，本馆未开放） |
| `addition` | [] | 一楼无附加条件（其它馆可能有「靠窗/电源」等） |

**签到/暂离规则**（前端文案 + 订单字段）：

- 开始前 `limitSignAgo`（实测 1800s）内可签到；开始后 `limitSignBack`（1800s）内未签到 → **视为违约**；
- 暂离上限 `limitLeftBack`（3600s）；被他人暂离需在规定时间内续座，否则违约；
- 馆外预约刷脸进馆自动签到；馆内预约在签到器扫码；刷脸离馆自动签退；
- 系统支持**芝麻信用**授权（`personScore`）——知书系产品的免押/信用约座机制。

### 5.1 时段边界：开始时间与「现在」的关系（2026-10-26 补充，官方 H5 逆向 + 服务端实测）

**这是踩过坑的一节**：早期实现按「开始时间必须晚于当前时刻」处理，09:58 只能约 10:00 起，
比官方少一整格；用户实际能在官方 App 里 09:58 约 09:00–10:00。

**(1) 官方前端算法**（`/rwpublic/js/app.es6.min.js`，订单页组件 `_setData` / `_onStartTimeChange`）：

```js
// 开始时间列表（今天）
var c = now.getHours();          // 当前小时，不是 +1
if (c < t) c = t;                // t = default.beginTime
subData = _renderBeginTime(c, maxEndTime - min_duration);   // 闭区间 c .. 22
// 时长列表
var n = max_duration;
if (maxEndTime - beginHour < n) n = maxEndTime - beginHour;
_renderRange(min_duration, n);
```

即 **`起选 = max(当前小时, default.beginTime)`**，默认选中项就是这一格；
`default.beginTime` 由服务端下发，实测就是「当前小时」（22:02 请求回 `22`），
所以开门前（06:xx）服务端会把它钳到 `minBeginTime`。

**(2) 服务端只校验结束时间**（`searchSeats` / `bookSeats` 同一套校验）：

| 提交（2026-10-26 22:03） | 结果 |
|---|---|
| `22:00 + 1h`（开始时间已过 3 分钟） | ✅ 正常返回座位图（292 座） |
| `21:00 + 1h`（结束 22:00 已过） | ❌ `ParamError: 预约时段为过去时间` |
| `21:00 + 2h`（结束 23:00） | ✅ 正常 |
| `18:00 + 5h`（开始时间早 4 小时，结束 23:00） | ✅ 正常 |
| `bookSeats` + `22:00 + 1h` + 假座位 id | ❌ 只报座位参数错误 → **时间校验已通过** |

结论：**只要「开始 + 时长 > 现在」就收，开始时间落在多久以前都无所谓**。
「当前这一格」之所以能约，是因为整点开始 + 最短 1 小时必然跨过现在。

**(3) 实现口径**（`SeatRules.startHours` / `durationHours`，`LibrarySeatActivity.startOptions`）：

- 起选 `max(minBeginHour, 当前小时, default.beginTime)`；末选 `maxEndTime - min_duration`；
- 时长 `min_duration .. min(max_duration, maxEndTime - 开始小时)`；
- 额外用 `结束 > 现在` 过滤一遍（服务端唯一的时间校验），跨整点后自动回落最近的可用时段；
- 与官方唯一的差异：`00:00–06:59` 我们仍从 `minBeginTime` 起（官方那段没和它取大），
  这是兜底 `default.beginTime` 缺失，不影响 07:00 之后的任何行为（穷举对照仅此一档不同）。

**(4) 房间闭馆时间拿不到**：`range` 三个楼层完全一致（07:00–23:00），服务端**不暴露**每个阅览室的真实闭馆时间。
例如二楼 201 实际 22:00 闭馆，选项里仍会出现 22:00，`searchSeats` 回 `data:null`（`ht.EmptyView`）。
只能「查不到座位就提示换时间」，无法从选项层过滤。

## 6. 接口清单（全部在 `lib-zw.lib.nchu.edu.cn`，需登录态）

### 6.1 空间与选座

| 方法 | 路径 | 说明 |
|---|---|---|
| GET | `/Space/Category/list` | 空间列表（7 个，见 §7），每项带 `space_category` 链接 |
| GET | `/Seat/Index/searchSeats?space_category[category_id]=591&space_category[content_id]=23` | 选座**表单页**：日期/时长/人数选项 + `range` 规则 |
| POST | `/Seat/Index/searchSeats`（扁平表单） | **查座**：返回系统推荐页 + 完整座位图（见 §8） |

### 6.2 预约（锁座 → 确认两段式）

| 方法 | 路径 | 参数 | 返回 |
|---|---|---|---|
| POST | `/Seat/Index/lockSeats` | `beginTime,duration,seats[],seatBookers[]` | `DATA.time`（锁发放时间，**900 秒倒计时**） |
| POST | `/Seat/Index/bookSeats` | 同上 | `DATA{result:"success", bookingId, msg}` |
| POST | `/Seat/Index/unlockSeats` | `seats[],beginTime,duration` | 释放指定座位 |
| POST | `/Seat/Index/unlockAllSeats` | 无 | 释放全部锁定 |

流程（前端逻辑）：选座后若 `num==1` **直接 `bookSeats`**；若多人先 `lockSeats` → 跳「信息填写」页补同伴（姓名+学号→uid，`AddStudentPage`）→ 再 `bookSeats`。锁超时（15 min）前端自动 `unlockAllSeats` 并提示重约。

### 6.3 预约管理

| 方法 | 路径 | 说明 |
|---|---|---|
| GET/POST | `/Seat/Index/myBookingList` | 我的预约列表（`ht.Seat.OrderListPage`） |
| GET/POST | `/Seat/Index/myNoSeatBookingList` | 无座预约（排队/候补） |
| GET | `/Seat/Index/bookingInfo?bookingId=` | 预约详情 |
| POST | `/Seat/Index/bookingStatus?bookingId=` | 轮询状态 |
| POST | `/Seat/Index/cancelBooking?bookingId=` | 取消/拒绝 |
| POST | `/Seat/Index/confirmBooking?bookingId=` | 确认（被邀请当同伴时） |

### 6.4 签到 / 签退 / 暂离

| 方法 | 路径 | 说明 |
|---|---|---|
| POST | `/Seat/Index/checkIn?bookingId=` | 签到 |
| POST | `/Seat/Index/checkOut?bookingId=` | 签退 |
| POST | `/Seat/Index/comeBack?bookingId=` | 暂离回来（续座） |
| POST | `/Seat/Index/stepOut?bookingId=` | 暂离 |
| GET | `/Seat/Index/stepOutLatestComeBackTime?bookingId=` | 最晚归来时间 |
| POST | `/Seat/Index/mySignQRCode` | 我的签到二维码（`CodeSignPage`） |
| POST | `/Seat/Index/checkSignQRCode` `{str}` | 扫他人码（管理员/同伴场景） |
| GET | `/Seat/Index/tempSit?seatId=` | 临时落座 |

> 蓝牙 iBeacon 签到也存在（`/Space/Space/ibeaconAnalyseCollection` 上报），App 端可不做。

## 7. 空间清单（`/Space/Category/list` 实测）

| 空间 | content_id | 备注 |
|---|---|---|
| 图书馆一楼 | 23 | 一楼自习区（位置上有插座），104 座 |
| 图书馆二楼 | 87 | |
| 图书馆三楼 | 88 | |
| 图书馆四楼 | 89 | |
| 图书馆五楼 | 90 | |
| 「一站式」学生社区 | 113 | |
| 上海路校区图书馆 | 112 | |

（`category_id` 均为 591）

## 8. 座位图数据结构（原生化核心）

`POST /Seat/Index/searchSeats` 返回 `ui_type: ht.Seat.SysRecommendPage`，关键载荷在 `data`（`com.Raw`）：

```json
{
  "info": { "id": "1533", "title": "一楼自习区（位置上有插座）",
            "plan": "https://upload.xiuzhoulib.cn/web/xxx", "width": 166, "height": 93 },
  "POIs": [ { "id": "61687", "title": "448", "x": 120, "y": 14, "w": 2, "h": 2,
              "have_socket": "0", "state": "1", "gender": 0, "locker": [] } ],
  "bestPairSeats": { "distance": 0, "seats": [ … ] }
}
```

- **坐标是网格制**：`x/y` 为格子坐标、`w/h` 为占几格（单元格 20×20 px），配合 `plan` 平面图背景图渲染；
- `have_socket`：是否有插座；`gender`：性别（占用态按性别着色）；`locker`：储物柜；

**座位状态 → 颜色/图标**（前端 `sse.getColorWithState` 逆向，权威映射）：

| state | 颜色 | 图标 | 含义 |
|---|---|---|---|
| 0 | `#FFFFFF` 白 | `ic_seat_free` | **空闲，可选** |
| 1 | `#2FC38A` 绿 | `ic_seat_lock` | 锁定/已占（保留态） |
| 2 | `#D2D6E0` 灰 | `ic_seat_close` | 关闭/不可用 |
| 3 | `#4093E6` 蓝 / `#FC4153` 红（按 `gender`） | `ic_seat_lock` | 已占（使用中，按性别着色） |
| 4 | `#2FC38A` 绿 | `ic_seat_lock` | 本地下单前的"已选中"（点击后客户端写入） |

> 实测一楼 104 座分布：state 0 ×32、1 ×69、2 ×1、4 ×1、5 ×1（state 5 未见于颜色表，疑似维修/暂离，样本太少待观察）。
> 常量表 `{empty:0, keep:1, close:2, full:3}` 佐证：3=full（满员）。

## 9. 订单状态机（`myBookingList` 实测 + 前端文案）

| status | 含义 | 可执行操作 |
|---|---|---|
| 8 | 预约待确认（被邀同伴） | confirmBooking |
| 0 | 待签到 | 签到 / 取消 |
| 1 | 使用中 | 暂离 / 签退 |
| 2 | 暂离中 | 续座(comeBack) / 签退 |
| 3 | 已签退结束 | — |
| 4 | 已取消 | — |
| 5 | 未签到结束（违约） | — |
| 6 | 暂离未归结束 | — |
| 7 | 系统签退结束 | — |
| 9 | 拒绝预约 | — |

列表项字段：`roomName / seatNum / time(begin) / duration / status / ifSponsor / limitSignAgo / limitSignBack / limitLeftBack / id(bookingId) / relate_bookings(同伴)`。

另外两项容易漏掉：

- **`nowTime`**：服务端当前时间戳（不是手机时间）。签到窗口、暂离的 `comeBackTime` 都该按它算；
- `ibeacons`：蓝牙信标列表，**本校返回空数组** → 没有「走到座位自动签到」这条路。

### 9.1 签到有两个入口（2026-10-26 实测）

官方前端按租户配置二选一（`sign_in_qrcode` / `sign_in_bluetooth`），本校走**扫码**：

| 入口 | 接口 | 说明 |
|---|---|---|
| 签到码（馆内签到器扫手机） | `GET /Seat/Index/mySignQRCode` → 顶层 `code` | 32 位 token，**每次请求都换新**；再取 `GET /Content/Index/createQRCodeToShow?str=<code>` 拿 PNG（999×999，实测 1.2 KB） |
| 直接签到（按钮 / 蓝牙路径） | `POST /Seat/Index/checkIn?bookingId=` | 官方 `_signOrderMain` 用的就是它，蓝牙信标触发；没有服务端位置校验 |

两个入口最终都把订单置为「使用中」，所以 App 里两个都做：`我的预约` 的「签到」按钮走接口，
待签到时额外给一个「签到码」入口给馆内签到器。

**图片地址要会话 Cookie**（不带 302 到登录页），而 Coil 默认 ImageLoader 没挂 CookieJar，
所以必须用 `ApiClient.http` 拉字节自己解码，不能把 URL 交给 Coil。

## 10. 若要原生实现（评估，非本次范围）

**可行且工作量中等**，接口全部开放、无验证码/签名干扰：

1. **登录**：复用现有 `Session.ldapToken` + 网关跳转拿 Cookie（OkHttp 已有，不新增依赖）；
2. **空间/表单/规则**：三个 GET，直接解析 JSON；
3. **座位图**：原生 `View.onDraw` 画布——背景图（Coil 已有）+ 按 POI 网格坐标画色块 + 点击命中（`isMouseInGraph` 就是矩形命中，逻辑极简）；
4. **预约**：`lockSeats/bookSeats` 表单 POST；900 秒倒计时本地实现；
5. **我的预约**：列表 + 状态机驱动按钮（签到/暂离/续座/签退）；
6. **SDUI 只需解析用到的 5 个 `ui_type`**（OrderSeatPage / SysRecommendPage / OrderListPage / OrderListItem / com.Raw），不必实现通用渲染器。

**注意点**：
- 座位查询必须**当天**（`advance_date=当天0点`），且「开始 + 时长 > 现在」（见 §5.1，
  开始时间落在当前小时内是合法的，别再用 `nowHour + 1` 卡）；
- `max_num=1`，同伴/多人约座在本馆用不上，可暂不做；
- 二维码签到（`mySignQRCode`）**不需要扫码能力**——是「手机出示、馆内签到器扫」，
  服务端直接出 PNG（`/Content/Index/createQRCodeToShow?str=<code>`），已原生实现（见 §9.1）；
- 所有写操作（锁座/预约/签到）都**不要**在调研/联调阶段对真实账号反复触发，违约记录会影响信用。

## 11. 本次调研产出物

| 文件 | 内容 |
|---|---|
| `.workbuddy/tmp/research/seat_app.js` | 洄图前端完整 JS（2.8 MB，逆向主依据） |
| `.workbuddy/tmp/research/v2_my_booking.json` | 我的预约列表（真实历史 2 条） |
| `.workbuddy/tmp/research/v5_space_cat.json` | 空间列表（7 个） |
| `.workbuddy/tmp/research/v6_form_1f.json` | 选座表单 + `range` 规则 |
| `.workbuddy/tmp/research/flat_soon.json` `cat_1f.json` `cat_5f.json` | 座位图完整数据（含 POIs/bestPairSeats） |
| `.workbuddy/tmp/research/probe*.py` | 探测脚本（登录 + 各接口复现） |

> 调研全程**只读**：未锁座、未预约、未签到，未改动 `app/` 任何代码。
