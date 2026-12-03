using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed class AppUpdate
{
    private const string Repository = "Deneleon/agr_mes";
    private const string Archive = "AgrMes-win-x64.zip";
    private const int MaxDownload = 64 * 1024 * 1024;
    private const int MaxExpanded = 128 * 1024 * 1024;
    private const string StagePrefix = ".agrmes-update-";
    private string etag;
    private Release latest;

    internal sealed class Release
    {
        public Version Version;
        public string Url;
        public string Digest;
        public int Size;
    }

    private sealed class ReleaseInfo
    {
        public string tag_name { get; set; }
        public bool draft { get; set; }
        public bool prerelease { get; set; }
        public Asset[] assets { get; set; }
    }

    private sealed class Asset
    {
        public string name { get; set; }
        public string digest { get; set; }
        public string browser_download_url { get; set; }
        public int size { get; set; }
    }

    private static HttpWebRequest Request(string url)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var request = (HttpWebRequest)WebRequest.Create(url);
        request.UserAgent = "AgrMes/" + typeof(AppUpdate).Assembly.GetName().Version;
        request.Timeout = 15000;
        request.ReadWriteTimeout = 15000;
        return request;
    }

    public Release Check()
    {
        var request = Request("https://api.github.com/repos/" + Repository + "/releases/latest");
        request.Accept = "application/vnd.github+json";
        if (etag != null) request.Headers[HttpRequestHeader.IfNoneMatch] = etag;
        try
        {
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream()))
            {
                latest = ParseRelease(reader.ReadToEnd());
                etag = response.Headers[HttpResponseHeader.ETag];
                return latest;
            }
        }
        catch (WebException error)
        {
            using (var response = error.Response as HttpWebResponse)
            {
                if (response == null) throw;
                if (response.StatusCode == HttpStatusCode.NotModified) return latest;
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    etag = null;
                    return latest = null;
                }
                throw;
            }
        }
    }

    private static Release ParseRelease(string json)
    {
        var release = new JavaScriptSerializer().Deserialize<ReleaseInfo>(json);
        Version version;
        if (release == null || release.draft || release.prerelease ||
            !Regex.IsMatch(release.tag_name ?? "", @"\Av\d+\.\d+\.\d+\z") ||
            !Version.TryParse(release.tag_name.Substring(1) + ".0", out version) ||
            version <= typeof(AppUpdate).Assembly.GetName().Version)
            return null;

        string url = "https://github.com/" + Repository + "/releases/download/" + release.tag_name + "/" + Archive;
        var asset = (release.assets ?? new Asset[0]).FirstOrDefault(item =>
            item.name == Archive && item.browser_download_url == url && item.size > 0 && item.size <= MaxDownload &&
            Regex.IsMatch(item.digest ?? "", @"\Asha256:[A-Fa-f0-9]{64}\z"));
        return asset == null ? null : new Release { Version = version, Url = url, Digest = asset.digest.Substring(7), Size = asset.size };
    }

    public static void DownloadAndStart(Release release)
    {
        string root = AppDomain.CurrentDomain.BaseDirectory;
        string stage = Path.Combine(root, StagePrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            DownloadPackage(release, stage);
            string helper = Path.Combine(stage, "installer.exe");
            File.Copy(Application.ExecutablePath, helper);
            using (var parent = Process.GetCurrentProcess())
            using (Process.Start(new ProcessStartInfo(helper, "--apply-update " + parent.Id) { UseShellExecute = false })) { }
        }
        catch
        {
            Directory.Delete(stage, true);
            throw;
        }
    }

    internal static string DownloadPackage(Release release, string stage)
    {
        string zip = Path.Combine(stage, Archive);
        using (var response = Request(release.Url).GetResponse())
        using (var stream = response.GetResponseStream())
        using (var file = File.Create(zip))
        {
            byte[] buffer = new byte[65536];
            int total = 0;
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > release.Size) throw new InvalidDataException("Размер обновления не совпадает с опубликованным.");
                file.Write(buffer, 0, read);
            }
            if (total != release.Size) throw new InvalidDataException("Обновление скачалось не полностью.");
        }
        using (var algorithm = SHA256.Create())
        using (var file = File.OpenRead(zip))
        {
            string hash = BitConverter.ToString(algorithm.ComputeHash(file)).Replace("-", "");
            if (!String.Equals(hash, release.Digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Контрольная сумма обновления не совпадает.");
        }
        string payload = Path.Combine(stage, "payload");
        using (var archive = ZipFile.OpenRead(zip))
        {
            if (archive.Entries.Count > 250 || archive.Entries.Sum(entry => entry.Length) > MaxExpanded)
                throw new InvalidDataException("Архив обновления слишком большой.");
        }
        ZipFile.ExtractToDirectory(zip, payload);
        File.Delete(zip);
        string exe = Path.Combine(payload, "AgrMes.exe");
        if (System.Reflection.AssemblyName.GetAssemblyName(exe).Version != release.Version)
            throw new InvalidDataException("Версия файла не совпадает с номером релиза.");
        Bundle(payload);
        return payload;
    }

    internal static string Bundle(string payload)
    {
        var bundles = Directory.GetDirectories(Path.Combine(payload, "out", "bundles"));
        Guid id;
        if (bundles.Length != 1 || !Guid.TryParseExact(Path.GetFileName(bundles[0]), "N", out id) ||
            !File.Exists(Path.Combine(bundles[0], "ui", "shell", "index.html")) ||
            !File.Exists(Path.Combine(bundles[0], "WebView2Loader.dll")))
            throw new InvalidDataException("В архиве отсутствуют компоненты AgrMes.");
        return bundles[0];
    }

    public static int Apply(string parentArgument)
    {
        var stage = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        Guid id;
        int parentId;
        if (!stage.Name.StartsWith(StagePrefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(stage.Name.Substring(StagePrefix.Length), "N", out id) ||
            !Int32.TryParse(parentArgument, out parentId)) return 3;

        string root = stage.Parent.FullName;
        string exe = Path.Combine(root, "AgrMes.exe");
        try
        {
            try
            {
                using (var parent = Process.GetProcessById(parentId))
                    if (!parent.WaitForExit(30000)) throw new IOException("Закройте AgrMes и повторите обновление.");
            }
            catch (ArgumentException) { }
            string payload = Path.Combine(stage.FullName, "payload");
            string bundle = Bundle(payload);
            string bundles = Path.Combine(root, "out", "bundles");
            Directory.CreateDirectory(bundles);
            string targetBundle = Path.Combine(bundles, Path.GetFileName(bundle));
            if (!Directory.Exists(targetBundle)) Directory.Move(bundle, targetBundle);
            foreach (string file in new[] { "Remove-AgrMes.cmd", "remove-agrmes.ps1" })
            {
                string source = Path.Combine(payload, file);
                if (File.Exists(source)) File.Copy(source, Path.Combine(root, file), true);
            }
            File.Replace(Path.Combine(payload, "AgrMes.exe"), exe, null);
            Directory.Delete(payload, true);
        }
        catch (Exception error)
        {
            MessageBox.Show("Не удалось установить обновление. " + error.Message, "AgrMes",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        using (Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = root })) { }
        return 0;
    }
}
