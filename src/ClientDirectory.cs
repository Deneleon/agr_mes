using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

internal sealed partial class ClientDirectory
{
    public static readonly string[] Services = { "Telegram", "ВКонтакте", "Discord" };
    private const int ReplaceExisting = 0x1;
    private static readonly Regex NoteMention = new Regex(@"@\{([0-9a-f]{32})\}", RegexOptions.CultureInvariant);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string source, string destination, int flags);

    private readonly string path;
    private readonly JavaScriptSerializer json;
    private ClientDirectoryData state;
    public List<ClientRecord> Clients { get { return state.Clients; } }
    public List<ClientTag> Tags { get { return state.Tags; } }

    public ClientDirectory(string directory, JavaScriptSerializer json)
    {
        this.json = json;
        path = Path.Combine(directory, "clients.dat");
        state = new ClientDirectoryData { Clients = new List<ClientRecord>(), Tags = new List<ClientTag>() };
        if (!File.Exists(path)) return;
        byte[] bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        string saved = Encoding.UTF8.GetString(bytes).TrimStart();
        if (saved.StartsWith("[", StringComparison.Ordinal))
            state.Clients = json.Deserialize<List<ClientRecord>>(saved);
        else
            state = json.Deserialize<ClientDirectoryData>(saved);
        if (state == null || Clients == null || Tags == null || Clients.Any(client => client == null || client.Links == null))
            throw new InvalidDataException("Не удалось прочитать базу клиентов.");
        foreach (var client in Clients)
            if (client.TagIds == null) client.TagIds = new List<string>();
    }

    public void Change(Action<List<ClientRecord>> change)
    {
        SaveChange(next => change(next.Clients));
    }

    private void SaveChange(Action<ClientDirectoryData> change)
    {
        var next = json.Deserialize<ClientDirectoryData>(json.Serialize(state));
        change(next);
        byte[] data = ProtectedData.Protect(Encoding.UTF8.GetBytes(json.Serialize(next)), null, DataProtectionScope.CurrentUser);
        WriteFile(path, data);
        state = next;
    }

    public void ChangeTag(string id, string name)
    {
        name = ValidateTagName(name);
        SaveChange(next =>
        {
            if (next.Tags.Any(tag => tag.Id != id && String.Equals(tag.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Тег с таким названием уже есть.");
            if (id == null) next.Tags.Add(NewTag(name));
            else FindTag(next, id).Name = name;
        });
    }

    public void DeleteTag(string id)
    {
        SaveChange(next =>
        {
            next.Tags.Remove(FindTag(next, id));
            foreach (var client in next.Clients) client.TagIds.Remove(id);
        });
    }

    private static ClientTag FindTag(ClientDirectoryData data, string id)
    {
        var tag = data.Tags.Find(item => item.Id == id);
        if (tag == null) throw new InvalidOperationException("Этот тег уже удалён.");
        return tag;
    }

    private static ClientTag NewTag(string name)
    {
        return new ClientTag { Id = Guid.NewGuid().ToString("N"), Name = name };
    }

    private static string ValidateTagName(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0 || name.Length > 40 || name.Any(Char.IsControl))
            throw new ArgumentException("Название тега должно содержать от 1 до 40 символов.");
        return name;
    }

    public static string ValidateName(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0 || name.Length > 100) throw new ArgumentException("Введите имя длиной до 100 символов.");
        return name;
    }

    public static string ValidateNote(string note)
    {
        note = (note ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        if (note.Length > 36000 || NoteMention.Replace(note, "@").Length > 1000)
            throw new ArgumentException("Заметка может содержать до 1000 символов.");
        return note.Trim();
    }

    internal static void WriteFile(string destination, byte[] data)
    {
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, data);
            if (!MoveFileEx(temporary, destination, ReplaceExisting))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}

internal sealed class ClientDirectoryData
{
    public List<ClientRecord> Clients { get; set; }
    public List<ClientTag> Tags { get; set; }
}

internal sealed class ClientTag
{
    public string Id { get; set; }
    public string Name { get; set; }
}

internal sealed class ClientRecord
{
    public string Id { get; set; }
    public string Name { get; set; }
    public List<ClientLink> Links { get; set; }
    public string Note { get; set; }
    public List<string> TagIds { get; set; }

    public ClientLink LinkFor(string service)
    {
        return Links.FirstOrDefault(link => link.Service == service && link.Handle != null) ??
            Links.FirstOrDefault(link => link.Service == service && link.Peer != null);
    }
}

internal sealed class ClientLink
{
    public string Id { get; set; }
    public string AccountId { get; set; }
    public string Service { get; set; }
    public string Peer { get; set; }
    public string Title { get; set; }
    public string Reference { get; set; }
    public string Handle { get; set; }
    [ScriptIgnore]
    public string Value
    {
        get
        {
            if (Handle != null) return Handle;
            if (Service == "Discord" && Peer != null) return "id:" + Peer.Substring(Peer.LastIndexOf('/') + 1);
            return Peer;
        }
    }

    public bool SameChat(ClientLink other)
    {
        return Service == other.Service && ((Handle != null && Handle == other.Handle) ||
            (Peer != null && Peer == other.Peer));
    }

    public static string ParseHandle(string service, string value)
    {
        string handle = (value ?? "").Trim().TrimStart('@');
        string pattern;
        switch (service)
        {
            case "Telegram": pattern = @"\A[a-z][a-z0-9_]{2,31}\z"; break;
            case "ВКонтакте": pattern = @"\A[a-z][a-z0-9_.]{1,63}\z"; break;
            case "Discord": pattern = @"\A[a-z0-9_.]{2,32}\z"; break;
            default: return null;
        }
        if (!Regex.IsMatch(handle, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return null;
        handle = handle.ToLowerInvariant();
        return service == "Discord" ? handle : "@" + handle;
    }

}
