using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BackupDesk.Core;

public static partial class Format
{
    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    [GeneratedRegex(@"^\d{8}T\d{6}Z$")] public static partial Regex BatchId();
    [GeneratedRegex(@"^[a-zA-Z0-9][a-zA-Z0-9._-]{0,127}\.age$")] public static partial Regex FileName();
    [GeneratedRegex(@"^[a-fA-F0-9]{64}$")] public static partial Regex Hash();
    public static string HashFile(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(file));
    }
    public static void AtomicWrite<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, JsonSerializer.Serialize(value, Json)); File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public static T Read<T>(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return JsonSerializer.Deserialize<T>(stream, Json) ?? throw new InvalidDataException("Invalid JSON file.");
    }
    public static void NoLink(string path)
    {
        var current = Path.GetFullPath(path);
        while (!string.IsNullOrEmpty(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Backup paths cannot contain symbolic links or junctions.");
            current = Path.GetDirectoryName(current);
        }
    }
}

public sealed record Artifact(string Name, string Project, string Category, long Size, string Sha256, DateTimeOffset? CapturedUtc = null);
public sealed record Manifest(int SchemaVersion, string BatchId, DateTimeOffset CapturedUtc, DateTimeOffset PublishedUtc, string Coverage, List<Artifact> Artifacts)
{
    public void Validate(string expectedId)
    {
        if (SchemaVersion != 1 || BatchId != expectedId || !Format.BatchId().IsMatch(BatchId) || Artifacts is null || Artifacts.Count is < 1 or > 100)
            throw new InvalidDataException("Unsupported or invalid batch manifest.");
        if (CapturedUtc == default || PublishedUtc == default || Coverage is not ("data-and-essentials" or "legacy-data-only"))
            throw new InvalidDataException("Invalid backup capture information.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in Artifacts)
            if (a is null || string.IsNullOrEmpty(a.Name) || !Format.FileName().IsMatch(a.Name) || a.Name.Contains("..") || !names.Add(a.Name)
                || a.Size <= 0 || a.Size > 1L << 40 || string.IsNullOrEmpty(a.Sha256) || !Format.Hash().IsMatch(a.Sha256)
                || a.Category is not ("data" or "essentials") || string.IsNullOrWhiteSpace(a.Project))
                throw new InvalidDataException("Unsafe or invalid backup artifact.");
        if (Coverage == "data-and-essentials" && !Artifacts.Any(a => a.Category == "essentials"))
            throw new InvalidDataException("Essentials are missing from this batch.");
    }
    public bool SameContent(Manifest other) => SchemaVersion == other.SchemaVersion && BatchId == other.BatchId && Coverage == other.Coverage
        && CapturedUtc == other.CapturedUtc && Artifacts.Count == other.Artifacts.Count
        && Artifacts.All(a => other.Artifacts.Any(b => a.Name == b.Name && a.Size == b.Size && a.Sha256.Equals(b.Sha256, StringComparison.OrdinalIgnoreCase)
            && a.Project == b.Project && a.Category == b.Category));
}

public sealed record ConnectionProfile(int SchemaVersion, string Host, int Port, string Username, string RemotePath, string HostKeySha256)
{
    public void Validate()
    {
        if (SchemaVersion != 1 || string.IsNullOrWhiteSpace(Host) || Host.Any(char.IsWhiteSpace) || Port is < 1 or > 65535
            || string.IsNullOrWhiteSpace(Username) || string.IsNullOrEmpty(RemotePath) || !RemotePath.StartsWith('/') || RemotePath.Contains("..")
            || string.IsNullOrEmpty(HostKeySha256) || !HostKeySha256.StartsWith("SHA256:") || HostKeySha256.Length < 40)
            throw new InvalidDataException("Invalid connection profile.");
    }
}
public sealed record AppSettings(ConnectionProfile? Connection = null, string Destination = "", bool Automatic = false);
public sealed record SyncState(DateTimeOffset? LastSuccessUtc = null, string? LastSuccessLocalDate = null, DateTimeOffset? NewestRemoteUtc = null);
public static class DailyGate
{
    public static bool ShouldRun(bool automaticEnabled, SyncState state, DateTime localNow) => automaticEnabled
        && state.LastSuccessLocalDate != localNow.ToString("yyyy-MM-dd");
}
public sealed record ProgressState(string Status, string? Batch = null, string? File = null, long Bytes = 0, long Total = 0, double BytesPerSecond = 0,
    int CompletedBatches = 0, int TotalBatches = 0, DateTimeOffset? UpdatedUtc = null);
public sealed record RemoteItem(string Name, long Size, bool IsDirectory, bool IsLink);
public sealed record LocalBatch(string Id, string Coverage, long Size, DateTimeOffset CapturedUtc, string Projects, string Status);
