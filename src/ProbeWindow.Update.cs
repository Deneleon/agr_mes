using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class ProbeWindow
{
    private Timer updateTimer;
    private readonly AppUpdate updater = new AppUpdate();
    private AppUpdate.Release availableUpdate;
    private bool checkingUpdates;
    private bool installingUpdate;
    private string updateStatus;

    private async void StartUpdateChecks()
    {
        if (test || !String.Equals(Path.GetFileName(Application.ExecutablePath), "AgrMes.exe",
            StringComparison.OrdinalIgnoreCase)) return;
        if (updateTimer != null)
        {
            SendUpdateState();
            return;
        }
        updateTimer = new Timer { Interval = (int)TimeSpan.FromHours(4).TotalMilliseconds };
        updateTimer.Tick += async (sender, args) => await CheckForUpdate();
        FormClosed += (sender, args) => updateTimer.Dispose();
        updateTimer.Start();
        await CheckForUpdate();
    }

    private async Task CheckForUpdate()
    {
        if (checkingUpdates || installingUpdate) return;
        checkingUpdates = true;
        try
        {
            availableUpdate = await Task.Run(() => updater.Check());
            updateStatus = availableUpdate == null ? "Обновлений нет" : "Доступна версия " + availableUpdate.Version.ToString(3);
        }
        catch (Exception)
        {
            updateStatus = availableUpdate == null
                ? "Не удалось проверить обновления. Повторим через четыре часа."
                : "Доступна версия " + availableUpdate.Version.ToString(3) + ". Последняя проверка не удалась.";
        }
        finally
        {
            checkingUpdates = false;
            SendUpdateState();
        }
    }

    private async Task InstallUpdate()
    {
        var release = availableUpdate;
        if (release == null || installingUpdate || test) return;
        installingUpdate = true;
        updateStatus = "Загружается версия " + release.Version.ToString(3);
        SendUpdateState();
        try
        {
            await Task.Run(() => AppUpdate.DownloadAndStart(release));
            if (!IsDisposed && !Disposing) Close();
        }
        catch (Exception error)
        {
            installingUpdate = false;
            updateStatus = "Не удалось установить обновление. " + error.Message;
            SendUpdateState();
        }
    }

    private void SendUpdateState()
    {
        if (IsDisposed || Disposing || !shellReady || shell.CoreWebView2 == null) return;
        shell.CoreWebView2.PostWebMessageAsJson(json.Serialize(new
        {
            appUpdate = new { available = availableUpdate != null && !installingUpdate, installing = installingUpdate, status = updateStatus }
        }));
    }
}
