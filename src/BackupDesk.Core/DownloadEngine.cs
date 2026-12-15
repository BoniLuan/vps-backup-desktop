using System.Diagnostics;
using System.Text.Json;

namespace BackupDesk.Core;

public sealed class DownloadEngine(IRemote remote, Action<ProgressState>? progress = null, Action<string, object>? log = null, Func<string, long>? freeSpace = null)
{
    private static string Join(string root, string value) => root.TrimEnd('/') + "/" + value;
    private static void Regular(RemoteItem item, long? expected = null)
    {
        if (item.IsDirectory || item.IsLink || expected is not null && item.Size != expected)
            throw new InvalidDataException("Remote file changed or has an unsafe type.");
    }
    private Manifest ReadManifest(string path, string id)
    {
        var stat = remote.Stat(path);
        Regular(stat);
        if (stat.Size is <= 0 or > 1_048_576) throw new InvalidDataException("Invalid manifest size.");
        using var source = remote.OpenRead(path);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = source.Read(buffer)) != 0)
        {
            memory.Write(buffer, 0, count);
            if (memory.Length > 1_048_576) throw new InvalidDataException("Manifest exceeds size limit.");
        }
        var manifest = JsonSerializer.Deserialize<Manifest>(memory.ToArray(), Format.Json) ?? throw new InvalidDataException("Empty manifest.");
        manifest.Validate(id);
        return manifest;
    }
    private static Manifest ReadLocalManifest(string path, string id)
    {
        var manifest = Format.Read<Manifest>(path);
        manifest.Validate(id);
        return manifest;
    }
    private static bool Verified(string path, Artifact a) => File.Exists(path) && new FileInfo(path).Length == a.Size && Format.HashFile(path).Equals(a.Sha256, StringComparison.OrdinalIgnoreCase);

    public async Task<SyncState> SyncAsync(string root, string destination, CancellationToken cancel = default)
    {
        if (string.IsNullOrWhiteSpace(destination)) throw new InvalidOperationException("Choose a backup folder first.");
        Format.NoLink(destination);
        Directory.CreateDirectory(destination);
        var lockPath = Path.Combine(destination, ".backupdesk.lock"); Format.NoLink(lockPath);
        using var destinationLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var batches = remote.List(root).Where(x => x.IsDirectory && !x.IsLink && Format.BatchId().IsMatch(x.Name)).OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
        if (batches.Count == 0) throw new InvalidDataException("No completed backups are available on the server.");
        var completed = 0;
        DateTimeOffset? newest = null;
        var failures = new List<BatchFailure>();
        foreach (var item in batches)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                var remoteDir = Join(root, item.Name);
                var batch = ReadManifest(Join(remoteDir, "manifest.json"), item.Name);
                newest = newest is null || batch.CapturedUtc > newest ? batch.CapturedUtc : newest;
                var final = Path.Combine(destination, item.Name);
                var stage = Path.Combine(destination, ".partial-" + item.Name);
                Format.NoLink(final); Format.NoLink(stage);
                if (Directory.Exists(final))
                {
                    var localManifest = Path.Combine(final, "manifest.json"); Format.NoLink(localManifest);
                    if (!File.Exists(localManifest) || !batch.SameContent(ReadLocalManifest(localManifest, item.Name))) throw new InvalidDataException("An existing batch conflicts with the server: " + item.Name);
                    foreach (var artifact in batch.Artifacts)
                    {
                        var localPath = Path.Combine(final, artifact.Name); Format.NoLink(localPath);
                        if (!Verified(localPath, artifact)) throw new InvalidDataException("A local backup failed verification. Preserve it and choose a new destination to download another copy.");
                    }
                    completed++;
                    progress?.Invoke(new("Verified existing batch", item.Name, CompletedBatches: completed, TotalBatches: batches.Count));
                    continue;
                }
                Directory.CreateDirectory(stage);
                var stageManifest = Path.Combine(stage, "manifest.json"); Format.NoLink(stageManifest);
                if (File.Exists(stageManifest) && !batch.SameContent(ReadLocalManifest(stageManifest, item.Name)))
                    throw new InvalidDataException("The partial batch identity changed. Preserve it and choose another destination.");
                Format.AtomicWrite(stageManifest, batch);
                var available = freeSpace?.Invoke(destination) ?? new DriveInfo(Path.GetPathRoot(Path.GetFullPath(destination))!).AvailableFreeSpace;
                long required = 0;
                foreach (var a in batch.Artifacts)
                {
                    var p = Path.Combine(stage, a.Name); Format.NoLink(p); Format.NoLink(p + ".part");
                    if (!Verified(p, a)) required = checked(required + Math.Max(0, a.Size - (File.Exists(p + ".part") ? Math.Min(new FileInfo(p + ".part").Length, a.Size) : 0)));
                }
                if (available < required + 16 * 1024 * 1024) throw new IOException("Not enough free disk space for this backup batch.");
                foreach (var artifact in batch.Artifacts)
                {
                    cancel.ThrowIfCancellationRequested();
                    var local = Path.Combine(stage, artifact.Name);
                    if (Verified(local, artifact)) continue;
                    var remoteFile = Join(remoteDir, artifact.Name);
                    Regular(remote.Stat(remoteFile), artifact.Size);
                    var partial = local + ".part";
                    using (var output = new FileStream(partial, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
                    using (var input = remote.OpenRead(remoteFile))
                    {
                        if (!input.CanSeek) throw new IOException("The server does not support resumable downloads.");
                        if (output.Length > artifact.Size) output.SetLength(0);
                        var offset = output.Length; output.Position = offset; input.Position = offset;
                        var watch = Stopwatch.StartNew();
                        var buffer = new byte[128 * 1024];
                        long transferred = offset; long sinceReport = 0;
                        while (transferred < artifact.Size)
                        {
                            cancel.ThrowIfCancellationRequested();
                            var count = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, artifact.Size - transferred)), cancel);
                            if (count == 0) throw new EndOfStreamException("Remote backup ended unexpectedly.");
                            await output.WriteAsync(buffer.AsMemory(0, count), cancel);
                            transferred += count; sinceReport += count;
                            if (sinceReport >= 512 * 1024 || transferred == artifact.Size)
                            {
                                progress?.Invoke(new("Downloading", item.Name, artifact.Name, transferred, artifact.Size,
                                    (transferred - offset) / Math.Max(0.001, watch.Elapsed.TotalSeconds), completed, batches.Count));
                                sinceReport = 0;
                            }
                        }
                        if (input.ReadByte() != -1) throw new InvalidDataException("Remote file grew during download.");
                        output.Flush(true);
                    }
                    if (!Verified(partial, artifact))
                    {
                        File.Delete(partial); // Only our incomplete transfer; never a verified backup.
                        throw new InvalidDataException("Checksum mismatch. The incomplete transfer was discarded; retry the download.");
                    }
                    Regular(remote.Stat(remoteFile), artifact.Size);
                    File.Move(partial, local, true);
                    log?.Invoke("artifact_verified", new { batch = item.Name, file = artifact.Name, bytes = artifact.Size });
                }
                if (!batch.SameContent(ReadManifest(Join(remoteDir, "manifest.json"), item.Name))) throw new InvalidDataException("Remote batch changed during download.");
                Directory.Move(stage, final);
                completed++;
                progress?.Invoke(new("Batch verified", item.Name, CompletedBatches: completed, TotalBatches: batches.Count));
                log?.Invoke("batch_verified", new { batch = item.Name, files = batch.Artifacts.Count });
            }
            catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or Renci.SshNet.Common.SshException)
            {
                cancel.ThrowIfCancellationRequested();
                var reason = error is InvalidDataException || error is IOException && error.Message.StartsWith("Not enough") ? error.Message : error.GetType().Name;
                failures.Add(new(item.Name, reason));
                log?.Invoke("batch_failed", new { batch = item.Name, errorType = error.GetType().Name, reason });
                progress?.Invoke(new("Batch failed; continuing with remaining backups", item.Name, CompletedBatches: completed, TotalBatches: batches.Count));
            }
        }
        if (failures.Count > 0) throw new BatchSyncException(failures, newest);
        return new(DateTimeOffset.UtcNow, DateTime.Now.ToString("yyyy-MM-dd"), newest);
    }

    public static IReadOnlyList<LocalBatch> History(string destination)
    {
        if (!Directory.Exists(destination)) return [];
        var result = new List<LocalBatch>();
        foreach (var directory in Directory.EnumerateDirectories(destination).OrderDescending())
        {
            var id = Path.GetFileName(directory);
            if (!Format.BatchId().IsMatch(id)) continue;
            try
            {
                Format.NoLink(directory);
                var manifestFile = Path.Combine(directory, "manifest.json"); Format.NoLink(manifestFile);
                var m = Format.Read<Manifest>(manifestFile); m.Validate(id);
                var present = m.Artifacts.All(a => { var path = Path.Combine(directory, a.Name); Format.NoLink(path); return File.Exists(path) && new FileInfo(path).Length == a.Size; });
                result.Add(new(id, m.Coverage, m.Artifacts.Sum(a => a.Size), m.CapturedUtc, string.Join(", ", m.Artifacts.Select(a => a.Project).Distinct()), present ? "Downloaded • checksum verified at download" : "Files missing or changed"));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or JsonException or InvalidOperationException or ArgumentException)
            { result.Add(new(id, "unknown", 0, default, "Unknown", "Unreadable backup metadata")); }
        }
        return result;
    }
}
