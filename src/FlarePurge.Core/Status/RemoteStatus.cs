using System.Text.Json.Serialization;

namespace FlarePurge.Core.Status;

// Only `disabled` drives behaviour. `message` is still parsed (the document is
// shared with the Apple and Android apps) but Windows never shows it: an
// unsigned, server-supplied string under the app's own "disabled" header is a
// ready-made phishing surface (audit W-01). The kill-switch screen uses fixed,
// localized text instead. Other keys (e.g. `cert_pinning_enabled`) are ignored
// on purpose: Windows' pinning cannot be switched off remotely (audit W-10).
public sealed record RemoteStatus(
    [property: JsonPropertyName("disabled")] bool Disabled = false,
    [property: JsonPropertyName("message")] string? Message = null)
{
    public static readonly RemoteStatus Enabled = new();
    public bool IsEnabled => !Disabled;
}
