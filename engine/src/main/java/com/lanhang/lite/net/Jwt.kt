package com.lanhang.lite.net

import android.util.Base64

/**
 * JWT 是否还在有效期内（留 5 分钟余量）。
 *
 * **过期令牌不要拿去请求**：网关联检 Token 头时会直接回鉴权失败
 * （`go.nchu.edu.cn` 回 `Error.aspx?code=4000`），而界面上只表现为一张「身份信息已过期」的错误页，
 * 完全看不出是本地令牌过期（2026-10-26 实测：设备里的 ldapToken 过期 179 分钟，
 * 用它与用新取到的 appToken 分别请求同一个地址，一个 4000、一个 302 正常）。
 *
 * 解析失败一律当过期处理——宁可多刷一次，也不要拿着废令牌去撞。
 */
fun isJwtFresh(token: String): Boolean {
    return try {
        val parts = token.split(".")
        if (parts.size < 3) return false
        val payload = Base64.decode(
            parts[1],
            Base64.URL_SAFE or Base64.NO_PADDING or Base64.NO_WRAP
        )
        val json = String(payload, Charsets.UTF_8)
        val exp = Regex("\"exp\"\\s*:\\s*(\\d+)").find(json)?.groupValues?.get(1)?.toLongOrNull()
            ?: return false
        exp * 1000 - System.currentTimeMillis() > 5 * 60 * 1000
    } catch (e: Exception) {
        false
    }
}
