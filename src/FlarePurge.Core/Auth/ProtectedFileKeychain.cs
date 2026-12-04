using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FlarePurge.Core.Json;

namespace FlarePurge.Core.Auth;

/// <summary>On-disk shape of <see cref="ProtectedFileKeychain"/>: slot → base64 DPAPI blob.</summary>
public sealed record ProtectedTokenFile(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("tokens")] Dictionary<string, string>? Tokens);

/// <summary>
/// Token store in the package's own LocalState folder (audit W-02, D2-DPAPI-local).
/// Each token is encrypted with <see cref="ITokenProtector"/> (DPAPI CurrentUser in
/// production) using 32 random bytes of app-private entropy kept next to it.
///
/// Why: <c>PasswordVault</c> in a full-trust packaged app is not isolated per app —
/// any process of the same user can enumerate it, it shows in Credential Manager,
/// it can roam with a Microsoft account and it most likely survives uninstall.
/// LocalState is deleted on uninstall and never roams; DPAPI ties the blobs to the
/// Windows user; the entropy means a generic "DPAPI-decrypt everything" sweep of
/// the user profile does not open them without also reading this folder.
/// Honest limit: malware running as the same user can still read both files —
/// that is the desktop threat model and no user-mode store avoids it.
/// </summary>
public sealed class ProtectedFileKeychain : IKeychainProvider
{
    public const string TokensFileName = "tokens.v1.json";
    public const string EntropyFileName = "token-entropy.bin";
    internal const int EntropyBytes = 32;

    private readonly string _tokensPath;
    private readonly string _entropyPath;
    private readonly ITokenProtector _protector;
    private readonly object _lock = new();

    public ProtectedFileKeychain(string directory, ITokenProtector protector)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _tokensPath = Path.Combine(directory, TokensFileName);
        _entropyPath = Path.Combine(directory, EntropyFileName);
    }

    public void Save(string token, string forAccount)
    {
        ArgumentException.ThrowIfNullOrEmpty(token);
        ArgumentException.ThrowIfNullOrEmpty(forAccount);
        lock (_lock)
        {
            // A corrupt file throws here instead of being overwritten: clobbering it
            // would silently lose every other account's token.
            var tokens = ReadTokens(throwOnCorrupt: true);
            var blob = _protector.Protect(Encoding.UTF8.GetBytes(token), GetOrCreateEntropy());
            tokens[forAccount] = Convert.ToBase64String(blob);
            WriteTokens(tokens);
        }
    }

    public string? LoadToken(string forAccount)
    {
        lock (_lock)
        {
            var tokens = ReadTokens(throwOnCorrupt: false);
            if (!tokens.TryGetValue(forAccount, out var b64)) return null;
            var entropy = ReadEntropy();
            if (entropy is null) return null;
            try
            {
                return Encoding.UTF8.GetString(_protector.Unprotect(Convert.FromBase64String(b64), entropy));
            }
            catch
            {
                return null; // other user, lost entropy, tampered blob: treat as absent.
            }
        }
    }

    public void Delete(string account)
    {
        lock (_lock)
        {
            var tokens = ReadTokens(throwOnCorrupt: false);
            if (tokens.Remove(account)) WriteTokens(tokens);
        }
    }

    public void DeleteAll()
    {
        lock (_lock)
        {
            if (File.Exists(_tokensPath)) File.Delete(_tokensPath);
        }
    }

    public IReadOnlyList<string> ListAccounts()
    {
        lock (_lock) { return ReadTokens(throwOnCorrupt: false).Keys.ToArray(); }
    }

    private Dictionary<string, string> ReadTokens(bool throwOnCorrupt)
    {
        if (!File.Exists(_tokensPath)) return new(StringComparer.Ordinal);
        try
        {
            using var stream = File.OpenRead(_tokensPath);
            var file = JsonSerializer.Deserialize(stream, CoreJsonContext.Default.ProtectedTokenFile);
            return new(file?.Tokens ?? new(), StringComparer.Ordinal);
        }
        catch (JsonException) when (!throwOnCorrupt)
        {
            return new(StringComparer.Ordinal);
        }
        catch (JsonException ex)
        {
            throw new IOException($"{TokensFileName} is unreadable; refusing to overwrite it.", ex);
        }
    }

    private void WriteTokens(Dictionary<string, string> tokens)
        => AtomicFile.Write(_tokensPath, stream =>
            JsonSerializer.Serialize(stream, new ProtectedTokenFile(1, tokens), CoreJsonContext.Default.ProtectedTokenFile));

    private byte[]? ReadEntropy()
    {
        if (!File.Exists(_entropyPath)) return null;
        var bytes = File.ReadAllBytes(_entropyPath);
        return bytes.Length == EntropyBytes ? bytes : null;
    }

    private byte[] GetOrCreateEntropy()
    {
        var existing = ReadEntropy();
        if (existing is not null) return existing;
        var fresh = RandomNumberGenerator.GetBytes(EntropyBytes);
        AtomicFile.Write(_entropyPath, stream => stream.Write(fresh));
        return fresh;
    }
}
