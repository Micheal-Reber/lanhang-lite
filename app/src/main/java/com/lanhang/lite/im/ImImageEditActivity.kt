package com.lanhang.lite.im

import android.content.Context
import android.content.Intent
import android.content.res.ColorStateList
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Color
import android.graphics.Matrix
import android.graphics.drawable.GradientDrawable
import android.media.ExifInterface
import android.net.Uri
import android.os.Bundle
import android.view.Gravity
import android.widget.LinearLayout
import android.widget.TextView
import androidx.activity.OnBackPressedCallback
import androidx.appcompat.app.AppCompatActivity
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.isVisible
import androidx.lifecycle.lifecycleScope
import com.lanhang.lite.R
import com.lanhang.lite.core.LocaleHelper
import com.lanhang.lite.core.toast
import com.lanhang.lite.databinding.ActivityImImageEditBinding
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import kotlin.math.roundToInt

/**
 * 私信发图前的「预览 / 裁剪 / 涂鸦 / 附言 → 确认发送」页（2026-12-28）。
 *
 * 背景：原来 Photo Picker 选完图在回调里直接 `sendImage`，选错图或想顺手标一下就没办法。
 * 现在选图后先进本页，点「发送」才返回结果给 [ImChatActivity] 真正发送；左上角关闭直接放弃。
 *
 * 结果回传约定（不通过 Intent 传 Bitmap，避免 TransactionTooLargeException）：
 * - 未涂鸦且未裁剪：只回传 [EXTRA_ORIGINAL_URI]，聊天页沿用原有 `copyToCache` 原图复制（保留原画质/GIF）；
 * - 有涂鸦或裁剪：在本页合成 JPEG 写入 `cache/im/`，回传文件路径 [EXTRA_RESULT_FILE]（文件留给 SDK 异步上传，不立即删）。
 */
class ImImageEditActivity : AppCompatActivity() {

    private lateinit var binding: ActivityImImageEditBinding
    private var originalUri: Uri? = null
    private var sending = false
    private var doodleOn = false
    private var thickBrush = false
    private var bottomBasePadding = 0
    private var cropMode = false
    private var hasCrop = false
    private var wasDoodleOn = false

    private val brushColors = intArrayOf(
        Color.parseColor("#FFFF3B30"), // 红
        Color.parseColor("#FFFFD60A"), // 黄
        Color.parseColor("#FF30D158"), // 绿
        Color.parseColor("#FF0A84FF"), // 蓝
        Color.WHITE,
    )

    override fun attachBaseContext(newBase: Context) {
        super.attachBaseContext(LocaleHelper.wrap(newBase))
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        binding = ActivityImImageEditBinding.inflate(layoutInflater)
        setContentView(binding.root)

        val uriStr = intent.getStringExtra(EXTRA_URI)
        val uri = uriStr?.let { runCatching { Uri.parse(it) }.getOrNull() }
        if (uri == null) {
            finish()
            return
        }
        originalUri = uri

        bottomBasePadding = binding.bottomBar.paddingBottom
        ViewCompat.setOnApplyWindowInsetsListener(binding.root) { v, insets ->
            val bars = insets.getInsets(WindowInsetsCompat.Type.systemBars())
            val ime = insets.getInsets(WindowInsetsCompat.Type.ime())
            binding.topBar.setPadding(0, bars.top, 0, 0)
            // 底部 padding 取 max(导航栏, 键盘)：键盘弹起时输入框与发送按钮整体被顶到键盘上方
            binding.bottomBar.setPadding(
                binding.bottomBar.paddingLeft,
                binding.bottomBar.paddingTop,
                binding.bottomBar.paddingRight,
                bottomBasePadding + maxOf(bars.bottom, ime.bottom),
            )
            insets
        }

        binding.btnClose.setOnClickListener { if (cropMode) exitCropMode(false) else finish() }
        onBackPressedDispatcher.addCallback(this, object : OnBackPressedCallback(true) {
            override fun handleOnBackPressed() {
                if (cropMode) exitCropMode(false)
                else {
                    isEnabled = false
                    onBackPressedDispatcher.onBackPressed()
                }
            }
        })
        updateUndoButton()

        val palette = brushColors
        palette.forEachIndexed { index, color ->
            val dot = buildColorDot(color)
            dot.setOnClickListener { selectColor(color) }
            binding.colorGroup.addView(dot)
        }
        selectColor(palette[0])

        binding.btnBrushSize.setTextColor(Color.WHITE)
        binding.btnBrushSize.text = getString(if (thickBrush) R.string.im_brush_thick else R.string.im_brush_thin)
        binding.btnBrushSize.setOnClickListener {
            thickBrush = !thickBrush
            applyBrushWidth()
            binding.btnBrushSize.text =
                getString(if (thickBrush) R.string.im_brush_thick else R.string.im_brush_thin)
        }

        binding.btnDoodle.setOnClickListener { if (!cropMode) setDoodleMode(!doodleOn) }
        binding.btnCrop.setOnClickListener { enterCropMode() }
        binding.btnCropCancel.setOnClickListener { exitCropMode(false) }
        binding.btnCropConfirm.setOnClickListener { exitCropMode(true) }
        bindRatioButtons()
        binding.btnUndo.setOnClickListener {
            binding.doodleView.undoLast()
            updateUndoButton()
        }
        binding.btnSend.setOnClickListener { sendCurrent() }

        loadPreview(uri)
    }

    private fun loadPreview(uri: Uri) {
        lifecycleScope.launch {
            val bmp = withContext(Dispatchers.IO) {
                runCatching { decodeOriented(this@ImImageEditActivity, uri, 2000) }.getOrNull()
            }
            if (isFinishing || isDestroyed) return@launch
            if (bmp == null) {
                toast(R.string.im_attach_failed)
                finish()
                return@launch
            }
            binding.doodleView.setBitmap(bmp)
        }
    }

    private fun buildColorDot(color: Int): android.view.View {
        val size = (30 * resources.displayMetrics.density).roundToInt()
        val margin = (7 * resources.displayMetrics.density).roundToInt()
        val wrap = LinearLayout(this).apply {
            layoutParams = LinearLayout.LayoutParams(size, size).apply { setMargins(margin, 0, margin, 0) }
            gravity = Gravity.CENTER
            tag = color
        }
        val innerSize = (18 * resources.displayMetrics.density).roundToInt()
        val dot = android.view.View(this)
        dot.layoutParams = LinearLayout.LayoutParams(innerSize, innerSize)
        dot.background = GradientDrawable().apply {
            shape = GradientDrawable.OVAL
            setColor(color)
        }
        wrap.addView(dot)
        return wrap
    }

    private fun selectColor(color: Int) {
        binding.doodleView.brushColor = color
        val dp = resources.displayMetrics.density
        for (i in 0 until binding.colorGroup.childCount) {
            val wrap = binding.colorGroup.getChildAt(i) as LinearLayout
            val dot = wrap.getChildAt(0)
            val selected = wrap.tag == color
            dot.background = GradientDrawable().apply {
                shape = GradientDrawable.OVAL
                setColor(wrap.tag as Int)
                if (selected) setStroke((2.5f * dp).roundToInt(), Color.WHITE)
            }
        }
    }

    private fun applyBrushWidth() {
        binding.doodleView.brushWidthRatio = if (thickBrush) 0.02f else 0.009f
    }

    private fun setDoodleMode(on: Boolean) {
        doodleOn = on
        binding.doodleView.drawEnabled = on
        binding.doodleBar.isVisible = on
        applyBrushWidth()
        if (!on) {
            val imm = getSystemService(android.view.inputmethod.InputMethodManager::class.java)
            imm?.hideSoftInputFromWindow(binding.btnDoodle.windowToken, 0)
        }
        val tint = ColorStateList.valueOf(
            if (on) Color.parseColor("#FF4FC3F7") else Color.WHITE
        )
        binding.btnDoodle.imageTintList = tint
        updateUndoButton()
    }

    private fun updateUndoButton() {
        val has = binding.doodleView.hasStrokes
        binding.btnUndo.isEnabled = has
        binding.btnUndo.alpha = if (has) 1f else 0.35f
    }

    private var ratioItems: List<Pair<TextView, Float?>> = emptyList()

    private fun bindRatioButtons() {
        val items = listOf(
            binding.ratioFree to null,
            binding.ratio11 to 1f,
            binding.ratio43 to (4f / 3f),
            binding.ratio34 to (3f / 4f),
            binding.ratio169 to (16f / 9f),
        )
        ratioItems = items
        for ((view, ratio) in items) {
            view.setOnClickListener {
                binding.cropView.aspectRatio = ratio
                highlightRatio(view)
            }
        }
        highlightRatio(binding.ratioFree)
    }

    private fun highlightRatio(selected: TextView) {
        for ((view, _) in ratioItems) {
            val on = view === selected
            view.setTextColor(if (on) Color.parseColor("#FF4FC3F7") else Color.WHITE)
            view.paint.isFakeBoldText = on
        }
    }

    private fun enterCropMode() {
        if (cropMode || sending) return
        val bmp = binding.doodleView.bitmap ?: return
        wasDoodleOn = doodleOn
        if (doodleOn) setDoodleMode(false)
        binding.etCaption.clearFocus()
        val imm = getSystemService(android.view.inputmethod.InputMethodManager::class.java)
        imm?.hideSoftInputFromWindow(binding.btnCrop.windowToken, 0)

        cropMode = true
        binding.cropView.setBitmap(bmp)
        highlightRatio(binding.ratioFree)
        binding.doodleView.isVisible = false
        binding.cropView.isVisible = true
        binding.doodleBar.isVisible = false
        binding.bottomBar.isVisible = false
        binding.cropBar.isVisible = true
        binding.btnUndo.isVisible = false
        binding.tvTitle.setText(R.string.im_crop)
    }

    private fun exitCropMode(apply: Boolean) {
        if (!cropMode) return
        if (apply) {
            val rect = binding.cropView.cropRectInBitmap()
            val src = binding.doodleView.bitmap
            if (rect != null && src != null) {
                val full = rect.left == 0 && rect.top == 0 &&
                    rect.right == src.width && rect.bottom == src.height
                if (!full) {
                    val cropped = runCatching {
                        Bitmap.createBitmap(src, rect.left, rect.top, rect.width(), rect.height())
                    }.getOrNull()
                    if (cropped != null) {
                        binding.doodleView.applyCroppedBitmap(
                            cropped, -rect.left.toFloat(), -rect.top.toFloat()
                        )
                        if (!src.isRecycled) src.recycle()
                        hasCrop = true
                    }
                }
            }
        }
        val restoreDoodle = wasDoodleOn
        cropMode = false
        wasDoodleOn = false
        binding.cropView.isVisible = false
        binding.doodleView.isVisible = true
        binding.cropBar.isVisible = false
        binding.doodleBar.isVisible = false
        binding.bottomBar.isVisible = true
        binding.btnUndo.isVisible = true
        binding.tvTitle.setText(R.string.im_edit_image_title)
        updateUndoButton()
        if (restoreDoodle) setDoodleMode(true)
    }

    private fun sendCurrent() {
        if (sending || cropMode) return
        val caption = binding.etCaption.text?.toString()?.trim().orEmpty()
        // 未涂鸦且未裁剪：不重新编码，回原图 uri 由聊天页走原图复制发送（保留画质 / GIF）
        if (!binding.doodleView.hasStrokes && !hasCrop) {
            setResult(
                RESULT_OK,
                Intent()
                    .putExtra(EXTRA_ORIGINAL_URI, originalUri?.toString())
                    .putExtra(EXTRA_CAPTION, caption),
            )
            finish()
            return
        }

        // 涂鸦合成放 IO 线程，按钮禁用防连点
        sending = true
        binding.btnSend.isEnabled = false
        binding.btnSend.text = getString(R.string.im_sending)
        lifecycleScope.launch {
            val outFile = withContext(Dispatchers.IO) {
                runCatching {
                    val bmp = binding.doodleView.renderBitmap(maxSide = 1920)
                    try {
                        val dir = File(cacheDir, "im").apply { mkdirs() }
                        val file = File(dir, "im_edit_${System.currentTimeMillis()}.jpg")
                        file.outputStream().use { bmp.compress(Bitmap.CompressFormat.JPEG, 92, it) }
                        file.takeIf { it.length() > 0 }
                    } finally {
                        val src = binding.doodleView.bitmap
                        if (bmp !== src && !bmp.isRecycled) bmp.recycle()
                    }
                }.getOrNull()
            }
            if (isFinishing || isDestroyed) return@launch
            if (outFile == null) {
                sending = false
                binding.btnSend.isEnabled = true
                binding.btnSend.text = getString(R.string.im_send)
                toast(R.string.im_send_failed)
                return@launch
            }
            setResult(
                RESULT_OK,
                Intent()
                    .putExtra(EXTRA_RESULT_FILE, outFile.absolutePath)
                    .putExtra(EXTRA_CAPTION, caption),
            )
            finish()
        }
    }

    override fun onDestroy() {
        super.onDestroy()
        binding.doodleView.bitmap?.let { if (!it.isRecycled) it.recycle() }
    }

    companion object {
        const val EXTRA_URI = "extra_uri"
        const val EXTRA_RESULT_FILE = "extra_result_file"
        const val EXTRA_ORIGINAL_URI = "extra_original_uri"
        const val EXTRA_CAPTION = "extra_caption"

        fun intent(context: Context, uri: Uri): Intent =
            Intent(context, ImImageEditActivity::class.java)
                .putExtra(EXTRA_URI, uri.toString())
    }
}

/**
 * 解码相册图片并按 EXIF 方向转正（长边限制到 [maxSide] 防大图 OOM）。
 * 必须在 IO 线程调用。
 */
private fun decodeOriented(context: Context, uri: Uri, maxSide: Int): Bitmap? {
    val resolver = context.contentResolver
    val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
    resolver.openInputStream(uri)?.use { BitmapFactory.decodeStream(it, null, bounds) }
    if (bounds.outWidth <= 0 || bounds.outHeight <= 0) return null

    var sample = 1
    val longest = maxOf(bounds.outWidth, bounds.outHeight)
    while (longest / (sample * 2) >= maxSide) sample *= 2

    val opts = BitmapFactory.Options().apply { inSampleSize = sample }
    val raw = resolver.openInputStream(uri)?.use { BitmapFactory.decodeStream(it, null, opts) }
        ?: return null

    val orientation = runCatching {
        resolver.openFileDescriptor(uri, "r")?.use { pfd ->
            ExifInterface(pfd.fileDescriptor).getAttributeInt(
                ExifInterface.TAG_ORIENTATION,
                ExifInterface.ORIENTATION_NORMAL,
            )
        } ?: ExifInterface.ORIENTATION_NORMAL
    }.getOrDefault(ExifInterface.ORIENTATION_NORMAL)

    val angle = when (orientation) {
        ExifInterface.ORIENTATION_ROTATE_90 -> 90f
        ExifInterface.ORIENTATION_ROTATE_180 -> 180f
        ExifInterface.ORIENTATION_ROTATE_270 -> 270f
        else -> 0f
    }
    if (angle == 0f) return raw
    val m = Matrix().apply { postRotate(angle) }
    return runCatching {
        val rotated = Bitmap.createBitmap(raw, 0, 0, raw.width, raw.height, m, true)
        if (rotated !== raw) raw.recycle()
        rotated
    }.getOrDefault(raw)
}
