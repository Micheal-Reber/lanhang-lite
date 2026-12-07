package com.lanhang.lite.moments

import com.google.gson.annotations.SerializedName

data class AuthResult(val authorization: String? = null)

// GET /timeline?from_feed_id=&size= → {feed_ids:[...]}
data class TimeLineResult(val feed_ids: List<String>? = null)

// POST /feed 成功 → result 里是新建动态的 feed_id
data class FeedIdRepo(
    val feed_id: String? = null,
    val create_dt: Long? = null,
    val update_dt: Long? = null
)

data class MomentFeed(
    val feed_id: String? = null,
    val user_id: String? = null,
    val type: Int? = null,
    val content: String? = null,
    val create_dt: Long? = null,
    val org_ids: List<String>? = null,
    val likes: List<LikeEntry>? = null,
    @SerializedName(
        value = "like_count",
        alternate = ["likes_count", "likeCount", "likesCount", "like_num", "likes_num"]
    )
    val likeCount: Int? = null,
    val comments: List<CommentEntry>? = null
)

// content 字段是 JSON 字符串，需二次解析
data class FeedContent(
    val text: String? = null,
    val media: List<MediaItem>? = null
)

data class MediaItem(
    val type: Int? = null,
    val url: String? = null,
    val thumbnail: String? = null,
    val digest: String? = null
) {
    val displayUrl: String? get() = thumbnail?.takeIf { it.isNotBlank() } ?: url
}

data class LikeEntry(
    val like_id: String? = null,
    val feed_id: String? = null,
    val user_id: String? = null,
    val create_dt: Long? = null
)

data class CommentEntry(
    val comment_id: String? = null,
    val feed_id: String? = null,
    val user_id: String? = null,
    val type: Int? = null,
    val content: String? = null,
    val reply_to: String? = null,
    val create_dt: Long? = null
)

/**
 * 工作圈「消息」里的一条互动记录（`GET /message/history`、`GET /message/unread`）。
 *
 * 两件事和别处不一样，写错就是整屏空白：
 * 1. 服务端 `result` 是**裸数组**（不是 `{data:[...]}`），所以反序列化要用 `Array<T>`；
 * 2. 评论内容的键是 `comment_content`，不是 `content`（2026-10-27 真机实测返回体）。
 *
 * `type`：1 = 评论，2 = 赞（官方 `HistoryMsgType`）；`status` 实测恒为 0，暂不参与判断。
 *
 * `reply_to` 是**被回复者的用户 id**（不是 comment_id）—— 发评论时传的就是它，
 * 所以「别人回复了我的评论」= `type == 1 && reply_to == 我的 userId`。
 *
 * ⚠️ 这批记录里混着**我赞过的别人的动态**上的互动（服务端当成「关注了这条动态」），
 * 是否与我有关由 [MomentMessageFilter] 判定，别直接拿去提醒用户。
 */
data class InteractionMessage(
    val message_id: String? = null,
    val feed_id: String? = null,
    val user_id: String? = null,
    val type: Int? = null,
    val status: Int? = null,
    val comment_content: String? = null,
    val reply_to: String? = null,
    val create_dt: Long? = null
) {
    val isComment: Boolean get() = type == TYPE_COMMENT

    companion object {
        const val TYPE_COMMENT = 1
        const val TYPE_LIKE = 2
    }
}
