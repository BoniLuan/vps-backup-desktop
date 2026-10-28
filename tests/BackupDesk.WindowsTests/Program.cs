using BackupDesk.App;
using BackupDesk.Core;
using Renci.SshNet;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Run these tests on Windows.");
var temporary = Path.Combine(Path.GetTempPath(), "backupdesk-windows-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temporary);
try
{
    Local.TestRoot = temporary;
    var first = Local.PublicKey(); var second = Local.PublicKey();
    if (first != second || !first.StartsWith("ssh-rsa ")) throw new Exception("Public key identity must be stable.");
    var privateKey = Local.ReadKey();
    try
    {
        using var rsa = RSA.Create(); rsa.ImportFromPem(Encoding.UTF8.GetString(privateKey));
        if (rsa.KeySize != 3072) throw new Exception("Expected RSA-3072.");
        using var stream = new MemoryStream(privateKey); using var ssh = new PrivateKeyFile(stream);
        if (File.ReadAllBytes(Local.KeyPath).AsSpan().IndexOf(privateKey) >= 0) throw new Exception("Plaintext key leaked to disk.");
    }
    finally { CryptographicOperations.ZeroMemory(privateKey); }
    Console.WriteLine("PASS Windows DPAPI key generation, stable identity and SSH.NET parsing");
    File.WriteAllBytes(Local.KeyPath, new byte[] { 0, 1, 2 });
    try { Local.PublicKey(); throw new Exception("Corrupt identity must require explicit repair."); }
    catch (CryptographicException) { }
    var repaired = Local.RepairIdentity();
    if (repaired == first || !repaired.StartsWith("ssh-rsa ")) throw new Exception("Identity repair did not generate a replacement.");
    var preserved = Directory.GetFiles(temporary, "identity.dpapi.preserved-*");
    if (preserved.Length != 1 || !File.ReadAllBytes(preserved[0]).SequenceEqual(new byte[] { 0, 1, 2 })) throw new Exception("Damaged identity was not preserved.");
    if (Directory.GetFiles(temporary, "*.tmp").Length != 0) throw new Exception("Temporary identity files leaked.");
    Console.WriteLine("PASS Explicit identity repair preserves old bytes and publishes a valid replacement");
    var xml = XDocument.Parse(Scheduling.TaskXml(@"C:\Users\Example & Name\BackupDesk.exe", "S-1-5-21-123", new DateTime(2026, 10, 28)));
    XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    if (xml.Descendants(ns + "LogonTrigger").Count() != 1 || xml.Descendants(ns + "CalendarTrigger").Count() != 1
        || xml.Descendants(ns + "RunLevel").Single().Value != "LeastPrivilege"
        || xml.Descendants(ns + "LogonType").Single().Value != "InteractiveToken"
        || xml.Descendants(ns + "Command").Single().Value != @"C:\Users\Example & Name\BackupDesk.exe") throw new Exception("Invalid scheduled-task definition.");
    Console.WriteLine("PASS Task Scheduler XML triggers, privileges, authentication and escaping");
    Local.Save(new AppSettings(Destination: temporary));
    if (Local.Settings().Destination != temporary) throw new Exception("Settings did not round trip.");
    var settings = Local.Settings();
    Format.AtomicWrite(Local.StatePath, new SyncState(LastSuccessLocalDate: DateTime.Now.ToString("yyyy-MM-dd"), Scope: SyncIdentity.For(settings)));
    Local.Progress(new ProgressState("All available backups verified", Scope: SyncIdentity.For(settings)));
    if (Local.CurrentProgress() is null) throw new Exception("Current progress should be visible.");
    if (Local.State().LastSuccessLocalDate is null) throw new Exception("Current destination should retain its success state.");
    Local.Save(settings with { Destination = Path.Combine(temporary, "new-destination") });
    if (Local.State().LastSuccessLocalDate is not null) throw new Exception("Old success state leaked into a new destination.");
    if (Local.CurrentProgress() is not null) throw new Exception("Old progress leaked into a new destination.");
    Console.WriteLine("PASS Settings changes cannot reuse another destination's success state");
    Local.Log("test_event", new { errorType = "SyntheticFailure" });
    if (Directory.GetFiles(Path.Combine(temporary, "logs"), "*.jsonl").Length != 1) throw new Exception("Diagnostic log missing.");
    Console.WriteLine("PASS Windows settings and diagnostic logging");
}
finally { Local.TestRoot = null; Directory.Delete(temporary, true); }
