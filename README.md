# BackupDesk

A Windows 11 desktop app that pulls encrypted application backups from a private
SFTP export to your own disk. It catches up after offline days, resumes interrupted
files, verifies SHA-256 checksums and preserves local history when the server rotates
its copies. No subscription, cloud account or incoming home-network port is needed.

## First connection

1. Download the Windows x64 application ZIP and extract the entire `BackupDesk` folder.
   See [Windows download and installation](docs/INSTALL-WINDOWS.md) for the built package,
   administrator SCP commands and GitHub artifact/release options.
2. Run `BackupDesk.exe`, open Settings and choose **Install for this Windows user**.
   The installed copy opens from `%LOCALAPPDATA%\BackupDesk\App` and a Start menu shortcut is created.
3. Import the server connection-profile JSON supplied through your trusted administrator
   connection. Independently confirm the SSH fingerprint displayed by the app.
4. Save this PC's public key as `backupdesk-client.pub`. Transfer **only that public key**
   to your server through your existing administrator session, then run:

   ```sh
   sudo python3 /usr/local/lib/backupdesk/backupdesk-admin.py authorize /path/to/backupdesk-client.pub
   ```

5. Test the connection, choose a local backup folder, enable automatic downloads if
   desired, and save settings. Click **Download now** for the first synchronization.

The app generates its dedicated RSA-3072 SSH identity on Windows and protects it with
DPAPI for the signed-in user. It never sends that private key to the server or GitHub.
This is an access key, **not the age key that decrypts your backups**. Preserve the age
decryption identity separately using the server operator's instructions.

## What runs automatically

A least-privilege Task Scheduler task runs one minute after sign-in and daily at 10:00
in the PC's local time while that user is signed in. Failed jobs retry every 15 minutes,
up to three times. A successful local calendar day is skipped automatically; manual
downloads always run. The app exits when a background job finishes. Open the dashboard
at any time to see progress or cancel it.

No local backups are deleted automatically. Diagnostic logs rotate after 30 days.
If an older batch is damaged, the app preserves it, logs the failure and continues
downloading newer batches. The overall run stays unsuccessful so automatic retries
remain eligible. Server freshness observed from valid manifests is retained even when
some batches fail; this never marks a partial run as a successful daily download.
Local and staged manifests are validated before reuse. Success dates are scoped to the connection and destination;
changing either requires a new successful run.
Disabling automation removes the named `BackupDesk Daily Download` task.
Settings, DPAPI identity, progress and logs live under `%LOCALAPPDATA%\BackupDesk`;
encrypted batches live in the folder you choose. Keep the installed app in its stable
directory. Re-enroll a new SSH identity if you replace your Windows account or PC.
Identity creation uses a flushed temporary file and atomic publication. If an old
identity becomes unreadable, Settings remains available: **Repair SSH identity**
preserves the old encrypted file and creates a replacement after confirmation.
Register the replacement public key on the VPS; backup files are unchanged.

## Backup meaning and limits

- A completed batch has been checksum-verified against the server manifest.
- Existing local batches are rehashed during synchronization. History checks file
  presence/size and identifies verification performed at download, not continuous auditing.
- Connection success, remote freshness and local history are separate indicators.
- A remote backup older than 36 hours is flagged; downloads do not generate new backups.
- Interrupted batches remain in `.partial-*` directories and do not appear completed.
- If the server retains 30 days and the PC stays offline longer, older missing batches
  may be unavailable. Already-downloaded local history is preserved.
- Checksum verification is not a restoration test. V1 contains no restore or decryption UI.
- Database snapshots are individually consistent; the suite is not a coordinated
  point-in-time snapshot across all applications.

## Develop and build

Install the SDK specified in `global.json`:

```sh
dotnet run --project tests/BackupDesk.Tests/BackupDesk.Tests.csproj
dotnet build src/BackupDesk.App/BackupDesk.App.csproj
dotnet publish src/BackupDesk.App/BackupDesk.App.csproj -c Release -r win-x64 --self-contained true -o artifacts/win-x64
python3 scripts/package.py artifacts/win-x64 artifacts/BackupDesk-win-x64.zip
```

The core and its transfer tests run on Linux. Windows UI compilation is enabled on
Linux, but UI execution, DPAPI and task registration require Windows. On Windows:

```powershell
dotnet run --project tests/BackupDesk.WindowsTests/BackupDesk.WindowsTests.csproj
```

CI tests the core on Linux, Windows cryptography/task definitions on Windows, and
produces a self-contained x64 ZIP. A version tag publishes the tested ZIP to GitHub
Releases. The repository contains only generic configuration and synthetic fixtures;
never commit connection profiles, keys, real manifests, backup data or diagnostics.

See [the protocol](docs/PROTOCOL.md) and [Windows acceptance checklist](docs/ACCEPTANCE.md).
Server-side tooling is maintained separately in
[boniluan/ops/vps](https://github.com/BoniLuan/boniluan/tree/main/ops/vps).


The [v1 specification](docs/SPEC.md) defines scope and acceptance. The
[current handoff](docs/HANDOFF.md) separates implemented work from pending VPS
rollout and Windows setup. DealWatch support is prepared server-side; do not assume
it is in a batch until deployment and real-batch validation succeed.
