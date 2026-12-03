using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class Program
{
    private const uint SuppressCrashDialog = 0x0002;
    private const uint SearchDllLoadDirectory = 0x0100;
    private const uint SearchDefaultDirectories = 0x1000;
    private const string LockName = ".agrmes-instance.lock";
    private const string SelfTestMarker = ".agrmes-self-test";
    private const string SelfTestVersion = "AGR MES isolated self-test v1";
    internal static readonly string ComponentDirectory = ResolveComponentDirectory();

    [DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint mode);

    [DllImport("kernel32.dll", EntryPoint = "LoadLibraryExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string path, IntPtr reserved, uint flags);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--apply-update") return AppUpdate.Apply(args[1]);
        bool test = args.Length == 2 && args[0] == "--self-test";
        bool diagnostic = args.Length == 2 && args[0] == "--notification-log";
        if (args.Length != 0 && !test && !diagnostic) return 3;
        try
        {
            string production = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AGR MES", "Probe");
            string data = test ? ResolveSelfTestDirectory(args[1], production) : production;
            string notificationLog = diagnostic ? Path.GetFullPath(args[1]) : null;
            if (test && Directory.Exists(data)) ValidateSelfTestDirectory(data);
            Directory.CreateDirectory(data);
            using (var dataLock = AcquireDataLock(data))
            {
                if (dataLock == null) return 2;
                if (test)
                {
                    if (!ValidateSelfTestDirectory(data))
                        File.WriteAllText(Path.Combine(data, SelfTestMarker), SelfTestVersion);
                    SetErrorMode(SuppressCrashDialog);
                    notificationLog = Path.Combine(data, "notifications.jsonl");
                }
                try
                {
                    LoadWebViewComponents();
                    if (!test) EnsureRemovalFiles();
                    return RunWindow(data, test, notificationLog);
                }
                catch (Exception error)
                {
                    if (!test) throw;
                    File.WriteAllText(Path.Combine(data, "result.txt"), error.ToString());
                    return 1;
                }
            }
        }
        catch (Exception error)
        {
            if (test) Console.Error.WriteLine(error.Message);
            else
            {
                LogStartupFailure(error);
                if (diagnostic) Console.Error.WriteLine(error.Message);
                else MessageBox.Show(error.Message, "Центр сообщений", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return 1;
        }
    }

    private static void EnsureRemovalFiles()
    {
        foreach (string file in new[] { "Remove-AgrMes.cmd", "remove-agrmes.ps1" })
        {
            string source = Path.Combine(ComponentDirectory, file);
            string destination = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, file);
            if (!File.Exists(source) || File.Exists(destination)) continue;
            try { File.Copy(source, destination); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void LoadWebViewComponents()
    {
        if (LoadLibraryEx(Path.Combine(ComponentDirectory, "WebView2Loader.dll"), IntPtr.Zero,
            SearchDllLoadDirectory | SearchDefaultDirectories) == IntPtr.Zero)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        var assemblies = new[]
        {
            Assembly.LoadFrom(Path.Combine(ComponentDirectory, "Microsoft.Web.WebView2.Core.dll")),
            Assembly.LoadFrom(Path.Combine(ComponentDirectory, "Microsoft.Web.WebView2.WinForms.dll"))
        };
        AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
        {
            foreach (var assembly in assemblies)
                if (String.Equals(args.Name, assembly.FullName, StringComparison.OrdinalIgnoreCase)) return assembly;
            return null;
        };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunWindow(string data, bool test, string notificationLog)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (var window = new ProbeWindow(data, test, notificationLog))
        {
            Application.Run(window);
            return window.ExitCode;
        }
    }

    private static FileStream AcquireDataLock(string directory)
    {
        try { return new FileStream(Path.Combine(directory, LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error)
        {
            int windowsError = error.HResult & 0xffff;
            if (windowsError == 32 || windowsError == 33) return null;
            throw;
        }
    }

    private static string ResolveSelfTestDirectory(string argument, string production)
    {
        string path = Path.GetFullPath(argument).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string output = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "out");
        string temp = Path.GetTempPath();
        if ((!IsWithin(path, output) && !IsWithin(path, temp)) ||
            path.Equals(production, StringComparison.OrdinalIgnoreCase) || IsWithin(path, production))
            throw new ArgumentException("Каталог самопроверки должен быть отдельной папкой внутри out или временного каталога Windows.");

        // NTFS junctions and symbolic links must not turn a test path into a production path.
        for (var directory = new DirectoryInfo(path); directory != null; directory = directory.Parent)
        {
            if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Путь к каталогу самопроверки проходит через ссылку Windows.");
        }
        return path;
    }

    private static bool IsWithin(string path, string directory)
    {
        return path.StartsWith(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
            Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool ValidateSelfTestDirectory(string data)
    {
        string marker = Path.Combine(data, SelfTestMarker);
        if (File.Exists(marker) && (File.GetAttributes(marker) & FileAttributes.ReparsePoint) == 0 &&
            File.ReadAllText(marker) == SelfTestVersion) return true;

        foreach (var entry in Directory.EnumerateFileSystemEntries(data))
        {
            if (!Path.GetFileName(entry).Equals(LockName, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Для первого запуска самопроверки нужен новый пустой каталог.");
        }
        return false;
    }

    private static string ResolveComponentDirectory()
    {
        string output = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "out");
        using (var stream = typeof(Program).Assembly.GetManifestResourceStream("AgrMes.BundleId"))
        {
            if (stream == null) return output;
            using (var reader = new StreamReader(stream))
            {
                Guid id;
                if (!Guid.TryParseExact(reader.ReadToEnd(), "N", out id))
                    throw new InvalidDataException("Неверный идентификатор сборки AgrMes.");
                return Path.Combine(output, "bundles", id.ToString("N"));
            }
        }
    }

    internal static void LogStartupFailure(Exception error)
    {
        try
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "out", "startup-error.log");
            File.WriteAllText(path, DateTimeOffset.Now.ToString("o") + Environment.NewLine +
                error.GetType().FullName + " (0x" + error.HResult.ToString("X8") + ")");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
