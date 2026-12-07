using Lanhang.Core.Domain;
using Lanhang.Core.Repositories;
using Lanhang.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Lanhang.Core;

/// <summary>
/// core 的依赖注册。放在 core 里而不是应用里：
/// 桌面端、自测程序、单元测试都共用同一套装配，避免三处各写一遍然后走样。
///
/// 应用层只要再补自己的服务（托盘/通知/ViewModel）即可。
/// </summary>
public static class LanhangServiceCollectionExtensions
{
    /// <param name="rootDirectory">数据根目录；测试传临时目录，生产传 null（走 %LOCALAPPDATA%）</param>
    public static IServiceCollection AddLanhangCore(this IServiceCollection services, string? rootDirectory = null)
    {
        services.AddSingleton(new StoragePaths(rootDirectory));
        services.AddSingleton(sp => new AppStore(sp.GetRequiredService<StoragePaths>().Root));
        services.AddSingleton<Session>();
        services.AddSingleton(sp => new CookieJar(sp.GetRequiredService<StoragePaths>().Root));
        services.AddSingleton<LanhangHttp>();
        services.AddSingleton<RceApi>();
        services.AddSingleton<MiniappApi>();
        services.AddSingleton<MomentsApi>();

        services.AddSingleton(sp => new ScheduleRepository(
            sp.GetRequiredService<MiniappApi>(),
            sp.GetRequiredService<Session>(),
            sp.GetRequiredService<StoragePaths>().CacheDir));
        services.AddSingleton<GradesRepository>();

        services.AddSingleton<CampusNetApi>();
        services.AddSingleton<MediaUploadService>();
        services.AddSingleton<MomentFilterService>();

        // ScheduleWeek 的构造函数要一个 Func<long>（缓存文件最后写入时间），
        // 容器解析不出 Func，必须显式给工厂 —— 否则启动时 InvalidOperationException
        services.AddSingleton(sp => new ScheduleWeek(
            sp.GetRequiredService<Session>(),
            sp.GetRequiredService<ScheduleRepository>().CacheLastModified));
        services.AddSingleton<AuthenticationService>();

        return services;
    }
}
