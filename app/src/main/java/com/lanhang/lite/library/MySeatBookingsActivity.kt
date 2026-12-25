package com.lanhang.lite.library

import com.lanhang.lite.core.toast
import android.content.Context
import android.content.Intent
import android.os.Bundle
import android.view.LayoutInflater
import android.view.ViewGroup
import android.widget.LinearLayout
import androidx.appcompat.app.AppCompatActivity
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.isVisible
import androidx.lifecycle.lifecycleScope
import androidx.recyclerview.widget.LinearLayoutManager
import androidx.recyclerview.widget.RecyclerView
import com.google.android.material.button.MaterialButton
import com.google.android.material.color.MaterialColors
import com.google.android.material.dialog.MaterialAlertDialogBuilder
import com.lanhang.lite.R
import com.lanhang.lite.core.LocaleHelper
import com.lanhang.lite.core.isCancellation
import com.lanhang.lite.core.userMessage
import com.lanhang.lite.databinding.ActivitySeatBookingsBinding
import com.lanhang.lite.databinding.ItemSeatBookingBinding
import com.lanhang.lite.schedule.AppContext
import com.lanhang.lite.session.Session
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * 我的座位预约。
 *
 * 按钮不是写死的，由订单状态机驱动（见调研报告 §9）：
 * - 0 待签到 → 签到（只在服务端允许的窗口内出现）/ 取消
 * - 1 使用中 → 暂离 / 签退
 * - 2 暂离中 → 续座 / 签退
 * - 3 及以上终态 → 无操作
 *
 * 签到、暂离、签退、取消都会影响真实座位与违约记录，一律二次确认；
 * 每次操作成功后重新拉列表，用服务端状态为准，不在本地猜。
 */
class MySeatBookingsActivity : AppCompatActivity() {

    override fun attachBaseContext(newBase: Context) {
        super.attachBaseContext(LocaleHelper.wrap(newBase))
    }

    private lateinit var binding: ActivitySeatBookingsBinding
    private val adapter = BookingAdapter(
        onAction = { booking, action -> onAction(booking, action) },
        onSignCode = { SeatSignCodeActivity.start(this) },
    )

    private var loading = false
    private var pendingOps = 0

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        binding = ActivitySeatBookingsBinding.inflate(layoutInflater)
        setContentView(binding.root)
        // 下拉刷新配色统一（2026-12-09）
        com.lanhang.lite.core.SwipeRefreshStyle.apply(binding.swipe)

        binding.toolbar.setNavigationOnClickListener { finish() }

        val baseBottom = binding.recycler.paddingBottom
        ViewCompat.setOnApplyWindowInsetsListener(binding.root) { _, insets ->
            val bars = insets.getInsets(WindowInsetsCompat.Type.systemBars())
            binding.toolbar.setPadding(
                binding.toolbar.paddingLeft,
                bars.top,
                binding.toolbar.paddingRight,
                0,
            )
            binding.recycler.setPadding(
                binding.recycler.paddingLeft,
                binding.recycler.paddingTop,
                binding.recycler.paddingRight,
                baseBottom + bars.bottom,
            )
            insets
        }

        binding.recycler.layoutManager = LinearLayoutManager(this)
        binding.recycler.adapter = adapter
        binding.swipe.setOnRefreshListener { load(fromSwipe = true) }

        // 只在这里发起 load()，不再额外调用 beginLoading()：
        // 否则 pendingOps 会多加一次（0→1→2，finally 只减到 1），居中转圈永远不会消失
        load()
    }

    /** 首次加载由 onCreate 发起；之后每次回到前台都重新拉，签到器签完回来不该还显示「待签到」 */
    private var firstResume = true

    /** 待签到订单的静默轮询；只在页面可见、且列表里确实有「待签到」时才跑 */
    private var pendingPoll: Job? = null

    override fun onResume() {
        super.onResume()
        if (firstResume) {
            firstResume = false
        } else {
            load()
        }
    }

    override fun onStart() {
        super.onStart()
        startPendingPoll()
    }

    override fun onStop() {
        super.onStop()
        pendingPoll?.cancel()
        pendingPoll = null
    }

    /**
     * 每 15 秒静默重拉一次（不转圈、不弹 toast）。
     *
     * 签到这一步往往不是在 App 里点的：用户走到馆内签到机前扫码，或者在微信端完成。
     * 本机不主动重拉就会一直停在「待签到」，于是出现「明明已经签到了却还提示未签到」。
     * 没有待签到订单时直接跳过，全部变成使用中 / 已结束就自然不再请求。
     */
    private fun startPendingPoll() {
        if (pendingPoll?.isActive == true) return
        pendingPoll = lifecycleScope.launch {
            while (isActive) {
                delay(PENDING_POLL_MS)
                // 正在加载或有写操作在飞时别插队，等下一轮
                if (loading || pendingOps > 0) continue
                if (!adapter.hasPendingSign()) continue
                load(showSpinner = false, silent = true)
            }
        }
    }

    private fun load(
        showSpinner: Boolean = true,
        silent: Boolean = false,
        fromSwipe: Boolean = false,
    ) {
        if (loading) {
            if (fromSwipe) binding.swipe.isRefreshing = false
            return
        }
        loading = true
        val useCenter = showSpinner && !fromSwipe && adapter.itemCount == 0
        if (fromSwipe || (showSpinner && adapter.itemCount > 0)) {
            binding.swipe.isRefreshing = true
        } else if (useCenter) {
            binding.swipe.isRefreshing = false
            beginLoading()
        }
        lifecycleScope.launch {
            try {
                val list = withContext(Dispatchers.IO) {
                    LibrarySeatApi.ensureLogin(Session.deviceId(AppContext.instance))
                    LibrarySeatApi.myBookings()
                }
                adapter.submit(list)
                binding.tvEmpty.isVisible = list.isEmpty()
                binding.tvEmpty.text = getString(R.string.library_seat_bookings_empty)
            } catch (e: Exception) {
                if (e.isCancellation) throw e
                // 后台静默轮询失败不上屏：列表还是原来那份，用户没做任何操作，
                // 弹一句「加载失败」只会让他以为出问题了
                if (!silent) {
                    binding.tvEmpty.text =
                        e.userMessage(this@MySeatBookingsActivity, R.string.library_seat_load_failed)
                    binding.tvEmpty.isVisible = adapter.itemCount == 0
                    if (adapter.itemCount > 0) {
                        toast(
                            e.userMessage(this@MySeatBookingsActivity, R.string.library_seat_load_failed)
                        )
                    }
                }
            } finally {
                loading = false
                if (useCenter) endLoading()
                binding.swipe.isRefreshing = false
            }
        }
    }

    // ==================== 操作 ====================

    private fun onAction(booking: SeatBooking, action: SeatAction) {
        when (action) {
            // 签到是正向操作且有时限，不拦一道确认
            SeatAction.CHECK_IN -> perform(booking, action)
            SeatAction.COME_BACK -> perform(booking, action)
            SeatAction.CANCEL -> confirm(
                R.string.seat_cancel_confirm_title,
                getString(R.string.seat_cancel_confirm),
                booking,
                action,
            )

            SeatAction.STEP_OUT -> confirm(
                R.string.seat_step_out_confirm_title,
                getString(R.string.seat_step_out_confirm, booking.limitLeftBack / 60),
                booking,
                action,
            )

            SeatAction.CHECK_OUT -> confirm(
                R.string.seat_check_out_confirm_title,
                getString(R.string.seat_check_out_confirm),
                booking,
                action,
            )
        }
    }

    private fun confirm(titleRes: Int, message: String, booking: SeatBooking, action: SeatAction) {
        MaterialAlertDialogBuilder(this)
            .setTitle(titleRes)
            .setMessage(message)
            .setNegativeButton(R.string.common_cancel, null)
            .setPositiveButton(R.string.common_confirm) { _, _ -> perform(booking, action) }
            .show()
    }

    private fun perform(booking: SeatBooking, action: SeatAction) {
        beginLoading()
        lifecycleScope.launch {
            try {
                withContext(Dispatchers.IO) {
                    LibrarySeatApi.perform(action, booking)
                }
                toast(getString(successTextOf(action)))
                load()
            } catch (e: Exception) {
                if (e.isCancellation) throw e
                toast(e.userMessage(this@MySeatBookingsActivity, R.string.seat_action_failed))
            } finally {
                endLoading()
            }
        }
    }

    // ==================== 小工具 ====================

    private fun beginLoading() {
        pendingOps++
        if (pendingOps == 1) binding.progress.show()
    }

    private fun endLoading() {
        pendingOps--
        if (pendingOps <= 0) {
            pendingOps = 0
            binding.progress.hide()
        }
    }


    private fun successTextOf(action: SeatAction): Int = when (action) {
        SeatAction.CHECK_IN -> R.string.seat_action_check_in_ok
        SeatAction.CHECK_OUT -> R.string.seat_action_check_out_ok
        SeatAction.STEP_OUT -> R.string.seat_action_step_out_ok
        SeatAction.COME_BACK -> R.string.seat_action_come_back_ok
        SeatAction.CANCEL -> R.string.seat_action_cancel_ok
    }

    companion object {
        /** 待签到订单的静默重拉间隔。与分叉第 65 轮同一节奏，足够跟上馆内签到机的回写 */
        private const val PENDING_POLL_MS = 15_000L

        fun start(context: Context) {
            context.startActivity(Intent(context, MySeatBookingsActivity::class.java))
        }
    }

    // ==================== 列表 ====================

    private class BookingAdapter(
        private val onAction: (SeatBooking, SeatAction) -> Unit,
        private val onSignCode: () -> Unit,
    ) : RecyclerView.Adapter<BookingAdapter.VH>() {

        private val items = mutableListOf<SeatBooking>()

        private val timeFormat = SimpleDateFormat("MM-dd HH:mm", Locale.CHINA)
        private val clockFormat = SimpleDateFormat("HH:mm", Locale.CHINA)

        fun submit(list: List<SeatBooking>) {
            items.clear()
            items.addAll(list)
            notifyDataSetChanged()
        }

        /**
         * 是否还有「待签到」的订单。
         *
         * 静默轮询只在为真时跑：签到这步往往不是在 App 里点的（用户走到馆内签到机前
         * 扫码，或者用微信端完成），本机不主动重拉就会一直停在「待签到」。
         * 全部变成使用中 / 已结束就自然停下，不会白白耗流量。
         */
        fun hasPendingSign(): Boolean = items.any { it.isPendingSign }

        override fun onCreateViewHolder(parent: ViewGroup, viewType: Int): VH {
            val binding = ItemSeatBookingBinding.inflate(
                LayoutInflater.from(parent.context),
                parent,
                false,
            )
            return VH(binding)
        }

        override fun getItemCount(): Int = items.size

        override fun onBindViewHolder(holder: VH, position: Int) =
            holder.bind(items[position], timeFormat, clockFormat, onAction, onSignCode)

        class VH(private val binding: ItemSeatBookingBinding) :
            RecyclerView.ViewHolder(binding.root) {

            fun bind(
                booking: SeatBooking,
                timeFormat: SimpleDateFormat,
                clockFormat: SimpleDateFormat,
                onAction: (SeatBooking, SeatAction) -> Unit,
                onSignCode: () -> Unit,
            ) {
                val context = binding.root.context
                binding.tvRoom.text = booking.roomName
                binding.tvStatus.text = context.getString(BookingAdapter.statusTextOf(booking.status))
                binding.tvSeat.text = context.getString(R.string.library_seat_seat_row, booking.seatNum)
                binding.tvTime.text = context.getString(
                    R.string.library_seat_time_row,
                    timeFormat.format(Date(booking.beginAt * 1000)),
                    clockFormat.format(Date(booking.endAt * 1000)),
                )

                binding.llActions.removeAllViews()
                val actions = BookingAdapter.actionsFor(booking)
                for (action in actions) {
                    binding.llActions.addView(
                        buildButton(
                            context,
                            context.getString(BookingAdapter.labelOf(action)),
                            destructive = action == SeatAction.CANCEL,
                        ) {
                            onAction(booking, action)
                        },
                    )
                }
                // 馆内签到器扫的是「签到码」，和 `checkIn` 那条接口是两条完全不同的路。
                // 扫码签到的馆藏下 actionsFor 已经不产出 CHECK_IN 了，所以这个按钮的
                // 显示条件不能挂在 `CHECK_IN in actions` 上，得看服务端配置的签到方式。
                //
                // 条件是「可能支持扫码」而不是「一定支持扫码」：两个字段都没下发时
                // （= 老响应 / 字段缺失）保持以前的行为，把签到码给出来 —— 少一个能用的
                // 入口比多一个没用的入口糟得多。只有**明确配成纯蓝牙签到**时才藏。
                if (booking.canCheckIn() && (booking.signInQrcode || !booking.signInBluetooth)) {
                    binding.llActions.addView(
                        buildButton(context, context.getString(R.string.seat_sign_code_action)) {
                            onSignCode()
                        },
                    )
                }
                binding.llActions.isVisible = binding.llActions.childCount > 0
            }

            private fun buildButton(
                context: Context,
                text: String,
                destructive: Boolean = false,
                onClick: () -> Unit,
            ): MaterialButton {
                val button = MaterialButton(
                    context,
                    null,
                    com.google.android.material.R.attr.borderlessButtonStyle,
                )
                button.text = text
                button.minWidth = 0
                button.insetTop = 0
                button.insetBottom = 0
                button.setPaddingRelative(0, 0, 0, 0)
                button.setTextColor(
                    MaterialColors.getColor(
                        button,
                        if (destructive) {
                            com.google.android.material.R.attr.colorError
                        } else {
                            com.google.android.material.R.attr.colorPrimary
                        },
                    )
                )
                val params = LinearLayout.LayoutParams(
                    LinearLayout.LayoutParams.WRAP_CONTENT,
                    LinearLayout.LayoutParams.WRAP_CONTENT,
                )
                params.marginStart = context.resources.getDimensionPixelSize(R.dimen.space_md)
                button.layoutParams = params
                button.setOnClickListener { onClick() }
                return button
            }
        }

        companion object {
            /** 状态机驱动按钮；窗口判定用服务端的实时时间（`nowTime` + 停留时长） */
            fun actionsFor(booking: SeatBooking): List<SeatAction> = buildList {
                when {
                    booking.isPendingSign -> {
                        // 🔴 `POST /Seat/Index/checkIn` 是给「蓝牙签到」场景用的（原设计是 iBeacon
                        // 靠近检测）。馆方只配扫码签到时它必然失败，用户点了只会看到「签到失败」，
                        // 而旁边「签到码」那条路才是对的。所以这里只在**不是扫码签到**时才给
                        // 「签到」按钮，扫码签到统一由「签到码」入口走。
                        if (booking.canCheckIn() && !booking.signByQrCode) add(SeatAction.CHECK_IN)
                        add(SeatAction.CANCEL)
                    }

                    booking.isInUse -> {
                        add(SeatAction.STEP_OUT)
                        add(SeatAction.CHECK_OUT)
                    }

                    booking.isAway -> {
                        add(SeatAction.COME_BACK)
                        add(SeatAction.CHECK_OUT)
                    }
                }
            }

            fun labelOf(action: SeatAction): Int = when (action) {
                SeatAction.CHECK_IN -> R.string.seat_action_check_in
                SeatAction.CHECK_OUT -> R.string.seat_action_check_out
                SeatAction.STEP_OUT -> R.string.seat_action_step_out
                SeatAction.COME_BACK -> R.string.seat_action_come_back
                SeatAction.CANCEL -> R.string.seat_action_cancel
            }

            /** 状态机文案：8 待确认 / 0 待签到 / 1 使用中 / 2 暂离中 / 3-7 已结束 / 9 被拒 */
            fun statusTextOf(status: Int): Int = when (status) {
                8 -> R.string.seat_status_waiting
                0 -> R.string.seat_status_pending
                1 -> R.string.seat_status_in_use
                2 -> R.string.seat_status_away
                3 -> R.string.seat_status_checked_out
                4 -> R.string.seat_status_canceled
                5 -> R.string.seat_status_violated
                6 -> R.string.seat_status_no_return
                7 -> R.string.seat_status_system
                9 -> R.string.seat_status_refused
                else -> R.string.seat_status_unknown
            }
        }
    }
}
