using BackupDesk.Core;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

if (args.Length > 0 && args[0] == "--sftp")
{
    var profile = Format.Read<ConnectionProfile>(args[1]);
    using var remote = new SftpRemote(profile, File.ReadAllBytes(args[2]));
    await new DownloadEngine(remote).SyncAsync(profile.RemotePath, args[3]);
    Console.WriteLine("Real SFTP download and checksum verification passed.");
    return;
}

int passed = 0;
async Task Test(string name, Func<Task> action)
{
    await action(); passed++; Console.WriteLine("PASS " + name);
}
static void Assert(bool value, string message = "Assertion failed") { if (!value) throw new Exception(message); }
static async Task Throws<T>(Func<Task> action) where T : Exception
{
    try { await action(); } catch (T) { return; }
    throw new Exception("Expected " + typeof(T).Name);
}

await Test("daily gate skips only successful local dates and retries failures", () =>
{
    var day = new DateTime(2026, 10, 28, 9, 0, 0);
    Assert(DailyGate.ShouldRun(true, new(), day));
    Assert(!DailyGate.ShouldRun(false, new(), day));
    Assert(!DailyGate.ShouldRun(true, new(LastSuccessLocalDate: "2026-10-28"), day));
    Assert(DailyGate.ShouldRun(true, new(LastSuccessLocalDate: "2026-10-27"), day));
    return Task.CompletedTask;
});

await Test("catch up in order, verify, preserve local history, idempotence", async () =>
{
    using var f = new Fixture(); f.Add("20261027T034500Z"); f.Add("20261028T034500Z");
    var state = await f.Engine().SyncAsync("/backups", f.Destination);
    Assert(state.LastSuccessLocalDate == DateTime.Now.ToString("yyyy-MM-dd"));
    Assert(DownloadEngine.History(f.Destination).Count == 2);
    f.Remote.Files.Clear(); f.Add("20261029T034500Z");
    await f.Engine().SyncAsync("/backups", f.Destination);
    Assert(DownloadEngine.History(f.Destination).Count == 3);
    await f.Engine().SyncAsync("/backups", f.Destination);
    Assert(DownloadEngine.History(f.Destination).Count == 3);
});
await Test("interrupted transfer resumes from persisted partial data", async () =>
{
    using var f = new Fixture(); var id = "20261028T034500Z"; f.Add(id, new byte[400_000]);
    f.Remote.FailAfterBytes = 128 * 1024;
    await Throws<IOException>(() => f.Engine().SyncAsync("/backups", f.Destination));
    var partial = Path.Combine(f.Destination, ".partial-" + id, "data.dump.age.part");
    Assert(File.Exists(partial) && new FileInfo(partial).Length > 0);
    f.Remote.FailAfterBytes = null;
    await f.Engine().SyncAsync("/backups", f.Destination);
    Assert(f.Remote.LastDataSeek > 0, "Expected resumed remote offset");
    Assert(Directory.Exists(Path.Combine(f.Destination, id)));
});
await Test("checksum mismatch is never published", async () =>
{
    using var f = new Fixture(); f.Add("20261028T034500Z");
    f.Remote.Files["/backups/20261028T034500Z/data.dump.age"][0] ^= 1;
    await Throws<InvalidDataException>(() => f.Engine().SyncAsync("/backups", f.Destination));
    Assert(DownloadEngine.History(f.Destination).Count == 0);
});
await Test("unsafe manifest filename is rejected", async () =>
{
    using var f = new Fixture(); var m = f.Add("20261028T034500Z");
    f.SetManifest(m with { Artifacts = [m.Artifacts[0] with { Name = "../escape.age" }] });
    await Throws<InvalidDataException>(() => f.Engine().SyncAsync("/backups", f.Destination));
});
await Test("case-insensitive filename collision is rejected", async () =>
{
    using var f = new Fixture(); var m = f.Add("20261028T034500Z");
    f.SetManifest(m with { Artifacts = [m.Artifacts[0], m.Artifacts[0] with { Name = "DATA.dump.age" }] });
    await Throws<InvalidDataException>(() => f.Engine().SyncAsync("/backups", f.Destination));
});
await Test("symbolic remote files are rejected", async () =>
{
    using var f = new Fixture(); f.Add("20261028T034500Z"); f.Remote.LinkData = true;
    await Throws<InvalidDataException>(() => f.Engine().SyncAsync("/backups", f.Destination));
});
await Test("insufficient disk space preserves existing data", async () =>
{
    using var f = new Fixture(); f.Add("20261028T034500Z");
    await Throws<IOException>(() => new DownloadEngine(f.Remote, freeSpace: _ => 0).SyncAsync("/backups", f.Destination));
    Assert(DownloadEngine.History(f.Destination).Count == 0);
});
await Test("cancellation cannot create a completed batch", async () =>
{
    using var f = new Fixture(); f.Add("20261028T034500Z");
    using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
    await Throws<OperationCanceledException>(() => f.Engine().SyncAsync("/backups", f.Destination, cancellation.Token));
    Assert(DownloadEngine.History(f.Destination).Count == 0);
});
await Test("changed identity cannot reuse a partial transfer", async () =>
{
    using var f = new Fixture(); f.Add("20261028T034500Z", new byte[400_000]); f.Remote.FailAfterBytes = 128 * 1024;
    await Throws<IOException>(() => f.Engine().SyncAsync("/backups", f.Destination));
    f.Remote.FailAfterBytes = null; f.Add("20261028T034500Z", Encoding.UTF8.GetBytes("different backup"));
    await Throws<InvalidDataException>(() => f.Engine().SyncAsync("/backups", f.Destination));
});
await Test("local corruption is reported without overwriting verified history", async () =>
{
    using var f = new Fixture(); f.Add("20261028T034500Z"); await f.Engine().SyncAsync("/backups", f.Destination);
    var path = Path.Combine(f.Destination, "20261028T034500Z", "data.dump.age");
    File.WriteAllText(path, "corrupt");
    await Throws<InvalidDataException>(() => f.Engine().SyncAsync("/backups", f.Destination));
    Assert(File.ReadAllText(path) == "corrupt");
});
await Test("empty server is not a successful backup", async () =>
{
    using var f = new Fixture();
    await Throws<InvalidDataException>(() => f.Engine().SyncAsync("/backups", f.Destination));
});
await Test("unsupported schema is rejected", async () =>
{
    using var f = new Fixture(); var m = f.Add("20261028T034500Z"); f.SetManifest(m with { SchemaVersion = 2 });
    await Throws<InvalidDataException>(() => f.Engine().SyncAsync("/backups", f.Destination));
});
await Test("server rotation during transfer cannot publish a partial batch", async () =>
{
    using var f = new Fixture(); f.Add("20261028T034500Z");
    bool rotated = false;
    var engine = new DownloadEngine(f.Remote, p => { if (p.Status == "Downloading" && !rotated) { rotated = true; f.Remote.Files.Remove("/backups/20261028T034500Z/manifest.json"); } });
    await Throws<FileNotFoundException>(() => engine.SyncAsync("/backups", f.Destination));
    Assert(DownloadEngine.History(f.Destination).Count == 0);
});
await Test("destination symbolic links are rejected", async () =>
{
    if (OperatingSystem.IsWindows()) return; // Windows integration covers junction permissions.
    using var f = new Fixture(); f.Add("20261028T034500Z");
    var target = Path.Combine(f.Root, "elsewhere"); Directory.CreateDirectory(target);
    var link = Path.Combine(f.Root, "link"); Directory.CreateSymbolicLink(link, target);
    await Throws<InvalidDataException>(() => f.Engine().SyncAsync("/backups", link));
});
Console.WriteLine($"{passed} transfer tests passed.");

sealed class Fixture : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "backupdesk-test-" + Guid.NewGuid().ToString("N"));
    public string Destination => Path.Combine(Root, "copies");
    public FakeRemote Remote { get; } = new();
    public Fixture() => Directory.CreateDirectory(Root);
    public DownloadEngine Engine() => new(Remote);
    public Manifest Add(string id, byte[]? bytes = null)
    {
        bytes ??= Encoding.UTF8.GetBytes("synthetic encrypted fixture");
        var m = new Manifest(1, id, DateTimeOffset.Parse("2026-10-28T03:45:00Z"), DateTimeOffset.Parse("2026-10-28T03:46:00Z"), "legacy-data-only",
            [new("data.dump.age", "synthetic", "data", bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)))]);
        Remote.Files["/backups/" + id + "/data.dump.age"] = bytes; SetManifest(m); return m;
    }
    public void SetManifest(Manifest m) => Remote.Files["/backups/" + m.BatchId + "/manifest.json"] = JsonSerializer.SerializeToUtf8Bytes(m, Format.Json);
    public void Dispose() { Remote.Dispose(); Directory.Delete(Root, true); }
}
sealed class FakeRemote : IRemote
{
    public Dictionary<string, byte[]> Files { get; } = [];
    public long? FailAfterBytes { get; set; }
    public long LastDataSeek { get; set; }
    public bool LinkData { get; set; }
    public IReadOnlyList<RemoteItem> List(string path) => Files.Keys.Select(x => x.Split('/')[2]).Distinct().Select(id => new RemoteItem(id, 0, true, false)).ToList();
    public RemoteItem Stat(string path) => Files.TryGetValue(path, out var bytes) ? new(Path.GetFileName(path), bytes.Length, false, LinkData && path.EndsWith(".age")) : throw new FileNotFoundException();
    public Stream OpenRead(string path)
    {
        if (!Files.TryGetValue(path, out var bytes)) throw new FileNotFoundException();
        return path.EndsWith(".age") ? new FaultStream(bytes, this) : new MemoryStream(bytes);
    }
    public void Dispose() { }
}
sealed class FaultStream(byte[] bytes, FakeRemote owner) : MemoryStream(bytes)
{
    public override long Position { get => base.Position; set { base.Position = value; owner.LastDataSeek = value; } }
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (owner.FailAfterBytes is long fail && Position >= fail) throw new IOException("Injected network loss");
        return base.ReadAsync(buffer, cancellationToken);
    }
}
