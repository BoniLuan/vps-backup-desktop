# BackupDesk continuation — December 15, 2026

## Where work stands

Windows source and rebuilt ZIP include the four latest review fixes: validated
local/staged manifests, partial-run remote freshness, and connection-test scoping.
The server's mutable-file FIFO hang is also fixed in source. The DealWatch recovery
integration is ready in `boniluan/ops/vps`, with its deployment checklist and script.

Validated: 21 core transfer tests; 26 server tests including encrypted synthetic
restore and age truncation rejection; Windows test project compilation and Windows
x64 self-contained publication. [GitHub CI run 49440076344](https://github.com/BoniLuan/vps-backup-desktop/actions/runs/49440076344)
passed on application revision `a2aaf5d`, executing the Windows-specific DPAPI,
identity repair, SSH key parsing, task XML, state and logging checks. It uploaded
`BackupDesk-win-x64`, containing the application ZIP and its checksum. The initial
Windows restore failure was corrected by removing an unnecessary explicit DPAPI
package reference; the Windows desktop runtime already supplies that assembly. The package was checked for ZIP integrity and
accidental keys/profiles. These facts do not establish Windows runtime acceptance.

Production still runs the previous server execution copies. DealWatch's daily local
SQLite snapshots remain active, but its shared encrypted export is not yet enabled.
No PC key was enrolled at the last verification. No real DealWatch archive restore
has yet been validated. Keep the decryption identity separate from downloaded data.

## Next work

1. Obtain explicit approval for the prepared production deployment. Automatic
   approval review previously blocked installing root execution copies and capturing
   private DealWatch state because “keep changes local” was interpreted as excluding
   deployment. Do not bypass that rejection.
2. After approval, run the focused `boniluan/ops/vps/deploy-backupdesk-update.sh`
   with the existing private age identity. Verify a fresh eight-artifact batch,
   disposable restore checks, timer and neighboring service health. Update server
   and DealWatch docs only after actual evidence exists.
3. Complete the owner's Windows setup using INSTALL-WINDOWS.md and ACCEPTANCE.md:
   enroll its public key, first download, daily/sign-in task and separate age-key copy.
4. Record actual Windows/CI results separately from Linux compilation and synthetic
   restore evidence. Update this handoff when status changes.

The owner authorized publishing BackupDesk and infrastructure work; DealWatch stays
local with no remote, per their response about its missing repository. Never publish
private profiles, credentials, age identities, real backups or diagnostic evidence.

## Workspace and commands

VPS workspace: `/home/luan/projects`. Relevant repos: `vps-backup-desktop`, `boniluan`,
`dealwatch`. Read each applicable AGENTS.md. Private operational evidence and the
connection profile live outside Git in `.vps-maintenance/backupdesk`; do not print
credentials or the age identity. The Linux SDK used for validation is
`/tmp/backupdesk-dotnet/dotnet` (ephemeral, may need reinstalling from global.json).

```sh
dotnet run --project tests/BackupDesk.Tests/BackupDesk.Tests.csproj -c Release --no-restore
dotnet build tests/BackupDesk.WindowsTests/BackupDesk.WindowsTests.csproj -c Release --no-restore
dotnet publish src/BackupDesk.App/BackupDesk.App.csproj -c Release -r win-x64 --self-contained true --no-restore -o artifacts/win-x64
python3 scripts/package.py artifacts/win-x64 artifacts/BackupDesk-0.1.0-win-x64.zip
# From boniluan:
python3 -m unittest discover -s ops/vps/tests -v
```

The existing environment's unprivileged sandbox previously failed with bwrap
loopback errors. Request normal tool escalation where needed and respect approval
results. A working GitHub SSH identity is configured in the two publishable repos;
do not expose or copy private keys. No additional server or paid storage is needed.
