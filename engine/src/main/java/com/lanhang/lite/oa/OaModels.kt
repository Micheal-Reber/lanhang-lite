package com.lanhang.lite.oa

import com.google.gson.annotations.SerializedName

/**
 * 网上办事大厅（工作台）的接口模型。
 *
 * 字段名对齐服务端下划线风格；契约来自工作台 H5 源码，
 * 见 `docs/oa-hall-and-campus-network-research.md` §2.3。
 */
data class OaApp(
    val id: String? = null,
    val name: String? = null,
    val description: String? = null,
    /** 移动端落地页；为空时官方会跳到该应用的公众号会话（我们没有 IM，直接提示） */
    @SerializedName("home_page_url") val homePageUrl: String? = null,
    @SerializedName("pc_home_page_url") val pcHomePageUrl: String? = null,
    @SerializedName("logo_url") val logoUrl: String? = null,
    val state: Int? = null,
    val type: Int? = null,
    @SerializedName(value = "order_num", alternate = ["orderNum"]) val orderNum: Int? = null,
)

/** `POST /apps/all` 的 result */
data class OaAppsAll(
    /** 基础应用 */
    val type1: OaTypeBucket? = null,
    /** 其他应用（可能是无分类的平铺列表，也可能按 types 分组） */
    val type2: OaType2Bucket? = null,
)

data class OaTypeBucket(val apps: List<OaApp>? = null)

data class OaType2Bucket(
    val apps: List<OaApp>? = null,
    val types: List<OaTypeGroup>? = null,
)

data class OaTypeGroup(
    val id: String? = null,
    @SerializedName(value = "type_name", alternate = ["typeName"]) val typeName: String? = null,
    @SerializedName(value = "order_num", alternate = ["orderNum"]) val orderNum: Int? = null,
    val apps: List<OaApp>? = null,
)

/** `GET /apps/favorites` 的 result：只回 appId 列表，详情要自己拼 */
data class OaFavorites(val apps: List<String>? = null)

/**
 * 宫格里的一行：分组标题占满整行，应用占一格。
 * 用一个扁平列表 + SpanSizeLookup 实现，比 ConcatAdapter 更好算跨列。
 */
sealed interface OaRow {
    data class Header(val title: String) : OaRow
    data class App(val app: OaApp) : OaRow
}

/** 搜索匹配：名称 + 说明（官方 `OASearchActivity` 也是这两个字段） */
fun OaApp.matches(query: String): Boolean {
    if (query.isBlank()) return true
    val q = query.trim()
    return name?.contains(q, ignoreCase = true) == true ||
        description?.contains(q, ignoreCase = true) == true
}
