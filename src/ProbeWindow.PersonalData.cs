using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

internal sealed partial class ProbeWindow
{
    private void ShowPersonalData()
    {
        using (var dialog = new Form
        {
            Text = "Личные данные AgrMes",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            AutoScaleMode = AutoScaleMode.Font,
            MinimizeBox = false,
            MaximizeBox = false,
            ClientSize = new Size(520, 160)
        })
        {
            var layout = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.Fill, Padding = new Padding(12) };
            layout.Controls.Add(new Label { Text = "Папка базы клиентов, аккаунтов и сеансов входа", AutoSize = true });
            layout.Controls.Add(new TextBox { Text = dataDirectory, Dock = DockStyle.Fill, ReadOnly = true });
            var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
            var open = new Button { Text = "Открыть папку", AutoSize = true };
            var remove = new Button { Text = "Удалить личные данные", AutoSize = true, Enabled = !test };
            var close = new Button { Text = "Закрыть", AutoSize = true, DialogResult = DialogResult.Cancel };
            actions.Controls.AddRange(new Control[] { open, remove, close });
            layout.Controls.Add(actions);
            dialog.Controls.Add(layout);
            dialog.CancelButton = close;
            open.Click += (sender, args) =>
            {
                using (Process.Start(new ProcessStartInfo(dataDirectory) { UseShellExecute = true })) { }
            };
            remove.Click += (sender, args) =>
            {
                var confirmed = MessageBox.Show(dialog,
                    "Приложение закроется. Клиентская база, аккаунты, сеансы входа и локальные настройки будут удалены без возможности восстановления.",
                    dialog.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (confirmed == DialogResult.Yes) dialog.DialogResult = DialogResult.Yes;
            };
            if (dialog.ShowDialog(this) != DialogResult.Yes) return;
        }

        string script = Path.Combine(Program.ComponentDirectory, "remove-agrmes.ps1");
        string powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        using (var process = Process.GetCurrentProcess())
        using (Process.Start(new ProcessStartInfo(powershell,
            "-NoLogo -NoProfile -ExecutionPolicy Bypass -File \"" + script + "\" -DataOnly -WaitProcessId " + process.Id)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        })) { }
        Close();
    }
}
