using System;

namespace FlarePurge.Core.Edition;

/// <summary>
/// State of an optional subscription. The free edition is always
/// <see cref="NotApplicable"/>.
/// </summary>
public abstract record Entitlement
{
    private Entitlement() { }

    public sealed record NotApplicable : Entitlement;
    public sealed record Unknown : Entitlement;
    public sealed record Trial(DateTimeOffset Until) : Entitlement;
    public sealed record Active(DateTimeOffset? RenewsAt) : Entitlement;
    public sealed record Grace(DateTimeOffset Until) : Entitlement;
    public sealed record BillingRetry : Entitlement;
    public sealed record Expired : Entitlement;
    public sealed record Revoked : Entitlement;

    /// <summary>True when paid features may be used.</summary>
    public bool Unlocks => this is Trial or Active or Grace;
}
