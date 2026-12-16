using System;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace MTile.Web.Pages;

// Account strip on the lobby menu (Plans/QUICK_MATCH_PLAN.md §1, §5): Google sign-in through
// wwwroot/account.js (window.mtileAccount), the chosen username, record and Elo. Guests never
// have to touch any of it. Every call is best-effort: if the scripts or Firebase are missing,
// the strip just stays in its signed-out state and the rest of the lobby works as before.
public partial class Index
{
    // ── DTOs (camelCase on the JS side; Blazor's web JSON options match case-insensitively) ──
    public sealed class AccountDto
    {
        public string Uid { get; set; } = "";
        public bool Google { get; set; }
        public string Name { get; set; } = "";   // "" = not chosen yet
        public string Tag { get; set; } = "";
        public int Wins { get; set; }
        public int Losses { get; set; }
        public int Draws { get; set; }
        public int Unfinished { get; set; }
        public double Elo { get; set; } = 1000;
        public int Games { get; set; }
        // Millisecond epoch or ISO string, whichever account.js sends; null/absent = now.
        public JsonElement CanRenameAt { get; set; }
    }

    public sealed class ProfileDto
    {
        public string Uid { get; set; } = "";
        public string Name { get; set; } = "";
        public string Tag { get; set; } = "";
        public int Wins { get; set; }
        public int Losses { get; set; }
        public int Draws { get; set; }
        public int Unfinished { get; set; }
        public double Elo { get; set; } = 1000;
        public int Games { get; set; }
    }

    private const int ProvisionalGames = 10;
    private static readonly Regex UsernamePattern = new("^[A-Za-z0-9_]{3,16}$");

    private AccountDto _account;
    private bool _accountInit;
    private bool _accountBusy;
    private string _accountError = "";
    private string _nameDraft = "";
    private bool _renaming;
    private bool _confirmDelete;

    private bool SignedInGoogle => _account != null && _account.Google;
    private bool NeedsUsername => SignedInGoogle && string.IsNullOrEmpty(_account.Name);
    private bool HasUsername => SignedInGoogle && !string.IsNullOrEmpty(_account.Name);

    // Elo rounded, with "?" while provisional (under 10 counted games).
    private static string EloText(double elo, int games)
        => $"{Math.Round(elo):0}{(games < ProvisionalGames ? "?" : "")}";

    private static string DisplayName(string name, string tag)
        => string.IsNullOrEmpty(name) ? "Guest" : string.IsNullOrEmpty(tag) ? name : name + "#" + tag;

    private string MyDisplayName => HasUsername ? DisplayName(_account.Name, _account.Tag) : "You";

    private DateTimeOffset? RenameAllowedAt
    {
        get
        {
            if (_account == null) return null;
            var e = _account.CanRenameAt;
            try
            {
                switch (e.ValueKind)
                {
                    case JsonValueKind.Number:
                        double ms = e.GetDouble();
                        return ms <= 0 ? null : DateTimeOffset.FromUnixTimeMilliseconds((long)ms);
                    case JsonValueKind.String:
                        return DateTimeOffset.TryParse(e.GetString(), out var t) ? t : null;
                }
            }
            catch { /* malformed: treat as allowed; the server rules still enforce it */ }
            return null;
        }
    }

    private bool CanRenameNow => RenameAllowedAt is not { } t || t <= DateTimeOffset.UtcNow;

    // Called once the lobby has rendered and Firebase is configured.
    private async Task InitAccountAsync()
    {
        if (_accountInit) return;
        _accountInit = true;
        try { await JsRuntime.InvokeVoidAsync("mtileAccount.init", SelfRef()); }
        catch (Exception ex) { Console.WriteLine("mtileAccount.init failed: " + ex.Message); }
        // Plan §5: finish matches remembered in localStorage from earlier visits.
        try { await JsRuntime.InvokeVoidAsync("mtileRecords.settlePending"); }
        catch (Exception ex) { Console.WriteLine("mtileRecords.settlePending failed: " + ex.Message); }
    }

    [JSInvokable]
    public void OnAccountChanged(AccountDto account)
    {
        if (_disposed) return;
        _account = account;
        if (account == null || !account.Google)
        {
            _renaming = false;
            _confirmDelete = false;
        }
        StateHasChanged();
    }

    private async Task SignInGoogleAsync()
    {
        if (_accountBusy) return;
        _accountBusy = true;
        _accountError = "";
        try
        {
            // No await before this call: the Google popup needs the click's user activation.
            await JsRuntime.InvokeVoidAsync("mtileAccount.signInGoogle");
        }
        catch (Exception ex) { _accountError = FriendlyAccountError(ex, "Sign-in didn't complete."); }
        finally { _accountBusy = false; }
    }

    private async Task SaveNameAsync()
    {
        if (_accountBusy) return;
        var name = (_nameDraft ?? "").Trim();
        if (!UsernamePattern.IsMatch(name))
        {
            _accountError = "Use 3 to 16 letters, numbers or underscores.";
            return;
        }
        _accountBusy = true;
        _accountError = "";
        try
        {
            await JsRuntime.InvokeVoidAsync("mtileAccount.setName", name);
            _renaming = false;
            _nameDraft = "";
        }
        catch (Exception ex) { _accountError = FriendlyAccountError(ex, "Couldn't save that name."); }
        finally { _accountBusy = false; }
    }

    private async Task OnNameKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Enter") await SaveNameAsync();
    }

    private void StartRename()
    {
        if (!CanRenameNow) return;
        _renaming = true;
        _confirmDelete = false;
        _accountError = "";
        _nameDraft = _account?.Name ?? "";
    }

    private void CancelRename()
    {
        _renaming = false;
        _accountError = "";
        _nameDraft = "";
    }

    private async Task SignOutAsync()
    {
        if (_accountBusy) return;
        _accountBusy = true;
        _accountError = "";
        try { await JsRuntime.InvokeVoidAsync("mtileAccount.signOut"); }
        catch (Exception ex) { _accountError = FriendlyAccountError(ex, "Couldn't sign out."); }
        finally { _accountBusy = false; }
    }

    private async Task DeleteAccountAsync()
    {
        if (_accountBusy) return;
        _accountBusy = true;
        _accountError = "";
        try
        {
            await JsRuntime.InvokeVoidAsync("mtileAccount.deleteAccount");
            _confirmDelete = false;
        }
        catch (Exception ex) { _accountError = FriendlyAccountError(ex, "Couldn't delete the account."); }
        finally { _accountBusy = false; }
    }

    // account.js rejects with friendly Errors; this only trims the JS stack and covers the
    // case where the script never loaded.
    private static string FriendlyAccountError(Exception ex, string fallback)
    {
        var msg = CleanJsMessage(ex);
        if (msg.Contains("mtileAccount", StringComparison.Ordinal) || msg.Contains("undefined", StringComparison.Ordinal))
            return "Accounts are not available right now. You can still play as a guest.";
        return string.IsNullOrWhiteSpace(msg) ? fallback : msg;
    }
}
