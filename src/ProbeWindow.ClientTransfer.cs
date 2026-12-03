using System;
using System.IO;
using System.Windows.Forms;

internal sealed partial class ProbeWindow
{
    private void TransferClients(bool export, bool backup)
    {
        string extension = backup ? "agrbackup" : "csv";
        string filter = backup ? "Защищённая копия (*.agrbackup)|*.agrbackup" : "Таблица CSV (*.csv)|*.csv";
        using (FileDialog dialog = export ? (FileDialog)new SaveFileDialog() : new OpenFileDialog())
        {
            dialog.Filter = filter;
            dialog.DefaultExt = extension;
            dialog.RestoreDirectory = true;
            if (export)
            {
                dialog.FileName = "Клиенты." + extension;
                dialog.Title = "Выгрузить CSV — имена, адреса и заметки будут открытым текстом";
            }
            else
            {
                dialog.CheckFileExists = true;
                dialog.Title = backup ? "Загрузить защищённую копию справочника" : "Загрузить клиентов из CSV";
            }
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            var path = dialog.FileName;
            if (export)
            {
                if (String.Equals(Path.GetDirectoryName(path), dataDirectory, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Сохрани выгрузку в отдельной папке.");
                directory.Export(path);
                ShowClientNotice("Таблица сохранена.");
                return;
            }
            string summary = backup ? directory.ImportBackup(path) : directory.Import(path, ParseClientAddress);
            SendClientState();
            ShowClientNotice(summary);
        }
    }
}
