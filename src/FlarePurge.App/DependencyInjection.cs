using System;
using System.Net.Http;
using System.Net.Http.Headers;
using FlarePurge.App.Demo;
using FlarePurge.App.ViewModels;
using FlarePurge.Core.Api;
using FlarePurge.Core.Auth;
using FlarePurge.Core.Purge;
using FlarePurge.Core.Services;
using FlarePurge.Core.Status;
using Microsoft.Extensions.DependencyInjection;

namespace FlarePurge.App;

public static class DependencyInjection
{
    // Audit W-02 (D2-DPAPI-local). When true, tokens live in LocalState encrypted
    // with DPAPI (CurrentUser) + app-private entropy (ProtectedFileKeychain), reads
    // fall back to PasswordVault, and App migrates vault entries on launch (read →
    // write → verify → delete). OFF until it has been verified in the Windows VM:
    // see the maintainers' internal audit notes for the VM test plan.
    // Turning it back off later is safe: App then migrates file tokens back to the
    // vault on launch.
    internal static readonly bool UseDpapiTokenStore = false;

    public static ServiceProvider Build(bool demoMode = false) => new ServiceCollection()
        .AddCoreServices(demoMode)
        .AddViewModels()
        .BuildServiceProvider();

    private static IServiceCollection AddCoreServices(this IServiceCollection services, bool demoMode)
    {
        // Windows' connectivity, for the status bar and to fail fast offline.
        services.AddSingleton<FlarePurge.Core.Net.INetworkStatus>(_ => new FlarePurge.Core.Net.WindowsNetworkStatus());
        if (demoMode)
        {
            // The demo's purges are not written to disk (as on Android).
            services.AddSingleton<IPurgeHistoryStore, InMemoryPurgeHistoryStore>();
            services.AddSingleton<IKeychainProvider, DemoKeychain>();
            services.AddSingleton<IAccountStore, InMemoryAccountStore>();
            services.AddSingleton<IZoneCacheStore, InMemoryZoneCacheStore>();
            services.AddSingleton<IAuthService, DemoAuthService>();
            services.AddSingleton<IZoneService, DemoZoneService>();
            services.AddSingleton<ICacheService>(sp => new CacheService(
                new DemoPurgeApiClient(), sp.GetRequiredService<IKillSwitch>()));
            services.AddSingleton<IRemoteStatusService, DemoRemoteStatusService>();
            services.AddSingleton<ITokenValidator, DemoTokenValidator>();
            services.AddSingleton<FlarePurge.Core.Edition.IZoneRequestSender, DemoZoneRequestSender>();
            AddKillSwitch(services);
            return services;
        }

        services.AddSingleton<WindowsCredentialKeychain>();
        services.AddSingleton(_ => new ProtectedFileKeychain(
            Windows.Storage.ApplicationData.Current.LocalFolder.Path,
            new DpapiTokenProtector()));
        if (UseDpapiTokenStore)
        {
            services.AddSingleton<IKeychainProvider>(sp => new FallbackKeychain(
                sp.GetRequiredService<ProtectedFileKeychain>(),
                sp.GetRequiredService<WindowsCredentialKeychain>()));
        }
        else
        {
            services.AddSingleton<IKeychainProvider>(sp => sp.GetRequiredService<WindowsCredentialKeychain>());
        }
        services.AddSingleton<IAccountStore>(_ => new JsonAccountStore());
        services.AddSingleton<IPurgeHistoryStore>(_ => new JsonPurgeHistoryStore());
        services.AddSingleton<IZoneCacheStore>(_ => new JsonZoneCacheStore());
        services.AddSingleton<RateLimiter>();

        services.AddSingleton(_ =>
        {
            var handler = new CertificatePinningHandler();
            var http = new HttpClient(handler)
            {
                BaseAddress = Endpoints.Base,
                Timeout = TimeSpan.FromSeconds(30),
            };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("FlarePurge/1.0 (Windows)");
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return http;
        });

        services.AddSingleton<IApiClient>(sp => new ApiClient(
            sp.GetRequiredService<HttpClient>(),
            sp.GetRequiredService<RateLimiter>(),
            TokenProviderFactory.FromActiveAccount(
                sp.GetRequiredService<IAccountStore>(),
                sp.GetRequiredService<IKeychainProvider>()),
            sp.GetRequiredService<FlarePurge.Core.Net.INetworkStatus>()));

#if DEBUG
        if (OfflineTokenValidator.IsRequested())
            services.AddSingleton<ITokenValidator, OfflineTokenValidator>();
        else
#endif
            services.AddSingleton<ITokenValidator>(sp => new HttpTokenValidator(
                sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<FlarePurge.Core.Net.INetworkStatus>()));
        services.AddSingleton<IAuthService, AuthService>();
        services.AddSingleton<IZoneService, ZoneService>();
        services.AddSingleton<ICacheService>(sp => new CacheService(
            sp.GetRequiredService<IApiClient>(), sp.GetRequiredService<IKillSwitch>()));
        services.AddSingleton<IRemoteStatusService, RemoteStatusService>();
        services.AddSingleton<FlarePurge.Core.Edition.IZoneRequestSender>(sp => new FlarePurge.Core.Edition.ZoneRequestSender(
            sp.GetRequiredService<IApiClient>(),
            sp.GetRequiredService<IKillSwitch>()));
        AddKillSwitch(services);

        return services;
    }

    // W-05: one process-wide kill-switch state, shared by the window, the tray and
    // CacheService (which refuses to purge while it is on).
    private static void AddKillSwitch(IServiceCollection services)
    {
        services.AddSingleton(sp => new KillSwitch(sp.GetRequiredService<IRemoteStatusService>()));
        services.AddSingleton<IKillSwitch>(sp => sp.GetRequiredService<KillSwitch>());
    }

    private static IServiceCollection AddViewModels(this IServiceCollection services)
    {
        // Edition seam: whichever edition module is linked (the free stub in the
        // open-source tree) provides EditionModule.Create().
        services.AddSingleton<FlarePurge.Core.Edition.IEdition>(_ => FlarePurge.Edition.EditionModule.Create());
        services.AddTransient<MainWindowViewModel>();
        services.AddTransient<TokenWizardViewModel>();
        services.AddTransient<ZoneListViewModel>();
        services.AddTransient<AboutViewModel>();
        services.AddTransient<SettingsViewModel>();
        return services;
    }
}
