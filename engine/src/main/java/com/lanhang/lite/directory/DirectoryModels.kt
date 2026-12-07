package com.lanhang.lite.directory

import com.google.gson.annotations.SerializedName

/**
 * 「成员录」数据模型。
 *
 * 接口来自官方客户端 `cn.rongcloud.rce.lib.OrganizationTask` / `FriendTask`（主 API `/api`）：
 * - `GET /departments/tree` → 整棵组织树（1500+ 节点一次性下发，`parent_id` 为空的是根）
 * - `GET /departments/{id}/branches?offset=&limit=` → 某部门的子部门 + 成员（`type` 1 = 部门，其余 = 人员）
 * - `POST /staffs/search` → 按姓名 / 学号 / 工号找人
 * - `POST /user/search/mobile` → 按手机号找人
 *
 * 字段名是服务端下划线命名，[SerializedName] 映射成驼峰，与工作圈那套模型保持一致。
 * 本包整体在 proguard-rules.pro 里 `-keep`（Gson 反射解析）。
 */

/** 组织树节点（`GET /departments/tree` 的 data[] 元素） */
data class Department(
    val id: String = "",
    @SerializedName("parent_id") val parentId: String = "",
    val name: String = "",
    @SerializedName("full_name") val fullName: String = "",
    @SerializedName("member_count") val memberCount: Int = 0,
    @SerializedName("manager_id") val managerId: String = "",
)

/** `GET /departments/tree` 的 result */
data class DepartmentTree(
    @SerializedName("total_count") val totalCount: Int = 0,
    val data: List<Department> = emptyList(),
)

/**
 * 部门下的一个条目：子部门（`type == 1`）或成员。
 *
 * 成员条目**没有学号**（branches 只给姓名 / 身份 / 手机号），学号由上层用
 * `POST /staffs/batch` 补（见 DirectoryActivity 补号逻辑）。
 */
data class OrgEntry(
    val id: String = "",
    @SerializedName("parent_id") val parentId: String = "",
    val type: Int = 0,
    val name: String = "",
    @SerializedName("portrait_url") val portraitUrl: String = "",
    val mobile: String = "",
    @SerializedName("duty_name") val dutyName: String = "",
    @SerializedName("member_count") val memberCount: Int = 0,
    val order: Int = 0,
) {
    val isDepartment: Boolean get() = type == 1
}

/** `GET /departments/{id}/branches`（或根层 `/departments/root`）的 result */
data class DepartmentBranches(
    @SerializedName("total_count") val totalCount: Int = 0,
    val count: Int = 0,
    val offset: Int = 0,
    val limit: Int = 0,
    val data: List<OrgEntry> = emptyList(),
)

/**
 * 搜索命中的一个人（`POST /staffs/search` / `POST /user/search/mobile`）。
 *
 * 官方 `FriendTask.searchFriendsWithStaffNo`：入参 `{"keywords":[...],"with_orgs":"0","type":1}`，
 * 服务端按**学号 / 工号**匹配，实测（参考项目 2026-10-27）按姓名也能命中同一个人。
 * `mobile` 只有 `/user/search/mobile` 会回；`email` 来自 `/staffs/search`。
 */
data class StaffSearchHit(
    val id: String = "",
    val name: String = "",
    @SerializedName("portrait_url") val portraitUrl: String = "",
    @SerializedName("staff_no") val staffNo: String = "",
    val email: String = "",
    @SerializedName("user_type") val userType: Int = 0,
    @SerializedName("duty_name") val dutyName: String = "",
    val mobile: String = "",
) {
    /**
     * 去掉 `@stu.nchu.edu.cn` 这类后缀的学号 / 工号。
     *
     * ⚠️ `staff_no` 可能是**完整邮箱**（`<学号>@stu.nchu.edu.cn`），一律走这里取号，
     * 不要直接用 `staff_no`（红线见 AGENTS.md 工作圈段）。
     */
    val studentNo: String?
        get() = staffNo.substringBefore('@').takeIf { it.isNotBlank() }
}
