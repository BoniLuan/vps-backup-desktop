# Windows acceptance

These checks require the actual Windows PC. Linux compilation does not establish UI,
DPAPI, task registration or end-user sign-in behaviour.

1. Extract the release ZIP, launch and install per-user. Verify no elevation prompt is
   requested and the application reopens from its stable directory.
2. Import the independently verified connection profile. Export/register only the public
   key. Test access, then temporarily import a wrong fingerprint and require failure.
3. Choose a folder with enough space. Download all available batches. Confirm manifests,
   complete files, projects, coverage and history; independently compare one SHA-256.
4. Interrupt networking during a larger transfer. No incomplete batch may appear in
   history. Restore connectivity and resume; the completed hash must match.
5. Start a background sync and open the UI. Observe its progress and cancel it; resume.
   Repeated manual clicks must not launch concurrent transfers.
6. Enable automation, inspect the Task Scheduler task, sign out/in and confirm a quiet
   run. A second successful automatic run that day must skip; manual download still works.
7. Test an unavailable network and verify retry events in the log. Leave the PC off for
   several days and verify catch-up without losing older local backups.
8. Disable automation and verify the task is removed. Verify diagnostic exports contain
   neither private keys nor the connection profile.
9. After a successful sync, choose an empty destination and confirm an automatic run
   populates it the same day. The old folder's success date must not skip this run.
10. Using a disposable local backup folder, damage an older artifact and make a newer
    batch available. The newer batch must download while the run reports the damaged
    batch. The damaged copy must remain untouched.
11. With automation disabled, save a copy of the encrypted identity and simulate a
    damaged identity file. The dashboard must still open. Confirm repair preserves
    the damaged bytes and requires registering a new public key before connecting.

12. In a disposable folder, replace an older completed or partial manifest's artifact
    list with null. A newer batch must still download and the malformed copy must
    remain untouched. The run must report failure and stay eligible for retry.
13. During a connection test, import a different profile or change the destination.
    The previous test must not set the new selection's freshness or success state.
14. With an older damaged batch and a new remote batch, verify remote freshness
    updates while the successful daily-download date remains unchanged.
15. After server-side DealWatch deployment, check that a new batch lists DealWatch
    and includes its encrypted recovery artifact. Historical batches must retain
    their original project coverage.

Keep restoration/decryption and cross-application point-in-time recovery out of v1.
