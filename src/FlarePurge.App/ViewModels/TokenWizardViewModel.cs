using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlarePurge.App.Localization;
using FlarePurge.Core.Api;
using FlarePurge.Core.Auth;

namespace FlarePurge.App.ViewModels;

public sealed partial class TokenWizardViewModel : ObservableObject
{
    private readonly ITokenValidator _validator;
    private readonly IKeychainProvider _keychain;
    private readonly IAccountStore _store;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private string _token = string.Empty;

    [ObservableProperty]
    private string _label = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _succeeded;

    [ObservableProperty]
    private string _successSummary = string.Empty;

    public TokenWizardViewModel(
        ITokenValidator validator, IKeychainProvider keychain, IAccountStore store,
        FlarePurge.Core.Edition.IEdition edition)
    {
        _validator = validator;
        _keychain = keychain;
        _store = store;
        // Read-only permissions an edition adds on top of Zone:Read + Cache
        // Purge. Empty in the free edition, so nothing extra is shown.
        ExtraPermissionsText = string.Join(Environment.NewLine,
            edition.ExtraTokenPermissions().Select(p => $"{p.Group} · {p.Name}"));
    }

    public string ExtraPermissionsText { get; }

    public bool HasExtraPermissions => ExtraPermissionsText.Length > 0;

    public bool IsIdle => !IsBusy && !Succeeded;
    public bool HasError => !string.IsNullOrEmpty(StatusMessage);

    public event EventHandler? TokenSaved;

    [RelayCommand]
    private async Task AddTokenAsync()
    {
        var trimmed = Token.Trim();
        if (trimmed.Length == 0) return;

        IsBusy = true;
        StatusMessage = string.Empty;

        try
        {
            var result = await _validator.ValidateAsync(trimmed).ConfigureAwait(true);
            PersistAccount(trimmed, result);
            SuccessSummary = FormatSummary(result);
            Succeeded = true;
            // G1: drop the plaintext token from the view-model once it's safely in the
            // vault, so it doesn't linger in memory (or reappear if the view is reused).
            Token = string.Empty;
            TokenSaved?.Invoke(this, EventArgs.Empty);
        }
        catch (CloudflareApiException ex)
        {
            StatusMessage = ex.Error.UserMessage;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void PersistAccount(string token, TokenValidationResult validation)
    {
        var localId = Guid.NewGuid().ToString("N");
        var cfAccountId = validation.Accounts.FirstOrDefault()?.Id;
        var userLabel = Label.Trim();
        var label = userLabel.Length > 0
            ? userLabel
            : (validation.Accounts.FirstOrDefault()?.Name ?? "Cloudflare");

        _keychain.Save(token, localId);

        var accounts = new List<StoredAccount>(_store.LoadAccounts())
        {
            new(localId, cfAccountId, label, localId, DateTimeOffset.UtcNow,
                AccountDetails.NamesFrom(validation.Accounts.Select(a => a.Name))),
        };
        _store.SaveAccounts(accounts);
        _store.SetActiveAccountId(localId);
    }

    private static string FormatSummary(TokenValidationResult validation)
    {
        if (validation.Accounts.Count == 0)
            return L.S("tokenWizard_success_body");
        if (validation.Accounts.Count == 1)
            return validation.Accounts[0].Name;
        return L.Format("accountPurge_menuOne", $"{validation.Accounts.Count}");
    }
}
