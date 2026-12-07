using System;
using Lanhang.Core.Domain;
using Lanhang.Core.Models;
using Lanhang.Core.Repositories;
using Lanhang.Core.Services;
using Microsoft.UI.Dispatching;

namespace Lanhang.Desktop.Services;

/// <summary>
/// 课前提醒。
///
/// 与 Android 那套 AlarmManager + 64 槽位对账完全不同 —— Windows 上进程活着就能算，
/// 所以是「常驻托盘 + 20 秒轮询」：每轮取今天的课，命中「上课时刻 - 提前量」就弹一条。
///
/// 两个必须处理的现实：
/// 1. **睡眠会冻结进程**：醒来后所有错过的点会集中命中，所以判定窗口是「触发点后 5 分钟内」，
///    超时不补（补发一堆早上 8 点的提醒比不补更烦）；
/// 2. **假期不能响**：用 `RawWeekOf`（不钳制）而不是 `Current`，学期外直接返回 null。
/// </summary>
public sealed class ReminderService
{
    private readonly Session _session;
    private readonly ScheduleRepository _repository;
    private readonly ScheduleWeek _week;
    private readonly NotificationService _notify;
    private readonly DispatcherQueueTimer _timer;

    private ScheduleData? _data;

    public ReminderService(Session session, ScheduleRepository repository, ScheduleWeek week,
        NotificationService notify)
    {
        _session = session;
        _repository = repository;
        _week = week;
        _notify = notify;

        var queue = DispatcherQueue.GetForCurrentThread()
                    ?? throw new InvalidOperationException("ReminderService 必须在 UI 线程创建");

        _timer = queue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(20);
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => Check();
    }

    /// <summary>课表刷新后由 ViewModel 推过来，避免每次轮询都读盘</summary>
    public void UpdateSchedule(ScheduleData data) => _data = data;

    /// <summary>开关打开就开跑，关掉就停</summary>
    public void ApplyEnabledState()
    {
        if (_session.ReminderEnabled && _session.IsLoggedIn)
        {
            Start();
        }
        else
        {
            Stop();
        }
    }

    public void Start()
    {
        if (!_timer.IsRunning) _timer.Start();
    }

    public void Stop() => _timer.Stop();

    private void Check()
    {
        if (!_session.IsLoggedIn || !_session.ReminderEnabled) return;

        var data = _data ?? _repository.TryLoadCached(null);
        if (data?.WeekInfo is not { } info) return;

        var now = DateTime.Now;
        var startWeek = info.StartWeekNumber;
        var endWeek = info.EndWeekNumber;

        // 学期外返回 null → 整个假期不排提醒
        var week = _week.RawWeekOf(now, info.CurrentWeekNumber, startWeek, endWeek);
        if (week is null) return;

        var dayIndex = ((int)now.DayOfWeek + 6) % 7;
        var blocks = DayCourses.Of(data, dayIndex, week.Value);
        if (blocks.Count == 0) return;

        var lead = Math.Clamp(_session.ReminderLeadMinutes, 0, 30);

        foreach (var block in blocks)
        {
            var start = PeriodClock.Start(block.Start);
            if (start is null) continue;

            var trigger = now.Date + start.Value.ToTimeSpan() - TimeSpan.FromMinutes(lead);
            var elapsed = now - trigger;

            // 触发点之前不管；超过 5 分钟算错过（睡眠唤醒后的补发上限）
            if (elapsed < TimeSpan.Zero || elapsed > TimeSpan.FromMinutes(5)) continue;

            var key = $"{now:yyyyMMdd}|{block.Name}|{block.Start}";
            if (_session.WasReminderFired(key)) continue;
            _session.MarkReminderFired(key);

            var when = lead > 0 ? $"还有 {lead} 分钟上课" : "现在上课";
            var room = string.IsNullOrWhiteSpace(block.Room) ? "" : $" · {block.Room}";
            _notify.Show($"{when}：{block.Name}", $"{PeriodClock.StartText(block.Start)}{room}");
        }
    }
}
