using BackupDesk.Core;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Windows;

namespace BackupDesk.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        Directory.CreateDirectory(Local.Root);
        if (args.Contains("--sync")) return RunSync(args.Contains("--automatic")).GetAwaiter().GetResult();
        var app = new Application();
        app.DispatcherUnhandledException += (_, e) => { Local.Log("ui_error", new { type = e.Exception.GetType().Name }); MessageBox.Show(Local.SafeError(e.Exception), "BackupDesk"); e.Handled = true; };
        try { app.Run(new MainWindow()); }
        catch (Exception error)
        {
            Local.Log("startup_failed", new { errorType = error.GetType().Name });
            MessageBox.Show(Local.SafeError(error), "BackupDesk could not start");
            return 1;
        }
        return 0;
    }
    public static Task<int> RunSync(bool automatic)
    {
        using var mutex = new Mutex(false, "Local\\" + Local.PipeName);
        bool owned;
        try { owned = mutex.WaitOne(0); } catch (AbandonedMutexException) { owned = true; }
        if (!owned) return Task.FromResult(0);
        // Run engine on a worker so the owning thread releases the named mutex.
        try { return Task.FromResult(Task.Run(() => SyncBody(automatic)).GetAwaiter().GetResult()); }
        finally { mutex.ReleaseMutex(); }
    }
    private static async Task<int> SyncBody(bool automatic)
    {
        using var cancel = new CancellationTokenSource();
        var listener = ListenForCancel(cancel);
        string? scope = null;
        AppSettings? settings = null;
        void Report(ProgressState value) => Local.Progress(value with { Scope = scope });
        try
        {
            settings = Local.Settings();
            scope = SyncIdentity.For(settings);
            if (automatic && !DailyGate.ShouldRun(settings, Local.State(), DateTime.Now)) return 0;
            if (settings.Connection is null) throw new UserActionException("Import a connection profile first.");
            settings.Connection.Validate();
            Report(new("Connecting")); Local.Log("sync_started", new { automatic });
            var key = Local.ReadKey();
            try
            {
                using var remote = new SftpRemote(settings.Connection, key);
                var engine = new DownloadEngine(remote, Report, Local.Log);
                var state = (await engine.SyncAsync(settings.Connection.RemotePath, settings.Destination, cancel.Token)) with { Scope = SyncIdentity.For(settings) };
                Format.AtomicWrite(Local.StatePath, state);
                Report(new("All available backups verified"));
                Local.Log("sync_completed", new { newestRemoteUtc = state.NewestRemoteUtc });
                return 0;
            }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
        catch (Exception error)
        {
            if (error is BatchSyncException { NewestRemoteUtc: { } newest } && settings is not null
                && SyncIdentity.For(Local.Settings()) == scope)
                Format.AtomicWrite(Local.StatePath, Local.State().Observe(settings, newest));
            var message = Local.SafeError(error);
            Report(new(message));
            Local.Log(error is OperationCanceledException ? "sync_cancelled" : "sync_failed", new { errorType = error.GetType().Name, message });
            return error is OperationCanceledException ? 2 : 1;
        }
        finally { cancel.Cancel(); try { await listener; } catch (OperationCanceledException) { } }
    }
    private static async Task ListenForCancel(CancellationTokenSource cancel)
    {
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                using var server = new NamedPipeServerStream(Local.PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(cancel.Token);
                using var reader = new StreamReader(server);
                if (await reader.ReadLineAsync(cancel.Token) == "cancel") cancel.Cancel();
            }
        }
        catch (OperationCanceledException) { }
    }
    public static async Task CancelRun()
    {
        using var pipe = new NamedPipeClientStream(".", Local.PipeName, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(1000);
        using var writer = new StreamWriter(pipe) { AutoFlush = true }; await writer.WriteLineAsync("cancel");
    }
}
