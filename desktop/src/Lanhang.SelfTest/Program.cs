using Lanhang.Core;
using Lanhang.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Lanhang.SelfTest;

/// <summary>
/// 联网冒烟测试：确认这台机器能打通学校的公开接口。
///
/// 这里**只放需要真实网络、且不需要账号**的检查；纯逻辑断言在 `Lanhang.Tests`（xunit）里。
/// 保留一个控制台程序的理由：装完机先跑它，能立刻区分「网络/证书问题」和「代码问题」。
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        // `--moments`：用**真实用户数据**（不是临时目录）走一遍工作圈全链路。
        // 这是唯一能证明「工作圈到底能不能加载」的办法 —— 界面只显示转圈时看不出原因。
        if (args.Any(a => a.Equals("--moments", StringComparison.OrdinalIgnoreCase)))
        {
            return MomentsSmokeAsync().GetAwaiter().GetResult();
        }

        return RunAsync().GetAwaiter().GetResult();
    }

    private static async Task<int> MomentsSmokeAsync()
    {
        Console.WriteLine("== 工作圈链路冒烟（使用本机真实登录态）==");
        Console.WriteLine();

        using var provider = new ServiceCollection().AddLanhangCore().BuildServiceProvider();

        var session = provider.GetRequiredService<Session>();
        if (!session.IsLoggedIn)
        {
            Console.WriteLine("FAIL  未登录：请先在应用里登录一次");
            return 1;
        }

        Console.WriteLine($"账号：{session.Name}（{session.Username}）");

        var moments = provider.GetRequiredService<MomentsApi>();
        var failed = 0;

        try
        {
            var auth = await moments.EnsureAuthorizedAsync();
            Console.WriteLine($"PASS  鉴权 authorization（{auth.Length} 字符）");

            var ids = await moments.GetTimeLineAsync(null);
            Console.WriteLine($"PASS  timeline：{ids.Count} 条 feed_id");
            if (ids.Count == 0)
            {
                Console.WriteLine("      时间线为空（不是错误，可能确实没人发动态）");
                return 0;
            }

            var feeds = await moments.GetFeedsAsync(ids);
            Console.WriteLine($"PASS  feed/batch：{feeds.Count} 条正文");

            foreach (var feed in feeds.Take(3))
            {
                var text = feed.Content?.Replace("\n", " ") ?? "";
                if (text.Length > 60) text = text[..60] + "…";
                var likes = feed.Likes?.Count ?? 0;
                var comments = feed.Comments?.Count ?? 0;
                Console.WriteLine($"      · {feed.UserId}  赞{likes} 评{comments}  {text}");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL  {ex.GetType().Name}: {ex.Message}");
            failed++;
        }

        Console.WriteLine();
        Console.WriteLine(failed == 0 ? "工作圈链路正常。" : "工作圈链路有失败项。");
        return failed == 0 ? 0 : 1;
    }

    private static async Task<int> RunAsync()
    {
        Console.WriteLine("== 蓝航 Lite 联网冒烟测试 ==");
        Console.WriteLine();

        var root = Path.Combine(Path.GetTempPath(), "lanhang-smoke-" + Guid.NewGuid().ToString("N")[..6]);

        using var provider = new ServiceCollection()
            .AddLanhangCore(root)
            .BuildServiceProvider();

        var http = provider.GetRequiredService<LanhangHttp>();
        http.Log = line => Console.WriteLine($"   [http] {line}");

        var failed = 0;

        try
        {
            var config = await provider.GetRequiredService<RceApi>().ConfigurationAllAsync();

            Report(ref failed, config is not null, "GET /api/configuration/all");

            var key = config?.Features?.Security?.PasswordPublicKeyRsa;
            Report(ref failed, !string.IsNullOrEmpty(key), "下发 RSA 公钥",
                string.IsNullOrEmpty(key) ? null : $"{key[..16]}…");

            var workUrl = config?.Features?.Work?.Url;
            Report(ref failed, !string.IsNullOrEmpty(workUrl), "下发办事大厅地址", workUrl);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL  请求失败：{ex.GetType().Name}: {ex.Message}");
            Console.WriteLine("      先确认这台机器能访问 nginx-1.app.nchu.edu.cn（校内外均可）");
            failed++;
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }

        Console.WriteLine();
        Console.WriteLine(failed == 0 ? "联网检查通过。" : $"有 {failed} 项失败。");
        return failed == 0 ? 0 : 1;
    }

    private static void Report(ref int failed, bool ok, string name, string? detail = null)
    {
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail is null ? "" : $"  —  {detail}")}");
        if (!ok) failed++;
    }
}
