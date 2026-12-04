namespace FlarePurge.Core.Api;

/// <summary>Why Cloudflare did not accept a token.</summary>
public enum TokenProblem
{
    /// <summary>Not recognised: mistyped, deleted or revoked (any 401, or a 403 whose token fails /user/tokens/verify).</summary>
    Invalid,
    /// <summary>/user/tokens/verify reports status "expired".</summary>
    Expired,
    /// <summary>/user/tokens/verify reports status "disabled".</summary>
    Revoked
}
