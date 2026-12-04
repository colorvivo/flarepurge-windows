namespace FlarePurge.Core.Auth;

/// <summary>
/// Encrypts token bytes at rest. The production implementation is
/// <see cref="DpapiTokenProtector"/> (Windows DPAPI, CurrentUser scope); tests use a
/// fake so the storage and migration logic can run on any OS.
/// </summary>
public interface ITokenProtector
{
    byte[] Protect(byte[] plaintext, byte[] entropy);

    /// <summary>Throws if the blob can't be decrypted (wrong user, wrong entropy, tampered).</summary>
    byte[] Unprotect(byte[] ciphertext, byte[] entropy);
}
