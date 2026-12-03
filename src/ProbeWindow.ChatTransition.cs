using System;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

internal sealed partial class ProbeWindow
{
    private static readonly string ChatTransitionScript = File.ReadAllText(AssetPath("chat-transition.js"));
    private static readonly string ChatReadyScript = File.ReadAllText(AssetPath("chat-ready.js"));
    private int chatSessionRequest;
    private int chatSessionRevision;
    private string chatSessionKey;

    private bool IsChatSessionCurrent(AccountView view, int request)
    {
        return request == chatOpenSequence && (chatSessionRequest != request || view.SessionRevision == chatSessionRevision);
    }

    private async Task RunChatTransition(AccountView view, bool cover, Func<int, Task> open)
    {
        int request = ++chatOpenSequence;
        chatSessionRequest = request;
        chatSessionRevision = view.SessionRevision;
        chatSessionKey = view.SessionKey;
        var browser = view.Browser;
        if (cover && browser.CoreWebView2 == null)
        {
            var startup = System.Diagnostics.Stopwatch.StartNew();
            while (browser.CoreWebView2 == null && startup.Elapsed < TimeSpan.FromSeconds(12) &&
                !view.Status.StartsWith("Ошибка", StringComparison.Ordinal))
            {
                await Task.Delay(100);
                if (!IsChatSessionCurrent(view, request) || Disposing || IsDisposed || browser.IsDisposed) return;
            }
        }
        var core = browser.CoreWebView2;
        if (!cover || core == null)
        {
            if (IsChatSessionCurrent(view, request) && !Disposing && !IsDisposed && !browser.IsDisposed) await open(request);
            return;
        }

        view.ChatTransitionRequest = request;
        if (browser.ContainsFocus) shell.Focus();
        browser.Enabled = false;
        string scriptId = null;
        ExceptionDispatchInfo failure = null;
        try
        {
            string show = ChatCoverCommand(request, true);
            // Register the cover before starting any full navigation. Each request
            // owns its registration, including when the user clicks again mid-load.
            scriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(show);
            if (IsChatSessionCurrent(view, request) && !Disposing && !IsDisposed) await core.ExecuteScriptAsync(show);
            if (IsChatSessionCurrent(view, request) && !Disposing && !IsDisposed) await open(request);
        }
        catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
        try
        {
            if (!browser.IsDisposed && scriptId != null)
            {
                core.RemoveScriptToExecuteOnDocumentCreated(scriptId);
                await core.ExecuteScriptAsync(ChatCoverCommand(request, false));
            }
        }
        catch (COMException) { }
        catch (InvalidOperationException) { }
        finally
        {
            if (!browser.IsDisposed && view.ChatTransitionRequest == request)
            {
                browser.Enabled = true;
                if (displayed == view) RefreshActiveClient();
            }
        }
        if (failure != null && IsChatSessionCurrent(view, request) && !Disposing && !IsDisposed) failure.Throw();
    }

    private static string ChatCoverCommand(int request, bool show)
    {
        return "(" + ChatTransitionScript + ")(" + request + ", " + (show ? "true" : "false") + ")";
    }

    private async Task<bool> WaitForChatReady(AccountView view, string peer, int request)
    {
        var core = view.Browser.CoreWebView2;
        string service = view.Account.Service;
        string command = "(" + ChatReadyScript + ")(" + json.Serialize(service) + ", " + json.Serialize(peer) + ")";
        if (service == "Telegram")
            command = "(" + TelegramChatScript(peer, false) + ") && " + command;

        var limit = System.Diagnostics.Stopwatch.StartNew();
        // VK can render the verified chat while the page is still loading ancillary resources.
        bool requireNavigationCompleted = service != "ВКонтакте";
        while (IsClientOpenCurrent(view, request) && limit.Elapsed < TimeSpan.FromSeconds(8))
        {
            string source = core.Source;
            var revision = view.DocumentRevision;
            Uri address;
            bool atChat = IsChatListPage(service, source) && Uri.TryCreate(source, UriKind.Absolute, out address) &&
                (service == "Telegram" || (service == "Discord" ? address.AbsolutePath : VkChatPeer(address)) == peer);
            if (atChat && (!requireNavigationCompleted || !view.PendingNavigation.HasValue))
            {
                try
                {
                    if (await core.ExecuteScriptAsync(command) == "true" &&
                        (!requireNavigationCompleted || !view.PendingNavigation.HasValue) &&
                        IsClientOpenCurrent(view, request) && core.Source == source && view.DocumentRevision == revision &&
                        (chatSessionKey == null || view.SessionVerified)) return true;
                }
                catch (COMException) { }
                catch (InvalidOperationException) { }
            }
            await Task.Delay(100);
        }
        return false;
    }
}
