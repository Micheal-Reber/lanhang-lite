package com.lanhang.lite.net

import android.os.Build
import com.google.gson.reflect.TypeToken
import com.lanhang.lite.engine.R
import com.lanhang.lite.core.ApiException
import com.lanhang.lite.core.TextRef
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody

object RceApi {
    private val JSON = "application/json;charset=utf-8".toMediaType()

    private inline fun <reified T> get(path: String, withCookie: Boolean = true): T {
        val builder = Request.Builder().url(ApiClient.BASE_URL + ApiClient.API_PREFIX + path).get()
        if (withCookie) {
            ApiClient.cookieHeader()?.let { builder.header("Cookie", it) }
        }
        return execute(builder.build())
    }

    private inline fun <reified T> post(path: String, body: String, withCookie: Boolean = true): T {
        val builder = Request.Builder()
            .url(ApiClient.BASE_URL + ApiClient.API_PREFIX + path)
            .post(body.toRequestBody(JSON))
        if (withCookie) {
            ApiClient.cookieHeader()?.let { builder.header("Cookie", it) }
        }
        return execute(builder.build())
    }

    private inline fun <reified T> put(path: String, body: String, withCookie: Boolean = true): T {
        val builder = Request.Builder()
            .url(ApiClient.BASE_URL + ApiClient.API_PREFIX + path)
            .put(body.toRequestBody(JSON))
        if (withCookie) {
            ApiClient.cookieHeader()?.let { builder.header("Cookie", it) }
        }
        return execute(builder.build())
    }

    private inline fun <reified T> delete(path: String, withCookie: Boolean = true): T {
        val builder = Request.Builder()
            .url(ApiClient.BASE_URL + ApiClient.API_PREFIX + path)
            .delete()
        if (withCookie) {
            ApiClient.cookieHeader()?.let { builder.header("Cookie", it) }
        }
        return execute(builder.build())
    }

    private inline fun <reified T> execute(request: Request): T {
        ApiClient.http.newCall(request).execute().use { resp ->
            val text = resp.body?.string().orEmpty()
            val type = object : TypeToken<ApiResponse<T>>() {}.type
            val parsed: ApiResponse<T> = try {
                ApiClient.gson.fromJson(text, type)
            } catch (e: Exception) {
                throw ApiException(
                    -1,
                    TextRef.Res(R.string.error_payload_invalid, text.take(200))
                )
            }
            if (!parsed.isSuccess) {
                throw ApiException(
                    parsed.code ?: -1,
                    parsed.msg?.let { TextRef.Raw(it) } ?: TextRef.Res(R.string.error_request_failed)
                )
            }
            @Suppress("UNCHECKED_CAST")
            return parsed.result as T
        }
    }

    fun login(
        username: String,
        password: String,
        deviceId: String,
        publicKeyBase64: String? = null,
    ): LoginInfo {
        val body = mapOf(
            "username" to username,
            "password" to Security.encryptPassword(password, publicKeyBase64),
            "agent" to mapOf("platform" to "Android", "device_id" to deviceId),
            "status" to "online",
            "device_info" to mapOf(
                "app_version" to "0.1.0",
                "app_version_code" to 1,
                "app_language" to "zh-CN",
                "os_version" to Build.VERSION.RELEASE,
                "device_name" to Build.MANUFACTURER,
                "device_model" to Build.MODEL,
                "network" to "WIFI",
                "timezone" to java.util.TimeZone.getDefault().id,
                "operator" to "",
                "imei" to deviceId,
                "package_name" to "com.lanhang.lite"
            )
        )
        return post("/user/security_login", ApiClient.gson.toJson(body), withCookie = false)
    }

    fun configurationAll(): ConfigInfo =
        get("/configuration/all", withCookie = false)

    fun getImageUploadToken(): MediaUploadToken =
        get("/user/get_image_token")

    // 这两个接口返回的是 {"code":10000,"result":"字符串"}，不是嵌套对象
    fun getLdapToken(): String? {
        val builder = Request.Builder()
            .url(ApiClient.BASE_URL + ApiClient.API_PREFIX + "/apps/getLdapToken")
            .get()
        ApiClient.cookieHeader()?.let { builder.header("Cookie", it) }
        return executeTokenString(builder.build())
    }

    fun getAppToken(appId: String): String? {
        val builder = Request.Builder()
            .url(ApiClient.BASE_URL + ApiClient.API_PREFIX + "/apps/getAppToken/$appId")
            .get()
        ApiClient.cookieHeader()?.let { builder.header("Cookie", it) }
        return executeTokenString(builder.build())
    }

    private fun executeTokenString(request: Request): String? {
        ApiClient.http.newCall(request).execute().use { resp ->
            val text = resp.body?.string().orEmpty()
            android.util.Log.d("RceApi", "token resp code=${resp.code} url=${request.url} body=${text.take(300)}")
            val parsed: RawTokenResponse = try {
                ApiClient.gson.fromJson(text, RawTokenResponse::class.java)
            } catch (e: Exception) {
                throw ApiException(
                    -1,
                    TextRef.Res(R.string.error_payload_invalid, text.take(200))
                )
            }
            if (parsed.code != 10000) {
                throw ApiException(
                    parsed.code ?: -1,
                    TextRef.Res(R.string.error_request_failed)
                )
            }
            return parsed.result
        }
    }

    fun refreshUserByDel(userId: String): Any? =
        get<Any?>("/user/refreshUserByDel/$userId", withCookie = false)

    /**
     * IM token 刷新（2026-10-31 接入私信用）。
     *
     * 官方 `AuthTask.USER_REFRESH_TOKEN` = `/user/refresh_token`，返回 `RefreshTokenInfo.token`。
     * **平时不需要它**：`RongIMClient.connect()` 直接用登录下发的那个 token（官方 `CacheTask.getToken()`），
     * 只有连接回调回 TOKEN_INCORRECT 时才来换一次。
     */
    fun refreshImToken(): String? =
        post<RefreshTokenInfo?>("/user/refresh_token", "{}")?.token?.takeIf { it.isNotBlank() }

    /**
     * 群资料（官方 `GroupTask.GROUP_INFO` = `/groups/%s`）。
     *
     * 加入群聊前先拿真群名：`joinGroup` 的第二个参数会被 SDK 当成群名落库，
     * 拿不到就传空，交给服务端后续补，**不要传占位符**（会把真名永久盖掉）。
     */
    fun groupInfo(id: String): GroupInfo? =
        get<GroupInfo?>("/groups/$id")

    /**
     * 我加入的群列表（官方 `GroupTask.GROUP_LIST` = `/groups/mine?offset=%d&limit=%d&type=%s`）。
     *
     * 返回**原始 JSON**，不在引擎里解析：官方反编译里这个常量虽然声明了却没有任何引用
     * （1.0.14 里像是遗留代码），响应结构没有对应 model 可抄，字段名只能实测确认。
     * 原文交给调用方解析，服务端结构一变也不用重新出引擎包。
     */
    fun myGroupsRaw(type: String = "0", offset: Int = 0, limit: Int = 100): String? {
        val builder = Request.Builder()
            .url(
                ApiClient.BASE_URL + ApiClient.API_PREFIX +
                    "/groups/mine?offset=$offset&limit=$limit&type=$type"
            )
            .get()
        ApiClient.cookieHeader()?.let { builder.header("Cookie", it) }
        return ApiClient.http.newCall(builder.build()).execute().use { resp ->
            resp.body?.string()?.takeIf { it.isNotBlank() }
        }
    }

    fun staffsBatch(ids: List<String>): StaffBatchResult? =
        post("/staffs/batch", ApiClient.gson.toJson(mapOf("ids" to ids)))

    /**
     * 建群（官方 `cn.rongcloud.rce.lib.GroupTask.GROUP_CREATE` = `POST /groups`）。
     *
     * 请求体与官方 `GroupTask.createGroup` 逐字段一致：`name` / `portrait_url`（官方
     * `SetGroupInfoActivity.groupPortraitUrl` 默认就是空串）/ `member_ids` / `type`。
     * `type` = `GroupInfo.GroupType.CUSTOM.ordinal()` = **0**（CUSTOM 是枚举第一项）。
     *
     * 🔴 **`member_ids` 必须含自己**：官方 `CreateGroupActivity.onClickConfirmButton`
     * 会把当前 userId 补进列表再提交，漏掉就建出一个自己不在里面的群。
     *
     * 只要登录 Cookie，**不需要融云 app secret** —— 群由学校自己的 RCE 服务端创建。
     * （AGENTS 里「IMLib 没有建群能力、建群要走融云 Server API」的旧结论只说对了
     * 客户端 SDK 那一半：SDK 确实没有 `createGroup`，但服务端接口是通的。）
     *
     * 服务端对「成员里有非好友」回 **10606**（官方界面提示「非好友不能建群」），
     * 由上层翻成人话。
     *
     * @return 新群 id；拿不到 id 时返回 null
     */
    fun createGroup(name: String, memberIds: List<String>): String? =
        post<CreateGroupResult?>(
            "/groups",
            ApiClient.gson.toJson(
                mapOf(
                    "name" to name,
                    "portrait_url" to "",
                    "member_ids" to memberIds,
                    "type" to 0,
                )
            )
        )?.id?.takeIf { it.isNotBlank() }

    /**
     * 单个人员的完整资料（含 email / portrait_big_url / mobile）。
     *
     * 官方 `UserTask.getStaffInfoFromServer` 的失败分支：普通学生查同学时服务端可能回
     * `10001 NOT_PERMITTED`，此时必须回退 [staffsBatch]，否则个人主页整页空白。
     * 这里对任何 **业务** 异常都回退（网络层异常回退后同样会抛，不影响错误提示）。
     *
     * ⚠️ 还必须在**成功但没头像**时也补一次批量接口（2026-10-26 真机实测 `某同学`）：
     * `/staffs/{id}` 返回 `code=10000` 但 `portrait_url` / `portrait_big_url` 都是空串，
     * 而同一时刻 `/staffs/batch` 对同一个人两档地址都有。以前只处理异常不处理空串，
     * 结果资料页、工作圈列表、设置页账号卡全都被这份「有名字没头像」的记录带成空白，
     * 而且它还会被 `UserInfoCache.remember` 收进缓存，传染给其它页面。
     */
    fun staffInfo(userId: String): StaffBrief? {
        if (userId.isBlank()) return null
        val single = try {
            get<StaffBrief?>("/staffs/$userId")
        } catch (e: ApiException) {
            return staffsBatch(listOf(userId))?.data?.firstOrNull()
        } ?: return staffsBatch(listOf(userId))?.data?.firstOrNull()

        if (single.bestPortrait.isNotBlank()) return single
        // 单接口没给地址：用批量接口的地址补上，其余字段仍以完整版为准
        val fromBatch = staffsBatch(listOf(userId))?.data?.firstOrNull() ?: return single
        if (fromBatch.bestPortrait.isBlank()) return single
        return single.copy(
            portrait_url = fromBatch.portrait_url?.takeIf { it.isNotBlank() },
            portrait_big_url = fromBatch.portrait_big_url?.takeIf { it.isNotBlank() },
        )
    }

    /** 对方的隐私权限位；失败时上层按「最严」处理（手机号/邮箱一律打码） */
    fun userStatus(userId: String): UserStatus? =
        get<UserStatus?>("/user/getUserStatusById/$userId")

    /**
     * **自己的**隐私权限位（「设置 → 权限控制」页用）。
     *
     * 端点出自官方 `PermissionControlActivity.getPermissonData`：读的是**不带 ById** 的那条，
     * 按登录会话取本人；拿不到时上层再退回 [userStatus]（带自己的 userId）。
     */
    fun myUserStatus(): UserStatus? = get<UserStatus?>("/user/getUserStatus")

    /**
     * 保存隐私权限位（官方 `PermissionControlActivity.setPermissonData` → `POST /user/setUserStatus`）。
     *
     * 🔴 9 个值**必须是 JSON 字符串**（官方是 `jSONObject.put("telFlag", i + "")`），
     * 发数字服务端不认。`hideTelFlag` / `hideOfficeFlag` 官方也不在页面上开放修改，
     * 只是读出来原样回传，调用方必须带上，否则可能被当成 0 覆盖掉。
     */
    fun setUserStatus(flags: Map<String, Int>): Any? = post<Any?>(
        "/user/setUserStatus",
        ApiClient.gson.toJson(flags.mapValues { it.value.toString() })
    )

    /** 查看者自己的身份：「0」= 学生，其它 = 教职工（官方登录后缓存在 SP） */
    fun getUserWork(): String? {
        val builder = Request.Builder()
            .url(ApiClient.BASE_URL + ApiClient.API_PREFIX + "/user/getUserWork")
            .get()
        ApiClient.cookieHeader()?.let { builder.header("Cookie", it) }
        return executeTokenString(builder.build())
    }

    /** 学校名（`company_id` 来自 StaffBrief） */
    fun company(companyId: String): CompanyInfo? {
        if (companyId.isBlank()) return null
        return get<CompanyInfo?>("/companies/$companyId")
    }

    /**
     * 身份码 token（动态码，每次调用都会变）。
     * 与 getLdapToken 同构：`{"code":10000,"result":"app://..."}`，token 本身就是二维码原文。
     */
    fun getUserQRCode(): String? {
        val builder = Request.Builder()
            .url(ApiClient.BASE_URL + ApiClient.API_PREFIX + "/apps/getUserQRCode")
            .get()
        ApiClient.cookieHeader()?.let { builder.header("Cookie", it) }
        return executeTokenString(builder.build())
    }

    // ------------------------------------------------------------------ 成员录（组织架构 + 找人）
    // 端点出处：官方 `cn.rongcloud.rce.lib.OrganizationTask` / `FriendTask`（与 staffsBatch 同一主 API）。
    // 官方 HttpClientHelper 的探测 URI 是 https://nginx-1.app.nchu.edu.cn/api/，
    // 所以这些路径都挂在 /api 前缀下，不在 /moments/api。

    /**
     * `GET /departments/tree` → 整棵组织树（1500+ 节点一次性下发，客户端按 parent_id 自拼树）。
     * 官方 `OrganizationTask.DEPARTMENTS_TREE`。
     */
    fun departmentTree(): List<com.lanhang.lite.directory.Department> =
        get<com.lanhang.lite.directory.DepartmentTree>("/departments/tree").data

    /**
     * 某个部门的下一级：子部门 + 成员（`type` 1 = 部门，其余 = 人员），offset/limit 分页。
     * 官方 `OrganizationTask.departmentsBranches(id, offset, limit)`；根层走 `/departments/root`。
     */
    fun departmentBranches(
        deptId: String?,
        offset: Int,
        limit: Int,
    ): com.lanhang.lite.directory.DepartmentBranches =
        if (deptId.isNullOrBlank()) {
            get("/departments/root?offset=$offset&limit=$limit")
        } else {
            get("/departments/$deptId/branches?offset=$offset&limit=$limit")
        }

    /**
     * `POST /staffs/search`：按姓名 / 学号 / 工号找人（成员录搜索用）。
     *
     * 请求体照抄官方 `FriendTask.searchFriendsWithStaffNo`（`type=1` = 按工号/学号），
     * `with_orgs=0` 省掉组织信息、避免响应膨胀。失败返回空表——搜索框不该因为
     * 一次网络抖动就弹错误提示。
     */
    fun searchStaff(keyword: String): List<com.lanhang.lite.directory.StaffSearchHit> {
        val q = keyword.trim()
        if (q.isEmpty()) return emptyList()
        val body = com.google.gson.JsonObject().apply {
            add("keywords", com.google.gson.JsonArray().apply { add(q) })
            addProperty("with_orgs", "0")
            addProperty("type", 1)
        }
        return runCatching {
            post<List<com.lanhang.lite.directory.StaffSearchHit>>("/staffs/search", ApiClient.gson.toJson(body))
        }.getOrDefault(emptyList())
    }

    /**
     * `POST /user/search/mobile`：按手机号找人（官方 `FriendTask.searchFriendsWithMobile`）。
     * 入参只有 `{"keywords":[...]}`，没有 type；只认手机号。
     */
    fun searchStaffByMobile(mobile: String): List<com.lanhang.lite.directory.StaffSearchHit> {
        val q = mobile.trim()
        if (q.isEmpty()) return emptyList()
        val body = com.google.gson.JsonObject().apply {
            add("keywords", com.google.gson.JsonArray().apply { add(q) })
        }
        return runCatching {
            post<List<com.lanhang.lite.directory.StaffSearchHit>>("/user/search/mobile", ApiClient.gson.toJson(body))
        }.getOrDefault(emptyList())
    }

    /**
     * 成员录搜索的统一入口：姓名 / 学号 / 手机号都能查。
     *
     * - `/staffs/search`（`type=1`）实测同时命中**姓名**与**学号 / 工号**；
     * - 关键词是 11 位手机号时，再补一次 `/user/search/mobile`，结果按 id 去重
     *   （顺序保持「先精确人、后补充」）；
     * - `/user/search/mobile` 只回 id/name/mobile，缺学号的一批统一补一次
     *   `/staffs/batch`（一次请求搞定，别一个人一个人去查）。
     */
    fun searchMembers(keyword: String): List<com.lanhang.lite.directory.StaffSearchHit> {
        val q = keyword.trim()
        if (q.isEmpty()) return emptyList()
        val byKeyword = searchStaff(q)
        val digits = q.filter { it.isDigit() }
        val merged = if (digits.length == 11 && digits == q) {
            (byKeyword + searchStaffByMobile(q)).distinctBy { it.id }
        } else {
            byKeyword
        }
        if (merged.isEmpty()) return merged
        val needNo = merged.filter { it.staffNo.isBlank() && it.id.isNotBlank() }.map { it.id }
        if (needNo.isEmpty()) return merged
        // 补号时走 StaffBrief.studentNo（staff_no 可能是完整邮箱，见 Models.kt 红线）
        val briefs = runCatching { staffsBatch(needNo) }.getOrNull()?.data
            ?.mapNotNull { b -> b.studentNo?.let { b.id to it } }
            ?.toMap()
            .orEmpty()
        if (briefs.isEmpty()) return merged
        return merged.map { hit ->
            if (hit.staffNo.isBlank()) hit.copy(staffNo = briefs[hit.id] ?: hit.staffNo) else hit
        }
    }

    // ------------------------------------------------------------------ 好友（官方 `cn.rongcloud.rce.lib.FriendTask`）
    // 与成员录同一个主 API，只要登录 Cookie。端点/字段契约见 docs/im-friend-requests-research.md §3，
    // 2026-11-12 已用设备会话逐条实测（含错误码与 HTTP 方法）。

    /**
     * 全量好友申请（`GET /friends/request_list?version=0`）。
     *
     * **必须不带 version 或传 0**：传服务端当前版本会回 `10007 not modified`（实测），
     * 我们没有本地版本号，永远按全量取。
     */
    fun friendRequests(): List<FriendRequestInfo> =
        get<FriendRequestListResult>("/friends/request_list?version=0").data.orEmpty()

    /** 全量好友列表（`GET /friends?version=0`），个人主页用它判定「是不是好友」 */
    fun friends(): List<FriendInfo> =
        get<FriendListResult>("/friends?version=0").data.orEmpty()

    /**
     * 发好友申请（`POST /friends/invite`）。
     * body 是 **JSON**（官方 `gson.toJson(map)`），不是表单；[content] 是验证语，允许空串。
     * 已是好友 / 加自己 服务端回 `10003`，由上层翻成人话。
     */
    fun inviteFriend(userId: String, content: String): Any? =
        post<Any?>(
            "/friends/invite",
            ApiClient.gson.toJson(mapOf("id" to userId, "content" to content))
        )

    /**
     * 同意申请（`POST /friends/accept/{requestId}`，**空 body**）。
     * 服务端对不存在/已处理的 requestId 回 `10401 request not exist`；
     * 超时等业务错误只认 msg，**不要按数值分支**（错误码常量的具体数值没拿到）。
     */
    fun acceptFriend(requestId: String): Any? = post<Any?>("/friends/accept/$requestId", "")

    /** 删除好友（`DELETE /friends/{uid}`，不存在时回 `10402 friend not found`） */
    fun deleteFriend(userId: String): Any? = delete<Any?>("/friends/$userId")

    /**
     * 删除一条好友申请记录（`DELETE /friends/request_list/{requestId}`）。
     * 端点出自官方 `FriendTask.FRIEND_REQUEST_DELETE`（`FriendTask.deleteFriendRequestFromServer`），
     * 官方在 `deleteFriendRequestByUid` 里「本地表删行 + 服务端删记录」两步一起做 ——
     * 我们没有本地表，所以这一步就是全部。
     *
     * 只删申请记录本身：**不影响已成立的好友关系**（那是 `DELETE /friends/{uid}` 的事）。
     * requestId 不存在时按业务错误走 msg，不猜错误码数值。
     */
    fun deleteFriendRequest(requestId: String): Any? =
        delete<Any?>("/friends/request_list/$requestId")

    /**
     * 把申请列表全部置为已读（`PUT /friends/clear_unread`）。
     * 实测：必须是 PUT，body 用 JSON `{}`（表单 Content-Type 会回 `10003`，GET 回 `10010`）。
     */
    fun clearFriendUnread(): Any? = put<Any?>("/friends/clear_unread", "{}")
}
