# Privacy Policy

**StashBay** — last updated 1 January 2027

StashBay is a free, MIT-licensed local Windows file staging shelf and workbench maintained by [rockbenben](https://github.com/rockbenben). This policy describes what data StashBay accesses, stores locally, and never transmits. There is no account, no sign-in, no cloud service, and no telemetry.

## Summary

- **100% local operation:** StashBay makes no network requests of its own. There are no analytics, telemetry, tracking SDKs, crash-report uploads, or automatic update checks.
- **No cloud upload:** Stashed files, snapshots, metadata, settings, and logs remain on your computer.
- **User-directed file paths only:** The only time file data crosses a network is if you explicitly choose a network share (UNC path or mapped network drive) as a source or restore destination.

## What StashBay stores on your device

All application-owned data is stored under your Windows user profile (or under the directory set by `STASHBAY_HOME` / legacy `FILESTASH_HOME` when redirected):

- **Stash database (`%LOCALAPPDATA%\StashBay\stashbay.db`, or legacy `%LOCALAPPDATA%\FileStash\filestash.db`):** A local SQLite database recording shelf groups, stashed item metadata (display names, original source paths, root and relative paths, file sizes, timestamps, optional NTFS `Zone.Identifier` data, and—for files inside a local Git repository—the repo root, branch name, and commit hash), saved root presets, and restore/undo operation history (target paths, actions, SHA-256 hashes, and error messages).
- **File snapshots and undo backups (`%LOCALAPPDATA%\StashBay\blobs\`):** Content-addressed (SHA-256) copies of stashed files and pre-overwrite target backups used for one-click undo.
- **Temporary staging folders (`%LOCALAPPDATA%\StashBay\export\` and `clipboard\`):** Temporary files materialized when dragging items out to another app or stashing text/images from the clipboard.
- **Diagnostic logs (`%LOCALAPPDATA%\StashBay\logs\stashbay-*.log`):** Daily rolling local log files recording startup parameters, UI language, operational events, and local errors for troubleshooting. Logs are never uploaded automatically.
- **Preferences (`%APPDATA%\StashBay\settings.json`, or legacy `%APPDATA%\FileStash\settings.json`):** Local JSON settings including conflict policy, retention days, exclude patterns, external diff command, hotkeys, tray/startup/context-menu options, view mode, last selected group, last target directory, language, theme, and window bounds.

## Local OS data accessed when you use features

StashBay interacts with Windows APIs locally only to perform actions you invoke or enable:

- **Files and folders:** Read and copied only when you explicitly add them via drag-and-drop, hotkey, paste, Explorer context menu, Send To, or CLI, and written only to restore targets you choose.
- **Explorer selection and clipboard:** Queried only when you trigger a summon/stash shortcut or paste command.
- **Shake-to-summon gesture:** When enabled in Settings, monitors local pointer movement during file drags solely to detect the shake gesture. No pointer or keyboard input is recorded or sent anywhere.
- **Local Git metadata:** For files inside a local Git repository, reads local Git state (repository root, branch, commit, and `.gitignore` when enabled) and watches local branch changes when enabled.
- **File-lock diagnostics:** Only when a restore fails because a destination file is in use, queries the local Windows Restart Manager API to display which local application holds the lock.
- **Optional shell and startup integration:** When enabled, writes per-user Explorer context menu entries under `HKCU\Software\Classes`, a per-user Send To shortcut, and—if Start with Windows is enabled—a per-user `Run` registry value or per-user Windows Task Scheduler task (`StashBay.Startup.<SID>` for optional administrator startup).

## What leaves your device

StashBay does not transmit any personal, account, file, or device data to the developer or to third parties.

- **Network shares you choose:** If you stash files from or restore files to a UNC path or mapped network drive, Windows performs standard file I/O against that share at your request.
- **External diff tool you configure:** If you click Compare in the conflict preview, StashBay launches the local diff command configured in Settings with the relevant local file paths.

## Retention and deletion

- **On our side:** We do not operate servers for StashBay and store no user data, so there is no remote data to request or delete.
- **In the app:** You can remove individual stashed items, clear shelves, or clear history at any time. Empty temporary shelves are cleaned up automatically. Operation history and pre-overwrite backups follow the `HistoryRetentionDays` setting (default 30 days; `0` keeps them until you clear them).
- **Full local removal:** Uninstalling StashBay removes the application and cleans up its Windows shell and startup registrations while preserving your data folder by default. To delete all stored snapshots, database records, logs, and settings completely, delete `%LOCALAPPDATA%\StashBay\` (and legacy `%LOCALAPPDATA%\FileStash\` if present) and `%APPDATA%\StashBay\`.

## Security

Stashed snapshots, pre-overwrite backups, database metadata, settings, and diagnostic logs are stored locally without additional app-level encryption and rely on your Windows user profile permissions and disk encryption (such as BitLocker). Clear shelves containing sensitive files when you no longer need them, especially on shared machines.

## Children

StashBay is a general-purpose desktop file utility, not directed at children, and collects no personal information from anyone.

## Changes

Updates to this privacy policy are committed to this file and dated at the top.

## Contact

Questions or corrections: open an issue at <https://github.com/rockbenben/stashbay/issues>.
