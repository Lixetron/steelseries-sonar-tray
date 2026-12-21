# Automatic Updates System

This document describes how the in-app update system works in Sonar Quick Mixer.

## Architecture

The update system consists of several components:

```
┌─────────────────────────────────────────────────────────────┐
│ Startup                                                     │
├─────────────────────────────────────────────────────────────┤
│                                                             │
│ 1. Helper mode check                                        │
│    └─> Args start with --apply-update <pid> <appDir> <ticks>│
│    └─> Wait for the old process to exit (check StartTime)   │
│    └─> Apply staged update (named mutex prevents parallel)  │
│    └─> Start app with --skip-pending-update, helper exits   │
│                                                             │
│ 2. Single-instance check                                    │
│    └─> If another instance runs, notify it and exit         │
│                                                             │
│ 3. Pending update check                                     │
│    └─> If .update_pending exists:                           │
│        └─> Start helper from staged SonarQuickMixer.exe     │
│        └─> Exit current process (helper waits for it)       │
│                                                             │
│ 4. App startup                                              │
│    └─> CleanupStaleUpdateFiles()                            │
│    └─> Initialize UpdateService                            │
│    └─> CheckForUpdateAsync() (one-time)                   │
│    └─> Schedule periodic checks (every 30 min)            │
│                                                             │
│ 5. UpdateService.UpdateCheckCompleted event               │
│    └─> Show UpdateWindow if update available              │
│                                                             │
└─────────────────────────────────────────────────────────────┘

                        ↓

┌─────────────────────────────────────────────────────────────┐
│ Download Phase (in UpdateWindow)                            │
├─────────────────────────────────────────────────────────────┤
│                                                             │
│ User sees:                                                  │
│  ┌───────────────────────────────────────────────────┐    │
│  │ Update Available v1.2.1                           │    │
│  │ Downloading... [████████░░] 65%                   │    │
│  │ 25 MB / 40 MB                                     │    │
│  │ [Cancel]                                          │    │
│  └───────────────────────────────────────────────────┘    │
│                                                             │
│ Behind the scenes:                                          │
│  1. UpdateDownloader.DownloadLatestReleaseAsync()          │
│     └─> Download .sha256 checksum asset from release      │
│     └─> Stream ZIP from GitHub releases                   │
│     └─> Report progress to UpdateWindow                   │
│     └─> Save to temp directory                            │
│     └─> Verify ZIP SHA-256 (reject on mismatch)           │
│                                                             │
│  2. UpdateDownloader.ExtractUpdateToStagingDirectory()    │
│     └─> Unzip to .update_staging folder (reject Zip Slip) │
│     └─> Create .update_pending marker file                │
│     └─> Clean up temp ZIP                                 │
│                                                             │
└─────────────────────────────────────────────────────────────┘

                        ↓

┌─────────────────────────────────────────────────────────────┐
│ Ready Phase (in UpdateWindow)                               │
├─────────────────────────────────────────────────────────────┤
│                                                             │
│ User can:                                                   │
│  ┌───────────────────────────────────────────────────┐    │
│  │ ✅ Update downloaded and ready to install.        │    │
│  │ Restart now or it will apply automatically       │    │
│  │ at next startup.                                  │    │
│  │                                                   │    │
│  │ [Later]  [Restart Now]                           │    │
│  └───────────────────────────────────────────────────┘    │
│                                                             │
│ Option 1: [Restart Now]                                    │
│  └─> App.RestartApplication()                              │
│  └─> Starts helper from staged SonarQuickMixer.exe         │
│  └─> Current process exits, helper waits for PID exit      │
│  └─> Helper swaps files, removes marker, starts new app    │
│                                                             │
│ Option 2: [Later]                                          │
│  └─> Close dialog, keep using app                         │
│  └─> On next startup the same helper applies the update    │
│                                                             │
└─────────────────────────────────────────────────────────────┘
```

## File Structure

```
AppContext.BaseDirectory/
├── SonarQuickMixer.exe              (main executable)
├── NAudio.dll
├── Presets/                         (official MIDI layouts)
├── .update_pending                  (marker: "path/to/.update_staging")
├── <file>.backup                    (temporary backup during apply, cleaned up)
├── <file>.update_tmp                (temporary copy during apply, cleaned up)
└── .update_staging/                 (staged files from latest release)
    ├── SonarQuickMixer.exe          (new version, also used as helper)
    ├── NAudio.dll                   (if changed)
    └── Presets/                     (if changed)
```

## Key Classes

### GitHubUpdateChecker
- Checks GitHub API for latest release
- Compares versions using semantic versioning
- Returns `UpdateCheckResult` with available update info

### UpdateDownloader
- Downloads ZIP from GitHub releases
- Verifies the ZIP's SHA-256 against the release's `.sha256` asset before extraction (fails closed if the checksum is missing or does not match)
- Streams data (memory-efficient)
- Reports download progress
- Extracts to `.update_staging` directory; rejects archive entries that would escape it (Zip Slip) and cleans up partial extraction
- Creates `.update_pending` marker file

### UpdateService
- Coordinates checking and downloading
- Fires events: `UpdateCheckCompleted`, `DownloadProgressChanged`, `DownloadCompleted`
- Non-blocking async operations

### Launcher
- Handles `--apply-update <pid> <appDir> <startTicks>` in a helper process started from the staged `SonarQuickMixer.exe`
- Verifies the old PID's start time and waits for that process to exit (up to 60 s)
- Serializes apply with a named mutex, so two helpers cannot apply the same update at once
- Copies staged files transactionally: temp copies first, then swap in with `.backup`; on any failure rolls back and leaves `.update_pending` in place
- Removes `.update_pending` only after a successful copy, then cleans up staging
- Starts the app with `--skip-pending-update` (prevents an update loop if apply failed)
- `CleanupStaleUpdateFiles()` removes leftover `.update_staging`, `.update_tmp` and `.backup` files on normal startup
- `RestartApplication()` in `App.xaml.cs`: uses the helper when an update is pending, otherwise exits and starts `Environment.ProcessPath` after the single-instance mutex is released

### UpdateWindow
- WPF window showing three states:
  - **Downloading**: Progress bar, cancel button
  - **Ready**: Success message, restart/later options
  - **Failed**: Error message, close/github link buttons

## Update Flow

### Normal Update Scenario

```
1. User is running v1.2.0
2. App checks GitHub API → finds v1.2.1 available
3. UpdateWindow opens automatically
4. User clicks "Download" (automatic)
5. Files stream and extract to .update_staging
6. .update_pending marker created
7. User chooses "Restart Now"
8. App.RestartApplication() starts helper from .update_staging/SonarQuickMixer.exe and exits
9. Helper waits for old PID exit, then copies .update_staging to app directory
   (temp copies, swap with backup, rollback on failure)
10. On success helper removes .update_pending and tries to clean up .update_staging
11. Helper starts SonarQuickMixer.exe from the app directory with --skip-pending-update
12. Main app loads and shows v1.2.1
```

### Delayed Update Scenario

```
1-7. [Same as above]
8. User clicks "Later"
9. UpdateWindow closes, app continues running
10. User manually restarts later (or when computer restarts)
11. On startup, pending update helper is started and applies update silently
12. App loads v1.2.1
```

### Failed Download Scenario

```
1-3. [Same as above]
4. Network error or timeout
5. UpdateWindow shows error message
6. User can retry or visit GitHub Releases manually
7. No .update_pending marker created
```

## Configuration

### Update Check Interval
Edit `App.xaml.cs`:
```csharp
_updateCheckTimer = new DispatcherTimer
{
    Interval = TimeSpan.FromMinutes(30)  // Change interval here
};
```

### Download Timeout
Edit `UpdateDownloader.cs`:
```csharp
private readonly HttpClient _httpClient = new()
{
    Timeout = TimeSpan.FromMinutes(5)  // Change timeout here
};
```

## GitHub Release Requirements

For updates to work, releases must:

1. Be tagged as `v{Major}.{Minor}.{Build}` (e.g., `v1.2.1`)
2. Include asset named `SonarQuickMixer-v1.2.1-single.zip`
   - This is the self-contained single-file build
   - Contains `SonarQuickMixer.exe` + `Presets\` folder
   - Built by CI/CD pipeline
3. Include its SHA-256 checksum asset `SonarQuickMixer-v1.2.1-single.zip.sha256`
   - Generated by the release workflow in `HASH  filename` format
   - Updates are refused if this asset is missing or does not match

Current release URL format:
```
https://github.com/lixetron/steelseries-sonar-tray/releases/download/v1.2.1/SonarQuickMixer-v1.2.1-single.zip
```

## CI/CD Integration

The GitHub Actions workflow (`release.yml`) already creates the required ZIP and checksum files:

```yaml
- name: Package release assets
  run: |
    Compress-Archive -Path (Join-Path $singleDir '*') `
      -DestinationPath "SonarQuickMixer-$tag-single.zip" -Force
    $hash = (Get-FileHash -Algorithm SHA256 -Path "SonarQuickMixer-$tag-single.zip").Hash
    "$hash  SonarQuickMixer-$tag-single.zip" | Set-Content -Path "SonarQuickMixer-$tag-single.zip.sha256" -Encoding ascii
```

The ZIP contains:
- `SonarQuickMixer.exe` (self-contained)
- `Presets/` folder (alongside exe)

No additional changes needed to CI/CD.

## Security Considerations

1. **Archive Integrity**: The downloaded ZIP's SHA-256 is checked against the release's `.sha256` asset before extraction; missing or mismatched checksum rejects the update.

2. **ZIP Extraction**: Files are extracted to temporary `.update_staging` directory
   - Every entry's resolved full path must stay inside `.update_staging` (Zip Slip protection); otherwise extraction fails and partial files are removed
   - Old staging directory deleted before new extraction

3. **File Replacement**: Updated files are swapped in transactionally
   - Each new file is first copied to `.update_tmp`, old file to `.backup`
   - If any swap fails (for example a locked target), previous files are restored and `.update_pending` stays for retry
   - `.backup` and `.update_tmp` are removed after success; stale leftovers are cleaned up on next startup

4. **Network**: Uses HTTPS for GitHub API and downloads
   - 10-second timeout for API checks
   - 5-minute timeout for large downloads

5. **User Control**:
   - Update is optional (user can click "Later")
   - Transparent UI showing what's happening
   - Can be cancelled during download

## Troubleshooting

### Update Never Completes
- Check network connectivity
- Verify GitHub is accessible
- Check temp directory has write permissions
- Look at `.update_staging` directory — if it exists but old, delete it

### Update Applied but Exe Didn't Change
- Check whether apply failed: `.update_pending` is kept only when copying failed
- Check if app was fully closed before restart; old process must exit before files are replaced
- `.update_staging` may remain after the first new start because the helper exe was still running; it is deleted on the next app start
- Stale `.backup`/`.update_tmp` files should be cleaned up on startup
- Builds older than the helper mechanism (before M1 fix) cannot apply updates automatically and need one manual update

### Infinite Update Loop
- Very unlikely, but delete `.update_pending` file manually
- App starts normally without update; the helper never returns to a pending update in the same start (`--skip-pending-update`)

## Future Improvements

1. **Delta Updates**: Download only changed files (2-10 MB instead of 50 MB)
2. **Automatic Restart**: Option to restart automatically after download
3. **Rollback**: Keep previous version to rollback if update fails
4. **Update Manifest**: Include checksums and release notes in metadata
5. **Background Check**: Check for updates even when tray icon minimized

## Testing

To test the update system locally:

```csharp
// In App.xaml.cs, manually trigger update check
_updateService?.CheckForUpdateAsync();

// To test staging, copy a published build (including SonarQuickMixer.exe)
// into .update_staging and create the marker:
var stagingDir = Path.Combine(AppContext.BaseDirectory, ".update_staging");
File.WriteAllText(
    Path.Combine(AppContext.BaseDirectory, ".update_pending"),
    stagingDir);
```

Then launch the app with no existing instance running: it starts the staged
`SonarQuickMixer.exe` helper, exits, waits for the copy to finish and relaunches
the app from the app directory. Add a probe file to staging to confirm the copy.
