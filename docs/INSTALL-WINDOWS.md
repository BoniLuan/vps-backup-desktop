# Install BackupDesk on Windows 11 x64

Download the **Windows x64 ZIP**, extract the entire folder, then run
`BackupDesk\BackupDesk.exe`. Do not download GitHub's source ZIP or copy only the
`.exe`; the adjacent runtime files are required.

The current manually built package on the VPS is:

```text
/home/luan/projects/vps-backup-desktop/artifacts/BackupDesk-0.1.0-win-x64.zip
```

Copy it through your existing administrator SSH connection. In PowerShell, replace
`ADMIN_HOST` with your administrator's SSH destination (for example `user@host`):

```powershell
scp -P 2277 ADMIN_HOST:/home/luan/projects/vps-backup-desktop/artifacts/BackupDesk-0.1.0-win-x64.zip .
scp -P 2277 ADMIN_HOST:/home/luan/projects/vps-backup-desktop/artifacts/BackupDesk-0.1.0-win-x64.zip.sha256 .
Get-FileHash .\BackupDesk-0.1.0-win-x64.zip -Algorithm SHA256
Get-Content .\BackupDesk-0.1.0-win-x64.zip.sha256
Expand-Archive .\BackupDesk-0.1.0-win-x64.zip -DestinationPath .\BackupDesk-Preview
Start-Process .\BackupDesk-Preview\BackupDesk\BackupDesk.exe
```

Compare the reported hash with the supplied SHA-256 file before running. This ZIP
includes its .NET runtime. There is no separate MSI installer. In Settings select
**Install for this Windows user** to create the stable per-user installation and
Start menu shortcut.

After GitHub CI succeeds, the Actions run also provides an artifact named
`BackupDesk-win-x64`; GitHub requires sign-in to download workflow artifacts. Extract
that artifact's outer ZIP, then extract its included application ZIP. A tagged
release provides the application ZIP directly in release assets. These options are
available only after the respective workflow completes successfully; source push
alone does not establish a release.

## First connection

1. Obtain the private deployment's connection-profile JSON through the existing
   administrator connection; never add it to the repository.
2. Import it in Settings and independently verify the server fingerprint.
3. Save the generated PC public key and have the VPS administrator authorize it.
   Transfer only the public key, never the private DPAPI file.
4. Choose a destination with sufficient space, test the connection and download.
5. Enable automatic downloads and verify the daily/sign-in task on this PC.
6. Separately preserve the age decryption identity off-server. The PC SSH key does
   not decrypt backups, and the downloader never fetches the age identity.

Follow [Windows acceptance](ACCEPTANCE.md) for interruption, cancellation, profile
changes, damaged history and identity repair. The prepared DealWatch integration
must be deployed and verified separately before expecting that project in batches.


The first successful Linux/Windows build is
[run 49440076344](https://github.com/BoniLuan/vps-backup-desktop/actions/runs/49440076344)
for application revision `a2aaf5d`. Its artifact is available while GitHub retains
it (the workflow requests seven days). The administrator SCP option above remains
available independently of artifact expiry. No tagged release has been created.
