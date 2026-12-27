package com.lanhang.lite.moments

import android.annotation.SuppressLint
import android.content.ClipData
import android.content.ClipboardManager
import android.graphics.Color
import android.os.Handler
import android.os.Looper
import android.text.SpannableStringBuilder
import android.text.Spanned
import android.text.TextUtils
import android.text.TextPaint
import android.text.method.LinkMovementMethod
import android.text.style.ClickableSpan
import android.text.style.ForegroundColorSpan
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.TextView
import androidx.recyclerview.widget.GridLayoutManager
import androidx.recyclerview.widget.RecyclerView
import coil.load
import com.google.android.material.color.MaterialColors
import com.google.android.material.R as MaterialR
import com.google.gson.JsonParser
import com.lanhang.lite.R
import com.lanhang.lite.core.toast
import com.lanhang.lite.session.Session
import com.lanhang.lite.ui.AvatarView
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.concurrent.CopyOnWriteArrayList

/** 一条动态的可变视图模型（点赞/评论本地翻转） */
class MomentItem(val feed: MomentFeed) {
    val content: FeedContent by lazy {
        val raw = feed.content
        if (raw.isNullOrBlank()) FeedContent() else try {
            JsonParser.parseString(raw).asJsonObject.let {
                FeedContent(
                    text = it.get("text")?.takeIf { e -> !e.isJsonNull }?.asString,
                    media = it.get("media")?.takeIf { e -> !e.isJsonNull }?.asJsonArray?.mapNotNull { e ->
                        try {
                            com.lanhang.lite.net.ApiClient.gson.fromJson(e, MediaItem::class.java)
                        } catch (_: Exception) {
                            null
                        }
                    }
                )
            }
        } catch (_: Exception) {
            FeedContent()
        }
    }
    val likes = CopyOnWriteArrayList<LikeEntry>(feed.likes ?: emptyList())
    val comments = CopyOnWriteArrayList<CommentEntry>(feed.comments ?: emptyList())
    var likeCount: Int = maxOf(feed.likeCount ?: 0, likes.size)

    val likedByMe: Boolean get() = likes.any { it.user_id == Session.userId }
}

class MomentAdapter(
    private val onLike: (MomentItem) -> Unit,
    private val onComment: (MomentItem) -> Unit,
    private val onImage: (List<String>, Int) -> Unit,
    private val onReply: (MomentItem, String) -> Unit,
    /**
     * 长按评论。第二个参数是**被长按的那一条**，`null` = 长按落在评论区的空白/内边距上。
     *
     * 2026-11-19 之前这里只传动态本身，于是「长按别人的评论」也只能走删除流程，
     * 结果永远弹「没有可删除的评论」—— 别人的评论占绝大多数，这个手势等于死路。
     * 现在宿主拿到具体评论后可以分派：自己的删、别人的复制。
     */
    private val onCommentLongPress: (MomentItem, CommentEntry?) -> Unit,
    /** 点头像 / 昵称进个人主页；为 null 时不注册点击（比如不想跳转的场景） */
    private val onUser: ((String) -> Unit)? = null,
    /** 整行点击（搜索页点结果进详情）；null = 不注册，行为与工作圈列表一致 */
    private val onRowClick: ((MomentItem) -> Unit)? = null,
    /**
     * 删除自己发布的动态（二次确认、调接口、摘列表都由宿主处理）。
     * 为 null 时动态行不显示「删除」，长按也不触发；非本人的动态一律不显示。
     */
    private val onDelete: ((MomentItem) -> Unit)? = null,
    private val commentsPreviewLimit: Int = Int.MAX_VALUE,
    private val onViewAllComments: ((MomentItem) -> Unit)? = null,
    private val collapseLongText: Boolean = true
) : RecyclerView.Adapter<MomentAdapter.VH>() {

    val items = mutableListOf<MomentItem>()

    /**
     * 整行点击改成「延迟执行」，给双击回顶让路。
     *
     * 手势层拿到双击时，第一次抬手早已触发过单击 —— 双击回顶就变成了「先打开详情页」。
     * 所以单击先挂 320ms（要长过 GestureDetector 的 300ms 双击窗口），
     * 真双击时由 [cancelPendingRowClick] 撤掉；只有单击才真的会执行。
     *
     * 没有整行点击的页面（工作圈主列表）完全不受影响。
     */
    private val rowClickHandler = Handler(Looper.getMainLooper())
    private var pendingRowClick: Runnable? = null

    /** 双击回顶会调用它，撤掉还没触发的那次单击 */
    fun cancelPendingRowClick() {
        pendingRowClick?.let { rowClickHandler.removeCallbacks(it) }
        pendingRowClick = null
    }

    /** 搜索命中的关键词：正文里命中的片段铺底色。空 = 不高亮 */
    var highlightWords: List<String> = emptyList()
        @SuppressLint("NotifyDataSetChanged")
        set(value) {
            field = value
            notifyDataSetChanged()
        }

    /**
     * 条目标记文案：返回 null / 空串就不显示这枚灰标。
     *
     * 两个调用方各有各的说法：搜索页写「已被过滤规则命中」（解释为什么列表里看不到它），
     * 「查看过滤消息」页写命中的具体规则（命中「广告推广」/ 自定义词），方便用户判断是不是误伤。
     * 工作圈列表与详情页传 null —— 那边过滤规则已经生效，不需要额外标注。
     */
    var filterTagText: ((MomentItem) -> CharSequence?)? = null

    @SuppressLint("NotifyDataSetChanged")
    fun submit(list: List<MomentItem>) {
        items.clear()
        items.addAll(list)
        notifyDataSetChanged()
    }

    @SuppressLint("NotifyDataSetChanged")
    fun clear() {
        items.clear()
        notifyDataSetChanged()
    }

    fun append(list: List<MomentItem>) {
        val start = items.size
        items.addAll(list)
        notifyItemRangeInserted(start, list.size)
    }

    fun indexOf(feedId: String?): Int = items.indexOfFirst { it.feed.feed_id == feedId }

    /**
     * 删除成功后从列表里摘掉一条（宿主已经调完接口）。
     *
     * @return true = 命中并已 `notifyItemRemoved`；false = 这条不在当前列表里
     * （比如分页/过滤把它分在另一份列表），宿主可据此决定是否还要处理。
     */
    fun remove(feedId: String): Boolean {
        val index = indexOf(feedId)
        if (index < 0) return false
        items.removeAt(index)
        notifyItemRemoved(index)
        return true
    }

    override fun onCreateViewHolder(parent: ViewGroup, viewType: Int): VH {
        val view = LayoutInflater.from(parent.context).inflate(R.layout.item_moment, parent, false)
        return VH(view)
    }

    override fun getItemCount(): Int = items.size

    override fun onBindViewHolder(holder: VH, position: Int) {
        holder.bind(items[position])
    }

    override fun onBindViewHolder(holder: VH, position: Int, payloads: List<Any>) {
        if (payloads.contains(PAYLOAD_AVATAR)) {
            holder.bindAvatarOnly(items[position])
        } else {
            super.onBindViewHolder(holder, position, payloads)
        }
    }

    /** 头像缓存更新后只局部重刷这些作者的头像，不动九宫格、点赞动画与展开状态 */
    fun refreshAvatars(userIds: Set<String>) {
        if (userIds.isEmpty()) return
        items.forEachIndexed { index, item ->
            if (item.feed.user_id in userIds) {
                notifyItemChanged(index, PAYLOAD_AVATAR)
            }
        }
    }

    override fun onViewRecycled(holder: VH) {
        super.onViewRecycled(holder)
        // 滚走的行不该再在后台把详情页打开
        cancelPendingRowClick()
    }

    inner class VH(itemView: View) : RecyclerView.ViewHolder(itemView) {
        private val ivAvatar: AvatarView = itemView.findViewById(R.id.ivAvatar)
        private val tvName: TextView = itemView.findViewById(R.id.tvName)
        private val tvSub: TextView = itemView.findViewById(R.id.tvSub)
        private val tvTime: TextView = itemView.findViewById(R.id.tvTime)
        private val tvText: TextView = itemView.findViewById(R.id.tvText)
        private val tvTextExpand: TextView = itemView.findViewById(R.id.tvTextExpand)
        private val tvFilterTag: TextView = itemView.findViewById(R.id.tvFilterTag)
        private val rvImages: RecyclerView = itemView.findViewById(R.id.rvImages)
        private val ivLikesSummary: ImageView = itemView.findViewById(R.id.ivLikesSummary)
        private val ivCommentsSummary: ImageView = itemView.findViewById(R.id.ivCommentsSummary)
        private val tvLikes: TextView = itemView.findViewById(R.id.tvLikes)
        private val llComments: LinearLayout = itemView.findViewById(R.id.llComments)
        private val llInteract: View = itemView.findViewById(R.id.llInteract)
        private val likesRow: View = itemView.findViewById(R.id.likesRow)
        private val dividerMid: View = itemView.findViewById(R.id.dividerMid)
        private val commentsRow: View = itemView.findViewById(R.id.commentsRow)
        private val tvViewAllComments: TextView = itemView.findViewById(R.id.tvViewAllComments)
        private val llLike: LinearLayout = itemView.findViewById(R.id.llLike)
        private val llComment: LinearLayout = itemView.findViewById(R.id.llComment)
        private val ivLike: ImageView = itemView.findViewById(R.id.ivLike)
        private val tvLike: TextView = itemView.findViewById(R.id.tvLike)
        private val tvComment: TextView = itemView.findViewById(R.id.tvComment)
        private val tvDelete: TextView = itemView.findViewById(R.id.tvDelete)

        fun bindAvatarOnly(item: MomentItem) {
            val user = UserInfoCache.get(item.feed.user_id)
            val label = user?.name?.takeIf { it.isNotBlank() } ?: itemView.context.getString(R.string.moments_anonymous)
            ivAvatar.bind(label, user?.bestPortrait, user?.altPortrait)
        }

        fun bind(item: MomentItem) {
            val ctx = itemView.context
            ivLike.animate().cancel()
            ivLike.scaleX = 1f
            ivLike.scaleY = 1f
            val isMine = item.feed.user_id == Session.userId
            val user = UserInfoCache.get(item.feed.user_id)
            val name = user?.name?.takeIf { it.isNotBlank() }
            val label = name ?: ctx.getString(R.string.moments_anonymous)
            tvName.text = label
            val department = user?.depart_name?.trim()?.takeIf { it.isNotEmpty() }
            val duty = user?.duty_name?.trim()?.takeIf { it.isNotEmpty() && it.any { ch -> !ch.isDigit() } }
            val sub = listOfNotNull(department, duty).distinct().joinToString(" · ")
            tvSub.text = sub
            tvSub.visibility = if (sub.isEmpty()) View.GONE else View.VISIBLE

            // 无地址或加载失败时显示中性人形占位（AvatarView 内部处理）。
            // 地址走 bestPortrait（大图优先），主地址失败时 AvatarView 会自动试 altPortrait
            ivAvatar.bind(label, user?.bestPortrait, user?.altPortrait)
            tvTime.text = item.feed.create_dt?.let(::formatMomentTime).orEmpty()

            val text = item.content.text.orEmpty()
            // 搜索页高亮：命中的片段铺一层 accent 底色，文字颜色不动（深色模式也读得清）
            tvText.text = if (highlightWords.isEmpty() || text.isEmpty()) {
                text
            } else {
                MomentTextMatcher.highlight(text, highlightWords, accentColor())
            }
            tvText.visibility = if (text.isBlank()) View.GONE else View.VISIBLE
            tvText.maxLines = if (collapseLongText) COLLAPSED_TEXT_LINES else Int.MAX_VALUE
            tvText.ellipsize = if (collapseLongText) TextUtils.TruncateAt.END else null
            tvTextExpand.visibility = View.GONE
            tvTextExpand.setOnClickListener(null)
            if (!text.isBlank() && collapseLongText) {
                val boundText = tvText.text
                tvText.post {
                    // Check the actual rendered line, so font scale and device width are respected.
                    val isTruncated = tvText.layout?.let { layout ->
                        layout.lineCount >= COLLAPSED_TEXT_LINES &&
                            layout.getEllipsisCount(layout.lineCount - 1) > 0
                    } == true
                    if (tvText.text == boundText) {
                        tvTextExpand.visibility = if (isTruncated) View.VISIBLE else View.GONE
                        tvTextExpand.text = ctx.getString(R.string.moments_expand_text)
                        tvTextExpand.setOnClickListener {
                            val expanded = tvText.maxLines != Int.MAX_VALUE
                            tvText.maxLines = if (expanded) Int.MAX_VALUE else COLLAPSED_TEXT_LINES
                            tvText.ellipsize = if (expanded) null else TextUtils.TruncateAt.END
                            tvTextExpand.text = ctx.getString(
                                if (expanded) R.string.moments_expand_text else R.string.moments_collapse_text
                            )
                        }
                    }
                }
            }
            tvText.setOnLongClickListener(
                if (text.isBlank()) null else View.OnLongClickListener {
                    val clipboard = ctx.getSystemService(ClipboardManager::class.java)
                    clipboard?.setPrimaryClip(ClipData.newPlainText("moment", text))
                    ctx.toast(R.string.moments_copied)
                    true
                }
            )

            val filterTag = filterTagText?.invoke(item)
            tvFilterTag.visibility =
                if (filterTag.isNullOrEmpty()) View.GONE else View.VISIBLE
            if (!filterTag.isNullOrEmpty()) tvFilterTag.text = filterTag

            bindImages(item.content.media)

            // 被屏蔽的人不该在点赞行和评论区冒出来：只藏他发的动态等于半遮半掩
            val blocked = BlockedUserStore.ids()
            val visibleLikes = if (blocked.isEmpty()) {
                item.likes
            } else {
                item.likes.filterNot { it.user_id?.let(blocked::contains) == true }
            }
            val visibleComments = if (blocked.isEmpty()) {
                item.comments
            } else {
                item.comments.filterNot { it.user_id?.let(blocked::contains) == true }
            }

            val hasLikes = visibleLikes.isNotEmpty()
            val hasComments = visibleComments.isNotEmpty()
            llInteract.visibility = if (hasLikes || hasComments) View.VISIBLE else View.GONE
            val hiddenLikeCount = item.likes.size - visibleLikes.size
            val visibleLikeCount = (item.likeCount - hiddenLikeCount).coerceAtLeast(0)

            if (hasLikes) {
                tvLikes.text = buildLikesLine(visibleLikes, linkColor())
                tvLikes.movementMethod = LinkMovementMethod.getInstance()
                tvLikes.highlightColor = Color.TRANSPARENT
                likesRow.visibility = View.VISIBLE
            } else {
                likesRow.visibility = View.GONE
            }

            if (hasComments) {
                commentsRow.visibility = View.VISIBLE
                val previewLimit = if (onViewAllComments == null) {
                    Int.MAX_VALUE
                } else {
                    commentsPreviewLimit.coerceAtLeast(0)
                }
                val preview = visibleComments.take(previewLimit)
                bindComments(item, preview)
                val canViewAll = preview.size < visibleComments.size
                tvViewAllComments.visibility = if (canViewAll) View.VISIBLE else View.GONE
                tvViewAllComments.setOnClickListener(
                    if (canViewAll) {
                        View.OnClickListener { onViewAllComments?.invoke(item) }
                    } else {
                        null
                    }
                )
                commentsRow.setOnLongClickListener {
                    // 整块评论区的空白处：没有具体评论，交给宿主决定（通常是列出我的评论）
                    onCommentLongPress(item, null)
                    true
                }
            } else {
                commentsRow.visibility = View.GONE
                llComments.removeAllViews()
                tvViewAllComments.setOnClickListener(null)
            }
            dividerMid.visibility =
                if (hasLikes && hasComments) View.VISIBLE else View.GONE
            ivLikesSummary.setOnClickListener { onLike(item) }
            ivCommentsSummary.setOnClickListener { onComment(item) }

            // 点赞明细受 like_size 限制，数量使用服务端返回的总数。
            tvLike.text = if (item.likedByMe) {
                ctx.getString(R.string.moments_liked, visibleLikeCount)
            } else {
                ctx.getString(R.string.moments_like, visibleLikeCount)
            }
            ivLike.setImageResource(if (item.likedByMe) R.drawable.ic_favorite else R.drawable.ic_favorite_outline)
            val tintRes = if (item.likedByMe) R.color.like_red else R.color.icon_muted
            ivLike.imageTintList = androidx.core.content.ContextCompat.getColorStateList(itemView.context, tintRes)
            tvComment.text = ctx.getString(R.string.moments_comment_count, visibleComments.size)

            llLike.setOnClickListener {
                ivLike.animate().cancel()
                ivLike.scaleX = 1f
                ivLike.scaleY = 1f
                ivLike.animate().scaleX(1.18f).scaleY(1.18f).setDuration(110)
                    .withEndAction {
                        ivLike.animate().scaleX(1f).scaleY(1f).setDuration(130).start()
                    }.start()
                onLike(item)
            }
            llComment.setOnClickListener { onComment(item) }

            // 删除自己的动态：右下角文字键 + 长按动态行，两条入口都交给宿主的二次确认。
            // 复用时必须显式清掉监听，否则滚到别人的帖子会继承上一条的删除行为。
            val canDelete = onDelete != null && isMine
            tvDelete.visibility = if (canDelete) View.VISIBLE else View.GONE
            tvDelete.setOnClickListener(
                if (canDelete) View.OnClickListener { onDelete.invoke(item) } else null
            )
            itemView.setOnLongClickListener(
                if (canDelete) View.OnLongClickListener {
                    onDelete.invoke(item)
                    true
                } else null
            )

            // 头像 / 昵称进个人主页（与官方 BaseFeedViewHolder 一致：只这两个视图可点，
            // tvSub 不注册，避免整行变成可点导致误触）。复用时必须显式清掉旧监听。
            val userId = item.feed.user_id
            if (onUser != null && !userId.isNullOrBlank()) {
                ivAvatar.setOnClickListener { onUser.invoke(userId) }
                tvName.setOnClickListener { onUser.invoke(userId) }
            } else {
                ivAvatar.setOnClickListener(null)
                tvName.setOnClickListener(null)
            }

            // 整行点击只在调用方要求时注册（搜索页）；复用时同样要清掉。
            // 点击延迟 320ms 执行：给双击回顶留出取消的机会（见 cancelPendingRowClick）
            val rowClick = onRowClick
            if (rowClick != null) {
                itemView.setOnClickListener {
                    cancelPendingRowClick()
                    val job = Runnable {
                        pendingRowClick = null
                        rowClick.invoke(item)
                    }
                    pendingRowClick = job
                    rowClickHandler.postDelayed(job, ROW_CLICK_DELAY_MS)
                }
            } else {
                itemView.setOnClickListener(null)
            }
        }

        /** 工作圈互动强调色与课表顶栏、课程状态共用当前主题主色。 */
        private fun accentColor(): Int =
            MaterialColors.getColor(itemView, MaterialR.attr.colorPrimary)

        private fun linkColor(): Int = accentColor()

        private fun buildLikesLine(likes: List<LikeEntry>, link: Int): CharSequence {
            val sb = SpannableStringBuilder()
            likes.forEachIndexed { index, like ->
                if (index > 0) sb.append("，")
                val userId = like.user_id
                val name = UserInfoCache.nameOf(userId) ?: UserInfoCache.fallbackName(itemView.context)
                val start = sb.length
                sb.append(name)
                if (onUser != null && !userId.isNullOrBlank()) {
                    sb.setSpan(
                        NameSpan(userId, link),
                        start,
                        sb.length,
                        Spanned.SPAN_EXCLUSIVE_EXCLUSIVE
                    )
                } else {
                    sb.setSpan(
                        ForegroundColorSpan(link),
                        start,
                        sb.length,
                        Spanned.SPAN_EXCLUSIVE_EXCLUSIVE
                    )
                }
            }
            return sb
        }

        /**
         * 每条评论独占一行：整行（正文 + 行末空白）点击都回复该评论作者。
         * 旧实现把所有评论拼进一个 TextView，只有名字的 ClickableSpan 能点，点正文完全没反应。
         *
         * 删除只走长按（→「我的评论」列表）：行内不再放「删除」键，
         * 否则每条自己的评论都被一个次要操作撑高一截。
         */
        private fun bindComments(item: MomentItem, list: List<CommentEntry>) {
            val ctx = itemView.context
            val link = linkColor()
            // 复用已有行，避免每次 bind 都 inflate
            while (llComments.childCount > list.size) {
                llComments.removeViewAt(llComments.childCount - 1)
            }
            list.forEachIndexed { i, c ->
                val uid = c.user_id ?: return@forEachIndexed
                val row = if (i < llComments.childCount) {
                    llComments.getChildAt(i)
                } else {
                    LayoutInflater.from(ctx)
                        .inflate(R.layout.item_moment_comment, llComments, false)
                        .also { llComments.addView(it) }
                }
                val line = row.findViewById<TextView>(R.id.tvCommentLine)
                line.text = buildCommentLine(c, link)
                // 人名是 ClickableSpan，必须给 movementMethod 才会响应点击。
                // ⚠️ 它同时会把 TextView 变成 clickable（TextView.fixFocusableAndClickableSettings），
                // 于是「点正文回复」「长按打开我的评论」会被文字区域吞掉 —— 这两件事要在 TextView
                // 上也挂一份；行上的监听保留，负责文字以外的内边距区域。
                line.movementMethod = LinkMovementMethod.getInstance()
                line.highlightColor = Color.TRANSPARENT
                line.setOnClickListener { onReply(item, uid) }
                line.setOnLongClickListener {
                    onCommentLongPress(item, c)
                    true
                }

                row.setOnClickListener { onReply(item, uid) }
                // 行本身 clickable 会吞掉触摸流，长按必须挂在行上；长按要带上这一条评论，
                // 宿主才能区分「删自己的」和「复制别人的」
                row.setOnLongClickListener {
                    onCommentLongPress(item, c)
                    true
                }
            }
        }

        /**
         * 「张三：内容」/「张三 回复 李四：内容」，人名染链接色。
         *
         * 人名单独吃点击 → 进个人主页；正文（以及行内边距）仍然是「回复这条评论」。
         * 以前整行共用一个监听，点名字和点正文都变成回复，想看看说话的人是谁没办法
         * （2026-11-02 用户反馈「点人名和点评论全是回复」）。
         */
        private fun buildCommentLine(c: CommentEntry, link: Int): CharSequence {
            val sb = SpannableStringBuilder()
            fun appendName(id: String?) {
                val uid = id ?: return
                val name = UserInfoCache.nameOf(uid) ?: UserInfoCache.fallbackName(itemView.context)
                val st = sb.length
                sb.append(name)
                // onUser 为空的场景（不提供跳转的宿主）退回纯色文本，点击仍然走「回复」，
                // 不会出现「点名字毫无反应」
                if (onUser != null) {
                    sb.setSpan(
                        NameSpan(uid, link), st, sb.length, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE
                    )
                } else {
                    sb.setSpan(
                        ForegroundColorSpan(link), st, sb.length, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE
                    )
                }
            }
            appendName(c.user_id)
            val replyTo = c.reply_to?.takeIf { it.isNotEmpty() && it != c.user_id }
            if (replyTo != null) {
                sb.append(" ")
                sb.append(itemView.context.getString(R.string.moments_reply_inline))
                sb.append(" ")
                appendName(replyTo)
            }
            sb.append(itemView.context.getString(R.string.moments_comment_separator))
            sb.append(c.content.orEmpty())
            return sb
        }

        /**
         * 评论里的人名：点一下进个人主页。
         *
         * 不用默认样式（`ClickableSpan.updateDrawState` 默认会加蓝色下划线），
         * 保持和工作圈其他地方一致的链接色，并去掉下划线。
         */
        private inner class NameSpan(
            private val userId: String,
            private val color: Int,
        ) : ClickableSpan() {
            override fun onClick(widget: View) {
                onUser?.invoke(userId)
            }

            override fun updateDrawState(ds: TextPaint) {
                ds.color = color
                ds.isUnderlineText = false
            }
        }

        private fun bindImages(media: List<MediaItem>?) {
            val list = media?.filter { !it.displayUrl.isNullOrBlank() }.orEmpty()
            if (list.isEmpty()) {
                rvImages.visibility = View.GONE
                return
            }
            rvImages.visibility = View.VISIBLE
            val cell = imageCellSize(itemView)
            val previewUrls = list.map { it.url?.takeIf { u -> u.isNotBlank() } ?: it.displayUrl.orEmpty() }
            rvImages.layoutManager = GridLayoutManager(itemView.context, 3)
            rvImages.adapter = ImageAdapter(list, cell) { index ->
                onImage(previewUrls, index)
            }
        }
    }

    private fun imageCellSize(parent: View): Int {
        val screenW = parent.resources.displayMetrics.widthPixels
        val cardMargin = (24 * parent.resources.displayMetrics.density).toInt()
        val cardPad = (28 * parent.resources.displayMetrics.density).toInt()
        val gap = (6 * parent.resources.displayMetrics.density).toInt()
        return (screenW - cardMargin - cardPad - gap * 2) / 3
    }

    private class ImageAdapter(
        private val items: List<MediaItem>,
        private val cell: Int,
        private val onClick: (Int) -> Unit
    ) : RecyclerView.Adapter<ImageAdapter.IVH>() {
        override fun onCreateViewHolder(parent: ViewGroup, viewType: Int): IVH {
            val iv = ImageView(parent.context)
            iv.scaleType = ImageView.ScaleType.CENTER_CROP
            val lp = RecyclerView.LayoutParams(cell, cell)
            val margin = (3 * parent.resources.displayMetrics.density).toInt()
            lp.setMargins(margin, margin, margin, margin)
            iv.layoutParams = lp
            return IVH(iv)
        }

        override fun getItemCount(): Int = items.size

        override fun onBindViewHolder(holder: IVH, position: Int) {
            val item = items[position]
            holder.iv.load(item.displayUrl) {
                // 图片格子用方形占位；头像是 ui/AvatarView（取不到照片就留空），不用占位图
                placeholder(R.drawable.bg_image_placeholder)
                error(R.drawable.bg_image_placeholder)
            }
            holder.iv.setOnClickListener {
                onClick(position)
            }
        }

        class IVH(val iv: ImageView) : RecyclerView.ViewHolder(iv)
    }

    companion object {
        private const val COLLAPSED_TEXT_LINES = 8
        private val PAYLOAD_AVATAR = Any()

        private fun formatMomentTime(timestamp: Long): String {
            val now = System.currentTimeMillis()
            val delta = now - timestamp
            if (delta in 0 until 60_000) return "刚刚"
            if (delta in 60_000 until 3_600_000) return "${delta / 60_000} 分钟前"
            val date = Date(timestamp)
            val current = java.util.Calendar.getInstance()
            val posted = java.util.Calendar.getInstance().apply { time = date }
            val format = when {
                current.get(java.util.Calendar.YEAR) == posted.get(java.util.Calendar.YEAR) &&
                    current.get(java.util.Calendar.DAY_OF_YEAR) == posted.get(java.util.Calendar.DAY_OF_YEAR) ->
                    SimpleDateFormat("'今天' HH:mm", Locale.getDefault())
                else -> {
                    val yesterday = (current.clone() as java.util.Calendar).apply {
                        add(java.util.Calendar.DAY_OF_YEAR, -1)
                    }
                    when {
                        yesterday.get(java.util.Calendar.YEAR) == posted.get(java.util.Calendar.YEAR) &&
                            yesterday.get(java.util.Calendar.DAY_OF_YEAR) == posted.get(java.util.Calendar.DAY_OF_YEAR) ->
                            SimpleDateFormat("'昨天' HH:mm", Locale.getDefault())
                        current.get(java.util.Calendar.YEAR) == posted.get(java.util.Calendar.YEAR) ->
                            SimpleDateFormat("MM-dd HH:mm", Locale.getDefault())
                        else -> SimpleDateFormat("yyyy-MM-dd HH:mm", Locale.getDefault())
                    }
                }
            }
            return format.format(date)
        }

        /**
         * 整行点击的延迟。必须**长过 GestureDetector 的 300ms 双击窗口**，
         * 否则双击时第一次单击已经执行完，守卫形同虚设。
         */
        private const val ROW_CLICK_DELAY_MS = 320L
    }
}
