using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class ProbeWindow
{
    private static readonly string VkOpenContactScript = File.ReadAllText(AssetPath("vk-open-contact.js"));
    private static readonly string TelegramResolveContactScript = File.ReadAllText(AssetPath("telegram-resolve-contact.js"));
    private static readonly string DiscordOpenContactScript = File.ReadAllText(AssetPath("discord-open-contact.js"));
    private static readonly string ClientCurrentChatScript = File.ReadAllText(AssetPath("client-current-chat.js"));
    private bool clientsVisible;
    private string clientTheme = "dark";
    private ClientDirectory directory;
    private string directoryError;
    private string activeClientId;
    private bool readingActiveClient;
    private bool activeClientRefreshPending;
    private bool followClientOnAccountSwitch;
    private ClientRecord openingClient;
    private AccountView openingClientView;
    private int openingClientRequest;
    private readonly Dictionary<string, string> discordRecipientIds = new Dictionary<string, string>();

    private void LoadClientDirectory()
    {
        if (directory == null && directoryError == null)
        {
            try { directory = new ClientDirectory(dataDirectory, json); }
            catch (Exception) { directoryError = "Не удалось открыть локальную базу клиентов."; }
        }
    }

    private void ShowClients()
    {
        LoadClientDirectory();
        clientsVisible = true;
        SendClientState(openClients: true);
    }

    private void SendClientState(bool openClients = false, int? savedEditor = null)
    {
        if (!shellReady || !clientsVisible || IsDisposed || Disposing) return;
        shell.CoreWebView2.PostWebMessageAsJson(json.Serialize(new { clientState = new
        {
            theme = clientTheme,
            activeClientId,
            openClients,
            savedEditor,
            tags = directory == null ? null : directory.Tags.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(),
            clients = directory == null ? null : directory.Clients.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(item => new
                {
                    item.Id, item.Name, item.Note, item.TagIds,
                    Links = ClientDirectory.Services.Select(service => item.LinkFor(service)).Where(link => link != null)
                        .Select(link => new { link.Service, link.Value, link.AccountId }).ToArray()
                }).ToArray(),
            error = directoryError
        } }));
        RefreshActiveClient();
    }

    private async void RefreshActiveClient()
    {
        if (!clientsVisible || !shellReady || directory == null || IsDisposed || Disposing) return;
        var view = displayed;
        if (view == null || view != selected || !view.Browser.Enabled)
        {
            PublishActiveClient(null);
            return;
        }
        var core = view.Browser.CoreWebView2;
        if (core == null || !IsChatListPage(view.Account.Service, core.Source))
        {
            PublishActiveClient(null);
            return;
        }
        if (readingActiveClient)
        {
            activeClientRefreshPending = true;
            return;
        }
        readingActiveClient = true;
        string source = core.Source;
        var revision = view.DocumentRevision;
        string sessionKey = view.SessionKey;
        try
        {
            var client = await FindClientInChat(view, source);
            if (IsDisposed || Disposing || !clientsVisible || displayed != view || selected != view ||
                !view.Browser.Enabled || core.Source != source || view.DocumentRevision != revision || view.SessionKey != sessionKey) return;
            PublishActiveClient(client == null ? null : client.Id);
        }
        catch (System.Runtime.InteropServices.COMException) { }
        catch (InvalidOperationException) { }
        finally
        {
            readingActiveClient = false;
            if (activeClientRefreshPending)
            {
                activeClientRefreshPending = false;
                RefreshActiveClient();
            }
        }
    }

    private async Task<ClientRecord> FindClientInChat(AccountView view, string source)
    {
        string service = view.Account.Service;
        var address = new Uri(source);
        string peer = service == "Discord" ? address.AbsolutePath : service == "ВКонтакте" ? VkChatPeer(address) : null;
        var handles = new string[0];
        if (service == "Telegram")
        {
            var chat = await ReadTelegramClientChat(view);
            if (chat != null) { peer = chat.peer; handles = chat.handles ?? handles; }
        }
        if (!IsDirectClientChat(service, peer)) return null;
        DiscordClientRecipient discord = null;
        if (service == "Discord")
        {
            discord = await ReadDiscordRecipient(view, peer);
            if (discord != null && discord.Handle != null) handles = new[] { discord.Handle };
        }
        else if (service == "ВКонтакте" && directory.Clients.Any(client =>
            client.Links.Any(link => link.Service == service && link.Handle != null)))
        {
            string handle = await ReadContactRoute(view, ClientCurrentChatScript + "(\"ВКонтакте\")");
            if (handle != null) handles = new[] { handle };
        }
        var confirmed = directory.Clients.Where(client =>
        {
            var link = client.LinkFor(service);
            if (link == null || link.Peer == null) return false;
            if (link.Peer == peer && (service != "Discord" || link.AccountId == view.Account.Id ||
                (link.AccountId == null && discord != null))) return true;
            string recipientId;
            return discord != null && link.AccountId != null && link.AccountId != view.Account.Id &&
                discordRecipientIds.TryGetValue(link.Peer, out recipientId) && recipientId == discord.Id;
        }).Take(2).ToArray();
        if (confirmed.Length != 0) return confirmed.Length == 1 ? confirmed[0] : null;
        if (handles.Length == 0) return null;
        var matches = directory.Clients.Where(client =>
        {
            var link = client.LinkFor(service);
            return link != null && link.Handle != null && handles.Contains(link.Handle, StringComparer.OrdinalIgnoreCase);
        }).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private async Task SwitchAccount(AccountView view)
    {
        var from = displayed;
        var pendingClient = from != null && !from.Browser.Enabled && openingClientView == from &&
            IsChatSessionCurrent(from, openingClientRequest) ? openingClient : null;
        int request = ++chatOpenSequence;
        if (!followClientOnAccountSwitch || from == null || from == view || from != selected ||
            (!from.Browser.Enabled && pendingClient == null) || from.Browser.CoreWebView2 == null)
        {
            await SelectAccount(view);
            return;
        }

        LoadClientDirectory();
        var core = from.Browser.CoreWebView2;
        string source = core.Source;
        var revision = from.DocumentRevision;
        string sessionKey = from.SessionKey;
        ClientRecord client = pendingClient;
        if (client == null && directory != null && IsChatListPage(from.Account.Service, source))
        {
            client = await FindClientInChat(from, source);
            // Telegram's username lookup can finish just after the first read.
            if (client == null && from.Account.Service == "Telegram" && request == chatOpenSequence &&
                !Disposing && !IsDisposed && core.Source == source)
            {
                await Task.Delay(120);
                if (request == chatOpenSequence && !Disposing && !IsDisposed && core.Source == source)
                    client = await FindClientInChat(from, source);
            }
        }
        if (request != chatOpenSequence || Disposing || IsDisposed) return;
        if (!followClientOnAccountSwitch || client == null || from != displayed || from != selected ||
            from.SessionKey != sessionKey || (pendingClient == null && (core.Source != source || from.DocumentRevision != revision)))
        {
            await SelectAccount(view);
            return;
        }

        var currentClient = directory.Clients.Find(item => item.Id == client.Id);
        var link = currentClient == null ? null : currentClient.LinkFor(view.Account.Service);
        DiscordClientRecipient discord = null;
        if (link != null && link.Service == "Discord" && link.Peer != null && link.AccountId != null && link.AccountId != view.Account.Id)
        {
            // Resolve the account-scoped channel to an immutable recipient before switching profiles.
            AccountView original;
            if (views.TryGetValue(link.AccountId, out original)) discord = await ReadDiscordRecipient(original, link.Peer);
            if (discord != null) discordRecipientIds[link.Peer] = discord.Id;
            link = null;
        }
        if (request != chatOpenSequence || Disposing || IsDisposed) return;
        if (!followClientOnAccountSwitch || from != displayed || from != selected ||
            from.SessionKey != sessionKey || (pendingClient == null && (core.Source != source || from.DocumentRevision != revision)))
        {
            await SelectAccount(view);
            return;
        }
        Action<string> report = status =>
        {
            if (clientsVisible) ShowClientNotice(status, client.Id);
            else ShowChatOpenStatus(status);
        };
        await RunClientChatTransition(view, client, async transition =>
        {
            report("");
            if (discord != null)
            {
                await OpenClientHandle(new ClientLink { Service = "Discord", Handle = discord.Handle }, view, transition, report, discord.Id);
                return;
            }
            if (link != null && link.Handle != null)
            {
                await OpenClientHandle(link, view, transition, report);
                return;
            }
            if (link != null)
            {
                if (await OpenClientPeer(link, view, transition, report)) return;
            }
            else await SelectAccount(view);

            await ShowMessengerHome(view, transition);
        });
    }

    private async Task RunClientChatTransition(AccountView view, ClientRecord client, Func<int, Task> open)
    {
        int request = 0;
        try
        {
            await RunChatTransition(view, !test, async transition =>
            {
                request = transition;
                openingClient = client;
                openingClientView = view;
                openingClientRequest = transition;
                await open(transition);
            });
        }
        finally
        {
            if (request != 0 && openingClientRequest == request)
            {
                openingClient = null;
                openingClientView = null;
            }
        }
    }

    private sealed class DiscordClientRecipient
    {
        public string Id { get; set; }
        public string Handle { get; set; }
    }

    private async Task<DiscordClientRecipient> ReadDiscordRecipient(AccountView view, string peer)
    {
        var core = view.Browser.CoreWebView2;
        if (core == null || !IsChatListPage("Discord", core.Source)) return null;
        string result = await ReadContactRoute(view, DiscordOpenContactScript + "(" + json.Serialize(peer) + ",\"recipient\")");
        if (result == null) return null;
        var recipient = json.Deserialize<DiscordClientRecipient>(result);
        if (recipient == null || recipient.Id == null || !Regex.IsMatch(recipient.Id, @"\A[1-9][0-9]{15,19}\z")) return null;
        recipient.Handle = ClientLink.ParseHandle("Discord", recipient.Handle);
        return recipient;
    }

    private void PublishActiveClient(string id)
    {
        if (activeClientId == id) return;
        activeClientId = id;
        shell.CoreWebView2.PostWebMessageAsJson(json.Serialize(new { activeClientId }));
    }

    private sealed class TelegramClientChat
    {
        public string peer { get; set; }
        public string[] handles { get; set; }
    }

    private async Task<TelegramClientChat> ReadTelegramClientChat(AccountView view)
    {
        string result = await ReadContactRoute(view, ClientCurrentChatScript + "(\"Telegram\")");
        return result == null ? null : json.Deserialize<TelegramClientChat>(result);
    }

    private async Task HandleClientMessage(ClientMessage message)
    {
        if (message == null || IsDisposed || Disposing) return;
        try
        {
            if (message.Action == "close")
            {
                clientsVisible = false;
                shell.CoreWebView2.PostWebMessageAsJson(json.Serialize(new { closeClients = true }));
                return;
            }
            if (!clientsVisible || directory == null) return;
            switch (message.Action)
            {
                case "create":
                case "save":
                    bool create = message.Action == "create";
                    if (!create && message.Baseline == null)
                        throw new InvalidOperationException("Открой карточку заново перед сохранением.");
                    string id = create ? Guid.NewGuid().ToString("N") : message.ClientId;
                    directory.Change(records =>
                    {
                        var client = create
                            ? new ClientRecord { Id = id, Links = new List<ClientLink>(), TagIds = new List<string>() }
                            : RequireClient(records, id);
                        var baseline = message.Baseline ?? new ClientEditFields();
                        var beforeDiscord = client.LinkFor("Discord");
                        var fields = new[]
                        {
                            SelectClientEdit(message.Telegram, baseline.Telegram, ClientLinkValue(client, "Telegram"), "Telegram"),
                            SelectClientEdit(message.Vk, baseline.Vk, ClientLinkValue(client, "ВКонтакте"), "ВКонтакте"),
                            SelectClientEdit(message.Discord, baseline.Discord, ClientLinkValue(client, "Discord"), "Discord")
                        };
                        bool capturedDiscord = !String.IsNullOrEmpty(message.DiscordAccountId);
                        bool editedDiscord = (message.Discord ?? "") != (baseline.Discord ?? "");
                        if (!create && (capturedDiscord || editedDiscord))
                        {
                            if ((capturedDiscord && ClientLinkValue(client, "Discord") != (baseline.Discord ?? "")) ||
                                (beforeDiscord == null ? "" : beforeDiscord.AccountId ?? "") != (baseline.DiscordAccountId ?? ""))
                                throw new InvalidOperationException("Привязка Discord изменилась. Открой карточку заново, чтобы проверить её.");
                        }
                        UpdateClient(records, client, SelectClientEdit(message.Name, baseline.Name, client.Name, "Имя"), fields, create);
                        var discord = client.LinkFor("Discord");
                        AccountView capturedAccount;
                        if (discord != null && discord.Peer != null && capturedDiscord &&
                            views.TryGetValue(message.DiscordAccountId, out capturedAccount) &&
                            capturedAccount.Account.Service == "Discord")
                            discord.AccountId = capturedAccount.Account.Id;
                        client.Note = ClientDirectory.ValidateNote(SelectClientEdit(message.Note, baseline.Note, client.Note, "Заметка"));
                        var beforeTags = new HashSet<string>(baseline.TagIds ?? new string[0]);
                        var editedTags = new HashSet<string>(message.TagIds ?? new string[0]);
                        var mergedTags = new HashSet<string>(client.TagIds);
                        mergedTags.ExceptWith(beforeTags.Except(editedTags));
                        mergedTags.UnionWith(editedTags.Except(beforeTags));
                        client.TagIds = directory.Tags.Where(tag => mergedTags.Contains(tag.Id)).Select(tag => tag.Id).ToList();
                        if (create) records.Add(client);
                    });
                    SendClientState(savedEditor: message.Request);
                    return;
                case "add-tag":
                    directory.ChangeTag(null, message.Name);
                    break;
                case "rename-tag":
                    if (String.IsNullOrEmpty(message.TagId)) return;
                    directory.ChangeTag(message.TagId, message.Name);
                    break;
                case "delete-tag":
                    directory.DeleteTag(message.TagId);
                    break;
                case "delete":
                    directory.Change(records => records.Remove(RequireClient(records, message.ClientId)));
                    break;
                case "open":
                    var clientToOpen = RequireClient(directory.Clients, message.ClientId);
                    var target = clientToOpen.LinkFor(message.Service);
                    if (target == null) return;
                    var view = AccountForClientLink(target);
                    if (view == null)
                        throw new InvalidOperationException("Сначала добавь свой аккаунт " + target.Service + ".");
                    Action<string> report = status => ShowClientNotice(status, message.ClientId);
                    if (target.Handle != null)
                    {
                        await RunClientChatTransition(view, clientToOpen, request => OpenClientHandle(target, view, request, report));
                        return;
                    }
                    await RunClientChatTransition(view, clientToOpen, request => OpenClientPeer(target, view, request, report));
                    return;
                case "capture-chat":
                    await CaptureClientChat(message);
                    return;
                case "export":
                    TransferClients(export: true, backup: false);
                    return;
                case "import":
                case "import-backup":
                    TransferClients(export: false, backup: message.Action == "import-backup");
                    return;
            }
            SendClientState();
        }
        catch (Exception error)
        {
            if (shellReady && !IsDisposed && !Disposing)
            {
                if (message.Action == "create" || message.Action == "save")
                    shell.CoreWebView2.PostWebMessageAsJson(json.Serialize(new { failedEditor = message.Request }));
                ShowClientNotice(error.Message, message.Action == "open" ? message.ClientId : null);
            }
        }
    }

    private void ShowClientNotice(string message, string clientId = null)
    {
        if (!shellReady || IsDisposed || Disposing) return;
        shell.CoreWebView2.PostWebMessageAsJson(json.Serialize(new { clientNotice = message, noticeClientId = clientId }));
    }

    private async Task CaptureClientChat(ClientMessage message)
    {
        string service = message.Service;
        if (!ClientDirectory.Services.Contains(service)) return;
        var view = displayed;
        string value = null;
        string accountId = null;
        string error = "Открой личный диалог в " + service + " и нажми кнопку ещё раз.";
        if (view != null && view == selected && view.Account.Service == service && view.Browser.Enabled &&
            view.Browser.CoreWebView2 != null)
        {
            var core = view.Browser.CoreWebView2;
            string source = core.Source;
            if (IsChatListPage(service, source))
            {
                string peer;
                if (service == "Telegram")
                {
                    var chat = await ReadTelegramClientChat(view);
                    peer = chat == null ? null : chat.peer;
                }
                else if (service == "Discord")
                    peer = await ReadContactRoute(view, DiscordOpenContactScript + "(null,\"capture-dm\")");
                else
                    peer = VkChatPeer(new Uri(source));

                if (!IsDisposed && !Disposing && displayed == view && selected == view && view.Browser.Enabled &&
                    core.Source == source && IsDirectClientChat(service, peer))
                {
                    value = new ClientLink { Service = service, Peer = peer }.Value;
                    if (service == "Discord") accountId = view.Account.Id;
                    error = null;
                }
            }
        }
        if (!IsDisposed && !Disposing)
            shell.CoreWebView2.PostWebMessageAsJson(json.Serialize(new
            {
                clientCapture = new { request = message.Request, value, accountId, error }
            }));
    }

    private async Task<bool> OpenClientPeer(ClientLink link, AccountView view, int request, Action<string> report)
    {
        if (!IsDirectClientChat(link.Service, link.Peer)) return false;
        if (link.Service == "Discord" && !test)
        {
            if (link.AccountId != null && link.AccountId != view.Account.Id) return false;
            await SelectAccount(view);
            if (!IsClientOpenCurrent(view, request)) return false;
            var limit = System.Diagnostics.Stopwatch.StartNew();
            DiscordClientRecipient recipient = null;
            while (IsClientOpenCurrent(view, request))
            {
                recipient = await ReadDiscordRecipient(view, link.Peer);
                if (recipient != null || limit.Elapsed >= TimeSpan.FromSeconds(3)) break;
                await Task.Delay(150);
            }
            if (!IsClientOpenCurrent(view, request)) return false;
            if (recipient == null)
            {
                report("Discord не подтвердил личный диалог в этом аккаунте. Открой переписку вручную и привяжи её из карточки.");
                return false;
            }
            discordRecipientIds[link.Peer] = recipient.Id;
        }
        var entry = activity.Find(item => item.View == view && item.Peer == link.Peer);
        return await OpenChat(entry ?? new Activity { View = view, Peer = link.Peer }, request, report);
    }

    private async Task OpenClientHandle(ClientLink link, AccountView view, int request, Action<string> report, string discordUserId = null)
    {
        await SelectAccount(view);
        if (!IsClientOpenCurrent(view, request)) return;
        var core = view.Browser.CoreWebView2;
        if (core == null)
        {
            report("Мессенджер ещё подключается. Попробуй открыть контакт после загрузки.");
            return;
        }
        if (link.Service == "Telegram")
        {
            await OpenTelegramContact(link, view, request, report);
            return;
        }
        if (link.Service == "ВКонтакте")
        {
            await OpenVkContact(link, view, request, report);
            return;
        }
        await OpenDiscordContact(link, view, request, report, discordUserId);
    }

    private bool IsClientOpenCurrent(AccountView view, int request)
    {
        return IsChatSessionCurrent(view, request) && selected == view && displayed == view && !Disposing && !IsDisposed;
    }

    private async Task OpenTelegramContact(ClientLink link, AccountView view, int request, Action<string> report)
    {
        var core = view.Browser.CoreWebView2;
        if (!IsChatListPage("Telegram", core.Source)) core.Navigate(ServiceUrls["Telegram"]);
        string script = TelegramResolveContactScript + "(" + json.Serialize(link.Handle.TrimStart('@')) + "," + request + ")";
        for (int attempt = 0; attempt < 32 && IsClientOpenCurrent(view, request); attempt++)
        {
            if (IsChatListPage("Telegram", core.Source))
            {
                var peer = await ReadContactRoute(view, script);
                if (!IsClientOpenCurrent(view, request)) return;
                if (IsDirectClientChat("Telegram", peer))
                {
                    await OpenVerifiedClientChat(link, view, peer, request, report);
                    return;
                }
                if (peer == "not-found")
                {
                    await FailClientContact(link, view, request, "Пользователь " + link.Handle + " не найден в Telegram.", report);
                    return;
                }
                if (peer == "unavailable") break;
            }
            await Task.Delay(150);
        }
        await FailClientContact(link, view, request, "Telegram не подтвердил пользователя " + link.Handle + ".", report);
    }

    private async Task OpenVkContact(ClientLink link, AccountView view, int request, Action<string> report)
    {
        var core = view.Browser.CoreWebView2;
        string handle = link.Handle.TrimStart('@');
        string command = VkOpenContactScript + "(" + json.Serialize(handle) + ")";
        string shortLink = "https://vk.me/" + handle;
        ulong? navigation = null;
        string redirectAddress = null;
        EventHandler<Microsoft.Web.WebView2.Core.CoreWebView2NavigationStartingEventArgs> observeRedirect = (sender, args) =>
        {
            if (!args.IsRedirected)
            {
                navigation = args.Uri == shortLink ? (ulong?)args.NavigationId : null;
                redirectAddress = null;
            }
            else if (navigation == args.NavigationId) redirectAddress = args.Uri;
        };
        core.NavigationStarting += observeRedirect;
        try
        {
            core.Navigate(shortLink);
            for (int attempt = 0; attempt < 36 && IsClientOpenCurrent(view, request); attempt++)
            {
                await Task.Delay(150);
                if (!IsClientOpenCurrent(view, request)) return;
                string source = core.Source;
                if (source == redirectAddress && IsMessengerOrigin("ВКонтакте", source))
                {
                    string peer = VkChatPeer(new Uri(source));
                    if (IsDirectClientChat("ВКонтакте", peer))
                    {
                        if (!await WaitForChatReady(view, peer, request))
                            await FailClientContact(link, view, request, "Не удалось открыть подтверждённый диалог ВКонтакте.", report);
                        return;
                    }
                }
                if (attempt == 15) core.Navigate("https://vk.com/" + handle);
                string result = await ReadContactRoute(view, command);
                if (!IsClientOpenCurrent(view, request)) return;
                if (core.Source == source && IsDirectClientChat("ВКонтакте", result))
                {
                    await OpenVerifiedClientChat(link, view, result, request, report);
                    return;
                }
            }
        }
        finally { if (!view.Browser.IsDisposed) core.NavigationStarting -= observeRedirect; }
        await FailClientContact(link, view, request, "ВКонтакте не подтвердил личный диалог с " + link.Handle + ".", report);
    }

    private async Task OpenVerifiedClientChat(ClientLink link, AccountView view, string peer, int request, Action<string> report)
    {
        var entry = activity.Find(item => item.View == view && item.Peer == peer);
        if (IsClientOpenCurrent(view, request) &&
            !await OpenChat(entry ?? new Activity { View = view, Peer = peer }, request, status => { }))
            await FailClientContact(link, view, request, "Не удалось открыть подтверждённый диалог в " + link.Service + ".", report);
    }

    private async Task FailClientContact(ClientLink link, AccountView view, int request, string message, Action<string> report)
    {
        await ShowMessengerHome(view, request);
        if (IsClientOpenCurrent(view, request))
            report(message + " Проверь имя пользователя в карточке.");
    }

    private async Task ShowMessengerHome(AccountView view, int request)
    {
        if (!IsClientOpenCurrent(view, request)) return;
        var core = view.Browser.CoreWebView2;
        if (core == null || test) return;
        string service = view.Account.Service;
        string home = service == "Discord" ? "https://discord.com/channels/@me" : ServiceUrls[service];
        if (IsChatListPage(service, core.Source))
        {
            var current = new Uri(core.Source);
            if (service == "Telegram") home = current.GetLeftPart(UriPartial.Query);
            if (service == "ВКонтакте") home = current.GetLeftPart(UriPartial.Authority) + "/im";
        }
        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<Microsoft.Web.WebView2.Core.CoreWebView2DOMContentLoadedEventArgs> ready = (sender, args) =>
        {
            Uri source;
            if (!Uri.TryCreate(core.Source, UriKind.Absolute, out source) ||
                !IsMessengerOrigin(service, source.AbsoluteUri)) return;
            bool atHome = service == "Telegram" ? source.AbsolutePath == "/k/" && source.Fragment.Length == 0 :
                service == "Discord" ? source.AbsolutePath == "/channels/@me" :
                source.AbsolutePath == "/im" && VkChatPeer(source) == null;
            if (atHome) loaded.TrySetResult(true);
        };
        core.DOMContentLoaded += ready;
        try
        {
            core.Navigate(home);
            // A Telegram hash-only change does not fire DOMContentLoaded.
            if (service == "Telegram")
            {
                for (int attempt = 0; attempt < 20 && IsClientOpenCurrent(view, request); attempt++)
                {
                    if (core.Source == home) break;
                    await Task.Delay(100);
                }
            }
            else await Task.WhenAny(loaded.Task, Task.Delay(2500));
        }
        finally { if (!view.Browser.IsDisposed) core.DOMContentLoaded -= ready; }
    }

    private async Task OpenDiscordContact(ClientLink link, AccountView view, int request, Action<string> report, string expectedUserId)
    {
        var core = view.Browser.CoreWebView2;
        string script = DiscordOpenContactScript + "(" + json.Serialize(link.Handle) + ",";
        string routeCommand = script + "\"route\"," + json.Serialize(expectedUserId) + ")";
        string stateCommand = script + "\"search-state\")";

        if (IsChatListPage("Discord", core.Source))
        {
            var direct = await ReadContactRoute(view, routeCommand);
            if (!IsClientOpenCurrent(view, request)) return;
            if (IsDirectClientChat("Discord", direct))
            {
                await OpenResolvedDiscordChat(link, view, request, direct, stateCommand, report);
                return;
            }
        }
        var startup = System.Diagnostics.Stopwatch.StartNew();
        System.Diagnostics.Stopwatch search = null;
        System.Diagnostics.Stopwatch confirmation = null;
        string confirmCommand = null;
        bool requestedHome = false;
        long nextOpenAttempt = 0;
        for (int attempt = 0; IsClientOpenCurrent(view, request); attempt++)
        {
            if (confirmation != null ? confirmation.Elapsed >= TimeSpan.FromSeconds(8) :
                search != null ? search.Elapsed >= TimeSpan.FromSeconds(7) :
                startup.Elapsed >= TimeSpan.FromSeconds(12)) break;

            string source = core.Source;
            bool atDiscord = IsChatListPage("Discord", source);
            if (!view.PendingNavigation.HasValue && IsMessengerOrigin("Discord", source))
            {
                if (atDiscord && (search != null || attempt % 5 == 0))
                {
                    // A changed URL alone does not prove the chat belongs to the requested user.
                    var route = await ReadContactRoute(view, confirmCommand ?? routeCommand);
                    if (route == null && confirmCommand != null)
                        route = await ReadContactRoute(view, routeCommand);
                    if (!IsClientOpenCurrent(view, request)) return;
                    if (IsDirectClientChat("Discord", route))
                    {
                        await OpenResolvedDiscordChat(link, view, request, route, stateCommand, report);
                        return;
                    }
                }

                if (core.Source != source) continue;
                string path = new Uri(source).AbsolutePath;
                if (!path.StartsWith("/channels/@me", StringComparison.Ordinal))
                {
                    if (!requestedHome && path != "/login" && core.Source == source)
                    {
                        requestedHome = true;
                        core.Navigate("https://discord.com/channels/@me");
                    }
                }
                else if (link.Handle != null && search == null && startup.ElapsedMilliseconds >= nextOpenAttempt)
                {
                    string result = await ReadContactRoute(view, script + "\"fill\")");
                    if (!IsClientOpenCurrent(view, request)) return;
                    if (result == "searching") search = System.Diagnostics.Stopwatch.StartNew();
                    else if (result == "opening") nextOpenAttempt = startup.ElapsedMilliseconds + 600;
                }
                else if (search != null && confirmCommand == null)
                {
                    string result = await ReadContactRoute(view, script + "\"select\"," + json.Serialize(expectedUserId) + ")", mayNavigate: true);
                    if (!IsClientOpenCurrent(view, request)) return;
                    if (result != null && Regex.IsMatch(result, @"\A[1-9][0-9]{15,19}\z") &&
                        (expectedUserId == null || result == expectedUserId))
                    {
                        confirmCommand = script + "\"confirm-dm\"," + json.Serialize(result) + ")";
                        confirmation = System.Diagnostics.Stopwatch.StartNew();
                    }
                }
            }
            await Task.Delay(150);
        }
        if (search == null)
        {
            await ShowMessengerHome(view, request);
            if (IsClientOpenCurrent(view, request)) report(link.Handle == null
                ? "Discord не нашёл подтверждённый личный диалог с получателем в этом аккаунте."
                : "Поиск в Discord не успел загрузиться. Попробуй открыть диалог ещё раз.");
        }
        else await FailClientContact(link, view, request, "Discord не подтвердил диалог с @" + link.Handle + ".", report);
    }

    private async Task<bool> CloseDiscordSearch(AccountView view, int request, string stateCommand)
    {
        var core = view.Browser.CoreWebView2;
        string state = await ReadContactRoute(view, stateCommand);
        if (!IsClientOpenCurrent(view, request) || state != "open") return true;
        try
        {
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",
                "{\"type\":\"rawKeyDown\",\"key\":\"Escape\",\"code\":\"Escape\",\"windowsVirtualKeyCode\":27}");
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",
                "{\"type\":\"keyUp\",\"key\":\"Escape\",\"code\":\"Escape\",\"windowsVirtualKeyCode\":27}");
        }
        catch (System.Runtime.InteropServices.COMException) { }
        for (int attempt = 0; attempt < 4 && IsClientOpenCurrent(view, request); attempt++)
        {
            if (await ReadContactRoute(view, stateCommand) == "closed") return true;
            await Task.Delay(75);
        }
        return false;
    }

    private async Task OpenResolvedDiscordChat(ClientLink link, AccountView view, int request, string route, string stateCommand, Action<string> report)
    {
        var core = view.Browser.CoreWebView2;
        bool searchClosed = await CloseDiscordSearch(view, request, stateCommand);
        if (!IsClientOpenCurrent(view, request)) return;
        if (!searchClosed)
        {
            string address = ChatDestination("Discord", core.Source, route).AbsoluteUri;
            if (core.Source == address) core.Reload();
            else core.Navigate(address);
            if (!await WaitForChatReady(view, route, request))
                await FailClientContact(link, view, request, "Не удалось открыть подтверждённый диалог в Discord.", report);
            return;
        }
        await OpenVerifiedClientChat(link, view, route, request, report);
    }

    private async Task<string> ReadContactRoute(AccountView view, string script, bool mayNavigate = false)
    {
        try
        {
            var core = view.Browser.CoreWebView2;
            if (core == null || view.Browser.IsDisposed) return null;
            string source = core.Source;
            string sessionKey = view.SessionKey;
            var revision = view.DocumentRevision;
            var result = await core.ExecuteScriptAsync(script);
            if (IsDisposed || Disposing || view.Browser.IsDisposed || view.SessionKey != sessionKey ||
                (!mayNavigate && (core.Source != source || view.DocumentRevision != revision))) return null;
            return result.StartsWith("\"", StringComparison.Ordinal) ? json.Deserialize<string>(result) : null;
        }
        catch (System.Runtime.InteropServices.COMException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private static ClientRecord RequireClient(List<ClientRecord> records, string id)
    {
        var client = records.Find(item => item.Id == id);
        if (client == null) throw new InvalidOperationException("Сначала выбери клиента.");
        return client;
    }

    private AccountView AccountForClientLink(ClientLink link)
    {
        AccountView original;
        // Old Discord records can contain a DM channel scoped to the account that opened it.
        if (link.Service == "Discord" && link.Handle == null && link.AccountId != null)
            return views.TryGetValue(link.AccountId, out original) && original.Account.Service == "Discord" ? original : null;
        if (selected != null && selected.Account.Service == link.Service) return selected;
        return accounts.Where(account => account.Service == link.Service && views.ContainsKey(account.Id))
            .Select(account => views[account.Id]).OrderByDescending(view => view.Status == "Открыт").FirstOrDefault();
    }

    private static void UpdateClient(List<ClientRecord> records, ClientRecord client, string name, string[] fields, bool create)
    {
        for (int i = 0; i < ClientDirectory.Services.Length; i++)
        {
            string service = ClientDirectory.Services[i];
            string value = (fields[i] ?? "").Trim();
            var previous = client.LinkFor(service);
            if (value == (previous == null ? "" : previous.Value)) continue;
            client.Links.RemoveAll(link => link.Service == service);
            if (value.Length == 0) continue;
            var replacement = ParseClientAddress(service, value);
            var owner = records.Find(item => item.Id != client.Id && item.Links.Any(link => link.SameChat(replacement)));
            if (owner != null) throw new InvalidOperationException("Адрес уже сохранён у клиента «" + owner.Name + "».");
            client.Links.Add(replacement);
        }
        if (create && String.IsNullOrWhiteSpace(name) && client.Links.Count > 0) name = client.Links[0].Value;
        client.Name = ClientDirectory.ValidateName(name);
    }

    private static string ClientLinkValue(ClientRecord client, string service)
    {
        var link = client.LinkFor(service);
        return link == null ? "" : link.Value;
    }

    private static string SelectClientEdit(string edited, string baseline, string current, string field)
    {
        edited = edited ?? "";
        baseline = baseline ?? "";
        current = current ?? "";
        if (edited == baseline) return current;
        if (current == baseline || current == edited) return edited;
        throw new InvalidOperationException(field + " — поле изменилось после открытия карточки. Сверь изменения с актуальной карточкой.");
    }
    private static bool IsDirectClientChat(string service, string peer)
    {
        if (!IsChatPeer(service, peer)) return false;
        if (service == "Discord") return peer.StartsWith("/channels/@me/", StringComparison.Ordinal);
        long id;
        return Int64.TryParse(peer, out id) && id > 0 && (service != "ВКонтакте" || id < 2000000000);
    }

    private static ClientLink ParseClientAddress(string service, string value)
    {
        if (value.Length > 160) throw new ArgumentException("Адрес для " + service + " слишком длинный.");
        string peer = null;
        if (service == "Discord" && value.StartsWith("id:", StringComparison.OrdinalIgnoreCase))
            peer = "/channels/@me/" + value.Substring(3);
        else if (service != "Discord" && Regex.IsMatch(value, @"\A[0-9]+\z"))
            peer = value;

        if (Regex.IsMatch(value, @"\A(?:t\.me|vk\.(?:com|ru|me))/", RegexOptions.IgnoreCase)) value = "https://" + value;
        Uri uri;
        if (peer == null && Uri.TryCreate(value, UriKind.Absolute, out uri))
        {
            if (uri.Scheme != "https" || !uri.IsDefaultPort)
                throw new ArgumentException("Проверь адрес для " + service + ".");
            bool telegram = service == "Telegram" && uri.Host == "t.me";
            bool vk = service == "ВКонтакте" && (uri.Host == "vk.me" || IsMessengerOrigin(service, uri.AbsoluteUri));
            if (telegram || vk)
            {
                value = uri.AbsolutePath.Trim('/');
                if (vk && Regex.IsMatch(value, @"\Aid[1-9][0-9]*\z", RegexOptions.IgnoreCase))
                    peer = value.Substring(2);
            }
            else throw new ArgumentException("Проверь адрес для " + service + ".");
        }
        string handle = peer == null ? ClientLink.ParseHandle(service, value) : null;
        if (handle == null && !IsDirectClientChat(service, peer))
            throw new ArgumentException("Проверь ник или адрес для " + service + ".");
        return new ClientLink
        {
            Id = Guid.NewGuid().ToString("N"), Service = service, Peer = peer, Handle = handle
        };
    }

    private class ClientEditFields
    {
        public string Name { get; set; }
        public string Telegram { get; set; }
        public string Vk { get; set; }
        public string Discord { get; set; }
        public string Note { get; set; }
        public string[] TagIds { get; set; }
        public string DiscordAccountId { get; set; }
    }

    private sealed class ClientMessage : ClientEditFields
    {
        public string Action { get; set; }
        public string ClientId { get; set; }
        public string Service { get; set; }
        public string TagId { get; set; }
        public int Request { get; set; }
        public ClientEditFields Baseline { get; set; }
    }
}
