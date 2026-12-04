using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FlarePurge.Core.Models;
using FlarePurge.Core.Purge;

namespace FlarePurge.Core.Edition;

/// <summary>Which build this is. The open-source build is always <see cref="Free"/>.</summary>
public enum EditionKind
{
    Free,
    Pro,
}

/// <summary>
/// Extension points the app offers to an edition module. The app renders
/// whatever the edition contributes to each slot; the free edition contributes
/// nothing, so every slot is empty and the app looks exactly as it does today.
/// </summary>
public enum Slot
{
    ZoneDetailActions,
    PurgeModes,
    ZoneListToolbar,
    SidebarItems,
    SettingsSections,
    TrayMenu,
    HistoryActions,
    AboutRows,
    OnboardingSteps,
}

/// <summary>
/// One item an edition adds to a <see cref="Slot"/>. <see cref="Create"/>
/// returns the platform object the slot expects (a UIElement for view slots,
/// a MenuFlyoutItemBase or a list of them for <see cref="Slot.TrayMenu"/>, a
/// <see cref="SidebarPage"/> for <see cref="Slot.SidebarItems"/>); Core stays UI-free.
/// </summary>
public sealed record SlotContribution(string Id, Func<SlotContext, object> Create);

/// <summary>
/// Where a contribution is being shown. Slots that are not about a zone get
/// <see cref="None"/>; zone slots (<see cref="Slot.ZoneDetailActions"/>,
/// <see cref="Slot.PurgeModes"/>) carry the zone and a few callbacks into the
/// screen that hosts them.
/// </summary>
public sealed record SlotContext
{
    public static readonly SlotContext None = new();

    public string? ZoneId { get; init; }
    public string? ZoneName { get; init; }

    /// <summary>Shows a message in the host screen's result banner (message, success).</summary>
    public Action<string, bool>? ReportResult { get; init; }

    /// <summary>Marks the host screen busy (true) or idle (false), so its own
    /// purge buttons are disabled while the contribution works.</summary>
    public Action<bool>? SetBusy { get; init; }

    /// <summary>
    /// Asks the user to confirm a zone-wide action with the app's own
    /// confirmation dialog (title, body, button label), honouring the user's
    /// confirmation setting. True when the action may go ahead.
    /// </summary>
    public Func<string, string, string, Task<bool>>? ConfirmZoneWide { get; init; }
}

/// <summary>
/// A page an edition adds to the sidebar: its label, a Segoe Fluent Icons
/// glyph, and the page itself (a UIElement), created when it is opened.
/// </summary>
public sealed record SidebarPage(string Title, string Glyph, Func<object> CreateContent);

/// <summary>A signed-in account as the app knows it (local id and label).</summary>
public sealed record HostAccount(string Id, string Label, string? CloudflareAccountId);

/// <summary>A favourite zone and the local account it belongs to (null for old favourites).</summary>
public sealed record HostFavorite(string ZoneId, string Name, string? AccountId);

/// <summary>An extra Cloudflare API token permission an edition needs (read-only).</summary>
public sealed record TokenPermission(string Group, string Name);

/// <summary>
/// What the app shares with an edition module. Deliberately small and
/// read-only: an edition never gets the token and never opens its own
/// connection; anything that talks to Cloudflare goes through the app's own
/// pipeline (pinning, kill switch, confirmation, history).
/// </summary>
public interface IHostContext
{
    string? ActiveAccountId { get; }
    IReadOnlyList<string> FavoriteZoneIds { get; }
    bool IsServiceDisabled { get; }
    string UiLanguage { get; }

    /// <summary>Authenticated zone-level requests through the app's pipeline.</summary>
    IZoneRequestSender ZoneRequests { get; }

    /// <summary>Adds an entry to the app's purge history.</summary>
    void RecordHistory(PurgeHistoryEntry entry);

    /// <summary>The app's purge history as it stands now (read-only copy).</summary>
    IReadOnlyList<PurgeHistoryEntry> GetHistory();

    /// <summary>True when the app runs on its built-in demo data (Debug only),
    /// so an edition can show its own sample data instead of calling Cloudflare.</summary>
    bool IsDemoMode { get; }

    /// <summary>The signed-in accounts.</summary>
    IReadOnlyList<HostAccount> Accounts { get; }

    /// <summary>Favourite zones with their owning account, in the user's order.</summary>
    IReadOnlyList<HostFavorite> Favorites { get; }

    /// <summary>An account's zones from the app's saved zone list (no network); empty when none is saved.</summary>
    IReadOnlyList<Zone> CachedZones(string accountId);

    /// <summary>When the account's saved zone list was fetched, or null.</summary>
    DateTimeOffset? CachedZonesFetchedAt(string accountId);

    /// <summary>Fetches an account's zones with that account's token and saves them, like opening the account does.</summary>
    Task<IReadOnlyList<Zone>> LoadZonesAsync(string accountId, CancellationToken ct = default);

    /// <summary>Zone-level requests made with a given account's token (any signed-in account, not only the active one).</summary>
    IZoneRequestSender ZoneRequestsFor(string accountId);

    /// <summary>The main window's XamlRoot (typed as object: Core is UI-free), to host a dialog; null when there is no window.</summary>
    object? DialogRoot { get; }

    /// <summary>Shows the main window and brings it to the front (it may be hidden in the tray).</summary>
    void BringToFront();

    /// <summary>Opens a zone in the main window, switching account when needed. False when it is not found.</summary>
    Task<bool> OpenZoneAsync(string accountId, string zoneId);

    /// <summary>Shows a page the edition contributed to <see cref="Slot.SidebarItems"/>, by contribution id.</summary>
    void ShowPage(string contributionId);
}

/// <summary>
/// The seam between the app and its edition. The open-source build links
/// <c>FlarePurge.EditionStub</c>, which implements this with no features.
/// Both the stub and any other edition expose
/// <c>FlarePurge.Edition.EditionModule.Create()</c>, so the app never needs
/// conditional compilation: which project is linked decides the edition.
/// </summary>
public interface IEdition
{
    EditionKind Kind { get; }

    Entitlement Entitlement { get; }

    event EventHandler? EntitlementChanged;

    /// <summary>Called once after the main window is shown.</summary>
    void Start(IHostContext host);

    /// <summary>Items for a slot; empty in the free edition.</summary>
    IReadOnlyList<SlotContribution> Contributions(Slot slot);

    /// <summary>Permissions to add to the token wizard; empty in the free edition.</summary>
    IReadOnlyList<TokenPermission> ExtraTokenPermissions();

    /// <summary>
    /// Price line for the About screen, or null to keep the app's own
    /// localized text (the free edition returns null).
    /// </summary>
    string? AboutPriceLabel();

    /// <summary>
    /// Handles a <c>flarepurge://</c> link whose route the app does not handle
    /// itself (the app has already checked it with
    /// <see cref="Links.DeepLinkParser"/>); false if not ours.
    /// </summary>
    bool HandleActivation(string argument);

    /// <summary>
    /// Handles a system activation the app does not handle itself (anything
    /// but a launch or a <c>flarepurge://</c> link). <paramref name="activation"/>
    /// is the platform's activated-event arguments object, passed on as soon
    /// as the activation arrives (on any thread) so its data can still be
    /// read; false if not ours.
    /// </summary>
    bool HandlePlatformActivation(object activation);
}
