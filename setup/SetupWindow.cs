using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class SetupWindow : Form
{
    private readonly TextBox destination = new TextBox { Dock = DockStyle.Fill };
    private readonly TextBox installPath = new TextBox { Dock = DockStyle.Fill, ReadOnly = true, TabStop = false };
    private readonly CheckBox desktop = new CheckBox { Text = "На рабочем столе", AutoSize = true };
    private readonly CheckBox startMenu = new CheckBox { Text = "В меню «Пуск»", AutoSize = true, Checked = true };
    private readonly ProgressBar progress = new ProgressBar { Dock = DockStyle.Fill, Visible = false, Style = ProgressBarStyle.Marquee };
    private readonly Label status = new Label { AutoSize = true, Dock = DockStyle.Fill };
    private readonly Button browse = new Button { Text = "Обзор…", AutoSize = true };
    private readonly Button install = new Button { Text = "Установить", AutoSize = true };
    private readonly Button close = new Button { Text = "Отмена", AutoSize = true };
    private bool installing;

    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (var window = new SetupWindow()) Application.Run(window);
    }

    private SetupWindow()
    {
        Text = "Установка AgrMes";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Font;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        ClientSize = new Size(540, 300);
        destination.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");

        var layout = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Fill, Padding = new Padding(16) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var shortcuts = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        shortcuts.Controls.Add(desktop);
        shortcuts.Controls.Add(startMenu);
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        actions.Controls.Add(close);
        actions.Controls.Add(install);
        layout.Controls.Add(new Label { Text = "Где создать папку AgrMes", AutoSize = true }, 0, 0);
        layout.Controls.Add(destination, 0, 1);
        layout.Controls.Add(browse, 1, 1);
        layout.Controls.Add(new Label { Text = "Итоговый путь установки", AutoSize = true }, 0, 2);
        layout.Controls.Add(installPath, 0, 3);
        layout.Controls.Add(new Label { Text = "Создать ярлыки", AutoSize = true, Margin = new Padding(3, 10, 3, 0) }, 0, 4);
        layout.Controls.Add(shortcuts, 0, 5);
        layout.Controls.Add(status, 0, 6);
        layout.Controls.Add(progress, 0, 7);
        layout.Controls.Add(actions, 0, 8);
        foreach (Control control in new Control[] { installPath, shortcuts, status, progress, actions }) layout.SetColumnSpan(control, 2);
        Controls.Add(layout);

        destination.TextChanged += (sender, args) => ShowInstallPath();
        ShowInstallPath();
        browse.Click += (sender, args) =>
        {
            using (var picker = new FolderBrowserDialog
            {
                Description = "Выберите, где создать папку AgrMes.",
                SelectedPath = destination.Text.Trim(),
                ShowNewFolderButton = true
            })
                if (picker.ShowDialog(this) == DialogResult.OK) destination.Text = picker.SelectedPath;
        };
        close.Click += (sender, args) => Close();
        install.Click += async (sender, args) => await Install();
        FormClosing += (sender, args) => args.Cancel = installing;
        AcceptButton = install;
        CancelButton = close;
    }

    private void ShowInstallPath()
    {
        try { installPath.Text = SetupFiles.GetInstallFolder(destination.Text); }
        catch (ArgumentException) { installPath.Clear(); }
        catch (NotSupportedException) { installPath.Clear(); }
        catch (PathTooLongException) { installPath.Clear(); }
    }

    private async Task Install()
    {
        string folder = destination.Text.Trim();
        string[] shortcuts =
        {
            desktop.Checked ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) : null,
            startMenu.Checked ? Environment.GetFolderPath(Environment.SpecialFolder.Programs) : null
        };
        installing = true;
        SetControls(false);
        status.Text = "Скачивание и установка AgrMes…";
        try
        {
            var result = await Task.Run(() => SetupFiles.Install(folder, shortcuts));
            status.Text = "Установлена версия " + result.ToString(3) + ".";
            close.Text = "Готово";
            AcceptButton = close;
        }
        catch (Exception error)
        {
            status.Text = "Установка не завершена.";
            MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            SetControls(true);
        }
        finally
        {
            installing = false;
            close.Enabled = true;
            progress.Visible = false;
        }
    }

    private void SetControls(bool enabled)
    {
        destination.Enabled = enabled;
        browse.Enabled = enabled;
        desktop.Enabled = enabled;
        startMenu.Enabled = enabled;
        install.Enabled = enabled;
        close.Enabled = enabled;
        progress.Visible = !enabled;
    }
}

internal static class SetupFiles
{
    internal static string GetInstallFolder(string parentFolder)
    {
        parentFolder = parentFolder.Trim();
        string root = Path.GetPathRoot(parentFolder);
        if (String.IsNullOrEmpty(root) || root.Length <= 2)
            throw new ArgumentException("Укажите полный путь к папке установки.");
        return Path.Combine(Path.GetFullPath(parentFolder), "AgrMes");
    }

    internal static Version Install(string parentFolder, string[] shortcuts)
    {
        string folder = GetInstallFolder(parentFolder);
        string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AGR MES", "Probe");
        if (folder.TrimEnd('\\').Equals(data, StringComparison.OrdinalIgnoreCase) ||
            folder.StartsWith(data + "\\", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Выберите папку вне каталога данных AgrMes.");
        string exe = Path.Combine(folder, "AgrMes.exe");
        var release = new AppUpdate().Check();
        if (release == null) throw new IOException("На GitHub не найден готовый выпуск AgrMes.");
        if (File.Exists(exe))
        {
            var existing = AssemblyName.GetAssemblyName(exe);
            if (existing.Name != "AgrMes") throw new IOException("В папке уже есть другой файл AgrMes.exe.");
            if (existing.Version > release.Version) throw new IOException("В выбранной папке уже установлена более новая версия.");
        }

        Directory.CreateDirectory(folder);
        string stage = Path.Combine(folder, ".agrmes-setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            string payload = AppUpdate.DownloadPackage(release, stage);
            string bundle = AppUpdate.Bundle(payload);
            string bundles = Path.Combine(folder, "out", "bundles");
            Directory.CreateDirectory(bundles);
            string targetBundle = Path.Combine(bundles, Path.GetFileName(bundle));
            if (!Directory.Exists(targetBundle)) Directory.Move(bundle, targetBundle);
            string config = exe + ".config";
            if (!File.Exists(config)) File.Move(Path.Combine(payload, "AgrMes.exe.config"), config);
            string newExe = Path.Combine(payload, "AgrMes.exe");
            if (File.Exists(exe)) File.Replace(newExe, exe, null);
            else File.Move(newExe, exe);
            foreach (string file in new[] { "Remove-AgrMes.cmd", "remove-agrmes.ps1" })
            {
                string source = Path.Combine(payload, file);
                if (File.Exists(source)) File.Copy(source, Path.Combine(folder, file), true);
            }
            foreach (string shortcut in shortcuts)
                if (shortcut != null) CreateShortcut(shortcut, exe);
            return release.Version;
        }
        finally
        {
            Directory.Delete(stage, true);
        }
    }

    private static void CreateShortcut(string folder, string exe)
    {
        if (String.IsNullOrWhiteSpace(folder)) throw new IOException("Windows не сообщила путь к папке ярлыков.");
        Directory.CreateDirectory(folder);
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        for (int index = 1; ; index++)
        {
            string name = index == 1 ? "AgrMes" : "AgrMes (" + index + ")";
            string path = Path.Combine(folder, name + ".lnk");
            dynamic shortcut = shell.CreateShortcut(path);
            if (File.Exists(path) && !String.Equals((string)shortcut.TargetPath, exe, StringComparison.OrdinalIgnoreCase))
                continue;
            shortcut.TargetPath = exe;
            shortcut.WorkingDirectory = Path.GetDirectoryName(exe);
            shortcut.Description = "Центр сообщений AgrMes";
            shortcut.Save();
            return;
        }
    }
}
