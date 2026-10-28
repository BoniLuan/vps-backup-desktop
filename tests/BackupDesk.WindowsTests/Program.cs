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
    var xml = XDocument.Parse(Scheduling.TaskXml(@"C:\Users\Example & Name\BackupDesk.exe", "S-1-5-21-123", new DateTime(2026, 10, 28)));
    XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    if (xml.Descendants(ns + "LogonTrigger").Count() != 1 || xml.Descendants(ns + "CalendarTrigger").Count() != 1
        || xml.Descendants(ns + "RunLevel").Single().Value != "LeastPrivilege"
        || xml.Descendants(ns + "LogonType").Single().Value != "InteractiveToken"
        || xml.Descendants(ns + "Command").Single().Value != @"C:\Users\Example & Name\BackupDesk.exe") throw new Exception("Invalid scheduled-task definition.");
    Console.WriteLine("PASS Task Scheduler XML triggers, privileges, authentication and escaping");
    Local.Save(new AppSettings(Destination: temporary));
    if (Local.Settings().Destination != temporary) throw new Exception("Settings did not round trip.");
    Local.Log("test_event", new { errorType = "SyntheticFailure" });
    if (Directory.GetFiles(Path.Combine(temporary, "logs"), "*.jsonl").Length != 1) throw new Exception("Diagnostic log missing.");
    Console.WriteLine("PASS Windows settings and diagnostic logging");
}
finally { Local.TestRoot = null; Directory.Delete(temporary, true); }
