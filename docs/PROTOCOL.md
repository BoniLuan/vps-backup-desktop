# File-based backup protocol v1

The trusted connection profile is local configuration with these fields:

```json
{
  "schemaVersion": 1,
  "host": "backup.example.invalid",
  "port": 2277,
  "username": "vps-backup-reader",
  "remotePath": "/backups",
  "hostKeySha256": "SHA256:REPLACE_WITH_TRUSTED_ED25519_HOST_FINGERPRINT"
}
```

The application negotiates the pinned Ed25519 host identity. A mismatch fails closed;
there is no automatic first-use trust or key replacement.

The remote directory contains completed UTC batch directories named
`yyyyMMddTHHmmssZ`. Other directories are ignored. Each batch contains `manifest.json`
and regular encrypted files. Manifest v1 fields:

| Field | Meaning |
|---|---|
| `schemaVersion` | Integer `1` |
| `batchId` | Same ID as the directory |
| `capturedUtc`, `publishedUtc` | ISO 8601 timestamps |
| `coverage` | `legacy-data-only` or `data-and-essentials` |
| `artifacts` | List of `{name, project, category, size, sha256, capturedUtc?}` |

Categories are `data` and `essentials`; projects are display identifiers. Artifact names
are safe basenames ending in `.age`, unique case-insensitively. Paths, symlinks and unknown
schema versions are rejected. Manifests are limited to 1 MiB and 100 artifacts. A batch
ID cannot be reused for different content. Sizes and SHA-256 values describe ciphertext.
The client never extracts archives or evaluates server-supplied commands.

A source timestamp is the completion time of the data job. Essentials carry their own
capture timestamp. Historical data-only batches are explicitly marked and never supplied
with a misleading current configuration snapshot.

Downloads stage under `.partial-<batchId>`. The stored manifest binds resumption to
the expected identity and hashes. Files are renamed after verification; the batch is
renamed after every file and a final remote manifest check succeed. A per-user process
mutex and destination lock prevent concurrent writers. Local state is replaced atomically.

Background execution: `BackupDesk.exe --sync --automatic`; manual execution:
`BackupDesk.exe --sync`. Exit codes: `0` success/disabled/already completed/busy, `1` failure,
`2` user cancellation. The current user's named pipe accepts only the `cancel` command;
status is read from atomically replaced local progress JSON. Neither is a network API.

Per-batch errors are collected and logged while later batches continue. A partial
failure returns exit code `1` and does not record a new daily success. Completed
local batches, including damaged copies, are never overwritten. Private sync state
includes a scope hash of the connection and normalized destination; legacy unscoped
state cannot skip a run. State from another scope is not displayed as current status.


Local and staged manifests must pass the same schema validation as remote manifests
before content comparison. Aggregate batch failures carry the newest observed valid
remote capture time; the app may persist that observation in the original scope
without advancing the fully successful run/date. Connection tests capture their
settings before awaiting network access and discard results if the scope changes.

Project identifiers are data, not a client-side allowlist. The prepared server
extension adds `dealwatch.tar.gz.age` with project `dealwatch` and category `data`;
it bundles database, session, explicit secrets and media under one encrypted
artifact. Protocol v1 and existing historical manifests stay unchanged. The client
never interprets its contents. This extension's production deployment is pending.
