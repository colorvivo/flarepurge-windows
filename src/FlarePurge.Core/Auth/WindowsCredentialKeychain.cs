using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Windows.Security.Credentials;

namespace FlarePurge.Core.Auth;

// Token store backed by the Windows Credential Locker (PasswordVault).
//
// What it really guarantees (corrected in the Dec 2026 audit, W-02):
// - Entries are encrypted at rest with DPAPI bound to the Windows user profile;
//   another Windows user on the same machine cannot read them.
// - It is NOT isolated per app. FlarePurge is a full-trust (runFullTrust)
//   packaged app, so any process running as the same user can enumerate and
//   read entries under our resource name, and they appear in Credential Manager.
// - Credential Locker entries can roam to other devices signed in with the same
//   Microsoft account, depending on the user's sync settings. This is NOT the
//   iOS "ThisDeviceOnly" behaviour and it is not an opt-in we control.
// - Entries live outside the package container, so they most likely survive an
//   uninstall (to be confirmed in the VM).
//
// ProtectedFileKeychain (DPAPI + app entropy in the package's LocalState) is the
// replacement, behind DependencyInjection.UseDpapiTokenStore until verified.
//
// Requires Package Identity (MSIX). Tests use EphemeralKeychain instead.
public sealed class WindowsCredentialKeychain : IKeychainProvider
{
    private const string Resource = "com.colorvivo.flarepurge";
    private readonly PasswordVault _vault = new();

    public void Save(string token, string forAccount)
    {
        TryDelete(forAccount);
        _vault.Add(new PasswordCredential(Resource, forAccount, token));
    }

    public string? LoadToken(string forAccount)
    {
        try
        {
            var credential = _vault.Retrieve(Resource, forAccount);
            credential.RetrievePassword();
            return credential.Password;
        }
        catch (COMException)
        {
            return null;
        }
    }

    public void Delete(string account) => TryDelete(account);

    public void DeleteAll()
    {
        try
        {
            foreach (var credential in _vault.FindAllByResource(Resource).ToArray())
                _vault.Remove(credential);
        }
        catch (COMException)
        {
            // Vault is empty — nothing to remove.
        }
    }

    public IReadOnlyList<string> ListAccounts()
    {
        try
        {
            return _vault.FindAllByResource(Resource).Select(c => c.UserName).ToArray();
        }
        catch (COMException)
        {
            return [];
        }
    }

    private void TryDelete(string account)
    {
        try
        {
            var credential = _vault.Retrieve(Resource, account);
            _vault.Remove(credential);
        }
        catch (COMException)
        {
            // Entry did not exist — nothing to remove.
        }
    }
}
