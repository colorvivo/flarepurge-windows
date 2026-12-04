using System;
using System.Linq;
using System.Threading.Tasks;
using FlarePurge.App.Localization;
using FlarePurge.App.Views;
using FlarePurge.Core.Edition;
using FlarePurge.Core.Links;
using FlarePurge.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;

namespace FlarePurge.App;

/// <summary>
/// R5: what the app does when it is activated with something to do. A launch
/// with a <c>flarepurge://</c> argument (the app's own shortcuts) and a
/// <c>flarepurge://</c> link from outside are checked with
/// <see cref="DeepLinkParser"/>; zone and purge links are handled here, any
/// other route goes to the edition module. A link never purges by itself: a
/// purge link opens the selective purge filled in, and the user confirms there.
/// Other system activations go to the edition module as they are.
/// </summary>
internal static class ActivationRouter
{
    /// <summary>What an activation asks for, read at once: a redirected activation's
    /// data is only reachable while the other process is still redirecting.</summary>
    internal sealed record Request(string? Link, bool TrustSource);

    /// <summary>
    /// Reads the activation right away (call it on the thread that received
    /// it). Links come back to be handled on the UI thread; any other
    /// activation (e.g. Share) goes to the edition module now, while its data
    /// can still be read.
    /// </summary>
    public static Request? Read(AppActivationArguments? args)
    {
        if (args is null) return null;
        try
        {
            switch (args.Kind)
            {
                case ExtendedActivationKind.Launch:
                    // Our own shortcuts launch the app with a link; their source is kept.
                    return args.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch
                        && launch.Arguments?.Trim() is { Length: > 0 } text
                        && text.StartsWith(DeepLinkParser.Scheme + ":", StringComparison.OrdinalIgnoreCase)
                        ? new Request(text, TrustSource: true)
                        : null;
                case ExtendedActivationKind.Protocol:
                    return args.Data is Windows.ApplicationModel.Activation.IProtocolActivatedEventArgs protocol
                        ? new Request(protocol.Uri?.OriginalString, TrustSource: false)
                        : null;
                default:
                    if (args.Data is { } data)
                        App.Services.GetRequiredService<IEdition>().HandlePlatformActivation(data);
                    return null;
            }
        }
        catch (Exception ex)
        {
            App.LogHandledException(ex, "Activation");
            return null;
        }
    }

    public static void Handle(Request request, MainWindow window, IHostContext host)
        => Safe.Fire(Root(window), () => HandleLinkAsync(request.Link, request.TrustSource, window, host));

    private static XamlRoot? Root(MainWindow window) => (window.Content as FrameworkElement)?.XamlRoot;

    private static async Task HandleLinkAsync(string? text, bool trustSource, MainWindow window, IHostContext host)
    {
        window.BringToFront();
        var link = DeepLinkParser.Parse(text, trustSource, allowDemoIds: App.IsDemoMode);
        if (link is null)
        {
            await MessageAsync(window, L.S("deepLink_invalidTitle"), L.S("deepLink_invalidBody")).ConfigureAwait(true);
            return;
        }
        // No account yet: the token wizard is showing; there is nothing to open.
        if (window.Shell is not { } shell) return;

        switch (link)
        {
            case DeepLink.OpenZone open:
                if (FindAccount(host, open.ZoneId) is { } owner && await shell.OpenZoneAsync(owner, open.ZoneId).ConfigureAwait(true))
                    return;
                await MessageAsync(window, L.S("deepLink_notFoundTitle"), L.S("deepLink_zoneNotFoundBody")).ConfigureAwait(true);
                return;

            case DeepLink.PurgeUrl purge:
                var address = ZoneLookup.Parse(purge.Url);
                var match = address is null ? null : Resolve(host, address.Host, purge.ZoneId);
                if (match is { } m && await shell.OpenZoneAsync(m.AccountId, m.ZoneId, purge.Url, link.Source).ConfigureAwait(true))
                    return;
                await MessageAsync(window, L.S("deepLink_notFoundTitle"),
                    L.Format("deepLink_urlNoZoneFmt", address?.Host ?? purge.Url)).ConfigureAwait(true);
                return;

            case DeepLink.Other other:
                // The edition gets the link in its canonical form, with the
                // source the app decided (never one an outside link claimed).
                var canonical = DeepLinkParser.Build(other.Route, other.Segments,
                    other.Parameters.Select(p => (p.Key, p.Value)).ToList(), other.Source);
                if (!App.Services.GetRequiredService<IEdition>().HandleActivation(canonical))
                    await MessageAsync(window, L.S("deepLink_invalidTitle"), L.S("deepLink_invalidBody")).ConfigureAwait(true);
                return;
        }
    }

    // The active account first: on equal zones it wins.
    private static System.Collections.Generic.IEnumerable<HostAccount> OrderedAccounts(IHostContext host)
        => host.Accounts.OrderBy(a => a.Id == host.ActiveAccountId ? 0 : 1);

    private static string? FindAccount(IHostContext host, string zoneId)
        => OrderedAccounts(host).FirstOrDefault(a => host.CachedZones(a.Id).Any(z => z.Id == zoneId))?.Id;

    private sealed record Match(string AccountId, string ZoneId);

    /// <summary>The zone the URL's host belongs to: the given zone (when it really
    /// contains the host) or the longest matching zone of any account.</summary>
    private static Match? Resolve(IHostContext host, string urlHost, string? zoneId)
    {
        var candidates = OrderedAccounts(host)
            .SelectMany(a => host.CachedZones(a.Id).Select(z => (Account: a.Id, Zone: z)))
            .ToList();
        if (zoneId is not null)
        {
            var given = candidates.FirstOrDefault(c => c.Zone.Id == zoneId);
            var name = ZoneLookup.NormalizeHost(given.Zone?.Name);
            return name is not null && ZoneLookup.IsSameOrSubdomain(urlHost, name)
                ? new Match(given.Account, zoneId)
                : null;
        }
        var best = ZoneLookup.Match(urlHost, candidates.Select(c => new Candidate(c.Account, c.Zone)), c => c.Zone.Name);
        return best is null ? null : new Match(best.Account, best.Zone.Id);
    }

    private sealed record Candidate(string Account, Zone Zone);

    private static async Task MessageAsync(MainWindow window, string title, string body)
    {
        if (Root(window) is not { } root) return;
        try
        {
            await new ContentDialog
            {
                XamlRoot = root,
                Title = title,
                Content = new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap },
                CloseButtonText = L.S("action_ok"),
                DefaultButton = ContentDialogButton.Close,
            }.ShowAsync();
        }
        catch (Exception ex)
        {
            // Another dialog is open: nothing was done, so nothing is lost.
            App.LogHandledException(ex, "Activation.Message");
        }
    }
}
