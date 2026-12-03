using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

internal sealed partial class ClientDirectory
{
    private static readonly string[] CsvColumns = { "Имя Фамилия", "ТГ", "ВК", "ДС", "Заметка", "Теги", "ID", "Профиль Discord" };
    private static readonly byte[] BackupPurpose = Encoding.UTF8.GetBytes("AGR MES client backup v1");

    public void Export(string destination)
    {
        var csv = new StringBuilder(String.Join(";", CsvColumns)).Append("\r\n");
        foreach (var client in Clients.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var fields = new[] { client.Name }.Concat(Services.Select(service =>
            {
                var link = client.LinkFor(service);
                return link == null ? "" : link.Value;
            }));
            var tags = Tags.Where(tag => client.TagIds.Contains(tag.Id)).Select(tag => tag.Name);
            var discord = client.LinkFor("Discord");
            fields = fields.Concat(new[] { client.Note ?? "", String.Join("\n", tags), client.Id,
                discord == null ? "" : discord.AccountId ?? "" });
            csv.Append(String.Join(";", fields.Select(CsvField))).Append("\r\n");
        }
        var utf8 = new UTF8Encoding(true);
        WriteFile(destination, utf8.GetPreamble().Concat(utf8.GetBytes(csv.ToString())).ToArray());
    }

    public string Import(string source, Func<string, string, ClientLink> parseAddress)
    {
        string csv;
        try { csv = File.ReadAllText(source, new UTF8Encoding(false, true)); }
        catch (DecoderFallbackException) { csv = File.ReadAllText(source, Encoding.GetEncoding(1251)); }
        string header;
        using (var reader = new StringReader(csv))
        {
            do { header = reader.ReadLine(); }
            while (header != null && String.IsNullOrWhiteSpace(header));
        }
        if (header == null) throw new InvalidDataException("CSV-файл пуст.");
        int added = 0;
        int matched = 0;
        char separator = header.Contains(";") ? ';' : ',';
        using (var reader = new StringReader(csv))
        {
            long line = 1;
            string[] columns;
            do { columns = ReadCsvRow(reader, separator, ref line); }
            while (columns != null && columns.All(String.IsNullOrWhiteSpace));
            if (columns == null) throw new InvalidDataException("CSV-файл пуст.");
            var indexes = CsvColumns.Select(column => Array.FindIndex(columns,
                value => String.Equals(value.Trim(), column, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (indexes[0] < 0) throw new InvalidDataException("В CSV нужен столбец «Имя Фамилия».");
            if (reader.Peek() < 0) return "В CSV нет клиентов.";
            SaveChange(next =>
            {
                var remappedIds = new Dictionary<string, string>();
                var importedNotes = new HashSet<ClientRecord>();
                while (reader.Peek() >= 0)
                {
                    long startLine = line;
                    var row = ReadCsvRow(reader, separator, ref line);
                    if (row.All(String.IsNullOrWhiteSpace)) continue;
                    if (row.Length != columns.Length)
                        throw CsvRowError(startLine, "Число полей отличается от заголовка.");
                    Func<int, string> field = index => indexes[index] < 0 ? "" : DecodeCsvField(row[indexes[index]]);
                    try
                    {
                        var name = ValidateName(field(0));
                        var note = ValidateNote(field(4));
                        var links = new List<ClientLink>();
                        for (int i = 0; i < Services.Length; i++)
                        {
                            string value = field(i + 1).Trim();
                            if (value.Length > 0) links.Add(parseAddress(Services[i], value));
                        }
                        string profile = field(7).Trim().ToLowerInvariant();
                        if (profile.Length != 0)
                        {
                            var discord = links.Find(link => link.Service == "Discord" && link.Peer != null);
                            if (discord == null || !IsRecordId(profile))
                                throw new ArgumentException("Профиль Discord требует ID личного диалога и ID профиля приложения.");
                            discord.AccountId = profile;
                        }
                        var tags = field(5).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                            .Where(value => !String.IsNullOrWhiteSpace(value)).Select(ValidateTagName);
                        string id = field(6).Trim().ToLowerInvariant();
                        if (id.Length > 0 && !IsRecordId(id))
                            throw new ArgumentException("Некорректный ID клиента.");
                        if (ImportClient(next, id, name, note, links, tags, remappedIds, importedNotes)) added++;
                        else matched++;
                    }
                    catch (ArgumentException error) { throw CsvRowError(startLine, error.Message); }
                }
                RemapNotes(importedNotes, remappedIds);
            });
        }
        return "Добавлено клиентов: " + added + ". Найдено в базе: " + matched + ".";
    }

    public string ImportBackup(string source)
    {
        var plain = ProtectedData.Unprotect(File.ReadAllBytes(source), BackupPurpose, DataProtectionScope.CurrentUser);
        ClientDirectoryData backup;
        try { backup = json.Deserialize<ClientDirectoryData>(Encoding.UTF8.GetString(plain)); }
        finally { Array.Clear(plain, 0, plain.Length); }
        if (backup == null || backup.Clients == null || backup.Tags == null ||
            backup.Clients.Any(client => client == null || !IsRecordId(client.Id) || client.Links == null || client.TagIds == null) ||
            backup.Tags.Any(tag => tag == null || !IsRecordId(tag.Id)))
            throw new InvalidDataException("Не удалось прочитать защищённую копию справочника.");
        int added = 0;
        SaveChange(next =>
        {
            var ids = new Dictionary<string, string>();
            var notes = new HashSet<ClientRecord>();
            var tagNames = backup.Tags.ToDictionary(tag => tag.Id, tag => ValidateTagName(tag.Name));
            foreach (string name in tagNames.Values)
                if (!next.Tags.Any(tag => String.Equals(tag.Name, name, StringComparison.OrdinalIgnoreCase))) next.Tags.Add(NewTag(name));
            foreach (var client in backup.Clients)
            {
                var tags = client.TagIds.Where(tagNames.ContainsKey).Select(id => tagNames[id]);
                if (ImportClient(next, client.Id, ValidateName(client.Name), ValidateNote(client.Note), client.Links, tags, ids, notes)) added++;
            }
            RemapNotes(notes, ids);
        });
        return "Добавлено клиентов: " + added + ". Найдено в базе: " + (backup.Clients.Count - added) + ".";
    }

    private static bool IsRecordId(string id)
    {
        return id != null && Regex.IsMatch(id, @"\A[0-9a-f]{32}\z", RegexOptions.CultureInvariant);
    }

    private static void RemapNotes(IEnumerable<ClientRecord> clients, Dictionary<string, string> ids)
    {
        foreach (var client in clients)
            client.Note = NoteMention.Replace(client.Note, mention =>
            {
                string id;
                return ids.TryGetValue(mention.Groups[1].Value, out id) ? "@{" + id + "}" : mention.Value;
            });
    }

    private static string[] ReadCsvRow(StringReader reader, char separator, ref long line)
    {
        if (reader.Peek() < 0) return null;
        long startLine = line;
        var fields = new List<string>();
        var field = new StringBuilder();
        bool quoted = false;
        bool closedQuote = false;
        while (true)
        {
            int next = reader.Read();
            bool lineEnd = next == '\r' || next == '\n';
            if (lineEnd)
            {
                if (next == '\r' && reader.Peek() == '\n') reader.Read();
                line++;
            }
            if (quoted)
            {
                if (next < 0) throw CsvRowError(startLine, "Не закрыта кавычка.");
                if (next == '"')
                {
                    if (reader.Peek() == '"') { reader.Read(); field.Append('"'); }
                    else { quoted = false; closedQuote = true; }
                }
                else field.Append(lineEnd ? '\n' : (char)next);
                continue;
            }
            if (next < 0 || lineEnd || next == separator)
            {
                fields.Add(field.ToString());
                if (next < 0 || lineEnd) return fields.ToArray();
                field.Clear();
                closedQuote = false;
            }
            else if (next == '"' && field.Length == 0 && !closedQuote) quoted = true;
            else if (next == '"' || closedQuote)
                throw CsvRowError(startLine, "Проверь кавычки и разделители.");
            else field.Append((char)next);
        }
    }

    private static bool ImportClient(ClientDirectoryData data, string id, string name, string note, List<ClientLink> links,
        IEnumerable<string> tags, Dictionary<string, string> remappedIds, HashSet<ClientRecord> importedNotes)
    {
        var byId = id.Length == 0 ? null : data.Clients.Find(item => item.Id == id);
        var matches = data.Clients.Where(item => item.Links.Any(link => links.Any(link.SameChat))).ToList();
        if (matches.Count > 1 || (byId != null && matches.Any(item => item != byId)))
            throw new ArgumentException("ID и адреса относятся к разным клиентам в базе.");
        var client = byId ?? matches.SingleOrDefault();
        bool added = client == null;
        if (added)
        {
            client = new ClientRecord { Id = id.Length == 0 ? Guid.NewGuid().ToString("N") : id, Name = name,
                Links = new List<ClientLink>(), TagIds = new List<string>() };
            data.Clients.Add(client);
        }
        else if (!String.Equals(client.Name, name, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("У совпавшего ID или адреса другое имя в базе.");
        foreach (var link in links)
        {
            var previous = client.LinkFor(link.Service);
            if (previous == null) client.Links.Add(link);
            else if (!previous.SameChat(link) || (previous.AccountId != null && link.AccountId != null && previous.AccountId != link.AccountId))
                throw new ArgumentException("Адрес или профиль «" + link.Service + "» отличается от записи в базе.");
            else if (previous.AccountId == null) previous.AccountId = link.AccountId;
        }
        if (id.Length > 0)
        {
            string previous;
            if (remappedIds.TryGetValue(id, out previous) && previous != client.Id)
                throw new ArgumentException("ID повторяется у разных клиентов в CSV.");
            remappedIds[id] = client.Id;
        }
        if (String.IsNullOrWhiteSpace(client.Note) && note.Length > 0)
        {
            client.Note = note;
            importedNotes.Add(client);
        }
        else if (note.Length > 0 && !String.Equals(client.Note, note, StringComparison.Ordinal))
            throw new ArgumentException("У совпавшего клиента уже есть другая заметка.");
        foreach (var nameInCsv in tags)
        {
            var tag = data.Tags.Find(item => String.Equals(item.Name, nameInCsv, StringComparison.OrdinalIgnoreCase));
            if (tag == null)
            {
                tag = NewTag(nameInCsv);
                data.Tags.Add(tag);
            }
            if (!client.TagIds.Contains(tag.Id)) client.TagIds.Add(tag.Id);
        }
        return added;
    }

    private static InvalidDataException CsvRowError(long line, string detail)
    {
        return new InvalidDataException("Строка " + line + " в CSV. " + detail);
    }

    private static bool NeedsCsvPrefix(string value)
    {
        string trimmed = value.TrimStart();
        bool plainHandle = Regex.IsMatch(trimmed, @"\A@[a-z][a-z0-9_.]{1,63}\z", RegexOptions.CultureInvariant);
        return value.StartsWith("'", StringComparison.Ordinal) ||
            (trimmed.Length > 0 && "=+-@".IndexOf(trimmed[0]) >= 0 && !plainHandle);
    }

    private static string CsvField(string value)
    {
        if (NeedsCsvPrefix(value)) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static string DecodeCsvField(string value)
    {
        return value.StartsWith("'", StringComparison.Ordinal) && NeedsCsvPrefix(value.Substring(1))
            ? value.Substring(1) : value;
    }
}
