using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal sealed partial class ProbeWindow : Form
{
    private const string ShellOrigin = "https://shell.agrmes.test";
    private const string FixtureOrigin = "https://fixture.agrmes.test";
    private const int UnroutedActivityLimit = 100;
    private static readonly Dictionary<string, string> ServiceUrls = new Dictionary<string, string>
    {
        { "Telegram", "https://web.telegram.org/k/" },
        { "ВКонтакте", "https://vk.com/im" },
        { "Discord", "https://discord.com/app" }
    };

    private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
    private readonly Dictionary<string, AccountView> views = new Dictionary<string, AccountView>();
    private readonly List<Activity> activity = new List<Activity>();
    private readonly long inboxStartedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private readonly System.Windows.Forms.Timer chatListTimer = new System.Windows.Forms.Timer { Interval = 750 };
    private readonly System.Windows.Forms.Timer cacheTimer = new System.Windows.Forms.Timer { Interval = 2000 };
    private readonly SemaphoreSlim startupSlots = new SemaphoreSlim(3);
    private static readonly string ChatListScan = File.ReadAllText(AssetPath("chat-list-scan.js"));
    private static readonly string TelegramOpenChat = File.ReadAllText(AssetPath("telegram-open-chat.js"));
    private static readonly Dictionary<string, string> ChatListRoots = new Dictionary<string, string>
    {
        { "Telegram", "#column-left .chatlist" },
        { "ВКонтакте", "#filters__all, [role=list][id^=folders__], .im-page--dialogs" },
        { "Discord", "#channels, nav, [role=navigation], [class*=privateChannels], [data-list-id=guildsnav]" }
    };
    private readonly Dictionary<string, string> chatListScripts = new Dictionary<string, string>
    {
        { "Telegram", File.ReadAllText(AssetPath("telegram-chat-list.js")) },
        { "ВКонтакте", File.ReadAllText(AssetPath("vk-chat-list.js")) },
        { "Discord", File.ReadAllText(AssetPath("discord-chat-list.js")) }
    };
    private readonly Dictionary<string, string> chatListScanScripts;
    private static readonly Dictionary<string, string> ChatListRows = new Dictionary<string, string>
    {
        { "Telegram", "#column-left .chatlist [data-peer-id]" },
        { "ВКонтакте", "[data-testid=vkme_convo_list_item], ._im_dialog, [data-testid=conversation-list-item], [class*=ConversationListItem__root], [class*=ConversationListItem_root], a[href*='/im?sel='], a[href*='/im?peer=']" },
        { "Discord", "[class*=privateChannels] a[href^='/channels/@me/'], nav a[href^='/channels/@me/'], #channels a[href^='/channels/']" }
    };
    private WebView2 shell = new WebView2 { Dock = DockStyle.Fill };
    private readonly Panel browserHost = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(32, 31, 27) };
    private readonly Label workspaceTitle = new Label();
    private readonly TableLayoutPanel layout = new TableLayoutPanel();
    private readonly string dataDirectory;
    private readonly bool test;
    private readonly string notificationLog;
    private CoreWebView2Environment accountEnvironment;
    private List<Account> accounts;
    private AccountView selected;
    private AccountView displayed;
    private int selectionSequence;
    private WebView2 backgroundBrowser;
    private AccountView backgroundAccount;
    private bool backgroundReady;
    private bool buildingBackgroundBrowser;
    private DateTime backgroundStartAfter;
    private bool shellReady;
    private bool cacheDirty;
    private readonly Dictionary<string, CachedChat[]> cachedChats = new Dictionary<string, CachedChat[]>();
    private bool publishPending;

    public ProbeWindow(string dataDirectory, bool test, string notificationLog)
    {
        chatListScanScripts = chatListScripts.ToDictionary(pair => pair.Key, pair =>
            "(" + ChatListScan + ")(" + json.Serialize(ChatListRoots[pair.Key]) + ", " + json.Serialize(ChatListRows[pair.Key]) +
            ", () => " + pair.Value.Trim().TrimEnd(';') + ", ");
        this.dataDirectory = dataDirectory;
        this.test = test;
        this.notificationLog = notificationLog;
        Text = "Центр сообщений";
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition = FormStartPosition.CenterScreen;
        var workArea = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(1680, workArea.Width), Math.Min(900, workArea.Height));
        MinimumSize = new Size(Math.Min(960, workArea.Width), Math.Min(560, workArea.Height));
        if (!test) WindowState = FormWindowState.Maximized;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Color.FromArgb(92, 88, 80);
        workspaceTitle.Text = "Выберите аккаунт";
        workspaceTitle.Dock = DockStyle.Top;
        workspaceTitle.Height = 64;
        workspaceTitle.Padding = new Padding(22, 0, 12, 0);
        workspaceTitle.Font = new Font("Segoe UI", 12, FontStyle.Bold);
        workspaceTitle.TextAlign = ContentAlignment.MiddleLeft;

        layout.Dock = DockStyle.Fill;
        layout.ColumnCount = 2;
        layout.RowCount = 1;
        layout.Margin = Padding.Empty;
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 400));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var workspace = new Panel { Dock = DockStyle.Fill, Margin = new Padding(1, 0, 0, 0) };
        workspace.Controls.Add(browserHost);
        workspace.Controls.Add(workspaceTitle);
        shell.Margin = Padding.Empty;
        layout.Controls.Add(shell, 0, 0);
        layout.Controls.Add(workspace, 1, 0);
        Controls.Add(layout);
        ApplyTheme("dark");
        layout.ClientSizeChanged += (sender, args) => UpdateSidebarWidth();
        browserHost.ClientSizeChanged += (sender, args) =>
        {
            foreach (var view in views.Values) FitAccountView(view);
            if (backgroundBrowser != null) backgroundBrowser.Bounds = browserHost.ClientRectangle;
        };
        UpdateSidebarWidth();
        chatListTimer.Tick += (sender, args) =>
        {
            foreach (var view in views.Values.ToArray()) ScanChatList(view);
            EnsureBackgroundBrowser();
            RefreshActiveClient();
        };
        cacheTimer.Tick += (sender, args) => SaveInboxCache();
        FormClosed += (sender, args) =>
        {
            chatListTimer.Dispose();
            SaveInboxCache();
            cacheTimer.Dispose();
        };
        Shown += Initialize;
    }

    private async void EnsureBackgroundBrowser()
    {
        var view = displayed;
        if (test || Disposing || IsDisposed || recoveringEnvironment || failedEnvironment != null || buildingBackgroundBrowser || backgroundBrowser != null ||
            view == null || selected != view || !view.SessionVerified || view.Status != "Открыт" || DateTime.UtcNow < backgroundStartAfter) return;

        var primary = view.Browser.CoreWebView2;
        if (primary == null || !IsChatListPage(view.Account.Service, primary.Source)) return;
        // Use the existing profile, but keep the collector's document and scroll position separate.
        var browser = new WebView2 { Bounds = browserHost.ClientRectangle, TabStop = false, Enabled = false };
        backgroundBrowser = browser;
        backgroundAccount = view;
        buildingBackgroundBrowser = true;
        browserHost.Controls.Add(browser);
        browser.SendToBack();
        try
        {
            var options = accountEnvironment.CreateCoreWebView2ControllerOptions();
            options.ProfileName = view.Account.Id;
            await browser.EnsureCoreWebView2Async(accountEnvironment, options);
            if (Disposing || IsDisposed || backgroundBrowser != browser) return;

            var core = browser.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsWebMessageEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            await DisableCredentialStorage(core, clear: false);
            core.IsMuted = true;
            core.NewWindowRequested += (sender, args) => args.Handled = true;
            core.DownloadStarting += (sender, args) => { args.Cancel = true; args.Handled = true; };
            core.PermissionRequested += (sender, args) =>
            {
                args.SavesInProfile = false;
                args.State = CoreWebView2PermissionState.Deny;
            };
            core.NotificationReceived += (sender, args) =>
            {
                args.Handled = true;
                args.Notification.ReportClosed();
            };
            core.NavigationStarting += (sender, args) => args.Cancel = !IsChatListPage(view.Account.Service, args.Uri);
            core.NavigationCompleted += (sender, args) =>
            {
                if (backgroundBrowser != browser) return;
                if (args.IsSuccess) backgroundReady = true;
                else BeginInvoke(new Action(() => DiscardBackgroundBrowser(browser)));
            };
            core.ProcessFailed += (sender, args) => BeginInvoke(new Action(() => DiscardBackgroundBrowser(browser)));
            var source = new Uri(primary.Source);
            core.Navigate(view.Account.Service == "Telegram" ? source.GetLeftPart(UriPartial.Query) : ServiceUrls[view.Account.Service]);
        }
        catch (Exception error)
        {
            if (backgroundBrowser == browser)
            {
                TraceAccount(view, "background-browser-error", error.HResult.ToString("X8"));
                DiscardBackgroundBrowser(browser);
            }
        }
        finally { buildingBackgroundBrowser = false; }
    }

    private void DiscardBackgroundBrowser(WebView2 expected)
    {
        if (backgroundBrowser != expected || expected == null) return;
        backgroundBrowser = null;
        backgroundAccount = null;
        backgroundReady = false;
        backgroundStartAfter = DateTime.UtcNow.AddSeconds(20);
        expected.Dispose();
    }

    private void UpdateSidebarWidth()
    {
        float scale = LayoutScale();
        layout.ColumnStyles[0].Width = !shell.Visible && TopLevel == false ? 0 : Math.Max(400 * scale, Math.Min(690 * scale, layout.ClientSize.Width * 0.40f));
    }

    private float LayoutScale()
    {
        return workspaceTitle.Height / 64f;
    }

    private void FitAccountView(AccountView view)
    {
        if (WindowState == FormWindowState.Minimized || browserHost.ClientSize.Width <= 0) return;
        if (view.Browser.Bounds != browserHost.ClientRectangle) view.Browser.Bounds = browserHost.ClientRectangle;
        // Give desktop messenger layouts a wider CSS viewport on smaller displays.
        double width = browserHost.ClientSize.Width / LayoutScale();
        double zoom = Math.Max(0.75, Math.Min(1.0, Math.Floor(width / 1200 * 20) / 20));
        if (Math.Abs(view.Browser.ZoomFactor - zoom) > 0.001) view.Browser.ZoomFactor = zoom;
    }

    private void ApplyTheme(string theme)
    {
        bool light = theme == "light";
        workspaceTitle.ForeColor = light ? Color.FromArgb(243, 238, 229) : Color.FromArgb(238, 234, 224);
        workspaceTitle.BackColor = light ? Color.FromArgb(17, 16, 14) : Color.FromArgb(11, 11, 10);
        BackColor = light ? Color.FromArgb(150, 142, 131) : Color.FromArgb(86, 83, 75);
        browserHost.BackColor = light ? Color.FromArgb(232, 225, 212) : Color.FromArgb(32, 31, 27);
        clientTheme = light ? "light" : "dark";
        SendClientState();
    }

    public int ExitCode { get; private set; }

    private string AccountsPath { get { return Path.Combine(dataDirectory, "accounts.dat"); } }

    private readonly TaskCompletionSource<bool> initialized = new TaskCompletionSource<bool>();
    private async void Initialize(object sender, EventArgs args)
    {
        try
        {
            Directory.CreateDirectory(dataDirectory);
            accounts = LoadAccounts();
            LoadHiddenChats();
            foreach (var group in LoadInboxCache() ?? Enumerable.Empty<IGrouping<string, CachedChat>>())
                cachedChats.Add(group.Key, group.ToArray());
            if (File.Exists(InboxCachePath)) ScheduleInboxCache();
            File.Delete(Path.Combine(dataDirectory, "inbox-cache.dat"));
            File.Delete(Path.Combine(dataDirectory, "inbox-cache.dat.tmp"));
            accountEnvironment = await CreateAccountEnvironment();
            await InitializeShell();
            if (!test) chatListTimer.Start();

            await Task.WhenAll(accounts.ToArray().Select(account =>
                OpenAccount(account, startup: true)));
            if (Disposing || IsDisposed) return;
            TraceNotification(new { time = DateTimeOffset.Now.ToString("o"), kind = "profiles-created", profiles = views.Count });
            initialized.TrySetResult(true);
            if (test) await RunSelfTest();
        }
        catch (Exception error)
        {
            if (Disposing || IsDisposed) return;
            initialized.TrySetResult(false);
            if (test) FinishTest(error.ToString(), 1);
            else
            {
                Program.LogStartupFailure(error);
                MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    private async Task InitializeShell()
    {
        await shell.EnsureCoreWebView2Async(accountEnvironment);
        var core = shell.CoreWebView2;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.AreDevToolsEnabled = false;
        await DisableCredentialStorage(core, clear: true);
        core.SetVirtualHostNameToFolderMapping("shell.agrmes.test", AssetPath("shell"), CoreWebView2HostResourceAccessKind.Deny);
        core.NavigationStarting += (sender, args) => { args.Cancel = args.Uri != ShellOrigin + "/index.html"; };
        core.NewWindowRequested += (sender, args) => { args.Handled = true; };
        core.PermissionRequested += (sender, args) => { args.SavesInProfile = false; args.State = CoreWebView2PermissionState.Deny; };
        core.DownloadStarting += (sender, args) => { args.Cancel = true; args.Handled = true; };
        core.ProcessFailed += (sender, args) => HandleShellProcessFailure(core, args.ProcessFailedKind);
        core.WebMessageReceived += HandleShellMessage;
        core.Navigate(ShellOrigin + "/index.html");
    }

    private static string AssetPath(string name)
    {
        return Path.Combine(Program.ComponentDirectory, "ui", name);
    }

    private async void HandleShellMessage(object sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (args.Source != ShellOrigin + "/index.html") return;
        try
        {
            var message = json.Deserialize<ShellMessage>(args.WebMessageAsJson);
            if (message == null || (!shellReady && message.Action != "ready")) return;
            switch (message.Action)
            {
                case "ready":
                    await CleanLegacyShellStorage((CoreWebView2)sender);
                    if (IsDisposed || Disposing || shell.CoreWebView2 != sender) return;
                    followClientOnAccountSwitch = message.FollowClient;
                    ApplyTheme(message.Theme);
                    shellReady = true;
                    StartUpdateChecks();
                    if (clientsVisible) SendClientState(openClients: true);
                    PublishState();
                    break;
                case "theme": ApplyTheme(message.Theme); break;
                case "personal-data": ShowPersonalData(); break;
                case "install-update": await InstallUpdate(); break;
                case "follow-client": followClientOnAccountSwitch = message.FollowClient; break;
                case "add": await AddAccount(message.Service, message.Name); break;
                case "select":
                    AccountView view;
                    if (message.Id != null && views.TryGetValue(message.Id, out view))
                    {
                        await SwitchAccount(view);
                    }
                    break;
                case "open-event": await OpenActivity(message.Id); break;
                case "hide-chats": ChangeHiddenChats(message.Ids, null); break;
                case "restore-chat": ChangeHiddenChats(null, message.Id); break;
                case "clients": ShowClients(); break;
                case "client": await HandleClientMessage(message.Client); break;
            }
        }
        catch (Exception error)
        {
            if (!IsDisposed && !Disposing && shell.CoreWebView2 == sender)
                shell.CoreWebView2.PostWebMessageAsJson(json.Serialize(new { error = error.Message }));
        }
    }

    private async Task<AccountView> AddAccount(string service, string name)
    {
        if (service == null || !ServiceUrls.ContainsKey(service)) throw new ArgumentException("Выберите службу.");
        name = (name ?? "").Trim();
        if (name.Length < 1 || name.Length > 60) throw new ArgumentException("Введите название от 1 до 60 символов.");
        int request = ++chatOpenSequence;
        var account = new Account(service, name);
        accounts.Add(account);
        try { SaveAccounts(); }
        catch { accounts.Remove(account); throw; }
        var view = await OpenAccount(account);
        if (request == chatOpenSequence && !Disposing && !IsDisposed) await SelectAccount(view);
        return view;
    }

    private void SaveAccounts()
    {
        WriteProtected(AccountsPath, accounts);
    }

    private string InboxCachePath { get { return Path.Combine(dataDirectory, "inbox-state.dat"); } }

    private ILookup<string, CachedChat> LoadInboxCache()
    {
        if (!File.Exists(InboxCachePath)) return null;
        try
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return (ReadProtected<CachedChat[]>(InboxCachePath) ?? new CachedChat[0])
                .Where(chat => chat != null && chat.AccountId != null && chat.SessionKey != null &&
                    chat.ExpiresAt > now).ToLookup(chat => chat.AccountId);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (CryptographicException) { return null; }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private void ScheduleInboxCache()
    {
        if (test) return;
        cacheDirty = true;
        cacheTimer.Start();
    }

    private void SaveInboxCache()
    {
        cacheTimer.Stop();
        if (!cacheDirty) return;
        try
        {
            var now = DateTimeOffset.UtcNow;
            var expires = now.AddDays(1).ToUnixTimeMilliseconds();
            var chats = activity.Where(entry => entry.Peer != null && entry.View.SessionKey != null && entry.View.SessionVerified).Select(entry => new CachedChat
            {
                AccountId = entry.View.Account.Id, SessionKey = entry.View.SessionKey, Peer = entry.Peer, Kind = entry.Kind,
                Title = entry.Title, SentAt = entry.SentAt, SortTime = entry.SortTime,
                ExpiresAt = entry.Cached ? entry.CacheExpiresAt : expires
            }).Concat(cachedChats.Values.SelectMany(group => group)).Where(chat => chat.ExpiresAt > now.ToUnixTimeMilliseconds()).ToArray();
            WriteProtected(InboxCachePath, chats);
            cacheDirty = false;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (CryptographicException) { }
    }

    private async Task<AccountView> OpenAccount(Account account, bool startup = false)
    {
        var browser = new WebView2 { Bounds = browserHost.ClientRectangle, TabStop = false };
        var view = new AccountView(account, browser) { Status = startup ? "В очереди" : "Подключение…" };
        views.Add(account.Id, view);
        browserHost.Controls.Add(browser);
        if (selected == null) await SelectAccount(view);
        else browser.SendToBack();
        PublishState();
        await InitializeAccountBrowser(view, startup);
        return view;
    }

    private async Task InitializeAccountBrowser(AccountView view, bool startup = false)
    {
        var account = view.Account;
        var browser = view.Browser;
        if (startup) await startupSlots.WaitAsync();
        try
        {
            if (Disposing || IsDisposed || view.Browser != browser) return;
            view.Status = "Подключение…";
            PublishState();
            var options = accountEnvironment.CreateCoreWebView2ControllerOptions();
            options.ProfileName = account.Id;
            await browser.EnsureCoreWebView2Async(accountEnvironment, options);
            if (Disposing || IsDisposed || view.Browser != browser) return;
            FitAccountView(view);
            var core = browser.CoreWebView2;
            await DisableCredentialStorage(core, clear: true);
            if (Disposing || IsDisposed || view.Browser != browser) return;
            ConfigureAccount(view);
            string url = test ? FixtureOrigin + "/index.html" : ServiceUrls[account.Service];
            if (startup)
            {
                var initialNavigation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                EventHandler<CoreWebView2DOMContentLoadedEventArgs> loaded = (sender, args) => initialNavigation.TrySetResult(true);
                core.DOMContentLoaded += loaded;
                try
                {
                    core.Navigate(url);
                    await Task.WhenAny(initialNavigation.Task, Task.Delay(3000));
                }
                finally
                {
                    if (!browser.IsDisposed) core.DOMContentLoaded -= loaded;
                }
            }
            else core.Navigate(url);
        }
        catch (Exception error)
        {
            if (Disposing || IsDisposed || view.Browser != browser) return;
            view.Status = "Ошибка WebView2: " + error.Message;
            PublishState();
            if (test) throw;
        }
        finally { if (startup) startupSlots.Release(); }
    }

    private void ConfigureAccount(AccountView view)
    {
        var core = view.Browser.CoreWebView2;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        if (test) core.SetVirtualHostNameToFolderMapping("fixture.agrmes.test", AssetPath("fixture"), CoreWebView2HostResourceAccessKind.Deny);

        ulong? userNavigation = null;
        core.NavigationStarting += (sender, args) =>
        {
            Uri uri;
            args.Cancel = true;
            if (Disposing || IsDisposed || view.Browser.CoreWebView2 != core) return;
            if (!TryGetWebAddress(args.Uri, out uri)) return;
            if (args.IsUserInitiated) userNavigation = args.NavigationId;
            if (IsAccountNavigation(view.Account.Service, uri))
            {
                args.Cancel = false;
                if (view.PendingNavigation != args.NavigationId)
                {
                    view.DocumentRevision++;
                    view.SessionVerified = false;
                    view.ReadyDocumentNavigation = null;
                    PublishState();
                }
                view.PendingNavigation = args.NavigationId;
                if (!IsServiceOrigin(view.Account.Service, args.Uri) || IsSignInPage(uri))
                    EndSession(view);
            }
            else if (!test && displayed == view && view.Browser.Enabled && userNavigation == args.NavigationId)
                OpenInDefaultBrowser(uri);
        };
        core.SourceChanged += (sender, args) =>
        {
            if (Disposing || IsDisposed || view.Browser.CoreWebView2 != core) return;
            Uri uri;
            if (Uri.TryCreate(core.Source, UriKind.Absolute, out uri) && IsSignInPage(uri)) EndSession(view);
            if (view == displayed) RefreshActiveClient();
        };
        core.NewWindowRequested += (sender, args) =>
        {
            args.Handled = true;
            Uri uri;
            if (!args.IsUserInitiated || !TryGetWebAddress(args.Uri, out uri)) return;
            // Service login pages need the same browser profile as the messenger.
            if (IsAccountNavigation(view.Account.Service, uri))
                core.Navigate(uri.AbsoluteUri);
            else if (!test && displayed == view && view.Browser.Enabled)
                OpenInDefaultBrowser(uri);
        };
        core.PermissionRequested += (sender, args) =>
        {
            Uri address;
            bool notifications = args.PermissionKind == CoreWebView2PermissionKind.Notifications;
            bool allowed = notifications ? IsServiceOrigin(view.Account.Service, args.Uri) :
                TryGetWebAddress(args.Uri, out address) && IsAccountNavigation(view.Account.Service, address);
            if (!allowed)
            {
                args.SavesInProfile = false;
                args.State = CoreWebView2PermissionState.Deny;
            }
            else if (notifications)
                args.State = CoreWebView2PermissionState.Allow;
            else return;
            TraceAccount(view, "permission-request", args.State.ToString());
        };
        core.DOMContentLoaded += (sender, args) =>
        {
            if (Disposing || IsDisposed || view.Browser.CoreWebView2 != core || view.PendingNavigation != args.NavigationId) return;
            view.ReadyDocumentNavigation = args.NavigationId;
            if (test) UpdateSession(view, HashSession(view.Account.Id, "fixture"));
            else ScanChatList(view);
        };
        core.NavigationCompleted += async (sender, args) =>
        {
            if (view.Browser.CoreWebView2 != core || (view.PendingNavigation.HasValue && view.PendingNavigation != args.NavigationId)) return;
            if (view.PendingNavigation == args.NavigationId) view.PendingNavigation = null;
            if (userNavigation == args.NavigationId) userNavigation = null;
            if (args.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
            view.Status = args.IsSuccess ? "Открыт" : "Ошибка загрузки: " + args.WebErrorStatus;
            PublishState();
            if (args.IsSuccess && view == displayed) RefreshActiveClient();
            if (args.IsSuccess)
            {
                if (test) UpdateSession(view, HashSession(view.Account.Id, "fixture"));
                else ScanChatList(view);
            }
            if (notificationLog == null) return;
            bool servicePage = IsServiceOrigin(view.Account.Service, core.Source);
            TraceAccount(view, "navigation", args.IsSuccess ? (servicePage ? "service-origin" : "other-origin") : args.WebErrorStatus.ToString());
            if (args.IsSuccess && servicePage) await TraceBrowserCapabilities(view, core);
        };
        core.ProcessFailed += (sender, args) => HandleAccountProcessFailure(view, core, args.ProcessFailedKind);
        if (notificationLog != null)
        {
            core.DocumentTitleChanged += (sender, args) =>
            {
                if (view.Account.Service != "Telegram" || !IsServiceOrigin(view.Account.Service, core.Source)) return;
                var count = Regex.Match(core.DocumentTitle ?? "", @"^([0-9]+)\s+(?:notifications?|уведомлени[еяй])\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                int value;
                if (count.Success && Int32.TryParse(count.Groups[1].Value, out value) && value != view.LastDiagnosticTitleCount)
                {
                    view.LastDiagnosticTitleCount = value;
                    TraceAccount(view, "telegram-title-count", value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
            };
        }
        core.NotificationReceived += (sender, args) =>
        {
            if (!Disposing && !IsDisposed && view.Browser.CoreWebView2 == core) ReceiveNotification(view, args);
        };
    }

    private void UpdateDiscordMentions(AccountView view, int serverMentions)
    {
        var entry = activity.Find(item => item.View == view && item.IsDiscordSummary);
        if (serverMentions <= 0)
        {
            if (entry != null)
            {
                activity.Remove(entry);
                PublishState();
            }
            return;
        }
        string preview = "Упоминания: " + serverMentions;
        if (entry != null && entry.Preview == preview) return;
        if (entry == null)
        {
            entry = GetActivity(view, null, "server");
            entry.IsDiscordSummary = true;
        }
        SetActivity(entry, "Упоминания на серверах Discord", preview, alreadyUnread: true);
        TraceAccount(view, "discord-server-mentions", serverMentions.ToString());
        PublishState();
    }

    private async void ScanChatList(AccountView view)
    {
        if (view.ReadingChatList || view.RestartingBrowser || recoveringEnvironment || failedEnvironment != null || Disposing || IsDisposed) return;
        string service = view.Account.Service;
        var browser = view.Browser;
        var primary = browser.CoreWebView2;
        if (primary == null || !CanReadSession(view, primary.Source)) return;
        view.ReadingChatList = true;
        try
        {
            int document = view.DocumentRevision;
            string session = await ReadSessionKey(view, primary);
            if (!IsScanCurrent(view, browser, primary, document)) return;
            if (session == SignedOutSession) { EndSession(view); return; }
            UpdateSession(view, session);
            if (!IsChatListPage(service, primary.Source)) return;
            document = view.DocumentRevision;
            bool backgroundAvailable = backgroundReady && backgroundAccount == view;
            var collector = backgroundAvailable && view.ReadBackgroundNext ? backgroundBrowser : null;
            view.ReadBackgroundNext = backgroundAvailable && collector == null;
            var core = collector == null ? primary : collector.CoreWebView2;
            if (collector != null && (core == null || !IsChatListPage(service, core.Source) ||
                await ReadSessionKey(view, core) != session)) return;
            if (!IsScanCurrent(view, browser, primary, document) || (collector != null && collector != backgroundBrowser)) return;
            bool allowScroll = !test && (collector != null || (selected != view && displayed != view));
            long notificationRevision = view.NotificationRevision;
            string rescan = view.ChatSnapshot == null ?
                "if (window.__agrMesChatListScan) window.__agrMesChatListScan.dirty = true;\n" : "";
            string result = await core.ExecuteScriptAsync(rescan + chatListScanScripts[service] + (allowScroll ? "true)" : "false)"));
            if (!IsScanCurrent(view, browser, primary, document) || (collector != null && collector != backgroundBrowser) ||
                !IsChatListPage(service, core.Source)) return;
            if (result == "false") return;
            string currentSession = await ReadSessionKey(view, primary);
            if (!IsScanCurrent(view, browser, primary, document) || (collector != null && collector != backgroundBrowser)) return;
            if (currentSession != session)
            {
                if (currentSession == SignedOutSession) EndSession(view);
                else UpdateSession(view, currentSession);
                return;
            }
            ChatPreview[] chats;
            if (service == "Discord")
            {
                var scan = json.Deserialize<DiscordChatScan>(result);
                if (scan == null) return;
                UpdateDiscordMentions(view, scan.ServerMentions);
                chats = scan.Chats;
            }
            else chats = json.Deserialize<ChatPreview[]>(result);
            if (notificationLog != null)
            {
                string summary = chats == null ? "no rows" : "rows=" + chats.Length + ", unread=" + chats.Count(chat => chat != null && chat.Unread > 0);
                if (summary != view.LastScanSummary)
                {
                    view.LastScanSummary = summary;
                    TraceAccount(view, "chat-scan", summary);
                }
            }
            if (collector == null)
            {
                view.PrimaryChatPeers = chats == null ? null : new HashSet<string>(chats.Where(chat => chat != null).Select(chat => chat.Peer));
                if (service == "ВКонтакте" && view.Status == "Подключение…" && view.PrimaryChatPeers != null &&
                    view.PrimaryChatPeers.Count > 0)
                {
                    // The VK chat list can be usable while the outer page is still loading resources.
                    view.Status = "Открыт";
                    PublishState();
                }
            }
            else if (chats != null && view.PrimaryChatPeers != null)
            {
                chats = chats.Where(chat => chat != null && !view.PrimaryChatPeers.Contains(chat.Peer)).ToArray();
            }
            if (chats != null) UpdateChatList(view, chats, notificationRevision);
        }
        catch (System.Runtime.InteropServices.COMException) { }
        catch (InvalidOperationException) { }
        finally { view.ReadingChatList = false; }
    }

    private bool IsScanCurrent(AccountView view, WebView2 browser, CoreWebView2 core, int document)
    {
        return !Disposing && !IsDisposed && view.Browser == browser && !browser.IsDisposed &&
            view.DocumentRevision == document && CanReadSession(view, core.Source);
    }

    private bool CanReadSession(AccountView view, string source)
    {
        return (!view.PendingNavigation.HasValue || view.PendingNavigation == view.ReadyDocumentNavigation) &&
            IsServiceOrigin(view.Account.Service, source) && !IsSignInPage(new Uri(source));
    }

    private void UpdateChatList(AccountView view, ChatPreview[] chats, long notificationRevision = Int64.MaxValue)
    {
        var current = view.ChatSnapshot ?? new Dictionary<string, ChatSnapshotEntry>();
        bool changed = false;
        var scanned = new HashSet<string>();
        var entries = activity.Where(item => item.View == view && item.Peer != null).ToDictionary(item => item.Peer);
        long latestSentAt = DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeMilliseconds();
        foreach (var chat in chats)
        {
            if (chat == null || !IsChatPeer(view.Account.Service, chat.Peer) || !scanned.Add(chat.Peer)) continue;
            int? previewHash = String.IsNullOrWhiteSpace(chat.Text) ? (int?)null : chat.Text.GetHashCode();
            ChatSnapshotEntry previous;
            bool wasSeen = current.TryGetValue(chat.Peer, out previous);
            Activity existing;
            entries.TryGetValue(chat.Peer, out existing);
            if (existing != null && existing.NotificationRevision > notificationRevision) continue;
            bool keepGrouping = chat.GroupingPending && MatchesGroupedTelegramMessage(existing, chat);
            string kind = chat.Kind ?? (previous == null ? null : previous.Kind) ?? (existing == null ? null : existing.Kind);
            long sentAt = chat.LastMessageTime > 0 && chat.LastMessageTime <= latestSentAt ? chat.LastMessageTime : 0;
            bool freshMessage = sentAt >= inboxStartedAt &&
                (!wasSeen || (chat.LastMessageId != null && chat.LastMessageId != previous.LastMessageId));
            if (existing != null && existing.Kind != kind)
            {
                existing.Kind = kind;
                changed = true;
            }
            if (chat.Unread == 0)
            {
                if (existing != null && (existing.Cached || (wasSeen && previous.Unread > 0)))
                {
                    // On first load a chat row can appear before its unread badge.
                    if (!existing.Cached || wasSeen)
                    {
                        activity.Remove(existing);
                        CloseNotification(existing);
                        changed = true;
                    }
                }
            }
            else if (!wasSeen || (existing != null && existing.Cached))
            {
                if (existing == null || existing.Cached)
                {
                    var entry = existing ?? CreateActivity(view, chat.Peer, kind);
                    if (existing == null || freshMessage)
                    {
                        SetActivity(entry, chat.Title, chat.Text, alreadyUnread: !freshMessage, keepGrouping: keepGrouping);
                    }
                    else
                    {
                        if (!String.IsNullOrWhiteSpace(chat.Title)) entry.Title = ShortText(chat.Title, 100);
                        if (!String.IsNullOrWhiteSpace(chat.Text))
                        {
                            string preview = CleanPreview(chat.Text);
                            if (preview != entry.Preview)
                            {
                                entry.SentAt = 0;
                                entry.SentLabel = null;
                            }
                            entry.Preview = preview;
                        }
                        entry.Cached = false;
                    }
                    existing = entry;
                    TraceAccount(view, "chat-list", "existing-unread");
                    changed = true;
                }
            }
            else if (freshMessage || chat.Unread > previous.Unread || (chat.Unread == previous.Unread &&
                previewHash.HasValue && previewHash != previous.PreviewHash))
            {
                var entry = existing ?? CreateActivity(view, chat.Peer, kind);
                existing = entry;
                // Preserve an actual notification if it arrived just before the list updated.
                if (entry.Notification == null || DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - entry.SortTime > 5000)
                {
                    SetActivity(entry, chat.Title, chat.Text, keepGrouping: keepGrouping);
                    TraceAccount(view, "chat-list", chat.Unread > previous.Unread ? "unread-count-increased" : "unread-preview-changed");
                    changed = true;
                }
            }
            if (existing != null && chat.Unread > 0)
            {
                if (view.Account.Service == "ВКонтакте" && !String.IsNullOrWhiteSpace(chat.Title))
                {
                    string title = ShortText(chat.Title, 100);
                    if (title.Length > 0 && existing.Title != title)
                    {
                        existing.Title = title;
                        changed = true;
                    }
                }
                // An incoming notification can replace the entry before the site's chat list catches up.
                bool listUpdated = wasSeen && (chat.Unread > previous.Unread || previewHash != previous.PreviewHash ||
                    (chat.LastMessageId != null && chat.LastMessageId != previous.LastMessageId));
                if (existing.Notification == null || existing.SharedChat != null || listUpdated)
                {
                    string sharedChat = chat.SharedChat;
                    string sharedMessageId = keepGrouping ? existing.SharedMessageId : chat.SharedMessageId;
                    string signature = keepGrouping ? existing.MessageSignature : chat.MessageSignature;
                    string groupingMessageId = sharedChat == null ? null :
                        keepGrouping ? (existing.GroupingMessageId ?? chat.LastMessageId) :
                        (sharedMessageId != null || signature != null) ? chat.LastMessageId : null;
                    if (existing.SharedChat != sharedChat || existing.SharedMessageId != sharedMessageId ||
                        existing.MessageSignature != signature || existing.GroupingMessageId != groupingMessageId)
                    {
                        existing.SharedChat = sharedChat;
                        existing.SharedMessageId = sharedMessageId;
                        existing.MessageSignature = signature;
                        existing.GroupingMessageId = groupingMessageId;
                        changed = true;
                    }
                }
                string sentLabel = ShortText(chat.SentLabel, 48);
                if (sentAt > 0 && existing.SentAt != sentAt)
                {
                    existing.SentAt = sentAt;
                    changed = true;
                }
                if (!String.IsNullOrEmpty(sentLabel) && existing.SentLabel != sentLabel)
                {
                    existing.SentLabel = sentLabel;
                    changed = true;
                }
            }
            current[chat.Peer] = new ChatSnapshotEntry { Unread = chat.Unread, PreviewHash = previewHash, Kind = kind, LastMessageId = chat.LastMessageId ?? (previous == null ? null : previous.LastMessageId) };
        }
        view.ChatSnapshot = current;
        if (changed)
        {
            ScheduleInboxCache();
            PublishState();
        }
    }

    private static bool IsChatPeer(string service, string value)
    {
        if (String.IsNullOrEmpty(value) || value.Length > 64) return false;
        switch (service)
        {
            case "Telegram": return Regex.IsMatch(value, @"\A-?[1-9][0-9]{0,15}\z");
            case "ВКонтакте": return Regex.IsMatch(value, @"\A(?:-|c)?[1-9][0-9]{0,15}\z");
            case "Discord": return Regex.IsMatch(value, @"\A/channels/(@me|[1-9][0-9]{15,19})/[1-9][0-9]{15,19}\z");
            default: return false;
        }
    }

    private bool IsChatListPage(string service, string url)
    {
        Uri uri;
        if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || !IsServiceOrigin(service, url)) return false;
        if (test) return uri.AbsolutePath == "/index.html";
        switch (service)
        {
            case "Telegram": return uri.AbsolutePath == "/k/";
            case "ВКонтакте": return uri.AbsolutePath.TrimEnd('/') == "/im" || uri.AbsolutePath.TrimEnd('/') == "/messenger" || VkChatPeer(uri) != null;
            case "Discord": return uri.AbsolutePath.StartsWith("/channels/", StringComparison.Ordinal) || uri.AbsolutePath == "/app";
            default: return false;
        }
    }

    private static string TelegramPeerFromTag(string tag)
    {
        var match = Regex.Match(tag ?? "", @"^([ugcs])([1-9][0-9]{0,15})(?:_-?[0-9]{1,20})?$", RegexOptions.CultureInvariant);
        return !match.Success ? null : (match.Groups[1].Value == "u" ? "" : "-") + match.Groups[2].Value;
    }

    private string DiscordPeerFromTag(AccountView view, string tag)
    {
        if (String.IsNullOrEmpty(tag) || tag.Length > 180) return null;
        string route = tag;
        Uri url;
        if (Uri.TryCreate(tag, UriKind.Absolute, out url) && IsServiceOrigin("Discord", tag)) route = url.AbsolutePath;
        if (IsChatPeer("Discord", route)) return route;
        if (view.ChatSnapshot == null || !Regex.IsMatch(tag, @"\A[1-9][0-9]{15,19}\z")) return null;
        return view.ChatSnapshot.Keys.FirstOrDefault(peer => peer.EndsWith("/" + tag, StringComparison.Ordinal));
    }

    private async Task TraceBrowserCapabilities(AccountView view, CoreWebView2 core)
    {
        try
        {
            string result = await core.ExecuteScriptAsync(
                "[typeof Notification === 'undefined' ? 'unavailable' : Notification.permission," +
                " 'PushManager' in window, document.visibilityState]");
            var values = json.Deserialize<object[]>(result);
            if (values == null || values.Length != 3 || !(values[1] is bool)) return;
            string permission = values[0] as string;
            string visibility = values[2] as string;
            if (permission != "granted" && permission != "denied" && permission != "default" && permission != "unavailable") return;
            if (visibility != "visible" && visibility != "hidden") return;
            TraceAccount(view, "browser-capabilities", permission + ", push-api=" + values[1] + ", page=" + visibility);
        }
        catch (System.Runtime.InteropServices.COMException error)
        {
            TraceAccount(view, "capabilities-error", error.ErrorCode.ToString("X8"));
        }
        catch (ObjectDisposedException) { }
    }

    private bool IsServiceOrigin(string service, string origin)
    {
        if (!test) return IsMessengerOrigin(service, origin);
        Uri uri;
        return Uri.TryCreate(origin, UriKind.Absolute, out uri) && uri.Scheme == Uri.UriSchemeHttps &&
            uri.IsDefaultPort && uri.Host == "fixture.agrmes.test";
    }

    private bool IsAccountNavigation(string service, Uri address)
    {
        if (test) return IsServiceOrigin(service, address.AbsoluteUri);
        if (address.Scheme != Uri.UriSchemeHttps || !address.IsDefaultPort) return false;
        if (IsMessengerOrigin(service, address.AbsoluteUri))
            return service != "ВКонтакте" || !address.AbsolutePath.Equals("/away.php", StringComparison.OrdinalIgnoreCase);
        if (service != "ВКонтакте") return false;
        switch (address.Host)
        {
            case "vk.me":
            case "id.vk.ru": case "id.vk.com":
            case "login.vk.ru": case "login.vk.com":
            case "oauth.vk.ru": case "oauth.vk.com":
            case "connect.vk.ru": case "connect.vk.com":
                return true;
            default: return false;
        }
    }

    private static bool TryGetWebAddress(string value, out Uri address)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out address) &&
            (address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps) &&
            address.Host.Length != 0 && address.UserInfo.Length == 0;
    }

    private void OpenInDefaultBrowser(Uri address)
    {
        try
        {
            using (var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address.AbsoluteUri)
            {
                UseShellExecute = true
            })) { }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            ShowChatOpenStatus("Не удалось открыть ссылку в браузере по умолчанию.");
        }
    }

    private static bool IsMessengerOrigin(string service, string origin)
    {
        Uri uri;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort)
            return false;
        if (service == "ВКонтакте") return uri.Host == "vk.com" || uri.Host == "vk.ru" || uri.Host == "www.vk.com" || uri.Host == "www.vk.ru";
        return uri.Host == new Uri(ServiceUrls[service]).Host;
    }

    private void ReceiveNotification(AccountView view, CoreWebView2NotificationReceivedEventArgs args)
    {
        bool serviceOrigin = IsServiceOrigin(view.Account.Service, args.SenderOrigin);
        TraceAccount(view, "notification-callback", serviceOrigin ? "accepted-origin" : "rejected-origin");
        if (!serviceOrigin) return;
        if (!view.SessionVerified || !CanReadSession(view, view.Browser.CoreWebView2.Source))
        {
            args.Handled = true;
            args.Notification.ReportClosed();
            return;
        }
        var notification = args.Notification;
        string peer = view.Account.Service == "Telegram" && IsChatListPage("Telegram", view.Browser.CoreWebView2.Source)
            ? TelegramPeerFromTag(notification.Tag) : null;
        string kind = null;
        if (view.Account.Service == "Discord")
        {
            peer = DiscordPeerFromTag(view, notification.Tag);
            if (peer != null) kind = peer.StartsWith("/channels/@me/", StringComparison.Ordinal) ? "direct" : "server";
        }
        else if (peer != null)
        {
            ChatSnapshotEntry snapshot;
            if (view.ChatSnapshot != null && view.ChatSnapshot.TryGetValue(peer, out snapshot)) kind = snapshot.Kind;
            if (kind == null)
            {
                switch (notification.Tag[0])
                {
                    case 'u': kind = "direct"; break;
                    case 'g':
                    case 's': kind = "group"; break;
                    case 'c': kind = "channel"; break;
                }
            }
        }
        var entry = GetActivity(view, peer, kind);
        entry.NotificationRevision = ++view.NotificationRevision;
        if (entry.Kind == null) entry.Kind = kind;
        args.Handled = true;
        CloseNotification(entry);
        entry.Notification = notification;
        notification.CloseRequested += (sender, data) =>
        {
            if (entry.Notification == notification) entry.Notification = null;
            PublishState();
        };
        notification.ReportShown();

        SetActivity(entry, notification.Title, notification.Body);
        if (peer != null) ScheduleInboxCache();
        TraceNotification(new
        {
            time = DateTimeOffset.Now.ToString("o"),
            kind = "notification",
            service = view.Account.Service,
            slot = accounts.Where(account => account.Service == view.Account.Service).ToList().IndexOf(view.Account) + 1,
            surface = GetSurface(view),
            origin = new Uri(args.SenderOrigin).Host,
            hasTag = !String.IsNullOrEmpty(notification.Tag),
            hasChatRoute = peer != null
        });
        PublishState();
    }

    private Activity GetActivity(AccountView view, string peer, string kind = null)
    {
        var entry = peer == null ? null : activity.Find(item => item.View == view && item.Peer == peer);
        if (entry != null) return entry;
        if (peer == null)
        {
            var unrouted = activity.Where(item => item.View == view && item.Peer == null && !item.IsDiscordSummary).ToList();
            if (unrouted.Count >= UnroutedActivityLimit)
            {
                var oldest = unrouted.OrderBy(item => item.SortTime).First();
                activity.Remove(oldest);
                CloseNotification(oldest);
            }
        }
        return CreateActivity(view, peer, kind);
    }

    private Activity CreateActivity(AccountView view, string peer, string kind)
    {
        var entry = new Activity { Id = Guid.NewGuid().ToString("N"), View = view, Peer = peer, Kind = kind };
        activity.Add(entry);
        return entry;
    }

    private static bool MatchesGroupedTelegramMessage(Activity entry, ChatPreview chat)
    {
        if (entry == null || entry.View.Account.Service != "Telegram" || entry.SharedChat != chat.SharedChat ||
            (entry.SharedMessageId == null && entry.MessageSignature == null)) return false;
        string previousId = entry.GroupingMessageId ?? entry.SharedMessageId;
        if (previousId != null && chat.LastMessageId != null) return previousId == chat.LastMessageId;

        // The first scan (or an older cache) may have only the visible preview.
        return !String.IsNullOrWhiteSpace(chat.Text) &&
            ShortText(entry.Preview, Int32.MaxValue) == ShortText(chat.Text, Int32.MaxValue) &&
            (String.IsNullOrEmpty(entry.SentLabel) || String.IsNullOrEmpty(chat.SentLabel) ||
                entry.SentLabel == ShortText(chat.SentLabel, 48));
    }

    private void SetActivity(Activity entry, string title, string text, bool alreadyUnread = false, bool keepGrouping = false)
    {
        entry.Cached = false;
        entry.Title = ShortText(title, 100);
        entry.Preview = CleanPreview(text);
        entry.SentAt = 0;
        entry.SentLabel = null;
        if (!keepGrouping)
        {
            entry.SharedChat = null;
            entry.SharedMessageId = null;
            entry.MessageSignature = null;
            entry.GroupingMessageId = null;
        }
        entry.Surface = GetSurface(entry.View);
        entry.SortTime = alreadyUnread ? 0 : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }

    private static string CleanPreview(string text)
    {
        return Regex.Replace(text ?? "", @"[\p{Co}\uFFFC\uFFFD]", "").Trim();
    }

    private static string ShortText(string text, int limit)
    {
        text = Regex.Replace(text ?? "", @"[\p{Co}\uFFFC\uFFFD]", "");
        text = Regex.Replace(text, @"\s+", " ").Trim();
        return text.Length <= limit ? text : text.Substring(0, Char.IsHighSurrogate(text[limit - 2]) ? limit - 2 : limit - 1) + "…";
    }

    private string GetSurface(AccountView view)
    {
        if (WindowState == FormWindowState.Minimized) return "Окно свёрнуто";
        return selected == view ? "Аккаунт открыт" : "Аккаунт в фоне";
    }

    private void TraceAccount(AccountView view, string kind, string detail)
    {
        if (notificationLog == null) return;
        TraceNotification(new
        {
            time = DateTimeOffset.Now.ToString("o"), kind, detail,
            service = view.Account.Service,
            slot = accounts.Where(account => account.Service == view.Account.Service).ToList().IndexOf(view.Account) + 1,
            surface = GetSurface(view)
        });
    }

    private void TraceNotification(object record)
    {
        if (notificationLog == null) return;
        try { File.AppendAllText(notificationLog, json.Serialize(record) + Environment.NewLine); }
        catch (IOException error) { System.Diagnostics.Trace.TraceError(error.Message); }
        catch (UnauthorizedAccessException error) { System.Diagnostics.Trace.TraceError(error.Message); }
    }

    private static void CloseNotification(Activity entry)
    {
        var notification = entry.Notification;
        if (notification == null) return;
        entry.Notification = null;
        try { notification.ReportClosed(); }
        catch (System.Runtime.InteropServices.COMException) { }
    }

    private int chatOpenSequence;

    private async Task OpenActivity(string id)
    {
        var entry = activity.Find(item => item.Id == id && item.View.SessionVerified);
        if (entry == null)
        {
            ShowChatOpenStatus("Сообщение уже исчезло из списка входящих.");
            return;
        }
        await OpenChat(entry);
    }

    private Task OpenChat(Activity entry)
    {
        return RunChatTransition(entry.View, entry.Peer != null && !test, request => OpenChat(entry, request, ShowChatOpenStatus));
    }

    private async Task<bool> OpenChat(Activity entry, int request, Action<string> report)
    {
        report("");
        long openedSortTime = entry.SortTime;
        long openedNotification = entry.NotificationRevision;
        await SelectAccount(entry.View);
        if (!IsClientOpenCurrent(entry.View, request)) return false;
        string service = entry.View.Account.Service;
        if ((entry.Peer == null || test) && entry.Notification != null)
        {
            try
            {
                entry.Notification.ReportClicked();
                return true;
            }
            catch (System.Runtime.InteropServices.COMException) { CloseNotification(entry); }
        }
        if (!IsClientOpenCurrent(entry.View, request)) return false;
        if (entry.Peer == null)
        {
            report("Открыл аккаунт. В этой записи нет адреса конкретного чата.");
            return false;
        }
        var core = entry.View.Browser.CoreWebView2;
        if (core == null)
        {
            report("Мессенджер ещё подключается. Попробуй открыть чат после загрузки.");
            return false;
        }
        if (!test && service == "Telegram" && IsChatListPage(service, core.Source))
        {
            string routed = await core.ExecuteScriptAsync(TelegramChatScript(entry.Peer, true));
            if (routed == "true" && await WaitForTelegramChat(entry, request, 8))
            {
                return await FinishChatOpen(entry, openedSortTime, openedNotification, request, report);
            }
        }
        else if (!test && IsChatListPage(service, core.Source))
        {
            var address = new Uri(core.Source);
            if ((service == "Discord" ? address.AbsolutePath : VkChatPeer(address)) == entry.Peer)
                return await FinishChatOpen(entry, openedSortTime, openedNotification, request, report);

            string lookup = service == "ВКонтакте" ? "'[data-testid=vkme_convo_list_item][data-peer-id], a[href]'" : "'a[href]'";
            string match = service == "Discord"
                ? "row.origin === location.origin && row.pathname === peer"
                : "(() => { const url = row.href && new URL(row.href); const target = row.dataset.peerId || " +
                    "(url?.origin === location.origin && (/^\\/im\\/convo\\/(-?[1-9]\\d*|c[1-9]\\d*)\\/?$/.exec(url.pathname)?.[1] ?? " +
                    "(/^\\/(?:im|messenger)\\/?$/.test(url.pathname) && (url.searchParams.get('sel') ?? url.searchParams.get('peer'))))); " +
                    "return target === peer || (peer.startsWith('c') && Number(target) === 2000000000 + Number(peer.slice(1))); })()";
            string script = "(() => { const peer = " + json.Serialize(entry.Peer) + "; const row = [...document.querySelectorAll(" + lookup +
                ")].find(row => row.getClientRects().length && (" + match + ")); if (!row) return false; row.click(); return true; })()";
            string clicked = await core.ExecuteScriptAsync(script);
            if (!IsClientOpenCurrent(entry.View, request)) return false;
            if (clicked == "true" && await WaitForChatAddress(entry, request, 8))
            {
                return await FinishChatOpen(entry, openedSortTime, openedNotification, request, report);
            }
        }
        if (!IsClientOpenCurrent(entry.View, request)) return false;
        var destination = ChatDestination(service, core.Source, entry.Peer);
        if (test)
        {
            var route = service == "Telegram" ? destination.Fragment.Substring(1) : destination.PathAndQuery;
            destination = new UriBuilder(FixtureOrigin + "/index.html") { Fragment = route }.Uri;
        }
        core.Navigate(destination.AbsoluteUri);
        if (test) return true;
        bool opened = service == "Telegram" ? await WaitForTelegramChat(entry, request, 20) : await WaitForChatAddress(entry, request, 32);
        if (opened) return await FinishChatOpen(entry, openedSortTime, openedNotification, request, report);
        if (IsClientOpenCurrent(entry.View, request))
            report("Не удалось открыть этот чат. Проверь, что аккаунт подключён.");
        return false;
    }

    private async Task<bool> FinishChatOpen(Activity entry, long openedSortTime, long openedNotification, int request, Action<string> report)
    {
        if (await WaitForChatReady(entry.View, entry.Peer, request))
        {
            if (entry.SortTime == openedSortTime && entry.NotificationRevision == openedNotification && activity.Remove(entry))
            {
                CloseNotification(entry);
                ScheduleInboxCache();
                PublishState();
            }
            return true;
        }
        if (IsClientOpenCurrent(entry.View, request))
            report("Чат не успел загрузиться.");
        return false;
    }

    private void ShowChatOpenStatus(string status)
    {
        if (shellReady && !Disposing && !IsDisposed)
            shell.CoreWebView2.PostWebMessageAsJson(json.Serialize(new { chatOpenStatus = status }));
    }

    private string TelegramChatScript(string peer, bool open)
    {
        return "(" + TelegramOpenChat + ")(" + json.Serialize(peer) + (open ? ", true)" : ", false)");
    }

    private async Task<bool> WaitForTelegramChat(Activity entry, int request, int attempts)
    {
        var core = entry.View.Browser.CoreWebView2;
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            if (!IsClientOpenCurrent(entry.View, request)) return false;
            if (await core.ExecuteScriptAsync(TelegramChatScript(entry.Peer, false)) == "true") return true;
            await Task.Delay(125);
        }
        return false;
    }

    private async Task<bool> WaitForChatAddress(Activity entry, int request, int attempts)
    {
        string service = entry.View.Account.Service;
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            if (!IsClientOpenCurrent(entry.View, request)) return false;
            string source = entry.View.Browser.CoreWebView2.Source;
            if (IsChatListPage(service, source))
            {
                var address = new Uri(source);
                if (service == "Discord" && address.AbsolutePath == entry.Peer) return true;
                if (service == "ВКонтакте" && VkChatPeer(address) == entry.Peer) return true;
            }
            await Task.Delay(75);
        }
        return false;
    }

    private Uri ChatDestination(string service, string url, string peer)
    {
        switch (service)
        {
            case "Telegram":
                var currentUrl = !test && IsChatListPage(service, url) ? url : ServiceUrls[service];
                return new UriBuilder(currentUrl) { Fragment = test ? peer : "/im?p=" + peer }.Uri;
            case "ВКонтакте":
                var host = !test && IsChatListPage(service, url) ? new Uri(url).Host : new Uri(ServiceUrls[service]).Host;
                return new Uri("https://" + host + "/im?sel=" + peer);
            default:
                return new Uri("https://discord.com" + peer);
        }
    }

    private static string VkChatPeer(Uri address)
    {
        string path = address.AbsolutePath.TrimEnd('/');
        var write = Regex.Match(path, @"\A/write([1-9][0-9]{0,9})\z");
        if (write.Success) return write.Groups[1].Value;
        var target = path == "/im" || path == "/messenger"
            ? Regex.Match(address.Query, @"(?:^\?|&)(?:sel|peer)=(-?[1-9][0-9]{0,15}|c[1-9][0-9]{0,15})(?:&|$)")
            : Regex.Match(path, @"\A/im/convo/(-?[1-9][0-9]{0,15}|c[1-9][0-9]{0,15})\z");
        if (!target.Success) return null;
        string peer = target.Groups[1].Value;
        long number;
        return Int64.TryParse(peer, out number) && number > 2000000000 ? "c" + (number - 2000000000) : peer;
    }

    private async Task SelectAccount(AccountView view)
    {
        int request = ++selectionSequence;
        selected = view;
        if (displayed != view)
        {
            var core = view.Browser.CoreWebView2;
            if (core != null && IsChatListPage(view.Account.Service, core.Source))
            {
                // Restore the user's position while the target view is still behind the current one.
                try { await core.ExecuteScriptAsync("window.__agrMesChatListScan?.returnToUser?.()"); }
                catch (System.Runtime.InteropServices.COMException) { }
                catch (InvalidOperationException) { }
            }
        }
        if (request != selectionSequence || Disposing || IsDisposed) return;
        if (displayed != view)
        {
            DiscardBackgroundBrowser(backgroundBrowser);
            backgroundStartAfter = DateTime.UtcNow.AddSeconds(2);
        }
        if (displayed != null) displayed.Browser.TabStop = false;
        displayed = view;
        FitAccountView(view);
        view.Browser.BringToFront();
        view.Browser.TabStop = true;
        workspaceTitle.Text = view.Account.Service + "  /  " + view.Account.Name;
        RefreshActiveClient();
        PublishState();
    }

    private void PublishState()
    {
        if (!shellReady || IsDisposed || Disposing || publishPending) return;
        publishPending = true;
        BeginInvoke(new Action(SendState));
    }

    private void SendState()
    {
        publishPending = false;
        if (IsDisposed || Disposing || !shellReady || shell.CoreWebView2 == null) return;
        shell.CoreWebView2.PostWebMessageAsJson(json.Serialize(new
        {
            accounts = accounts.Where(account => views.ContainsKey(account.Id)).Select(account => new
            {
                account.Id, account.Name, account.Service, views[account.Id].Status
            }).ToArray(),
            selected = selected == null ? null : selected.Account.Id,
            hiddenChats = hiddenChats.Values.Where(IsCurrentHiddenChat).Select(item => new
            {
                key = item.Key, title = String.IsNullOrWhiteSpace(item.Title) ? "Чат" : item.Title,
                account = views[item.AccountId].Account.Service + " · " + views[item.AccountId].Account.Name
            }).ToArray(),
            activity = activity.Where(item => item.View.SessionVerified)
                .OrderByDescending(item => item.SentAt > 0 ? item.SentAt : item.SortTime)
                .ThenByDescending(item => item.SortTime).Select(item => new
            {
                item.Id, item.Title, item.Preview, item.SentAt, item.SentLabel, item.Kind, item.View.Account.Name, item.View.Account.Service,
                AccountId = item.View.Account.Id, item.Cached, item.SharedChat, item.SharedMessageId, item.MessageSignature,
                ChatKey = ChatKey(item),
                CanOpenChat = item.Peer != null || item.Notification != null
            }).ToArray()
        }));
    }

    private sealed class CachedChat
    {
        public string AccountId { get; set; }
        public string SessionKey { get; set; }
        public string Peer { get; set; }
        public string Kind { get; set; }
        public string Title { get; set; }
        public long SentAt { get; set; }
        public long SortTime { get; set; }
        public long ExpiresAt { get; set; }
    }

    private sealed class ShellMessage
    {
        public string Action { get; set; }
        public string Id { get; set; }
        public string[] Ids { get; set; }
        public string Name { get; set; }
        public string Service { get; set; }
        public string Theme { get; set; }
        public bool FollowClient { get; set; }
        public ClientMessage Client { get; set; }
    }

    private sealed class Activity
    {
        public string Id { get; set; }
        public AccountView View { get; set; }
        public bool IsDiscordSummary { get; set; }
        public bool Cached { get; set; }
        public long CacheExpiresAt { get; set; }
        public long NotificationRevision { get; set; }
        public string Peer { get; set; }
        public string Kind { get; set; }
        public string SharedChat { get; set; }
        public string SharedMessageId { get; set; }
        public string MessageSignature { get; set; }
        public string GroupingMessageId { get; set; }
        public string Title { get; set; }
        public string Preview { get; set; }
        public CoreWebView2Notification Notification { get; set; }
        public long SentAt { get; set; }
        public string SentLabel { get; set; }
        public long SortTime { get; set; }
        public string Surface { get; set; }
    }

    private async Task RunSelfTest()
    {
        await WaitFor(() => shellReady, "Shell did not initialize");
        if (accounts.Count == 0)
        {
            var first = await AddAccount("Telegram", "Первый");
            var second = await AddAccount("Telegram", "Второй");
            await WaitForAsync(async () => await shell.CoreWebView2.ExecuteScriptAsync(
                "document.querySelectorAll('.account-row .service-icon.telegram').length === 2 && document.documentElement.scrollWidth === innerWidth") == "true",
                "Account icons or shell layout did not render");
            await shell.CoreWebView2.ExecuteScriptAsync("document.querySelector('button[data-theme=light]').click()");
            await WaitFor(() => browserHost.BackColor == Color.FromArgb(232, 225, 212), "Light theme did not reach native workspace");
            await WaitForFixture(first);
            await WaitForFixture(second);
            await VerifyChatTransition(second);
            await first.Browser.CoreWebView2.ExecuteScriptAsync("document.title = '4 notifications'");
            await WaitFor(() => first.LastDiagnosticTitleCount == 4, "Hidden view title change did not arrive");
            await first.Browser.CoreWebView2.ExecuteScriptAsync("localStorage.setItem('profile-test', 'first')");
            Assert(await second.Browser.CoreWebView2.ExecuteScriptAsync("localStorage.getItem('profile-test')") == "null", "Profiles shared localStorage");
            await second.Browser.CoreWebView2.ExecuteScriptAsync("localStorage.setItem('profile-test', 'second')");
            await first.Browser.CoreWebView2.ExecuteScriptAsync("sendFixtureNotification()");
            await WaitFor(() => activity.Any(item => item.View == first), "Hidden view notification did not arrive");
            var firstEvent = activity.Single(item => item.View == first);
            Assert(firstEvent.Surface == "Аккаунт в фоне" && firstEvent.Preview == "PRIVATE_FIXTURE_TEXT", "Preview or background state missing");
            await OpenActivity(firstEvent.Id);
            await WaitForAsync(async () => await first.Browser.CoreWebView2.ExecuteScriptAsync("window.fixtureClicked") == "true", "Notification click did not reach the page");
            await first.Browser.CoreWebView2.ExecuteScriptAsync("window.fixtureNotification.close()");
            await WaitFor(() => firstEvent.Notification == null, "Closed notification remained active");
            await OpenActivity(firstEvent.Id);
            await WaitForAsync(async () => await first.Browser.CoreWebView2.ExecuteScriptAsync("location.hash") == "\"#101\"", "Expired notification did not navigate to the recorded chat");
            WindowState = FormWindowState.Minimized;
            await second.Browser.CoreWebView2.ExecuteScriptAsync("sendFixtureNotification()");
            await WaitFor(() => activity.Any(item => item.View == second), "Minimized window notification did not arrive");
            Assert(activity.Find(item => item.View == second).Surface == "Окно свёрнуто", "Minimized state was not recorded");
            ScanChatList(second);
            await WaitFor(() => second.ChatSnapshot != null, "Chat list baseline was not established");
            await second.Browser.CoreWebView2.ExecuteScriptAsync("document.querySelector('.dialog-subtitle-badge').textContent = '1'");
            ScanChatList(second);
            await WaitFor(() => activity.Any(item => item.View == second && item.Peer == "202" && item.Preview == "List preview"), "Chat list update without an OS notification was missed");
            WindowState = FormWindowState.Normal;
            var listEntry = activity.Single(item => item.View == second && item.Peer == "202");
            await WaitForAsync(async () => await shell.CoreWebView2.ExecuteScriptAsync(
                "!!document.querySelector('[data-id=" + listEntry.Id + "]')") == "true", "Telegram inbox button did not render");
            await shell.CoreWebView2.ExecuteScriptAsync("document.querySelector('[data-id=\"" + listEntry.Id + "\"]').click()");
            await WaitForAsync(async () => selected == second &&
                await second.Browser.CoreWebView2.ExecuteScriptAsync("location.hash") == "\"#202\"", "Inbox click did not route the list entry in its own profile");
            Assert(!File.ReadAllText(notificationLog).Contains("PRIVATE_FIXTURE_TEXT"), "Notification body leaked into diagnostics");
            var vk = await AddAccount("ВКонтакте", "VK fixture");
            var discord = await AddAccount("Discord", "Discord fixture");
            foreach (var view in new[] { vk, discord })
            {
                await WaitForFixture(view);
                await view.Browser.CoreWebView2.ExecuteScriptAsync("sendFixtureNotification()");
                await WaitFor(() => activity.Any(item => item.View == view && item.Preview == "PRIVATE_FIXTURE_TEXT"), "Native preview missing for " + view.Account.Service);
                await OpenActivity(activity.Single(item => item.View == view).Id);
                await WaitForAsync(async () => await view.Browser.CoreWebView2.ExecuteScriptAsync("window.fixtureClicked") == "true", "Native click did not reach " + view.Account.Service);
            }
            await SelectAccount(first);
            await VerifyChatList(vk, "document.querySelector('[data-fixture-vk]').className = '_im_dialog_unread'; document.querySelector('[data-fixture-vk]').textContent = '2'", "c42", "VK list preview", "/im?sel=c42");
            await SelectAccount(first);
            await VerifyChatList(discord, "document.querySelector('[data-fixture-discord]').className = 'unread__123'", "/channels/@me/123456789012345678", "Discord list preview", "/channels/@me/123456789012345678");
            FinishTest("PASS: native notifications and direct list previews and routes for all three services, minimized notifications and private diagnostics", 0);
            return;
        }

        Assert(accounts.Count == 4, "Saved accounts did not restore");
        Assert(await shell.CoreWebView2.ExecuteScriptAsync("document.documentElement.dataset.theme") == "\"light\"" &&
            browserHost.BackColor == Color.FromArgb(232, 225, 212), "Selected theme did not persist across restart");
        var savedFirst = views[accounts[0].Id];
        var savedSecond = views[accounts[1].Id];
        await WaitForFixture(savedFirst);
        await WaitForFixture(savedSecond);
        Assert(await savedFirst.Browser.CoreWebView2.ExecuteScriptAsync("localStorage.getItem('profile-test')") == "\"first\"", "First profile did not persist");
        Assert(await savedSecond.Browser.CoreWebView2.ExecuteScriptAsync("localStorage.getItem('profile-test')") == "\"second\"", "Second profile did not persist");

        var savedVk = views[accounts[2].Id];
        var savedDiscord = views[accounts[3].Id];
        await WaitForFixture(savedVk);
        await WaitForFixture(savedDiscord);
        await savedFirst.Browser.CoreWebView2.ExecuteScriptAsync("document.querySelector('.dialog-subtitle-badge').textContent = '3'");
        await savedVk.Browser.CoreWebView2.ExecuteScriptAsync("const badge = document.querySelector('[data-fixture-vk]'); badge.className = '_im_dialog_unread'; badge.textContent = '2'");
        await savedDiscord.Browser.CoreWebView2.ExecuteScriptAsync("document.querySelector('[data-fixture-discord]').className = 'unread__123'");
        await savedFirst.Browser.CoreWebView2.ExecuteScriptAsync("document.querySelector('.chatlist').insertAdjacentHTML('beforeend', '<div class=rp data-peer-id=303><span class=dialog-title>Read chat</span></div>')");
        chatListTimer.Start();
        await WaitFor(() => activity.Count == 3, "Initial unread chats did not appear for all three services");
        Assert(activity.All(item => item.SentAt == 0 && item.SortTime == 0 && item.Preview.Length > 0), "Initial unread rows must show their preview without inventing a send time");
        await WaitForAsync(async () => await shell.CoreWebView2.ExecuteScriptAsync("document.querySelectorAll('#activity .row-preview').length") == "3", "Initial previews did not render in the inbox");
        var vkActivity = activity.Single(item => item.View == savedVk);
        await savedVk.Browser.CoreWebView2.ExecuteScriptAsync("document.querySelector('._im_dialog_link').textContent = 'VK updated title'");
        await WaitFor(() => vkActivity.Title == "VK updated title", "VK title-only update did not reach the existing inbox row");
        await savedVk.Browser.CoreWebView2.ExecuteScriptAsync("document.querySelector('[data-fixture-vk]').textContent = '0'");
        await WaitFor(() => !activity.Any(item => item.View == savedVk), "Read chat stayed in the inbox");
        await Task.Delay(chatListTimer.Interval + 500);
        Assert(activity.Count == 2, "Repeated scans duplicated an unread row");
        Assert(activity.Any(item => item.View == savedDiscord && item.Kind == "direct" && item.Title == "Discord fixture chat"), "Discord DM name or category missing");
        await savedDiscord.Browser.CoreWebView2.ExecuteScriptAsync("document.title = '(9) Discord | Friends'; document.querySelector('[data-fixture-server-badge]').textContent = '4'");
        await WaitFor(() => activity.Any(item => item.View == savedDiscord && item.IsDiscordSummary && item.Kind == "server" && item.Preview == "Упоминания: 4"), "Discord server mention summary did not use the server badge");
        await savedDiscord.Browser.CoreWebView2.ExecuteScriptAsync("document.querySelector('[data-fixture-server-badge]').textContent = ''");
        await WaitFor(() => !activity.Any(item => item.View == savedDiscord && item.IsDiscordSummary), "Discord server summary stayed after badge cleared");

        chatListTimer.Stop();
        var core = savedFirst.Browser.CoreWebView2;
        await core.ExecuteScriptAsync("" +
            "const list = document.querySelector('.chatlist'); list.style.cssText = 'height:200px;overflow-y:auto';" +
            "list.firstElementChild.style.height = '600px';" +
            "list.addEventListener('scroll', () => { if (list.scrollTop < 390 || list.dataset.appended) return; list.dataset.appended = 'true';" +
            "list.insertAdjacentHTML('beforeend', '<div class=rp data-peer-id=909 style=height:200px><span class=dialog-title>Older chat</span><span class=dialog-subtitle-badge>1</span></div>'); });");
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        for (int attempt = 0; attempt < 15 && !activity.Any(item => item.Peer == "909"); attempt++)
        {
            var rows = await core.ExecuteScriptAsync(chatListScanScripts["Telegram"] + "true)");
            if (rows != "false" && rows != "null") UpdateChatList(savedFirst, json.Deserialize<ChatPreview[]>(rows));
            await Task.Delay(100);
        }
        Assert(activity.Any(item => item.View == savedFirst && item.Peer == "909"), "Scrolling did not discover the old unread chat");
        long oldChatMs = stopwatch.ElapsedMilliseconds;
        cacheDirty = true;
        SaveInboxCache();
        var restored = LoadInboxCache();
        Assert(restored != null && restored[savedFirst.Account.Id].Any(item => item.Peer == "909" && item.Title == "Older chat"), "Encrypted inbox snapshot did not restore the old unread chat");
        FinishTest("PASS: startup unread reconciliation, Discord mentions, scroll-discovered Telegram chat (" + oldChatMs + " ms), encrypted inbox cache", 0);
    }

    private async Task VerifyChatTransition(AccountView view)
    {
        var core = view.Browser.CoreWebView2;
        const string cover = "document.getElementById('agrmes-chat-transition')";
        string hasBlur = "getComputedStyle(" + cover + ").backdropFilter === 'blur(16px)'";
        await RunChatTransition(view, true, async request =>
        {
            Assert(!view.Browser.Enabled, "Messenger input was enabled during transition");
            Assert(await core.ExecuteScriptAsync(hasBlur) == "true", "Blur did not cover the original page");
            core.Navigate(FixtureOrigin + "/index.html?transition-test");
            await WaitForAsync(async () => await core.ExecuteScriptAsync(
                "location.search === '?transition-test' && " + hasBlur) == "true", "Blur did not survive navigation");
        });
        Assert(view.Browser.Enabled && await core.ExecuteScriptAsync(cover + " === null") == "true",
            "Transition did not restore the messenger");
    }

    private async Task VerifyChatList(AccountView view, string markUnread, string peer, string preview, string route)
    {
        ScanChatList(view);
        await WaitFor(() => view.ChatSnapshot != null && view.ChatSnapshot.ContainsKey(peer), "Chat list baseline missing for " + view.Account.Service);
        await view.Browser.CoreWebView2.ExecuteScriptAsync(markUnread);
        ScanChatList(view);
        await WaitFor(() => activity.Any(item => item.View == view && item.Peer == peer && item.Preview == preview), "Unread chat missed for " + view.Account.Service);
        var entry = activity.Single(item => item.View == view && item.Peer == peer);
        Assert(entry.Surface == "Аккаунт в фоне", "List update did not come from the hidden account");
        await OpenActivity(entry.Id);
        await WaitFor(() => new Uri(view.Browser.CoreWebView2.Source).Fragment == "#" + route,
            "Chat route did not open for " + view.Account.Service);
    }

    private static async Task WaitForFixture(AccountView view)
    {
        await WaitForAsync(async () => await view.Browser.CoreWebView2.ExecuteScriptAsync("typeof sendFixtureNotification === 'function'") == "true", "Fixture did not load");
    }

    private static Task WaitFor(Func<bool> condition, string error)
    {
        return WaitForAsync(() => Task.FromResult(condition()), error);
    }

    private static async Task WaitForAsync(Func<Task<bool>> condition, string error)
    {
        var deadline = DateTime.UtcNow.AddSeconds(12);
        do
        {
            if (await condition()) return;
            await Task.Delay(100);
        } while (DateTime.UtcNow < deadline);
        throw new InvalidOperationException(error);
    }

    private static void Assert(bool condition, string error)
    {
        if (!condition) throw new InvalidOperationException(error);
    }

    private void FinishTest(string result, int code)
    {
        File.WriteAllText(Path.Combine(dataDirectory, "result.txt"), result);
        ExitCode = code;
        Close();
    }
}

