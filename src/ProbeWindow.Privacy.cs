using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

internal sealed partial class ProbeWindow
{
    private static readonly string SessionIdentityScript = File.ReadAllText(AssetPath("session-identity.js"));
    private const string SignedOutSession = "signed-out";
    private readonly Dictionary<string, HiddenChat> hiddenChats = new Dictionary<string, HiddenChat>();
    private string HiddenChatsPath { get { return Path.Combine(dataDirectory, "hidden-chats.dat"); } }
    private string LegacyAccountsPath { get { return Path.Combine(dataDirectory, "accounts.json"); } }

    private T ReadProtected<T>(string path)
    {
        var plain = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        try { return json.Deserialize<T>(Encoding.UTF8.GetString(plain)); }
        finally { Array.Clear(plain, 0, plain.Length); }
    }

    private void WriteProtected<T>(string path, T value)
    {
        var plain = Encoding.UTF8.GetBytes(json.Serialize(value));
        try
        {
            ClientDirectory.WriteFile(path, ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser));
        }
        finally
        {
            Array.Clear(plain, 0, plain.Length);
        }
    }

    private List<Account> LoadAccounts()
    {
        bool migrate = !File.Exists(AccountsPath) && File.Exists(LegacyAccountsPath);
        var saved = migrate ? json.Deserialize<List<Account>>(File.ReadAllText(LegacyAccountsPath)) :
            File.Exists(AccountsPath) ? ReadProtected<List<Account>>(AccountsPath) : new List<Account>();
        if (saved == null || saved.Any(account => account == null || account.Id == null ||
            !Regex.IsMatch(account.Id, @"\A[0-9a-f]{32}\z") || account.Service == null || !ServiceUrls.ContainsKey(account.Service)) ||
            saved.Select(account => account.Id).Distinct().Count() != saved.Count)
            throw new InvalidDataException("Не удалось прочитать список учётных записей.");
        if (migrate) WriteProtected(AccountsPath, saved);
        File.Delete(LegacyAccountsPath);
        File.Delete(LegacyAccountsPath + ".tmp");
        return saved;
    }

    private static async Task DisableCredentialStorage(CoreWebView2 core, bool clear)
    {
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        if (clear)
            await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.PasswordAutosave |
                CoreWebView2BrowsingDataKinds.GeneralAutofill);
    }

    private async Task CleanLegacyShellStorage(CoreWebView2 core)
    {
        var migrated = Path.Combine(dataDirectory, "shell-storage-v2");
        if (File.Exists(migrated)) return;
        // The old list has no verified owner. Preserve only non-sensitive display preferences.
        var preferences = await core.ExecuteScriptAsync("Object.fromEntries(['theme','follow-client','inbox-hidden-categories','account-colors']" +
            ".map(key => [key, localStorage.getItem(key)]).filter(([, value]) => value !== null))");
        await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.LocalStorage);
        if (preferences != "null")
            await core.ExecuteScriptAsync("Object.entries(" + preferences + ").forEach(([key,value]) => localStorage.setItem(key,value))");
        File.WriteAllText(migrated, "2");
    }

    private void LoadHiddenChats()
    {
        if (!File.Exists(HiddenChatsPath)) return;
        foreach (var item in ReadProtected<HiddenChat[]>(HiddenChatsPath) ?? new HiddenChat[0])
        {
            if (item != null && item.Key != null && item.AccountId != null && item.SessionKey != null)
                hiddenChats[item.Key] = item;
        }
    }

    private string ChatKey(Activity item)
    {
        return item.Peer == null || item.View.SessionKey == null || !item.View.SessionVerified ? null :
            HashSession(item.View.SessionKey, item.Peer);
    }

    private bool IsCurrentHiddenChat(HiddenChat item)
    {
        AccountView view;
        return views.TryGetValue(item.AccountId, out view) && view.SessionVerified && view.SessionKey == item.SessionKey;
    }

    private void ChangeHiddenChats(string[] ids, string restoreKey)
    {
        var next = new Dictionary<string, HiddenChat>(hiddenChats);
        if (restoreKey != null)
        {
            HiddenChat item;
            if (next.TryGetValue(restoreKey, out item) && IsCurrentHiddenChat(item)) next.Remove(restoreKey);
        }
        else
        {
            var events = new HashSet<string>(ids ?? new string[0]);
            foreach (var item in activity.Where(entry => events.Contains(entry.Id)))
            {
                var key = ChatKey(item);
                if (key != null) next[key] = new HiddenChat { Key = key, AccountId = item.View.Account.Id,
                    SessionKey = item.View.SessionKey, Title = item.Title };
            }
        }
        WriteProtected(HiddenChatsPath, next.Values.ToArray());
        hiddenChats.Clear();
        foreach (var pair in next) hiddenChats.Add(pair.Key, pair.Value);
        PublishState();
    }

    private static string HashSession(string accountId, string principal)
    {
        using (var hash = SHA256.Create())
            return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(accountId + ":" + principal)));
    }

    private async Task<string> ReadSessionKey(AccountView view, CoreWebView2 core)
    {
        if (test) return HashSession(view.Account.Id, "fixture");
        var result = await core.ExecuteScriptAsync(SessionIdentityScript + "(" + json.Serialize(view.Account.Service) + ")");
        string principal = json.Deserialize<string>(result);
        if (principal == SignedOutSession) return SignedOutSession;
        return principal != null && Regex.IsMatch(principal, @"\A[1-9][0-9]{0,19}\z") ?
            HashSession(view.Account.Id, principal) : null;
    }

    private void UpdateSession(AccountView view, string key)
    {
        var previous = view.SessionKey;
        if (previous != key)
        {
            ForgetSessionActivity(view);
            view.SessionRevision++;
            view.SessionKey = key;
            LoadInboxForSession(view);
            ScheduleInboxCache();
        }
        if (!view.SessionVerified || previous != key)
        {
            view.SessionVerified = true;
            PublishState();
        }
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (activity.RemoveAll(item => item.View == view && item.Cached && item.CacheExpiresAt <= now) > 0)
        {
            ScheduleInboxCache();
            PublishState();
        }
    }

    private void EndSession(AccountView view)
    {
        bool hadState = view.SessionVerified || view.SessionKey != null;
        bool hadCache = cachedChats.Remove(view.Account.Id);
        if (!hadState && !hadCache) return;
        ForgetSessionActivity(view);
        view.SessionRevision++;
        view.SessionKey = null;
        view.SessionVerified = false;
        ScheduleInboxCache();
        PublishState();
    }

    private static bool IsSignInPage(Uri address)
    {
        return Regex.IsMatch(address.AbsolutePath, @"\A/(?:login|logout|register|auth|login\.php)(?:/|\z)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private void LoadInboxForSession(AccountView view)
    {
        CachedChat[] group;
        if (!cachedChats.TryGetValue(view.Account.Id, out group)) return;
        cachedChats.Remove(view.Account.Id);
        if (view.SessionKey == null) return;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var saved in group.Where(chat => chat.SessionKey == view.SessionKey && chat.ExpiresAt > now &&
            IsChatPeer(view.Account.Service, chat.Peer)))
        {
            var entry = GetActivity(view, saved.Peer, saved.Kind);
            entry.Title = saved.Title;
            entry.SentAt = saved.SentAt;
            entry.SortTime = saved.SortTime;
            entry.CacheExpiresAt = saved.ExpiresAt;
            entry.Cached = true;
        }
    }

    private void ForgetSessionActivity(AccountView view)
    {
        foreach (var item in activity.Where(entry => entry.View == view).ToArray())
        {
            activity.Remove(item);
            CloseNotification(item);
        }
        view.DocumentRevision++;
        view.ChatSnapshot = null;
        view.PrimaryChatPeers = null;
        if (backgroundAccount == view) DiscardBackgroundBrowser(backgroundBrowser);
    }

    private sealed class HiddenChat
    {
        public string Key { get; set; }
        public string AccountId { get; set; }
        public string SessionKey { get; set; }
        public string Title { get; set; }
    }
}
