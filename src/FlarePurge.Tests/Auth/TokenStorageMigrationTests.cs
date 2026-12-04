using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FlarePurge.Core.Auth;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Auth;

/// <summary>Runs only on Windows (DPAPI); reported as skipped elsewhere.</summary>
public sealed class WindowsOnlyFactAttribute : FactAttribute
{
    public WindowsOnlyFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "DPAPI exists only on Windows — run in the VM.";
    }
}

// Audit W-02: DPAPI-in-LocalState token store + migration away from PasswordVault.
public class TokenStorageMigrationTests : IDisposable
{
    /// <summary>Reversible stand-in for DPAPI: XOR with the entropy plus a marker,
    /// and it fails on the wrong entropy, like the real thing.</summary>
    private sealed class FakeProtector : ITokenProtector
    {
        public List<byte[]> EntropiesSeen { get; } = new();
        public bool FailProtect { get; set; }

        public byte[] Protect(byte[] plaintext, byte[] entropy)
        {
            if (FailProtect) throw new CryptographicException("boom");
            EntropiesSeen.Add(entropy);
            return new byte[] { 0xFE }.Concat(Xor(plaintext, entropy)).Concat(entropy.Take(4)).ToArray();
        }

        public byte[] Unprotect(byte[] ciphertext, byte[] entropy)
        {
            if (ciphertext.Length < 5 || ciphertext[0] != 0xFE || !ciphertext[^4..].SequenceEqual(entropy.Take(4)))
                throw new CryptographicException("bad blob or entropy");
            return Xor(ciphertext[1..^4], entropy);
        }

        private static byte[] Xor(byte[] data, byte[] key)
            => data.Select((b, i) => (byte)(b ^ key[i % key.Length])).ToArray();
    }

    /// <summary>Target store that accepts writes but loses them (round-trip check).</summary>
    private sealed class LossyKeychain : IKeychainProvider
    {
        public void Save(string token, string forAccount) { }
        public string? LoadToken(string forAccount) => null;
        public void Delete(string account) { }
        public void DeleteAll() { }
        public IReadOnlyList<string> ListAccounts() => [];
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fp-tokens-" + Guid.NewGuid().ToString("N"));
    private readonly FakeProtector _protector = new();

    public TokenStorageMigrationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private ProtectedFileKeychain NewStore() => new(_dir, _protector);

    private static EphemeralKeychain Legacy(params (string Slot, string Token)[] entries)
    {
        var k = new EphemeralKeychain();
        foreach (var (slot, token) in entries) k.Save(token, slot);
        return k;
    }

    // ── ProtectedFileKeychain ───────────────────────────────────────────────

    [Fact]
    public void FileStore_RoundTripsAndPersistsAcrossInstances()
    {
        NewStore().Save("secret-token-A", "slot-a");

        var reopened = NewStore();
        reopened.LoadToken("slot-a").Should().Be("secret-token-A");
        reopened.ListAccounts().Should().Equal("slot-a");
    }

    [Fact]
    public void FileStore_NeverWritesThePlaintextToken_AndUses32BytesOfEntropy()
    {
        NewStore().Save("secret-token-A", "slot-a");

        File.ReadAllText(Path.Combine(_dir, ProtectedFileKeychain.TokensFileName))
            .Should().NotContain("secret-token-A");
        File.ReadAllBytes(Path.Combine(_dir, ProtectedFileKeychain.EntropyFileName))
            .Should().HaveCount(32);
        _protector.EntropiesSeen.Should().ContainSingle().Which.Should().HaveCount(32);
    }

    [Fact]
    public void FileStore_ReusesTheSameEntropy()
    {
        var store = NewStore();
        store.Save("t1", "s1");
        store.Save("t2", "s2");

        _protector.EntropiesSeen[0].Should().Equal(_protector.EntropiesSeen[1]);
    }

    [Fact]
    public void FileStore_LostEntropy_ReadsAsAbsent()
    {
        NewStore().Save("t1", "s1");
        File.Delete(Path.Combine(_dir, ProtectedFileKeychain.EntropyFileName));

        NewStore().LoadToken("s1").Should().BeNull();
    }

    [Fact]
    public void FileStore_DeleteAndDeleteAll()
    {
        var store = NewStore();
        store.Save("t1", "s1");
        store.Save("t2", "s2");

        store.Delete("s1");
        store.ListAccounts().Should().Equal("s2");
        store.LoadToken("s1").Should().BeNull();

        store.DeleteAll();
        store.ListAccounts().Should().BeEmpty();
    }

    [Fact]
    public void FileStore_CorruptFile_ReadsEmpty_ButSaveRefusesToClobberIt()
    {
        var path = Path.Combine(_dir, ProtectedFileKeychain.TokensFileName);
        File.WriteAllText(path, "{ not json");
        var store = NewStore();

        store.LoadToken("s1").Should().BeNull();
        store.ListAccounts().Should().BeEmpty();
        store.Invoking(s => s.Save("t1", "s1")).Should().Throw<IOException>();
        File.ReadAllText(path).Should().Be("{ not json");
    }

    // ── KeychainMigration ───────────────────────────────────────────────────

    [Fact]
    public void Migration_MovesEveryTokenAndEmptiesTheLegacyStore()
    {
        var legacy = Legacy(("s1", "t1"), ("s2", "t2"));
        var target = NewStore();

        var result = KeychainMigration.Migrate(legacy, target);

        result.Should().Be(new KeychainMigration.Result(Migrated: 2, AlreadyPresent: 0, Failed: 0));
        target.LoadToken("s1").Should().Be("t1");
        target.LoadToken("s2").Should().Be("t2");
        legacy.ListAccounts().Should().BeEmpty();
    }

    [Fact]
    public void Migration_IsIdempotent()
    {
        var legacy = Legacy(("s1", "t1"));
        var target = NewStore();
        KeychainMigration.Migrate(legacy, target);

        var second = KeychainMigration.Migrate(legacy, target);

        second.Should().Be(new KeychainMigration.Result(0, 0, 0));
        target.LoadToken("s1").Should().Be("t1");
    }

    [Fact]
    public void Migration_WriteFailure_KeepsTheLegacyToken()
    {
        var legacy = Legacy(("s1", "t1"));
        _protector.FailProtect = true;

        var result = KeychainMigration.Migrate(legacy, NewStore());

        result.Failed.Should().Be(1);
        legacy.LoadToken("s1").Should().Be("t1");
    }

    [Fact]
    public void Migration_WriteThatDoesNotRoundTrip_KeepsTheLegacyToken()
    {
        var legacy = Legacy(("s1", "t1"));

        var result = KeychainMigration.Migrate(legacy, new LossyKeychain());

        result.Failed.Should().Be(1);
        legacy.LoadToken("s1").Should().Be("t1");
    }

    [Fact]
    public void Migration_SlotAlreadyInTarget_KeepsTargetValueAndDropsStaleLegacy()
    {
        var target = NewStore();
        target.Save("newer", "s1");
        var legacy = Legacy(("s1", "stale"));

        var result = KeychainMigration.Migrate(legacy, target);

        result.AlreadyPresent.Should().Be(1);
        target.LoadToken("s1").Should().Be("newer");
        legacy.ListAccounts().Should().BeEmpty();
    }

    [Fact]
    public void Migration_PartialFailureThenRetry_Completes()
    {
        var legacy = Legacy(("s1", "t1"));
        _protector.FailProtect = true;
        KeychainMigration.Migrate(legacy, NewStore());

        _protector.FailProtect = false;
        var retry = KeychainMigration.Migrate(legacy, NewStore());

        retry.Migrated.Should().Be(1);
        NewStore().LoadToken("s1").Should().Be("t1");
        legacy.ListAccounts().Should().BeEmpty();
    }

    // ── FallbackKeychain ────────────────────────────────────────────────────

    [Fact]
    public void Fallback_ReadsLegacyWhenPrimaryLacksTheSlot()
    {
        var keychain = new FallbackKeychain(NewStore(), Legacy(("s1", "t1")));

        keychain.LoadToken("s1").Should().Be("t1");
        keychain.ListAccounts().Should().Equal("s1");
    }

    [Fact]
    public void Fallback_SaveWritesPrimaryAndRemovesLegacyCopy()
    {
        var legacy = Legacy(("s1", "old"));
        var primary = NewStore();
        var keychain = new FallbackKeychain(primary, legacy);

        keychain.Save("new", "s1");

        primary.LoadToken("s1").Should().Be("new");
        legacy.LoadToken("s1").Should().BeNull();
        keychain.LoadToken("s1").Should().Be("new");
    }

    [Fact]
    public void Fallback_DeleteRemovesFromBothAndListIsDistinctUnion()
    {
        var legacy = Legacy(("s1", "t1"), ("s2", "t2"));
        var primary = NewStore();
        primary.Save("t1", "s1");
        var keychain = new FallbackKeychain(primary, legacy);

        keychain.ListAccounts().Should().BeEquivalentTo("s1", "s2");

        keychain.Delete("s1");
        keychain.LoadToken("s1").Should().BeNull();
        keychain.ListAccounts().Should().Equal("s2");
    }

    [Fact]
    public void Reconciler_WorksThroughTheFallbackKeychain()
    {
        var accountsPath = Path.Combine(_dir, "accounts.v1.json");
        var store = new JsonAccountStore(accountsPath);
        store.SaveAccounts(new[] { new StoredAccount("id1", null, "acc", "s1", DateTimeOffset.UtcNow) });
        var keychain = new FallbackKeychain(NewStore(), Legacy(("s1", "t1"), ("orphan", "t2")));

        KeychainReconciler.Reconcile(store, keychain).Should().Be(1);
        keychain.ListAccounts().Should().Equal("s1");
    }

    // ── Real DPAPI (Windows VM only) ────────────────────────────────────────

    [WindowsOnlyFact]
    public void Dpapi_RoundTrips_AndRejectsTheWrongEntropy()
    {
        var dpapi = new DpapiTokenProtector();
        var entropy = RandomNumberGenerator.GetBytes(32);
        var plain = Encoding.UTF8.GetBytes("dpapi-token-123");

        var blob = dpapi.Protect(plain, entropy);

        blob.Should().NotBeEquivalentTo(plain);
        dpapi.Unprotect(blob, entropy).Should().Equal(plain);
        dpapi.Invoking(d => d.Unprotect(blob, RandomNumberGenerator.GetBytes(32)))
            .Should().Throw<CryptographicException>();
    }

    [WindowsOnlyFact]
    public void Dpapi_FileStoreAndMigration_EndToEnd()
    {
        var legacy = Legacy(("s1", "t1"));
        var target = new ProtectedFileKeychain(_dir, new DpapiTokenProtector());

        KeychainMigration.Migrate(legacy, target).Migrated.Should().Be(1);

        new ProtectedFileKeychain(_dir, new DpapiTokenProtector()).LoadToken("s1").Should().Be("t1");
        File.ReadAllText(Path.Combine(_dir, ProtectedFileKeychain.TokensFileName)).Should().NotContain("t1\"");
    }
}
