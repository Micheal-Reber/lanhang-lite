using System.Text.Json;
using Lanhang.Core.Models;
using Lanhang.Core.Services;

namespace Lanhang.Core.Repositories;

/// <summary>
/// 课表仓储：按周拉取 + 按周缓存。对应 app/schedule/ScheduleRepository.kt。
///
/// 🔴 **必须按周请求**：`GetSchedule` 返回的是「该周展开的课程集合」，
/// 不带 week 参数只返回当前周要上的课 —— 当周不开的课根本不在响应里，
/// 本地再怎么过滤也变不出来。所以「翻到第 N 周」就是「请求 week=N」。
/// </summary>
public sealed class ScheduleRepository
{
    private readonly MiniappApi _miniapp;
    private readonly Session _session;
    private readonly string _cacheDir;

    public ScheduleRepository(MiniappApi miniapp, Session session, string cacheDir)
    {
        _miniapp = miniapp;
        _session = session;
        _cacheDir = cacheDir;
        Directory.CreateDirectory(cacheDir);
    }

    private string FileFor(int? week) =>
        Path.Combine(_cacheDir, week is null ? "schedule_cur.json" : $"schedule_w{week}.json");

    /// <summary>缓存文件最后写入时间：没有锚点时用它反推周次</summary>
    public long CacheLastModified()
    {
        try
        {
            var files = Directory.GetFiles(_cacheDir, "schedule_*.json");
            if (files.Length == 0) return 0;

            var newestUtc = files.Max(File.GetLastWriteTimeUtc);
            return new DateTimeOffset(newestUtc).ToUnixTimeMilliseconds();
        }
        catch
        {
            return 0;
        }
    }

    public ScheduleData? TryLoadCached(int? week)
    {
        var path = FileFor(week);
        if (!File.Exists(path)) return null;

        try
        {
            return Parse(File.ReadAllText(path));
        }
        catch
        {
            // 缓存坏了就当没有，重新拉
            return null;
        }
    }

    public async Task<ScheduleData> FetchAsync(int? week, CancellationToken ct = default)
    {
        var raw = await _miniapp.GetScheduleRawAsync(week, ct).ConfigureAwait(false);
        var data = Parse(raw);

        try
        {
            File.WriteAllText(FileFor(week), raw);
        }
        catch
        {
            // 缓存写不进去不影响本次显示
        }

        // 只有「不带周次」的那次拉取才写锚点：它拿到的才是服务端承认的当前周
        if (week is null && data.WeekInfo is { } info)
        {
            _session.ScheduleWeekAnchorAt = DateTimeOffset.Now.ToUnixTimeMilliseconds();
            _session.ScheduleWeekAnchorWeek = info.CurrentWeekNumber;
        }

        return data;
    }

    private static ScheduleData Parse(string raw)
    {
        ScheduleResponse? response;
        try
        {
            response = JsonSerializer.Deserialize<ScheduleResponse>(raw, RceJson.Options);
        }
        catch (Exception)
        {
            throw new ApiException(-1, $"课表数据不是合法 JSON：{Truncate(raw)}", raw);
        }

        // 成功码是 0（不是主 API 的 10000）
        if (response is null || response.Code != 0)
        {
            throw new ApiException(response?.Code ?? -1,
                string.IsNullOrWhiteSpace(response?.Msg) ? "课表请求失败" : response!.Msg!,
                Truncate(raw));
        }

        if (response.Data is null)
        {
            throw new ApiException(-1, "课表数据为空", Truncate(raw));
        }

        return response.Data;
    }

    private static string Truncate(string text) => text.Length <= 200 ? text : text[..200];
}
