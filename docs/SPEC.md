# BackupDesk v1 specification

## Purpose and scope

A Windows 11 x64 downloader for one owner's encrypted VPS application backups,
using spare PC disk space without a cloud subscription or another server. English
UI. Compact dashboard, manual transfers, local history, settings and diagnostic
logs. No restore, decryption, tray process or server command execution in v1.

The VPS creates encrypted immutable batches. The PC pulls them over pinned-host
SFTP with read-only credentials; it exposes no incoming network listener. A source
project appearing in a manifest is displayed automatically. Coverage comes from
the actual batch manifest, never from an assumed list of installed applications.

## Enrollment and installation

Distribute the self-contained Windows x64 ZIP, not a lone executable. Extract the
entire ZIP and run `BackupDesk/BackupDesk.exe`; Settings provides **Install for this
Windows user**. No .NET SDK, administrator privilege or Windows password is needed.
The stable installation directory is `%LOCALAPPDATA%\BackupDesk\App`.

Import a separately supplied trusted connection profile and verify its Ed25519
fingerprint independently. Generate the PC's dedicated RSA-3072 identity locally,
protect it with CurrentUser DPAPI, and enroll only its public key through the VPS
administrator. The SFTP account cannot read the age decryption identity. Preserve
that separate identity off-server through a protected administrator workflow.

## Transfer and correctness

- Download every available completed batch, oldest first; catch up after offline days.
- Resume files in `.partial-*` directories only against matching validated manifests.
- Verify ciphertext sizes and SHA-256 hashes before publishing completed local batches.
- Revalidate local and staged manifest schemas before comparing or reusing their contents.
- Reject unsafe paths, links/junctions, conflicting batch identities and unknown schemas.
- Preserve all completed local copies indefinitely, including damaged copies.
- Continue later batches after individual failures, then report overall failure.
- Record observed remote freshness independently of a fully successful download day.
- Scope success, freshness and progress to the connection and normalized destination.
- Discard connection-test results if the selected profile/destination changes while awaiting them.
- Preserve interrupted or unreadable identity material; explicit repair creates a new key and requires enrollment.

Server retention is 30 days. PC offline periods longer than server retention may
leave gaps that cannot be recovered later. No automatic local backup deletion.
Diagnostic JSONL logs rotate after 30 days and exclude credentials/private keys.
A verified download is not a restore test or a coordinated cross-project snapshot.

## Automation

Per-user Task Scheduler: sign-in plus one minute and daily at 10:00 local time;
retry failures every 15 minutes up to three times. Run only while that user is
signed in, with least privilege. Skip after a fully successful day in the current
scope; manual runs always attempt synchronization. Partial failures remain eligible
for retry. Background jobs exit when finished. The UI can show progress and cancel.

## Acceptance and current implementation status

As of December 15, 2026: 21 transfer tests pass on Linux; the Windows test project
and self-contained app compile without warnings/errors. [GitHub CI](https://github.com/BoniLuan/vps-backup-desktop/actions/runs/49440076344)
passed both Linux and Windows jobs for application revision `a2aaf5d`. Windows CI
executed DPAPI/key repair, SSH key parsing, task XML, settings/state and logging
checks and produced the downloadable x64 artifact. Windows UI execution, actual
task registration/sign-in, PC enrollment and the first off-host download have not
been established on the owner's PC. Use
[the acceptance checklist](ACCEPTANCE.md), [installation guide](INSTALL-WINDOWS.md)
and [handoff](HANDOFF.md).

The separate server tooling has 26 passing tests, including encrypted synthetic
DealWatch recovery. The production integration is prepared but not deployed;
real-batch DealWatch recovery remains pending. The current shared export covers
FinPulse, Vigil, Relay, Lume, Sítio, Redis and shared essentials. The prepared
DealWatch bundle adds online snapshots of application/session SQLite databases,
explicit secrets/configuration and private media; historical batches stay unchanged.

Repository publication and CI status do not prove production deployment or Windows
acceptance. No application or live Telegram worker is started by restore verification.
