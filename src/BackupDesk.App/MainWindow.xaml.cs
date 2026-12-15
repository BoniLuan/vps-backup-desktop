using BackupDesk.Core;
using Microsoft.Win32;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace BackupDesk.App;

public partial class MainWindow : Window
{
    private AppSettings settings;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private int ticks;
    private bool testing;
    public MainWindow()
    {
        InitializeComponent();
        settings = Local.Settings();
        DestinationBox.Text = settings.Destination;
        AutomaticBox.IsChecked = settings.Automatic;
        ShowPublicKey();
        ShowConnection();
        if (settings.Connection is null) Tabs.SelectedIndex = 3;
        timer.Tick += (_, _) => { RefreshProgress(); if (++ticks % 10 == 0) RefreshHistory(); };
        Closed += (_, _) => timer.Stop();
        RefreshHistory(); RefreshProgress(); LoadLogs(); timer.Start();
    }
    private static string Size(long value) => value >= 1L << 30 ? $"{value / (double)(1L << 30):N2} GB" : $"{value / (1024d * 1024):N1} MB";
    private static string Date(DateTimeOffset? value) => value?.ToLocalTime().ToString("dd MMM yyyy · HH:mm") ?? "Not checked";
    private void ShowConnection() => ConnectionDescription.Text = settings.Connection is null ? "No connection configured" : $"{settings.Connection.Host}:{settings.Connection.Port} · {settings.Connection.Username}\nTrusted host: {settings.Connection.HostKeySha256}";
    private void RefreshProgress()
    {
        try
        {
            var p = Local.CurrentProgress();
            if (p is null)
            {
                Activity.Text = TransferStatus.Text = "Ready to download for the selected connection and folder.";
                TransferDetail.Text = ""; OverviewProgress.Value = TransferProgress.Value = 0;
                return;
            }
            Activity.Text = p.Status; TransferStatus.Text = p.Status;
            var percent = p.Total > 0 ? 100d * p.Bytes / p.Total : p.Status == "All available backups verified" ? 100 : 0;
            OverviewProgress.Value = percent; TransferProgress.Value = percent;
            TransferDetail.Text = $"{p.Batch ?? ""}  {p.File ?? ""}\n{Size(p.Bytes)} / {Size(p.Total)} · {Size((long)p.BytesPerSecond)}/s\n{p.CompletedBatches} / {p.TotalBatches} batches";
        }
        catch (Exception e) when (e is IOException or JsonException) { /* An atomic state replacement may briefly race a UI refresh. */ }
    }
    private void RefreshHistory()
    {
        var history = DownloadEngine.History(settings.Destination);
        HistoryGrid.ItemsSource = history;
        LocalCount.Text = $"{history.Count} completed batches";
        LocalDate.Text = history.Count == 0 ? "No downloads yet" : Date(history[0].CapturedUtc);
        Storage.Text = Size(history.Sum(x => x.Size));
        var state = Local.State();
        RemoteDate.Text = Date(state.NewestRemoteUtc);
        LastSuccess.Text = "Last successful synchronization: " + Date(state.LastSuccessUtc);
        Freshness.Text = state.NewestRemoteUtc is null ? "Connect to check freshness" : DateTimeOffset.UtcNow - state.NewestRemoteUtc > TimeSpan.FromHours(36) ? "Warning: remote backup is over 36h old" : "Remote backup is recent";
        ProjectCards.Children.Clear();
        var projects = history.Take(1).SelectMany(x => x.Projects.Split(", ")).Distinct().ToList();
        foreach (var project in projects)
        {
            var text = new TextBlock { Text = project.ToUpperInvariant(), FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(25, 115, 99)) };
            ProjectCards.Children.Add(new Border { Child = text, Background = new SolidColorBrush(Color.FromRgb(223, 245, 237)), CornerRadius = new CornerRadius(7), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 10, 10) });
        }
    }
    private void DownloadNow(object sender, RoutedEventArgs e)
    {
        if (settings.Connection is null || string.IsNullOrWhiteSpace(settings.Destination)) { Tabs.SelectedIndex = 3; MessageBox.Show("Import your connection profile, register the public key and save a destination folder first.", "BackupDesk setup"); return; }
        Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { ArgumentList = { "--sync" }, UseShellExecute = false, CreateNoWindow = true });
        Tabs.SelectedIndex = 1;
    }
    private async void CancelDownload(object sender, RoutedEventArgs e)
    {
        try { await Program.CancelRun(); } catch (Exception error) when (error is TimeoutException or IOException) { MessageBox.Show("No active download was found.", "BackupDesk"); }
    }
    private void ImportProfile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Connection profile (*.json)|*.json" };
        if (dialog.ShowDialog() != true) return;
        var profile = Format.Read<ConnectionProfile>(dialog.FileName); profile.Validate();
        if (MessageBox.Show($"Import this trusted connection profile?\n\nServer: {profile.Host}:{profile.Port}\nSSH fingerprint: {profile.HostKeySha256}\n\nConfirm the fingerprint through your existing administrator connection.", "Verify server identity", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        settings = settings with { Connection = profile }; Local.Save(settings); ShowConnection();
    }
    private async void TestConnection(object sender, RoutedEventArgs e)
    {
        if (testing || settings.Connection is null) return;
        testing = true;
        try
        {
            var observedSettings = settings;
            var profile = observedSettings.Connection!;
            var newest = await Task.Run(() =>
            {
                var key = Local.ReadKey();
                try
                {
                    using var remote = new SftpRemote(profile, key);
                    return remote.List(profile.RemotePath).Where(x => x.IsDirectory && !x.IsLink && Format.BatchId().IsMatch(x.Name)).OrderByDescending(x => x.Name).FirstOrDefault();
                }
                finally { CryptographicOperations.ZeroMemory(key); }
            });
            if (SyncIdentity.For(settings) != SyncIdentity.For(observedSettings)) return;
            if (newest is null) throw new InvalidDataException("Connected, but no completed backups are available.");
            var utc = DateTime.ParseExact(newest.Name, "yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal);
            var state = Local.State().Observe(observedSettings, new DateTimeOffset(utc)); Format.AtomicWrite(Local.StatePath, state);
            Local.Log("connection_test_succeeded"); RefreshHistory();
            MessageBox.Show("Read-only SFTP connection and trusted server fingerprint verified.", "Connection successful");
        }
        catch (Exception error) { Local.Log("connection_test_failed", new { type = error.GetType().Name }); MessageBox.Show(Local.SafeError(error), "Connection failed"); }
        finally { testing = false; }
    }
    private void ShowPublicKey()
    {
        try { PublicKeyBox.Text = Local.PublicKey(); }
        catch (Exception error) when (error is CryptographicException or IOException)
        {
            PublicKeyBox.Text = "SSH identity unavailable. Use Repair SSH identity below. Existing key material is preserved.";
            Local.Log("identity_unavailable", new { errorType = error.GetType().Name });
        }
    }
    private void RepairIdentity(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("Preserve the existing identity and create a replacement? You must register the new public key on the server. Existing backups are not changed.", "Repair SSH identity", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        PublicKeyBox.Text = Local.RepairIdentity();
        Local.Log("identity_replaced");
    }
    private void RequirePublicKey()
    {
        if (!PublicKeyBox.Text.StartsWith("ssh-rsa ")) throw new UserActionException("Repair the SSH identity before copying or saving a public key.");
    }
    private void CopyPublicKey(object sender, RoutedEventArgs e) { RequirePublicKey(); Clipboard.SetText(PublicKeyBox.Text); }
    private void SavePublicKey(object sender, RoutedEventArgs e)
    {
        RequirePublicKey();
        var dialog = new SaveFileDialog { FileName = "backupdesk-client.pub", Filter = "SSH public key (*.pub)|*.pub" };
        if (dialog.ShowDialog() == true) File.WriteAllText(dialog.FileName, PublicKeyBox.Text + "\n");
    }
    private void BrowseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose your encrypted backup folder" };
        if (dialog.ShowDialog() == true) DestinationBox.Text = dialog.FolderName;
    }
    private void SaveSettings(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(DestinationBox.Text)) throw new UserActionException("Choose a backup destination folder first.");
        var destination = Path.GetFullPath(DestinationBox.Text.Trim()); Format.NoLink(destination); Directory.CreateDirectory(destination);
        if (AutomaticBox.IsChecked == true && !AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar).Equals(Path.Combine(Local.Root, "App"), StringComparison.OrdinalIgnoreCase))
            throw new UserActionException("Install for this Windows user before enabling automatic downloads.");
        Scheduling.Configure(AutomaticBox.IsChecked == true);
        settings = settings with { Destination = destination, Automatic = AutomaticBox.IsChecked == true };
        Local.Save(settings); Local.Log("settings_saved", new { automatic = settings.Automatic }); RefreshHistory();
        MessageBox.Show("Settings saved. Local backups will never be deleted automatically.", "BackupDesk");
    }
    private void InstallApp(object sender, RoutedEventArgs e)
    {
        Scheduling.InstallHere();
        if (!AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar).Equals(Path.Combine(Local.Root, "App"), StringComparison.OrdinalIgnoreCase)) Close();
        else MessageBox.Show("BackupDesk is already installed for this Windows user.", "BackupDesk");
    }
    private void OpenBackups(object sender, RoutedEventArgs e)
    { if (!string.IsNullOrWhiteSpace(settings.Destination)) Local.OpenFolder(settings.Destination); else Tabs.SelectedIndex = 3; }
    private void OpenLogs(object sender, RoutedEventArgs e) => Local.OpenFolder(Path.Combine(Local.Root, "logs"));
    private void LoadLogs()
    {
        var path = Path.Combine(Local.Root, "logs");
        static IEnumerable<string> ReadShared(string file)
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        }
        LogsBox.Text = !Directory.Exists(path) ? "No diagnostic events yet." : string.Join("\n", Directory.EnumerateFiles(path, "*.jsonl").OrderDescending().Take(3).SelectMany(ReadShared).TakeLast(500));
    }
    private void RefreshLogs(object sender, RoutedEventArgs e) => LoadLogs();
    private void ExportLogs(object sender, RoutedEventArgs e)
    {
        LoadLogs(); var dialog = new SaveFileDialog { FileName = "backupdesk-diagnostics.txt", Filter = "Text (*.txt)|*.txt" };
        if (dialog.ShowDialog() == true) File.WriteAllText(dialog.FileName, "BackupDesk diagnostics • no keys or connection profile included\n" + LogsBox.Text);
    }
}
