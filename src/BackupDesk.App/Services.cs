using BackupDesk.Core;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Xml;

namespace BackupDesk.App;

public sealed class UserActionException(string message) : Exception(message);

public static class Local
{
    internal static string? TestRoot { get; set; }
    public static string Root => TestRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BackupDesk");
    public static string SettingsPath => Path.Combine(Root, "settings.json");
    public static string StatePath => Path.Combine(Root, "state.json");
    public static string ProgressPath => Path.Combine(Root, "progress.json");
    public static string KeyPath => Path.Combine(Root, "identity.dpapi");
    public static string PipeName => "BackupDesk-" + WindowsIdentity.GetCurrent().User!.Value.Replace('-', '_');
    public static AppSettings Settings() => File.Exists(SettingsPath) ? Format.Read<AppSettings>(SettingsPath) : new();
    public static SyncState State()
    {
        if (!File.Exists(StatePath)) return new();
        var state = Format.Read<SyncState>(StatePath);
        return state.Scope == SyncIdentity.For(Settings()) ? state : new();
    }
    public static void Save(AppSettings settings) => Format.AtomicWrite(SettingsPath, settings);
    public static void Progress(ProgressState value) => Format.AtomicWrite(ProgressPath, value with { UpdatedUtc = DateTimeOffset.UtcNow });
    public static ProgressState? CurrentProgress()
    {
        if (!File.Exists(ProgressPath)) return null;
        var progress = Format.Read<ProgressState>(ProgressPath);
        return progress.Scope == SyncIdentity.For(Settings()) ? progress : null;
    }
    public static string SafeError(Exception error) => error switch
    {
        OperationCanceledException => "Download cancelled. Partial files can resume next time.",
        UserActionException => error.Message,
        BatchSyncException => error.Message,
        CryptographicException => "The saved SSH identity cannot be decrypted. Open Settings to repair it, then register the new public key on the server.",
        Renci.SshNet.Common.SshAuthenticationException => "SSH authentication failed. Register this PC's public key on the server.",
        Renci.SshNet.Common.SshConnectionException => "SSH connection failed. Check the network and trusted server fingerprint.",
        Renci.SshNet.Common.SftpPathNotFoundException => "A remote backup was rotated or is unavailable. Refresh and retry.",
        System.Net.Sockets.SocketException => "The server could not be reached. Check your network and connection profile.",
        InvalidDataException => error.Message,
        IOException when error.Message.StartsWith("Not enough") => error.Message,
        UnauthorizedAccessException => "Access denied. Check destination folder permissions and the read-only server account.",
        _ => "The operation failed (" + error.GetType().Name + "). See diagnostic logs and retry."
    };
    public static void Log(string eventName, object? data = null)
    {
        using var mutex = new Mutex(false, "Local\\" + PipeName + "-logs");
        try { mutex.WaitOne(); } catch (AbandonedMutexException) { }
        try
        {
        var logs = Path.Combine(Root, "logs"); Directory.CreateDirectory(logs);
        foreach (var f in Directory.EnumerateFiles(logs, "????-??-??.jsonl"))
            if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-30)) File.Delete(f);
        var text = JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, eventName, data }, Format.Json).Replace("\r", "").Replace("\n", "") + "\n";
        File.AppendAllText(Path.Combine(logs, DateTime.UtcNow.ToString("yyyy-MM-dd") + ".jsonl"), text);
        }
        finally { mutex.ReleaseMutex(); }
    }
    public static string PublicKey()
    {
        using var mutex = new Mutex(false, "Local\\" + PipeName + "-identity");
        try { mutex.WaitOne(); } catch (AbandonedMutexException) { }
        try
        {
        Directory.CreateDirectory(Root);
        if (!File.Exists(KeyPath))
        {
            using var rsa = RSA.Create(3072);
            var pem = Encoding.UTF8.GetBytes(rsa.ExportRSAPrivateKeyPem());
            byte[]? protectedKey = null;
            try
            {
                protectedKey = ProtectedData.Protect(pem, null, DataProtectionScope.CurrentUser);
                Format.AtomicWriteFile(KeyPath, stream => stream.Write(protectedKey), overwrite: false);
            }
            finally { CryptographicOperations.ZeroMemory(pem); }
        }
        var key = ReadKey();
        try
        {
            using var rsa = RSA.Create(); rsa.ImportFromPem(Encoding.UTF8.GetString(key));
            var p = rsa.ExportParameters(false);
            using var stream = new MemoryStream();
            void Write(byte[] bytes)
            {
                Span<byte> size = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(size, bytes.Length); stream.Write(size); stream.Write(bytes);
            }
            static byte[] MpInt(byte[] bytes) => bytes[0] >= 128 ? [0, .. bytes] : bytes;
            Write(Encoding.ASCII.GetBytes("ssh-rsa")); Write(MpInt(p.Exponent!)); Write(MpInt(p.Modulus!));
            return "ssh-rsa " + Convert.ToBase64String(stream.ToArray()) + " backupdesk-client";
        }
        finally { CryptographicOperations.ZeroMemory(key); }
        }
        finally { mutex.ReleaseMutex(); }
    }
    public static byte[] ReadKey() => ProtectedData.Unprotect(File.ReadAllBytes(KeyPath), null, DataProtectionScope.CurrentUser);
    public static string RepairIdentity()
    {
        using var mutex = new Mutex(false, "Local\\" + PipeName + "-identity");
        try { mutex.WaitOne(); } catch (AbandonedMutexException) { }
        try
        {
            if (File.Exists(KeyPath)) File.Move(KeyPath, KeyPath + ".preserved-" + Guid.NewGuid().ToString("N"));
            return PublicKey();
        }
        finally { mutex.ReleaseMutex(); }
    }
    public static void OpenFolder(string path) { Directory.CreateDirectory(path); Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { path }, UseShellExecute = false }); }
}

public static class Scheduling
{
    public const string TaskName = "BackupDesk Daily Download";
    public static void Configure(bool enable)
    {
        if (!enable)
        {
            Run("/Delete", "/TN", TaskName, "/F", allowMissing: true); return;
        }
        var executable = Environment.ProcessPath ?? throw new UserActionException("Cannot locate the application executable.");
        var xml = TaskXml(executable, WindowsIdentity.GetCurrent().User!.Value, DateTime.Today);
        var file = Path.Combine(Local.Root, "schedule.xml");
        File.WriteAllText(file, xml, Encoding.Unicode);
        try { Run("/Create", "/TN", TaskName, "/XML", file, "/F"); }
        finally { File.Delete(file); }
    }
    public static string TaskXml(string executable, string sid, DateTime day)
    {
        var start = day.Date.AddHours(10).ToString("s");
        return $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo><Description>Download and verify encrypted backups once per local day.</Description></RegistrationInfo>
          <Triggers>
            <LogonTrigger><Enabled>true</Enabled><UserId>{sid}</UserId><Delay>PT1M</Delay></LogonTrigger>
            <CalendarTrigger><StartBoundary>{start}</StartBoundary><Enabled>true</Enabled><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger>
          </Triggers>
          <Principals><Principal id="User"><UserId>{sid}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
          <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><StartWhenAvailable>true</StartWhenAvailable><ExecutionTimeLimit>PT4H</ExecutionTimeLimit><RestartOnFailure><Interval>PT15M</Interval><Count>3</Count></RestartOnFailure></Settings>
          <Actions Context="User"><Exec><Command>{System.Security.SecurityElement.Escape(executable)}</Command><Arguments>--sync --automatic</Arguments><WorkingDirectory>{System.Security.SecurityElement.Escape(Path.GetDirectoryName(executable))}</WorkingDirectory></Exec></Actions>
        </Task>
        """;
    }
    private static void Run(string a, string b, string c, string d, string? e = null, string? f = null, bool allowMissing = false)
    {
        var info = new ProcessStartInfo("schtasks.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { a, b, c, d, e, f }.Where(x => x != null)) info.ArgumentList.Add(argument!);
        using var child = Process.Start(info)!;
        var output = child.StandardOutput.ReadToEndAsync(); var error = child.StandardError.ReadToEndAsync();
        if (!child.WaitForExit(30000)) { child.Kill(); throw new IOException("Windows Task Scheduler did not respond."); }
        Task.WaitAll(output, error);
        if (child.ExitCode != 0 && !allowMissing) throw new UserActionException("Windows could not register the automatic task. Run from a stable local folder and try again.");
    }
    public static void InstallHere()
    {
        var source = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var target = Path.Combine(Local.Root, "App");
        if (Path.GetFullPath(source).Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return;
        Directory.CreateDirectory(target);
        var distribution = Path.Combine(source, "distribution-files.json");
        if (!File.Exists(distribution)) throw new UserActionException("Install from the complete release ZIP, not an individual executable.");
        var files = Format.Read<List<string>>(distribution);
        foreach (var relative in files.Append("distribution-files.json"))
        {
            if (Path.IsPathRooted(relative) || relative.Split('/', '\\').Any(p => p is ".." or "." or "")) throw new InvalidDataException("Unsafe distribution file list.");
            var file = Path.Combine(source, relative); Format.NoLink(file);
            var destination = Path.Combine(target, relative); Format.NoLink(destination); Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, true);
        }
        CreateShortcut(target);
        Process.Start(new ProcessStartInfo(Path.Combine(target, "BackupDesk.exe")) { UseShellExecute = true });
    }
    private static void CreateShortcut(string target)
    {
        object? shellObject = null; object? shortcutObject = null;
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type is null) return;
            shellObject = Activator.CreateInstance(type)!;
            dynamic shell = shellObject;
            shortcutObject = shell.CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "BackupDesk.lnk"));
            dynamic shortcut = shortcutObject;
            shortcut.TargetPath = Path.Combine(target, "BackupDesk.exe");
            shortcut.WorkingDirectory = target;
            shortcut.Description = "Download and verify your encrypted server backups";
            shortcut.Save();
        }
        catch (System.Runtime.InteropServices.COMException) { Local.Log("start_menu_shortcut_unavailable"); }
        finally
        {
            if (shortcutObject is not null) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcutObject);
            if (shellObject is not null) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shellObject);
        }
    }
}
