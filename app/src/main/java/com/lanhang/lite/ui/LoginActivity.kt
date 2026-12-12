package com.lanhang.lite.ui

import com.lanhang.lite.core.toast
import android.content.Intent
import android.os.Bundle
import androidx.appcompat.app.AppCompatActivity
import androidx.core.view.isVisible
import androidx.lifecycle.lifecycleScope
import com.google.android.material.dialog.MaterialAlertDialogBuilder
import com.lanhang.lite.R
import com.lanhang.lite.core.networkHint
import com.lanhang.lite.core.userDetail
import com.lanhang.lite.databinding.ActivityLoginBinding
import com.lanhang.lite.core.ApiException
import com.lanhang.lite.net.MiniappApi
import com.lanhang.lite.net.NetworkDoctor
import com.lanhang.lite.net.RceApi
import com.lanhang.lite.schedule.ScheduleRepository
import com.lanhang.lite.session.Session
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import android.content.Context
import com.lanhang.lite.core.LocaleHelper

class LoginActivity : AppCompatActivity() {
    override fun attachBaseContext(newBase: Context) {
        // 语言切换见 LocaleHelper：用 createConfigurationContext 包 base context，
        // 切语言时由设置页显式 recreate()，不走系统的 per-app locale（会黑屏）
        super.attachBaseContext(LocaleHelper.wrap(newBase))
    }


    private lateinit var binding: ActivityLoginBinding

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        binding = ActivityLoginBinding.inflate(layoutInflater)
        setContentView(binding.root)

        // M3 edge-to-edge：内容绘制到系统栏下，这里把状态栏/导航栏/输入法的占位补回
        val base = binding.root
        val baseL = base.paddingLeft
        val baseT = base.paddingTop
        val baseR = base.paddingRight
        val baseB = base.paddingBottom
        androidx.core.view.ViewCompat.setOnApplyWindowInsetsListener(base) { v, insets ->
            val bars = insets.getInsets(
                androidx.core.view.WindowInsetsCompat.Type.systemBars() or
                    androidx.core.view.WindowInsetsCompat.Type.ime()
            )
            v.setPadding(baseL + bars.left, baseT + bars.top, baseR + bars.right, baseB + bars.bottom)
            insets
        }

        if (Session.isLoggedIn) {
            goMain()
            return
        }

        binding.loginButton.setOnClickListener { doLogin() }
        binding.btnNetworkDiagnose.setOnClickListener { showNetworkDiagnosis() }
    }

    private fun doLogin() {
        val username = binding.usernameInput.text?.toString()?.trim().orEmpty()
        val password = binding.passwordInput.text?.toString().orEmpty()
        if (username.isEmpty() || password.isEmpty()) {
            toast(getString(R.string.login_input_required))
            return
        }
        binding.loginButton.isEnabled = false
        lifecycleScope.launch {
            try {
                val info = withContext(Dispatchers.IO) {
                    val rsaKey = runCatching {
                        RceApi.configurationAll().features?.security?.password_public_key_rsa
                    }.getOrNull()
                    val login = RceApi.login(
                        username,
                        password,
                        Session.deviceId(this@LoginActivity),
                        rsaKey,
                    )
                    Session.username = username
                    Session.userId = login.staffInfo?.userId ?: ""
                    Session.name = login.staffInfo?.name ?: ""
                    Session.companyId = login.staffInfo?.company_id ?: ""
                    Session.token = login.token ?: ""
                    // 登录成功后尝试拿 LDAP token（OA 免登用）
                    runCatching { RceApi.getLdapToken() }.getOrNull()
                        ?.let { Session.ldapToken = it }
                    login
                }
                if (Session.token.isEmpty()) {
                    toast(getString(R.string.login_no_token))
                } else {
                    toast(getString(R.string.login_welcome, Session.name.ifEmpty { username }))
                    // 登录后自动导入课表
                    withContext(Dispatchers.IO) {
                        runCatching {
                            MiniappApi.handshake(Session.deviceId(this@LoginActivity))
                            ScheduleRepository.refresh(null)
                        }
                    }
                    goMain()
                }
            } catch (e: ApiException) {
                toast(getString(R.string.login_failed, e.code, e.userDetail(this@LoginActivity)))
            } catch (e: Exception) {
                toast(getString(R.string.login_network_error, e.userDetail(this@LoginActivity)))
                // 网络类失败（不是账号密码问题）：顺手自检一次，直接告诉用户卡在哪一步。
                // 移动数据下部分用户连不上学校接口，光说「网络异常」等于没说。
                if (e.networkHint(this@LoginActivity) != null) showNetworkDiagnosis()
            } finally {
                binding.loginButton.isEnabled = true
            }
        }
    }

    /**
     * 网络自检。
     *
     * 逐项测 DNS、主接口（HTTPS）、统一身份与课表服务（明文 HTTP），把结果用
     * 「通 / 不通 + 原因 + 下一步」列出来。用户看到「移动数据 · 主接口超时 ·
     * 试试校园网或 VPN」就知道该干什么了，而不是对着 UnknownHostException 发懵。
     */
    private fun showNetworkDiagnosis() {
        val ctx = this
        binding.btnNetworkDiagnose.isEnabled = false
        binding.tvDiagnosing.isVisible = true
        lifecycleScope.launch {
            val report = NetworkDoctor.diagnose(ctx)
            if (isFinishing || isDestroyed) return@launch
            binding.btnNetworkDiagnose.isEnabled = true
            binding.tvDiagnosing.isVisible = false

            val text = buildString {
                append(getString(R.string.login_diag_network, report.networkLabel))
                if (!report.dnsOk) {
                    append('\n')
                    append(getString(R.string.login_diag_dns))
                }
                report.probes.forEach { p ->
                    append('\n')
                    append(if (p.ok) "✓ " else "✗ ")
                    append(p.label)
                    append('：')
                    append(if (p.ok) getString(R.string.login_diag_ok, p.elapsedMs) else p.detail)
                }
                if (!report.mainApiOk) {
                    append('\n')
                    append(getString(R.string.login_diag_conclusion))
                }
            }
            MaterialAlertDialogBuilder(ctx)
                .setTitle(R.string.login_diag_title)
                .setMessage(text)
                .setPositiveButton(R.string.common_ok, null)
                .show()
        }
    }

    private fun goMain() {
        startActivity(Intent(this, MainActivity::class.java))
        finish()
    }

}
