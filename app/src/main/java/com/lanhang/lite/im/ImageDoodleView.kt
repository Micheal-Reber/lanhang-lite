package com.lanhang.lite.im

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Matrix
import android.graphics.Paint
import android.graphics.Path
import android.graphics.RectF
import android.util.AttributeSet
import android.view.MotionEvent
import android.view.View
import kotlin.math.min

/**
 * 私信发图确认页的画布：fitCenter 显示原图 + 涂鸦笔迹叠加。
 *
 * 关键设计：**笔画 Path 直接记录在「原图像素坐标系」里**（触点先经 fitMatrix 逆变换再入 Path）。
 * 因此屏幕上的缩放映射与最终导出合成用的是同一个坐标系，笔画绝不会因为 View 与图片宽高比不同而画偏；
 * 导出时也只需按同一比例把原图和 Path 一起缩放绘制即可。
 */
class ImageDoodleView @JvmOverloads constructor(
    context: Context,
    attrs: AttributeSet? = null,
) : View(context, attrs) {

    private class Stroke(val path: Path, val color: Int, val widthPx: Float)

    private val bitmapPaint = Paint(Paint.ANTI_ALIAS_FLAG or Paint.FILTER_BITMAP_FLAG)
    private val strokePaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeJoin = Paint.Join.ROUND
        strokeCap = Paint.Cap.ROUND
    }

    private val fitMatrix = Matrix()
    private val invMatrix = Matrix()
    private val dstRect = RectF()

    var bitmap: Bitmap? = null
        private set
    private val strokes = mutableListOf<Stroke>()
    private var currentStroke: Stroke? = null

    var drawEnabled: Boolean = false
        set(value) {
            field = value
            invalidate()
        }
    var brushColor: Int = Color.RED
    /** 笔宽相对图片宽度的比例（细 0.009 / 粗 0.02），与图片分辨率解耦 */
    var brushWidthRatio: Float = 0.009f

    val hasStrokes: Boolean get() = strokes.isNotEmpty() || currentStroke != null

    fun setBitmap(bmp: Bitmap) {
        bitmap = bmp
        invalidate()
    }

    /** 应用裁剪后的新位图，并把已有笔画整体平移（dx/dy 为原图坐标偏移，通常取 -left / -top） */
    fun applyCroppedBitmap(newBmp: Bitmap, dx: Float, dy: Float) {
        for (s in strokes) s.path.offset(dx, dy)
        currentStroke = null
        bitmap = newBmp
        invalidate()
    }

    fun undoLast(): Boolean {
        if (strokes.isEmpty()) return false
        strokes.removeAt(strokes.size - 1)
        invalidate()
        return strokes.isNotEmpty()
    }

    private fun rebuildMatrix(bw: Int, bh: Int) {
        if (width <= 0 || height <= 0 || bw <= 0 || bh <= 0) return
        val scale = min(width.toFloat() / bw, height.toFloat() / bh)
        val dx = (width - bw * scale) / 2f
        val dy = (height - bh * scale) / 2f
        fitMatrix.setScale(scale, scale)
        fitMatrix.postTranslate(dx, dy)
        fitMatrix.invert(invMatrix)
        dstRect.set(dx, dy, dx + bw * scale, dy + bh * scale)
    }

    override fun onDraw(canvas: Canvas) {
        super.onDraw(canvas)
        val bmp = bitmap ?: return
        rebuildMatrix(bmp.width, bmp.height)
        canvas.drawBitmap(bmp, fitMatrix, bitmapPaint)

        canvas.save()
        canvas.clipRect(dstRect)
        canvas.concat(fitMatrix)
        for (s in strokes) drawStroke(canvas, s)
        currentStroke?.let { drawStroke(canvas, it) }
        canvas.restore()
    }

    private fun drawStroke(canvas: Canvas, s: Stroke) {
        strokePaint.color = s.color
        strokePaint.strokeWidth = s.widthPx
        canvas.drawPath(s.path, strokePaint)
    }

    override fun onTouchEvent(event: MotionEvent): Boolean {
        // 触摸消费红线：无论是否处于涂鸦态都返回 true，否则后续 MOVE/UP 不会再送进来
        if (!drawEnabled) return true
        val bmp = bitmap ?: return true
        val mapped = FloatArray(2)

        fun toBitmap(x: Float, y: Float) {
            mapped[0] = x
            mapped[1] = y
            invMatrix.mapPoints(mapped)
        }

        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                performClick()
                if (!dstRect.contains(event.x, event.y)) return true
                toBitmap(event.x, event.y)
                val widthPx = (bmp.width * brushWidthRatio).coerceAtLeast(2f)
                val path = Path().apply {
                    moveTo(mapped[0], mapped[1])
                    // 轻点一下也算一个小圆点：加一段极短位移让 drawPath 能画出圆头
                    lineTo(mapped[0] + 0.1f, mapped[1] + 0.1f)
                }
                currentStroke = Stroke(path, brushColor, widthPx)
                invalidate()
            }

            MotionEvent.ACTION_MOVE -> {
                val path = currentStroke?.path ?: return true
                toBitmap(event.x, event.y)
                path.lineTo(mapped[0], mapped[1])
                invalidate()
            }

            MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                currentStroke?.let {
                    if (event.actionMasked == MotionEvent.ACTION_UP) {
                        strokes.add(it)
                    }
                }
                currentStroke = null
                invalidate()
            }
        }
        return true
    }

    override fun performClick(): Boolean = super.performClick()

    /** 导出合成后的图片（最长边压到 [maxSide]）；必须在非主线程调用 */
    fun renderBitmap(maxSide: Int = 1920): Bitmap {
        val src = bitmap ?: throw IllegalStateException("图片尚未解码")
        val scale = minOf(1f, maxSide.toFloat() / maxOf(src.width, src.height))
        val outW = (src.width * scale).toInt().coerceAtLeast(1)
        val outH = (src.height * scale).toInt().coerceAtLeast(1)
        val out = Bitmap.createBitmap(outW, outH, Bitmap.Config.ARGB_8888)
        val canvas = Canvas(out)
        val m = Matrix().apply { setScale(scale, scale) }
        canvas.drawBitmap(src, m, bitmapPaint)
        canvas.save()
        canvas.scale(scale, scale)
        for (s in strokes) drawStroke(canvas, s)
        canvas.restore()
        return out
    }
}
