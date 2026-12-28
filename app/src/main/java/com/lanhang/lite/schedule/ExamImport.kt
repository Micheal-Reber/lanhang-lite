package com.lanhang.lite.schedule

import android.util.Log
import com.google.gson.Gson
import com.google.gson.reflect.TypeToken
import java.time.LocalDate

/**
 * 从「智慧教务」（正方 jsxsd）的考试安排查询页导入考试（2026-11-26）。
 *
 * 为什么走网页抓表格而不是直接调接口：教务是**独立的一套系统**
 * （`jwc-publish2.jwc.nchu.edu.cn/jsxsd/...`），登录态与学校主 API / 课表小程序都不共享，
 * 接口还依赖 jsxsd 自己的 session 与表单提交。抓页面 DOM 对系统改版更耐受 ——
 * 只要表头文字还在（「课程名称」「考试时间」），换一套页面结构也能用。
 *
 * 页面上的操作仍由用户完成（选学期 → 点「查询」）：查询是表单提交，
 * 自动点按钮要赌页面结构，失败时用户只会看到「什么都没发生」。
 */
object ExamImport {

    private const val TAG = "ExamImport"

    /** 智慧教务（本科生）在 OA 应用列表里的 appId */
    const val APP_ID = "T3rwRtF_SrMp27ZALKT78g"

    /** 入口地址：网关会带着 token 自动把用户送进 jsxsd 并完成 SSO（走 https 保护 Token 头） */
    const val ENTRY_URL = "https://go.nchu.edu.cn/?id=84"

    /** JS 桥的名字（只在考试导入模式注入） */
    const val BRIDGE_NAME = "LhExamImport"

    private const val MAX_ROWS = 200

    /**
     * 页面脚本：扫描所有表格，按**表头文字**定位「课程名称 / 考试时间 / 教师 / 考场 / 座位」，
     * 不写死列序号（jsxsd 不同版本列顺序会变）。
     */
    val SCRIPT_JS: String = """
        (function () {
          function txt(el) {
            return (el.innerText || el.textContent || '').replace(/\s+/g, ' ').trim();
          }
          function findIdx(heads, keys) {
            for (var i = 0; i < heads.length; i++) {
              for (var k = 0; k < keys.length; k++) {
                if (heads[i].indexOf(keys[k]) >= 0) return i;
              }
            }
            return -1;
          }
          var items = [];
          var tables = Array.prototype.slice.call(document.querySelectorAll('table'));
          tables.forEach(function (t) {
            var heads = Array.prototype.slice.call(t.querySelectorAll('thead th, thead td')).map(txt);
            if (heads.length === 0) {
              var firstRow = t.querySelector('tr');
              if (firstRow) heads = Array.prototype.slice.call(firstRow.children).map(txt);
            }
            var iName = findIdx(heads, ['课程名称', '课程名']);
            var iTime = findIdx(heads, ['考试时间']);
            if (iName < 0 || iTime < 0) return;
            var iTeacher = findIdx(heads, ['授课教师', '教师']);
            var iRoom = findIdx(heads, ['考场', '考试地点']);
            var iSeat = findIdx(heads, ['座位号', '座位']);
            var rows = t.querySelectorAll('tbody tr');
            if (!rows.length) rows = t.querySelectorAll('tr');
            Array.prototype.slice.call(rows).forEach(function (tr) {
              var cells = Array.prototype.slice.call(tr.children).map(txt);
              if (cells.length <= Math.max(iName, iTime)) return;
              var name = cells[iName];
              var time = cells[iTime];
              if (!name || !time) return;
              if (name.indexOf('课程名称') >= 0) return;
              items.push({
                name: name,
                time: time,
                teacher: iTeacher >= 0 ? cells[iTeacher] : '',
                room: iRoom >= 0 ? cells[iRoom] : '',
                seat: iSeat >= 0 ? cells[iSeat] : ''
              });
            });
          });
          window.$BRIDGE_NAME.post(JSON.stringify({ items: items.slice(0, $MAX_ROWS) }));
        })();
    """.trimIndent()

    private val gson = Gson()

    private data class Raw(
        val name: String? = null,
        val time: String? = null,
        val teacher: String? = null,
        val room: String? = null,
        val seat: String? = null
    )

    private data class Payload(val items: List<Raw>? = null)

    /**
     * 解析 JS 回传的 JSON 并写入 [LocalExamStore]。
     *
     * @return 新增条数；`-1` 表示页面上一行都没抓到（通常是因为没点「查询」）
     */
    fun import(json: String, termId: String): Int {
        val payload = runCatching {
            gson.fromJson<Payload>(
                json,
                object : TypeToken<Payload>() {}.type
            )
        }.getOrNull()
        val rows = payload?.items.orEmpty()
        if (rows.isEmpty()) return -1

        val existing = LocalExamStore.all()
        var added = 0
        rows.forEach { row ->
            val name = row.name?.trim().orEmpty()
            val parsed = parseTime(row.time.orEmpty()) ?: return@forEach
            if (name.isEmpty()) return@forEach
            // 去重：同科目 + 同日期 + 同开始时间视为同一条（重复点导入不会翻倍）
            val dup = existing.any {
                it.subject == name && it.date == parsed.date.toString() &&
                    it.startMinute == parsed.startMinute
            }
            if (dup) return@forEach
            val exam = LocalExam(
                termId = termId,
                date = parsed.date.toString(),
                startMinute = parsed.startMinute,
                endMinute = parsed.endMinute,
                subject = name,
                location = row.room.orEmpty().trim(),
                seat = row.seat.orEmpty().trim(),
                note = row.teacher.orEmpty().trim()
            )
            if (LocalExamStore.save(exam)) added++
        }
        Log.i(TAG, "imported added=$added total=${rows.size}")
        return added
    }

    private data class Slot(val date: LocalDate, val startMinute: Int, val endMinute: Int)

    private val dateRegex = Regex("(\\d{4})\\s*[-/.年]\\s*(\\d{1,2})\\s*[-/.月]\\s*(\\d{1,2})")
    private val minuteRegex = Regex("(\\d{1,2})\\s*[:：]\\s*(\\d{2})")

    /**
     * 解析「考试时间」列。
     *
     * 实测 jsxsd 常见写法：`2026-12-06 09:00-11:00`、`2026-12-06(09:00-11:00)`、
     * `2026年12月6日 09:00~11:00`；也有只给日期不给钟点的场次（此时按上午 9:00 默认 2 小时，
     * 用户可在「我的考试」里再改）。
     */
    private fun parseTime(raw: String): Slot? {
        val d = dateRegex.find(raw) ?: return null
        val date = runCatching {
            LocalDate.of(d.groupValues[1].toInt(), d.groupValues[2].toInt(), d.groupValues[3].toInt())
        }.getOrNull() ?: return null
        val times = minuteRegex.findAll(raw).mapNotNull {
            val h = it.groupValues[1].toIntOrNull() ?: return@mapNotNull null
            val m = it.groupValues[2].toIntOrNull() ?: return@mapNotNull null
            if (h !in 0..23 || m !in 0..59) null else h * 60 + m
        }.toList()
        val start = times.getOrNull(0) ?: (9 * 60)
        val end = times.getOrNull(1) ?: (start + 120)
        return Slot(date, start, if (end > start) end else start + 120)
    }
}
