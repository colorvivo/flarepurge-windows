using System;
using System.Collections.Generic;
using FlarePurge.Core.Edition;

namespace FlarePurge.Edition;

/// <summary>Entry point the app calls; every edition module exposes the same one.</summary>
public static class EditionModule
{
    public static IEdition Create() => new FreeEdition();
}

/// <summary>The free, open-source edition: complete app, no extras, nothing to buy.</summary>
public sealed class FreeEdition : IEdition
{
    public EditionKind Kind => EditionKind.Free;

    public Entitlement Entitlement { get; } = new Entitlement.NotApplicable();

    // Never raised: the free edition's entitlement never changes.
    public event EventHandler? EntitlementChanged { add { } remove { } }

    public void Start(IHostContext host) { }

    public IReadOnlyList<SlotContribution> Contributions(Slot slot) => [];

    public IReadOnlyList<TokenPermission> ExtraTokenPermissions() => [];

    public string? AboutPriceLabel() => null;

    public bool HandleActivation(string argument) => false;

    public bool HandlePlatformActivation(object activation) => false;
}
