using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal sealed partial class ProbeWindow
{
    private static readonly TimeSpan BrowserRestartInterval = TimeSpan.FromSeconds(15);
    private CoreWebView2Environment failedEnvironment;
    private DateTime lastEnvironmentRestart;
    private DateTime lastShellRestart;
    private bool recoveringEnvironment;
    private bool recoveringShell;

    private async Task<CoreWebView2Environment> CreateAccountEnvironment()
    {
        var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(dataDirectory, "WebView2"));
        environment.BrowserProcessExited += (sender, args) =>
        {
            if (args.BrowserProcessExitKind != CoreWebView2BrowserProcessExitKind.Failed ||
                accountEnvironment != environment || Disposing || IsDisposed) return;
            if (test)
            {
                BeginInvoke(new Action(() => FinishTest("Browser process exited unexpectedly.", 1)));
                return;
            }
            // This event fires after the failed process has released its profile resources.
            failedEnvironment = environment;
            shellReady = false;
            ++chatOpenSequence;
            ++selectionSequence;
            selected = displayed ?? selected;
            foreach (var view in views.Values) InvalidateBrowserDocument(view);
            QueueEnvironmentRecovery();
        };
        return environment;
    }

    private void QueueEnvironmentRecovery()
    {
        if (recoveringEnvironment || failedEnvironment == null || Disposing || IsDisposed) return;
        recoveringEnvironment = true;
        BeginInvoke(new Action(RecoverEnvironment));
    }

    private async void RecoverEnvironment()
    {
        try
        {
            await WaitForBrowserRestart(lastEnvironmentRestart);
            if (Disposing || IsDisposed || failedEnvironment != accountEnvironment) return;
            lastEnvironmentRestart = DateTime.UtcNow;
            failedEnvironment = null;
            DiscardBackgroundBrowser(backgroundBrowser);
            ReplaceShellBrowser();
            var activeViews = views.Values.ToArray();
            foreach (var view in activeViews) ReplaceAccountBrowser(view);
            var rebound = await CreateAccountEnvironment();
            if (Disposing || IsDisposed) return;
            accountEnvironment = rebound;
            await InitializeShell();
            if (Disposing || IsDisposed || failedEnvironment != null) return;
            await Task.WhenAll(activeViews.Select(view => InitializeAccountBrowser(view, startup: true)));
        }
        catch (Exception error)
        {
            if (!Disposing && !IsDisposed && failedEnvironment == null) ShowBrowserRecoveryError(error);
        }
        finally
        {
            recoveringEnvironment = false;
            QueueEnvironmentRecovery();
        }
    }

    private void HandleShellProcessFailure(CoreWebView2 core, CoreWebView2ProcessFailedKind kind)
    {
        if (Disposing || IsDisposed || shell.CoreWebView2 != core || !NeedsRendererRestart(kind)) return;
        shellReady = false;
        if (recoveringShell) return;
        recoveringShell = true;
        var failed = shell;
        BeginInvoke(new Action(async () =>
        {
            try
            {
                await WaitForBrowserRestart(lastShellRestart);
                if (Disposing || IsDisposed || shell != failed || failedEnvironment != null) return;
                if (test) { FinishTest("Shell renderer failed: " + kind, 1); return; }
                lastShellRestart = DateTime.UtcNow;
                ReplaceShellBrowser();
                await InitializeShell();
            }
            catch (Exception error)
            {
                if (!Disposing && !IsDisposed && failedEnvironment == null) ShowBrowserRecoveryError(error);
            }
            finally { recoveringShell = false; }
        }));
    }

    private void HandleAccountProcessFailure(AccountView view, CoreWebView2 core, CoreWebView2ProcessFailedKind kind)
    {
        if (Disposing || IsDisposed || view.Browser.CoreWebView2 != core) return;
        TraceAccount(view, "process-failed", kind.ToString());
        if (!NeedsRendererRestart(kind) || view.RestartingBrowser) return;
        if (view == displayed || view == selected) ++chatOpenSequence;
        InvalidateBrowserDocument(view);
        PublishState();
        view.RestartingBrowser = true;
        var failed = view.Browser;
        BeginInvoke(new Action(async () =>
        {
            try
            {
                await WaitForBrowserRestart(view.LastRestart);
                if (Disposing || IsDisposed || view.Browser != failed || failedEnvironment != null) return;
                if (test) { FinishTest("Account renderer failed: " + kind, 1); return; }
                view.LastRestart = DateTime.UtcNow;
                if (backgroundAccount == view) DiscardBackgroundBrowser(backgroundBrowser);
                ReplaceAccountBrowser(view);
                await InitializeAccountBrowser(view);
            }
            catch (Exception error)
            {
                if (!Disposing && !IsDisposed && failedEnvironment == null)
                {
                    view.Status = "Ошибка восстановления WebView2.";
                    TraceAccount(view, "recovery-failed", error.GetType().Name);
                    PublishState();
                }
            }
            finally { view.RestartingBrowser = false; }
        }));
    }

    private static bool NeedsRendererRestart(CoreWebView2ProcessFailedKind kind)
    {
        return kind == CoreWebView2ProcessFailedKind.RenderProcessExited ||
            kind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive;
    }

    private static Task WaitForBrowserRestart(DateTime previous)
    {
        var remaining = BrowserRestartInterval - (DateTime.UtcNow - previous);
        return remaining > TimeSpan.Zero && remaining <= BrowserRestartInterval ? Task.Delay(remaining) : Task.CompletedTask;
    }

    private void InvalidateBrowserDocument(AccountView view)
    {
        view.PendingNavigation = null;
        view.DocumentRevision++;
        view.SessionVerified = false;
        view.Status = "Восстановление соединения…";
        foreach (var entry in activity.Where(item => item.View == view)) entry.Notification = null;
    }

    private void ReplaceShellBrowser()
    {
        shellReady = false;
        var previous = shell;
        shell = new WebView2 { Dock = DockStyle.Fill, Margin = Padding.Empty };
        previous.Dispose();
        layout.Controls.Add(shell, 0, 0);
    }

    private void ReplaceAccountBrowser(AccountView view)
    {
        var previous = view.Browser;
        view.Browser = new WebView2 { Bounds = browserHost.ClientRectangle, TabStop = view == displayed };
        previous.Dispose();
        browserHost.Controls.Add(view.Browser);
        if (view == displayed) view.Browser.BringToFront();
        else view.Browser.SendToBack();
    }

    private void ShowBrowserRecoveryError(Exception error)
    {
        Program.LogStartupFailure(error);
        MessageBox.Show(this, "Не удалось восстановить WebView2. Перезапусти приложение.", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
