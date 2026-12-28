package com.lanhang.lite.im

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Matrix
import android.graphics.Paint
import android.graphics.Rect
import android.graphics.RectF
import android.util.AttributeSet
import android.view.MotionEvent
import android.view.View
import kotlin.math.abs
import kotlin.math.min

/**
 * 私信发图确认页的裁剪视图（纯原生 Canvas，无三方库）。
 *
 * 裁剪框 [cropRect] 直接记录在「当前位图像素坐标系」里：
 * 绘制时经 fitCenter 矩阵映射到屏幕，触摸点再经逆矩阵映射回位图坐标，
 * 因此框选位置与最终 `Bitmap.createBitmap` 出来的区域严格一致。
 */
class ImageCropView @JvmOverloads constructor(
    context: Context,
    attrs: AttributeSet? = null,
) : View(context, attrs) {

    private enum class Handle { NONE, MOVE, TL, TR, BL, BR, L, R, T, B }

    private val dp = resources.displayMetrics.density
    private val padPx = 24 * dp
    private val touchSlopPx = 28 * dp

    private val bitmapPaint = Paint(Paint.ANTI_ALIAS_FLAG or Paint.FILTER_BITMAP_FLAG)
    private val dimPaint = Paint().apply { color = Color.parseColor("#A8000000") }
    private val borderPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeWidth = 1.5f * dp
        color = Color.WHITE
    }
    private val gridPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeWidth = dp
        color = Color.parseColor("#66FFFFFF")
    }
    private val cornerPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeWidth = 3.5f * dp
        strokeCap = Paint.Cap.SQUARE
        color = Color.WHITE
    }
    private val barPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.FILL
        color = Color.WHITE
    }

    private var bitmap: Bitmap? = null
    private val cropRect = RectF()
    private val fitMatrix = Matrix()
    private val dstRect = RectF()

    /** 固定宽高比（宽/高），null 表示自由比例 */
    var aspectRatio: Float? = null
        set(value) {
            field = value
            if (value != null && value > 0f) applyRatioToCurrentRect(value)
            invalidate()
        }

    private var activeHandle: Handle = Handle.NONE
    private var activePointerId: Int = MotionEvent.INVALID_POINTER_ID
    private var lastX = 0f
    private var lastY = 0f

    fun setBitmap(bmp: Bitmap) {
        bitmap = bmp
        cropRect.set(0f, 0f, bmp.width.toFloat(), bmp.height.toFloat())
        activeHandle = Handle.NONE
        aspectRatio = null
        invalidate()
    }

    fun resetCrop() {
        val bmp = bitmap ?: return
        cropRect.set(0f, 0f, bmp.width.toFloat(), bmp.height.toFloat())
        aspectRatio = null
        invalidate()
    }

    /** 当前裁剪框换算到位图像素坐标（整数，已钳制在位图范围内，最小 8×8） */
    fun cropRectInBitmap(): Rect? {
        val bmp = bitmap ?: return null
        val l = cropRect.left.toInt().coerceIn(0, bmp.width - 1)
        val t = cropRect.top.toInt().coerceIn(0, bmp.height - 1)
        val r = cropRect.right.toInt().coerceIn(l + 1, bmp.width)
        val b = cropRect.bottom.toInt().coerceIn(t + 1, bmp.height)
        if (r - l < 8 || b - t < 8) return null
        return Rect(l, t, r, b)
    }

    private fun rebuildMatrix() {
        val bmp = bitmap ?: return
        val availW = width - padPx * 2
        val availH = height - padPx * 2
        if (availW <= 0 || availH <= 0) return
        val scale = min(availW / bmp.width, availH / bmp.height)
        val dx = (width - bmp.width * scale) / 2f
        val dy = (height - bmp.height * scale) / 2f
        fitMatrix.setScale(scale, scale)
        fitMatrix.postTranslate(dx, dy)
        dstRect.set(0f, 0f, bmp.width.toFloat(), bmp.height.toFloat())
        fitMatrix.mapRect(dstRect)
    }

    override fun onDraw(canvas: Canvas) {
        super.onDraw(canvas)
        val bmp = bitmap ?: return
        rebuildMatrix()
        canvas.drawBitmap(bmp, fitMatrix, bitmapPaint)

        val cr = RectF(cropRect)
        fitMatrix.mapRect(cr)
        val bounds = RectF(dstRect)

        // 四周压暗：分四块画矩形，避免 CLEAR 图层掉帧或硬件加速兼容问题
        if (cr.top > bounds.top) canvas.drawRect(bounds.left, bounds.top, bounds.right, cr.top, dimPaint)
        if (cr.bottom < bounds.bottom) canvas.drawRect(bounds.left, cr.bottom, bounds.right, bounds.bottom, dimPaint)
        if (cr.left > bounds.left) canvas.drawRect(bounds.left, cr.top, cr.left, cr.bottom, dimPaint)
        if (cr.right < bounds.right) canvas.drawRect(cr.right, cr.top, bounds.right, cr.bottom, dimPaint)

        // 九宫格参考线
        for (i in 1..2) {
            val x = cr.left + cr.width() * i / 3f
            val y = cr.top + cr.height() * i / 3f
            canvas.drawLine(x, cr.top, x, cr.bottom, gridPaint)
            canvas.drawLine(cr.left, y, cr.right, y, gridPaint)
        }
        canvas.drawRect(cr, borderPaint)

        // 四角加粗直角线
        val len = min(22 * dp, min(cr.width(), cr.height()) / 4f)
        canvas.drawLine(cr.left, cr.top, cr.left + len, cr.top, cornerPaint)
        canvas.drawLine(cr.left, cr.top, cr.left, cr.top + len, cornerPaint)
        canvas.drawLine(cr.right, cr.top, cr.right - len, cr.top, cornerPaint)
        canvas.drawLine(cr.right, cr.top, cr.right, cr.top + len, cornerPaint)
        canvas.drawLine(cr.left, cr.bottom, cr.left + len, cr.bottom, cornerPaint)
        canvas.drawLine(cr.left, cr.bottom, cr.left, cr.bottom - len, cornerPaint)
        canvas.drawLine(cr.right, cr.bottom, cr.right - len, cr.bottom, cornerPaint)
        canvas.drawLine(cr.right, cr.bottom, cr.right, cr.bottom - len, cornerPaint)

        // 四边中点手柄条
        val barHalf = 12 * dp
        val barThick = 2f * dp
        canvas.drawRect((cr.left + cr.right) / 2f - barHalf, cr.top - barThick, (cr.left + cr.right) / 2f + barHalf, cr.top + barThick, barPaint)
        canvas.drawRect((cr.left + cr.right) / 2f - barHalf, cr.bottom - barThick, (cr.left + cr.right) / 2f + barHalf, cr.bottom + barThick, barPaint)
        canvas.drawRect(cr.left - barThick, (cr.top + cr.bottom) / 2f - barHalf, cr.left + barThick, (cr.top + cr.bottom) / 2f + barHalf, barPaint)
        canvas.drawRect(cr.right - barThick, (cr.top + cr.bottom) / 2f - barHalf, cr.right + barThick, (cr.top + cr.bottom) / 2f + barHalf, barPaint)
    }

    private fun hitHandle(vx: Float, vy: Float): Handle {
        val screenCr = RectF(cropRect).apply { fitMatrix.mapRect(this) }
        fun near(x: Float, y: Float) = abs(vx - x) <= touchSlopPx && abs(vy - y) <= touchSlopPx

        if (near(screenCr.left, screenCr.top)) return Handle.TL
        if (near(screenCr.right, screenCr.top)) return Handle.TR
        if (near(screenCr.left, screenCr.bottom)) return Handle.BL
        if (near(screenCr.right, screenCr.bottom)) return Handle.BR

        if (abs(vy - screenCr.top) <= touchSlopPx && vx >= screenCr.left - touchSlopPx && vx <= screenCr.right + touchSlopPx) return Handle.T
        if (abs(vy - screenCr.bottom) <= touchSlopPx && vx >= screenCr.left - touchSlopPx && vx <= screenCr.right + touchSlopPx) return Handle.B
        if (abs(vx - screenCr.left) <= touchSlopPx && vy >= screenCr.top - touchSlopPx && vy <= screenCr.bottom + touchSlopPx) return Handle.L
        if (abs(vx - screenCr.right) <= touchSlopPx && vy >= screenCr.top - touchSlopPx && vy <= screenCr.bottom + touchSlopPx) return Handle.R
        if (screenCr.contains(vx, vy)) return Handle.MOVE
        return Handle.NONE
    }

    override fun onTouchEvent(event: MotionEvent): Boolean {
        // 触摸消费红线：必须始终返回 true，不能调 super.onTouchEvent()
        val bmp = bitmap ?: return true
        rebuildMatrix()
        val mVals = FloatArray(9).also { fitMatrix.getValues(it) }
        val scale = mVals[Matrix.MSCALE_X].takeIf { it > 0f } ?: 1f

        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                performClick()
                activePointerId = event.getPointerId(0)
                activeHandle = hitHandle(event.x, event.y)
                lastX = event.x
                lastY = event.y
            }

            MotionEvent.ACTION_POINTER_DOWN -> {
                // 多指落下时不切换基准点，防止裁剪框跳变
                if (activePointerId == MotionEvent.INVALID_POINTER_ID) {
                    val idx = event.actionIndex
                    activePointerId = event.getPointerId(idx)
                    activeHandle = hitHandle(event.getX(idx), event.getY(idx))
                    lastX = event.getX(idx)
                    lastY = event.getY(idx)
                }
            }

            MotionEvent.ACTION_MOVE -> {
                val idx = event.findPointerIndex(activePointerId)
                if (idx >= 0 && activeHandle != Handle.NONE) {
                    val vx = event.getX(idx)
                    val vy = event.getY(idx)
                    val dxBmp = (vx - lastX) / scale
                    val dyBmp = (vy - lastY) / scale
                    lastX = vx
                    lastY = vy
                    updateCrop(activeHandle, dxBmp, dyBmp, bmp)
                    invalidate()
                }
            }

            MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                activeHandle = Handle.NONE
                activePointerId = MotionEvent.INVALID_POINTER_ID
            }

            MotionEvent.ACTION_POINTER_UP -> {
                val idx = event.actionIndex
                if (event.getPointerId(idx) == activePointerId) {
                    activeHandle = Handle.NONE
                    activePointerId = MotionEvent.INVALID_POINTER_ID
                }
            }
        }
        return true
    }

    override fun performClick(): Boolean = super.performClick()

    /** 切换预设比例时：在当前框内居中内接最大目标比例矩形 */
    private fun applyRatioToCurrentRect(ratio: Float) {
        val bmp = bitmap ?: return
        val cx = cropRect.centerX()
        val cy = cropRect.centerY()
        var w = cropRect.width()
        var h = w / ratio
        if (h > cropRect.height()) {
            h = cropRect.height()
            w = h * ratio
        }
        w = min(w, bmp.width.toFloat())
        h = min(h, bmp.height.toFloat())
        val l = (cx - w / 2f).coerceIn(0f, (bmp.width - w).coerceAtLeast(0f))
        val t = (cy - h / 2f).coerceIn(0f, (bmp.height - h).coerceAtLeast(0f))
        cropRect.set(l, t, l + w, t + h)
    }

    private fun updateCrop(handle: Handle, dx: Float, dy: Float, bmp: Bitmap) {
        val maxW = bmp.width.toFloat()
        val maxH = bmp.height.toFloat()
        val minW = min(48f, maxW)
        val minH = min(48f, maxH)
        val ratio = aspectRatio

        if (handle == Handle.MOVE) {
            val w = cropRect.width()
            val h = cropRect.height()
            val nl = (cropRect.left + dx).coerceIn(0f, maxW - w)
            val nt = (cropRect.top + dy).coerceIn(0f, maxH - h)
            cropRect.set(nl, nt, nl + w, nt + h)
            return
        }

        if (handle == Handle.TL || handle == Handle.TR || handle == Handle.BL || handle == Handle.BR) {
            val isLeft = handle == Handle.TL || handle == Handle.BL
            val isTop = handle == Handle.TL || handle == Handle.TR
            val ax = if (isLeft) cropRect.right else cropRect.left
            val ay = if (isTop) cropRect.bottom else cropRect.top
            val hSign = if (isLeft) -1f else 1f
            val vSign = if (isTop) -1f else 1f

            val nx = (if (isLeft) cropRect.left else cropRect.right) + dx
            val ny = (if (isTop) cropRect.top else cropRect.bottom) + dy
            var newW = (nx - ax) * hSign
            var newH = (ny - ay) * vSign
            val prevW = cropRect.width()
            val prevH = cropRect.height()

            if (ratio != null) {
                // 取本次位移变化更大的那一维作为主驱动，手感更跟手
                val estW = if (abs(newW - prevW) >= abs(newH - prevH)) newW else newH * ratio
                newW = estW
                newH = newW / ratio
            }
            newW = newW.coerceIn(minW, if (hSign > 0) maxW - ax else ax)
            newH = newH.coerceIn(minH, if (vSign > 0) maxH - ay else ay)
            if (ratio != null) {
                newH = newW / ratio
                val availH = if (vSign > 0) maxH - ay else ay
                if (newH > availH) {
                    newH = availH
                    newW = newH * ratio
                }
                if (newH < minH) {
                    newH = minH.coerceAtMost(availH)
                    newW = (newH * ratio).coerceAtMost(if (hSign > 0) maxW - ax else ax)
                }
            }
            val l = if (isLeft) ax - newW else ax
            val r = if (isLeft) ax else ax + newW
            val t = if (isTop) ay - newH else ay
            val b = if (isTop) ay else ay + newH
            cropRect.set(l, t, r, b)
            return
        }

        // 单边拖拽：有固定比例时另一维绕中心对称缩放
        when (handle) {
            Handle.L, Handle.R -> {
                var l = cropRect.left
                var r = cropRect.right
                if (handle == Handle.L) l = (l + dx).coerceIn(0f, r - minW)
                else r = (r + dx).coerceIn(l + minW, maxW)
                var w = r - l
                var h = cropRect.height()
                if (ratio != null) {
                    h = w / ratio
                    val cy = cropRect.centerY()
                    if (h > maxH) {
                        h = maxH
                        w = h * ratio
                        l = (cropRect.right - w).coerceIn(0f, maxW - w)
                        r = l + w
                    } else {
                        val t = (cy - h / 2f).coerceIn(0f, maxH - h)
                        cropRect.set(if (handle == Handle.L) l else cropRect.left, t,
                            if (handle == Handle.L) cropRect.right else r, t + h)
                        return
                    }
                }
                cropRect.set(if (handle == Handle.L) l else cropRect.left, cropRect.top,
                    if (handle == Handle.L) cropRect.right else r, cropRect.top + h)
            }

            Handle.T, Handle.B -> {
                var t = cropRect.top
                var b = cropRect.bottom
                if (handle == Handle.T) t = (t + dy).coerceIn(0f, b - minH)
                else b = (b + dy).coerceIn(t + minH, maxH)
                var w = cropRect.width()
                var h = b - t
                if (ratio != null) {
                    w = h * ratio
                    val cx = cropRect.centerX()
                    if (w > maxW) {
                        w = maxW
                        h = w / ratio
                        t = (cropRect.bottom - h).coerceIn(0f, maxH - h)
                        b = t + h
                    } else {
                        val l = (cx - w / 2f).coerceIn(0f, maxW - w)
                        cropRect.set(l, if (handle == Handle.T) t else cropRect.top, l + w,
                            if (handle == Handle.T) cropRect.bottom else b)
                        return
                    }
                }
                cropRect.set(cropRect.left, if (handle == Handle.T) t else cropRect.top,
                    cropRect.left + w, if (handle == Handle.T) cropRect.bottom else b)
            }

            else -> Unit
        }
    }
}
