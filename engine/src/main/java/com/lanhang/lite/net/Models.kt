package com.lanhang.lite.net

import com.google.gson.annotations.SerializedName

data class ApiResponse<T>(
    val code: Int? = null,
    val msg: String? = null,
    val result: T? = null
) {
    val isSuccess: Boolean get() = code == 10000
}

// 官方 LoginInfo：staff 字段带 @SerializedName("staff")
data class LoginInfo(
    val token: String? = null,
    @SerializedName("staff") val staffInfo: StaffInfo? = null,
    val user_type: Int? = null
)

// 官方 StaffInfo.getUserId() 返回的是 id 字段
data class StaffInfo(
    val id: String? = null,
    val name: String? = null,
    val code: String? = null,
    val mobile: String? = null,
    val company_id: String? = null,
    val depart_id: String? = null,
    val depart_name: String? = null
) {
    val userId: String? get() = id
}

data class RawTokenResponse(val code: Int? = null, val result: String? = null)

/**
 * 人员信息。两个接口共用（官方都是 `cn.rongcloud.rce.lib.model.StaffInfo`）：
 * - `POST /staffs/batch` → 批量精简版（姓名/头像/职务；`staff_no` 可能是完整邮箱、无 org/专业）
 * - `GET /staffs/{id}` → 完整版，**只有它带 email / portrait_big_url / mobile / org / 专业 / orgs_info**
 *
 * ⚠️ 有个反直觉的坑（真机实测）：`depart_name` 对**学生**是班级代码（`<班级代码>`）不是学院名，
 * 真正的学院要么取 `org` 的第一段（`仪器科学与光电工程学院-2024-<班级代码>`），
 * 要么取 `orgs_info[0].path` 里的组织节点。
 *
 * 字段名必须与官方 JSON 一致（Gson 静默丢弃对不上的字段，写错等于永远拿不到）。
 * 官方 `StaffInfo.getUserId()` 返回的是 `id` 字段。
 */
data class StaffBrief(
    val id: String? = null,
    val name: String? = null,
    val portrait_url: String? = null,
    val portrait_big_url: String? = null,
    val depart_name: String? = null,
    val duty_name: String? = null,
    val company_id: String? = null,
    val depart_id: String? = null,
    // 身份码页需要：学号/工号（条形码内容），extra（组织信息，学生账号可能不是 JSON）
    val staff_no: String? = null,
    val code: String? = null,
    val mobile: String? = null,
    val tel: String? = null,
    val email: String? = null,
    // 组织路径（如「仪器科学与光电工程学院-2024-<班级代码>」），/staffs/{id} 才有
    val org: String? = null,
    // 专业名（如「电子信息工程(光电方向)(中外合作)」），/staffs/{id} 才有
    val userOrgencode: String? = null,
    // 办公地点（教职工）/ 宿舍（学生，如「26栋709」）
    val officename: String? = null,
    // 完整组织链：orgs_info[0].path = 学校 > 学生 > 学院 > 年级 > 班级
    @SerializedName("orgs_info") val orgsInfo: List<OrgNode>? = null,
    val extra: String? = null
) {
    /**
     * 学号 / 工号，**已去掉邮箱后缀**。
     *
     * `POST /staffs/batch` 对部分学生返回的 `staff_no` 是完整邮箱
     * （真机实测：`<学号>@stu.nchu.edu.cn`），直接渲染会把邮箱当学号显示，
     * 身份码条形码里也会编进邮箱。所以凡是「给人看的学号」都用这个而不是 `staff_no`。
     */
    val studentNo: String?
        get() = (staff_no ?: code)?.substringBefore('@')?.trim()?.takeIf { it.isNotEmpty() }

    /**
     * 头像地址：**大图优先，缩略图兜底**。凡是取头像的地方都走这个，不要只认 `portrait_url`。
     *
     * 两个接口**都会**返回这两档地址（2026-10-26 用设备会话实测：
     * `POST /staffs/batch` 与 `GET /staffs/{id}` 的 `portrait_url` / `portrait_big_url` 都非空）。
     * 但 `GET /staffs/{id}` 对部分账号两档都会给**空串**（实测 `某同学`），所以 [com.lanhang.lite.net.RceApi.staffInfo]
     * 拿到空地址时会再用批量接口补一次；不要因为「这里已经是完整版」就跳过补地址。
     */
    val bestPortrait: String
        get() = portrait_big_url?.takeIf { it.isNotBlank() }
            ?: portrait_url?.takeIf { it.isNotBlank() }
            ?: ""

    /** 另一档尺寸（主地址失败时再试）；与 [bestPortrait] 相同或没有时返回空串 */
    val altPortrait: String
        get() = portrait_url?.takeIf { it.isNotBlank() && it != bestPortrait } ?: ""
}

/**
 * 组织节点。[path] 只在 `orgs_info[]` 的最外层出现，元素本身也可能带 path（但实测为空），
 * 所以这里保留可空嵌套，解析时不假设深度。
 */
data class OrgNode(
    val id: String? = null,
    val name: String? = null,
    /** 1 = 组织（学院/年级/班级），2 = 学校 */
    val type: Int? = null,
    val path: List<OrgNode>? = null
)

data class StaffBatchResult(val data: List<StaffBrief>? = null, val timestamp: Long? = null)

/**
 * `GET /user/getUserStatusById/{id}` → 隐私权限位（官方 `PermissonBean.ResultBean`）。
 *
 * 语义（`StaffDetailFragment` 实测）：字段为 **0 表示公开**，非 0 表示需要打码。
 * `userWorkFlag` 是**对方**的身份：0=学生，1=教职工。
 */
data class UserStatus(
    val id: String? = null,
    val friendFlag: Int? = null,
    val groupFlag: Int? = null,
    val headFlag: Int? = null,
    val mailFlag: Int? = null,
    val messageFlag: Int? = null,
    val pinFlag: Int? = null,
    val telFlag: Int? = null,
    val userWorkFlag: Int? = null,
    val hideTelFlag: Int? = null,
    val hideOfficeFlag: Int? = null
)

/** `GET /companies/{id}` → 学校/企业信息，个人主页只用 name */
data class CompanyInfo(
    val id: String? = null,
    val name: String? = null,
    val fullName: String? = null
)

data class ConfigInfo(val features: Features? = null) {
    data class Features(
        val security: Security? = null,
        val work: Work? = null,
        @SerializedName("media") val mediaServer: MediaServerInfo? = null,
        /** 私信（融云私有云）配置，见 [ImInfo] */
        val im: ImInfo? = null
    )
    data class Security(val password_public_key_rsa: String? = null)
    data class Work(val enable: Boolean? = null, val url: String? = null)
}

/**
 * `features.im`：融云私有云配置（2026-10-31 实测 `GET /api/configuration/all` 就带，无需登录）。
 *
 * 实测值：`app_key=25wehl3w7y4ew`、`navi_urls=[https://nginx-1.app.nchu.edu.cn:1444]`、
 * `media_urls=[https://nginx-1.app.nchu.edu.cn:1446]`、`stats_urls=[http://xxx]`（占位，别用）。
 *
 * `navi_urls` 必须交给 `RongIMClient.setServerInfo()` 且**要在 `init()` 之前**，
 * 否则 SDK 会去连默认的 `nav.cn.ronghub.com`（这网络下根本不通）。
 */
data class ImInfo(
    @SerializedName("app_key") val appKey: String? = null,
    @SerializedName("navi_urls") val naviUrls: List<String>? = null,
    @SerializedName("media_urls") val mediaUrls: List<String>? = null,
    @SerializedName("stats_urls") val statsUrls: List<String>? = null
)

/** `POST /user/refresh_token` → `{"code":10000,"result":{"token":"..."}}`（官方 `RefreshTokenInfo`） */
data class RefreshTokenInfo(val token: String? = null)

data class MediaServerInfo(
    val type: Int? = null,
    @SerializedName("max_file_size") val maxFileSize: Long? = null,
    @SerializedName("upload_urls") val uploadUrls: List<String>? = null,
    @SerializedName("download_urls") val downloadUrls: List<String>? = null
)

data class MediaUploadToken(
    val token: String? = null,
    val key: String? = null,
    val server: String? = null,
    val domain: String? = null,
    val target: String? = null
)

/**
 * 群信息（`GET /groups/{id}`，官方 `cn.rongcloud.rce.lib.model.GroupInfo` 的字段子集）。
 *
 * 只取私信要用的几项：加入群聊前用它换**真群名** —— `RongIMClient.joinGroup(id, name)` 的
 * 第二个参数会被 SDK 当成群名写进本地库，传占位名会把真名盖掉（官方/参考项目都踩过）。
 */
data class GroupInfo(
    @SerializedName("id") val id: String? = null,
    @SerializedName("name") val name: String? = null,
    @SerializedName("portrait_url") val portraitUrl: String? = null,
    @SerializedName("member_count") val memberCount: Int? = null,
    @SerializedName("need_join_permit") val needJoinPermit: Int? = null
)

/** `POST /groups` 的 result（官方 `cn.rongcloud.rce.lib.model.CreateGroupResultInfo`：id + version） */
data class CreateGroupResult(
    val id: String? = null,
    val version: Int? = null
)

// ------------------------------------------------------------------ 好友（官方 `cn.rongcloud.rce.lib.FriendTask`）

/**
 * `GET /friends/request_list` 的 `result`：`{"data":[FriendRequestInfo],"version":N}`。
 *
 * [version] 是服务端的增量版本号：**传当前值会回 `10007 not modified`**（真机实测），
 * 所以本项目一律传 `version=0` 拿全量、不用这个字段，也就没有本地版本号要维护。
 * 两个接口都不需要 Token/Version/DeviceID 头，只要登录 Cookie（与 `/staffs` 那批一致）。
 *
 * ⚠️ 刻意写成两个**具体类**而不是 `FriendListResult<T>`：泛型嵌套要靠 Gson 按
 * `TypeToken` 逐层解类型变量，一旦解不开就是「不报错、data 恒为空」的静默失败，
 * 而这里没有单测兜底。多两个类换确定性，值。
 */
data class FriendRequestListResult(
    val data: List<FriendRequestInfo>? = null,
    val version: Long? = null
)

/** `GET /friends` 的 `result`，结构同 [FriendRequestListResult]，元素换成 [FriendInfo] */
data class FriendListResult(
    val data: List<FriendInfo>? = null,
    val version: Long? = null
)

/**
 * 好友 / 加好友前的搜索结果（官方 `cn.rongcloud.rce.lib.model.FriendInfo`）。
 * 字段名与官方一致：Gson 按**原样 snake_case** 映射，官方 model 上没有 `@SerializedName`。
 */
data class FriendInfo(
    val id: String? = null,
    val name: String? = null,
    val portrait_url: String? = null,
    val tel: String? = null,
    val user_type: Int? = null,
    /** 对方也把我加了 = 双向好友；单向时为 false */
    val is_both_friend: Boolean? = null,
    val create_dt: Long? = null,
    val update_dt: Long? = null
)

/**
 * 好友申请记录（官方 `FriendRequestInfo`，`requestId` 是**服务端的驼峰**，别改成下划线）。
 *
 * [state] 状态机（官方 `FriendStatus`，2026-11-12 真机实测到 0/2/3/4，1 = 待处理由真人发一条申请验证）：
 * | 值 | 含义 | 界面 |
 * |---|---|---|
 * | [STATE_INVITE] 0 | 我发出的邀请，等对方 | 「等待对方同意」（不可点） |
 * | [STATE_INVITED] 1 | **别人请求我，待我处理** | 「同意」按钮 |
 * | [STATE_ACCEPT] 2 | 对方请求我、我已同意 | 「已同意」 |
 * | [STATE_ACCEPTED] 3 | 我发出、对方已接受 | 「已同意」 |
 * | [STATE_TIME_OUT] 4 | 申请超时 | 「已超时」 |
 *
 * [read_state] 就是**未读位**（0 = 未读），`PUT /friends/clear_unread` 置 1 —— 服务端字段，
 * 因此未读角标直接数它即可，**不需要自建本地表**（官方那套 `t_friend_request` 我们没有同步机制）。
 */
data class FriendRequestInfo(
    val uid: String? = null,
    val name: String? = null,
    val portrait_url: String? = null,
    val requestId: String? = null,
    val state: Int? = null,
    /** 验证语（对方写的「我是 XXX」），可以是空串 */
    val content: String? = null,
    val read_state: Int? = null,
    val user_type: Int? = null,
    val create_dt: Long? = null,
    val update_dt: Long? = null
) {
    /** 待我处理（别人发来的、还没点同意） */
    val isPending: Boolean get() = state == STATE_INVITED

    /** 待处理且没看过 —— 私信顶栏那个数字就是数它 */
    val isUnreadPending: Boolean get() = isPending && read_state == 0

    companion object {
        const val STATE_INVITE = 0
        const val STATE_INVITED = 1
        const val STATE_ACCEPT = 2
        const val STATE_ACCEPTED = 3
        const val STATE_TIME_OUT = 4
    }
}
