using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;

namespace BackupDesk.Core;

public interface IRemote : IDisposable
{
    IReadOnlyList<RemoteItem> List(string path);
    RemoteItem Stat(string path);
    Stream OpenRead(string path);
}

public sealed class SftpRemote : IRemote
{
    private readonly SftpClient client;
    private readonly PrivateKeyFile key;
    public SftpRemote(ConnectionProfile profile, byte[] privateKey)
    {
        profile.Validate();
        using var input = new MemoryStream(privateKey);
        key = new PrivateKeyFile(input);
        var info = new PrivateKeyConnectionInfo(profile.Host, profile.Port, profile.Username, key) { Timeout = TimeSpan.FromSeconds(20) };
        // Provisioning pins the server's Ed25519 host identity, not an arbitrary negotiated key.
        foreach (var algorithm in info.HostKeyAlgorithms.Keys.Where(k => k != "ssh-ed25519").ToList()) info.HostKeyAlgorithms.Remove(algorithm);
        client = new SftpClient(info) { OperationTimeout = TimeSpan.FromSeconds(30), KeepAliveInterval = TimeSpan.FromSeconds(15) };
        client.HostKeyReceived += (_, e) =>
        {
            var actual = "SHA256:" + Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=');
            e.CanTrust = CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(actual), Encoding.ASCII.GetBytes(profile.HostKeySha256));
        };
        try { client.Connect(); } catch { client.Dispose(); key.Dispose(); throw; }
    }
    public IReadOnlyList<RemoteItem> List(string path) => client.ListDirectory(path).Select(f => new RemoteItem(f.Name, f.Length, f.IsDirectory, f.IsSymbolicLink)).ToList();
    public RemoteItem Stat(string path)
    {
        var f = client.Get(path);
        return new(f.Name, f.Length, f.IsDirectory, f.IsSymbolicLink);
    }
    public Stream OpenRead(string path) => client.OpenRead(path);
    public void Dispose() { client.Dispose(); key.Dispose(); }
}
