package com.lanhang.lite.ui

import android.content.Context
import android.content.res.ColorStateList
import android.graphics.drawable.GradientDrawable
import android.util.AttributeSet
import android.widget.FrameLayout
import android.widget.ImageView
import coil.load
import coil.request.Disposable
import coil.transform.CircleCropTransformation
import com.google.android.material.color.MaterialColors
import com.lanhang.lite.R
import com.lanhang.lite.schedule.AppContext
import com.lanhang.lite.settings.Diagnostics

/**
 * 圆形头像：优先显示本人照片；**无地址或加载失败时显示主题色中性人形剪影占位**，
 * 避免空白头像让人分不清「未加载」与「对方隐藏/未设置头像」。
 *
 * 注意：仍然**不用**「姓名首字母彩色圆」或刺眼的白/灰实心圆，占位底色与图标着色
 * 全部走 M3 语义色，深色主题自动适配。
 *
 * 用法：
 * ```
 * binding.ivAvatar.bind(name = staff?.name, url = staff?.bestPortrait, altUrl = staff?.altPortrait)
 * ```
 * 地址一律取 `StaffBrief.bestPortrait`（大图优先、缩略图兜底），不要自己拼 `portrait_url`；
 * 主地址失败才试备用尺寸，两个都失败就退回中性人形占位。
 */
class AvatarView @JvmOverloads constructor(
    context: Context,
    attrs: AttributeSet? = null,
    defStyleAttr: Int = 0,
) : FrameLayout(context, attrs, defStyleAttr) {

    /**
     * 照片位**必须常驻 VISIBLE**：`GONE` 的子 View 不参与 measure/layout，宽高是 0，
     * coil 的 ViewSizeResolver 会一直等尺寸 → 请求挂着，既不成功也不报错，
     * 头像就永远是空白（2026-10-26 实测：diagnostics.log 一条失败都没有但全都不显示）。
     */
    private val photo = ImageView(context).apply {
        scaleType = ImageView.ScaleType.CENTER_CROP
    }

    /** 每次 bind 自增；异步回调里对比，防止列表复用后把上一个用户的图贴到这一行 */
    private var generation = 0

    /**
     * 进行中的加载请求。
     *
     * 切到图标占位时必须 `dispose()`：coil 在成功回调里**自己**会把 drawable 贴上，
     * 不看我们的 generation —— 不取消的话，上一张（或上一次加载的）图会在几百毫秒后
     * 盖住刚画好的图标，表现为「占位图标闪一下就没了」。
     */
    private var request: Disposable? = null

    init {
        addView(photo, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))
    }

    /**
     * @param name   只用于诊断日志（取不到时方便定位是哪一行），不参与显示
     * @param url    主头像地址
     * @param altUrl 备用地址（一般传另一档尺寸），主地址失败才会用到
     */
    fun bind(name: String?, url: String?, altUrl: String? = null) {
        val token = ++generation
        request?.dispose()
        // 先清空：换人或换地址时不能留着上一张图（也把占位图标那套背景/着色清掉）
        photo.setImageDrawable(null)
        resetPhotoStyle()
        val primary = url?.takeIf { it.isNotBlank() }
        val alt = altUrl?.takeIf { it.isNotBlank() && it != primary }
        if (primary == null) {
            if (alt != null) {
                loadPhoto(alt, null, token) {
                    recordProblem("无头像地址 name=${name.orEmpty()}", null)
                    showPersonPlaceholder(token)
                }
            } else {
                recordProblem("无头像地址 name=${name.orEmpty()}", null)
                showPersonPlaceholder(token)
            }
            return
        }
        loadPhoto(primary, alt, token) {
            showPersonPlaceholder(token)
        }
    }

    /**
     * 群头像：有 `portrait_url` 就显示照片；**没有地址或加载失败时画群图标**。
     *
     * 为什么群和单人分两套图标：双人剪影能立刻把「群聊」和「单聊」区分开；
     * 而且我们这边的群名常是「240853H」这种编号，取首字显示出来只是一串数字。
     *
     * 学校的群大多没设 `portrait_url`（官方客户端是用成员头像拼合图，见反编译
     * `GroupTask.GROUP_PORTRAIT_COMPOSITE_MAX_NUMBER = 9`），所以这条路是常态而不是兜底。
     */
    fun bindGroup(name: String?, url: String?, altUrl: String? = null) {
        val token = ++generation
        request?.dispose()
        photo.setImageDrawable(null)
        val primary = url?.takeIf { it.isNotBlank() }
        if (primary == null) {
            showGroupPlaceholder(token)
            return
        }
        resetPhotoStyle()
        loadPhoto(primary, altUrl, token) { showGroupPlaceholder(token) }
    }

    /** 个人默认占位：低对比中性圆形底 + 居中人形剪影（深色模式自动反色） */
    private fun showPersonPlaceholder(token: Int) {
        showIconPlaceholder(
            token = token,
            iconRes = R.drawable.ic_person,
            bgAttr = com.google.android.material.R.attr.colorSurfaceContainerHighest,
            fgAttr = com.google.android.material.R.attr.colorOnSurfaceVariant,
        )
    }

    /** 群图标占位：圆形浅色底 + 居中双人剪影（颜色全部走主题，深色模式自动反色） */
    private fun showGroupPlaceholder(token: Int) {
        showIconPlaceholder(
            token = token,
            iconRes = R.drawable.ic_group,
            bgAttr = com.google.android.material.R.attr.colorSecondaryContainer,
            fgAttr = com.google.android.material.R.attr.colorOnSecondaryContainer,
        )
    }

    private fun showIconPlaceholder(token: Int, iconRes: Int, bgAttr: Int, fgAttr: Int) {
        if (token != generation) return
        photo.scaleType = ImageView.ScaleType.CENTER_INSIDE
        photo.imageTintList = ColorStateList.valueOf(MaterialColors.getColor(this, fgAttr))
        photo.background = GradientDrawable().apply {
            shape = GradientDrawable.OVAL
            setColor(MaterialColors.getColor(this@AvatarView, bgAttr))
        }
        photo.setImageResource(iconRes)
        // 图标四周留白 = 边长的 26%（在圆形底里视觉刚好，太大像缩略图、太小顶边）
        val applyPad = {
            if (token == generation) {
                val side = minOf(photo.width, photo.height)
                if (side > 0) {
                    val pad = (side * 0.26f).toInt()
                    photo.setPadding(pad, pad, pad, pad)
                }
            }
        }
        if (photo.width > 0 && photo.height > 0) {
            applyPad()
        } else {
            post { applyPad() }
        }
    }

    /** 回到「纯照片」状态（照片是 CENTER_CROP、无底色、无着色、无内边距） */
    private fun resetPhotoStyle() {
        photo.scaleType = ImageView.ScaleType.CENTER_CROP
        photo.imageTintList = null
        photo.background = null
        photo.setPadding(0, 0, 0, 0)
    }

    private fun loadPhoto(url: String, alt: String?, token: Int, onExhausted: (() -> Unit)? = null) {
        request?.dispose()
        request = photo.load(url) {
            crossfade(true)
            transformations(CircleCropTransformation())
            listener(
                onError = { _, result ->
                    if (token != generation) return@listener
                    photo.setImageDrawable(null)
                    // 主地址挂了就试备用尺寸；都挂了就记录并落回默认占位
                    if (alt != null) {
                        loadPhoto(alt, null, token, onExhausted)
                    } else {
                        recordProblem(url, result.throwable)
                        onExhausted?.invoke()
                    }
                },
            )
        }
    }

    /**
     * 取不到时记一条诊断（每次启动最多 [MAX_DIAGNOSTICS] 条），用来区分
     * 「没有地址」「网络到不了」「解码失败」——以前这里静默失败，查不出原因。
     */
    private fun recordProblem(detail: String, error: Throwable?) {
        if (recorded.incrementAndGet() > MAX_DIAGNOSTICS) return
        runCatching {
            Diagnostics.record(
                AppContext.instance,
                "Avatar",
                error ?: IllegalStateException(detail.take(160)),
            )
        }
    }

    private companion object {
        /** 诊断日志里每次启动最多记几条头像问题，避免被列表刷满 */
        const val MAX_DIAGNOSTICS = 3

        val recorded = java.util.concurrent.atomic.AtomicInteger(0)
    }
}
