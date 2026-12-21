using System.Diagnostics;
using System.Drawing;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Application = System.Windows.Application;
using SonarQuickMixer.Localization;
using SonarQuickMixer.Midi;
using SonarQuickMixer.Services;
using SonarQuickMixer.Settings;
using SonarQuickMixer.Tray;
using SonarQuickMixer.Updates;
using SonarQuickMixer.Views;
using WinForms = System.Windows.Forms;

namespace SonarQuickMixer;

public partial class App : Application
{
    private WinForms.NotifyIcon? _notifyIcon;
    private MainWindow? _mainWindow;
    private MidiConfigWindow? _midiConfigWindow;
    private AppSettings? _settings;
    private MediaKeysOverrideService? _mediaKeysOverride;
    private MidiControlService? _midiControl;
    private DiscordScreenshareEchoFixService? _discordScreenshareEchoFix;
    private VolumeOverlayService? _volumeOverlay;
    private SingleInstanceManager? _singleInstance;
    private bool _trayUpdateAvailable;
    private UpdateService? _updateService;
    private DispatcherTimer? _updateCheckTimer;
    private UpdateWindow? _updateWindow;
    private bool _restartRequested;
    private bool _restartInProgress;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (Launcher.TryRunApplyUpdateHelper(e.Args))
        {
            Shutdown();
            return;
        }

        // Must run before any window is created so native menus use the dark theme.
        NativeDarkMode.Enable();

        _singleInstance = new SingleInstanceManager();
        if (!_singleInstance.TryAcquireOwnership())
        {
            _singleInstance.NotifyExistingInstance();
            _singleInstance.Dispose();
            _singleInstance = null;
            Shutdown();
            return;
        }

        var skipPendingUpdate = e.Args.Any(arg =>
            string.Equals(arg, Launcher.SkipPendingUpdateArg, StringComparison.OrdinalIgnoreCase));
        if (!skipPendingUpdate && Launcher.TryStartPendingUpdate(AppContext.BaseDirectory))
        {
            Shutdown();
            return;
        }

        base.OnStartup(e);
        Launcher.CleanupStaleUpdateFiles(AppContext.BaseDirectory);

        _settings = AppSettings.Load();
        LocalizationManager.Initialize(_settings.Language);
        Loc.LanguageChanged += Localization_LanguageChanged;
        WindowsStartupRegistration.Apply(_settings.RunAtWindowsStartup);

        _volumeOverlay = new VolumeOverlayService(() => _settings!.VolumeOverlayEnabled);
        _mediaKeysOverride = new MediaKeysOverrideService();
        _mediaKeysOverride.VolumeAdjusted += state => _volumeOverlay.Show(state);

        _midiControl = new MidiControlService(_settings);
        _midiControl.VolumeAdjusted += state => _volumeOverlay.Show(state);
        _midiControl.SetEnabled(_settings.MidiEnabled);

        _discordScreenshareEchoFix = new DiscordScreenshareEchoFixService();
        _discordScreenshareEchoFix.SetEnabled(_settings.DiscordScreenshareEchoFix);
        _mainWindow = new MainWindow(
            _settings,
            _mediaKeysOverride,
            _discordScreenshareEchoFix,
            _volumeOverlay,
            ApplyTrayIcon,
            SetTrayUpdateAvailable,
            _midiControl,
            ShowMidiSetup);
        _ = new WindowInteropHelper(_mainWindow).EnsureHandle();
        _ = _mainWindow.WarmupAsync();

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = TrayIconProvider.Load(_settings.TrayIconStyle, _trayUpdateAvailable),
            Text = BuildTrayTooltip(),
            Visible = true
        };

        _notifyIcon.MouseClick += NotifyIcon_MouseClick;
        _notifyIcon.MouseUp += NotifyIcon_MouseUp;

        _singleInstance.StartListening(() => ShowMixer());

        // Initialize update service and start checking for updates
        _updateService = new UpdateService();
        _updateService.UpdateCheckCompleted += UpdateService_UpdateCheckCompleted;
        _updateService.CheckForUpdateAsync();

        // Check for updates every 30 minutes
        _updateCheckTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMinutes(30)
        };
        _updateCheckTimer.Tick += (_, _) => _updateService?.CheckForUpdateAsync();
        _updateCheckTimer.Start();
    }

    internal void ApplyTrayIcon()
    {
        if (_notifyIcon is null || _settings is null)
        {
            return;
        }

        var previousIcon = _notifyIcon.Icon;
        _notifyIcon.Icon = TrayIconProvider.Load(_settings.TrayIconStyle, _trayUpdateAvailable);
        _notifyIcon.Text = BuildTrayTooltip();

        if (previousIcon is not null)
        {
            previousIcon.Dispose();
        }
    }

    internal void SetTrayUpdateAvailable(bool available)
    {
        if (_trayUpdateAvailable == available)
        {
            return;
        }

        _trayUpdateAvailable = available;
        ApplyTrayIcon();
    }

    private string BuildTrayTooltip() =>
        Loc.Get(_trayUpdateAvailable ? "tray.tooltipUpdate" : "tray.tooltip");

    private void Localization_LanguageChanged(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            ApplyTrayIcon();
            _volumeOverlay?.RefreshLocalization();
        });
    }

    private void NotifyIcon_MouseClick(object? sender, WinForms.MouseEventArgs e)
    {
        if (e.Button != WinForms.MouseButtons.Left)
        {
            return;
        }

        ShowMixer(new System.Drawing.Point(e.X, e.Y));
    }

    private void NotifyIcon_MouseUp(object? sender, WinForms.MouseEventArgs e)
    {
        if (e.Button != WinForms.MouseButtons.Right || _mainWindow is null)
        {
            return;
        }

        var owner = new WindowInteropHelper(_mainWindow).Handle;
        NativeTrayMenu.Show(owner, WinForms.Cursor.Position, new[]
        {
            new TrayMenuCommand(Loc.Get("tray.openMixer"), () => ShowMixer()),
            new TrayMenuCommand(Loc.Get("tray.midiSetup"), ShowMidiSetup),
            new TrayMenuCommand(Loc.Get("tray.exit"), ShutdownApplication)
        });
    }

    private void ShowMixer(System.Drawing.Point? anchorScreenPoint = null)
    {
        if (_mainWindow is null)
        {
            return;
        }

        Dispatcher.Invoke(() => _ = _mainWindow.ShowInstantlyAsync(anchorScreenPoint));
    }

    private void ShowMidiSetup()
    {
        if (_midiControl is null)
        {
            return;
        }

        Dispatcher.Invoke(() =>
        {
            if (_midiConfigWindow is null)
            {
                _midiConfigWindow = new MidiConfigWindow(_midiControl);
                _midiConfigWindow.Closed += (_, _) => _midiConfigWindow = null;
            }

            _midiConfigWindow.Show();
            _midiConfigWindow.Activate();
        });
    }

    internal void RestartApplication()
    {
        if (_restartInProgress)
        {
            return;
        }

        _restartInProgress = true;

        if (Launcher.TryStartPendingUpdate(AppContext.BaseDirectory))
        {
            Shutdown();
            return;
        }

        _restartRequested = true;
        Shutdown();
    }

    private void ShutdownApplication()
    {
        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }

        Shutdown();
    }

    private void UpdateService_UpdateCheckCompleted(object? sender, UpdateCheckEventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            if (e.IsUpdateAvailable && e.Result is not null)
            {
                SetTrayUpdateAvailable(true);
                ShowUpdateWindow(e.Result.LatestVersion);
            }
        });
    }

    private void ShowUpdateWindow(Version targetVersion)
    {
        if (_updateService is null)
        {
            return;
        }

        // Only show one update window at a time
        if (_updateWindow is { IsLoaded: true })
        {
            _updateWindow.Activate();
            return;
        }

        _updateWindow = new UpdateWindow(targetVersion, _updateService);
        _updateWindow.Closed += (_, _) => _updateWindow = null;
        _updateWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }

        Loc.LanguageChanged -= Localization_LanguageChanged;

        _midiConfigWindow?.Close();
        _midiConfigWindow = null;

        _mediaKeysOverride?.Dispose();
        _mediaKeysOverride = null;

        _midiControl?.Dispose();
        _midiControl = null;

        _discordScreenshareEchoFix?.Dispose();
        _discordScreenshareEchoFix = null;

        _volumeOverlay?.Dispose();
        _volumeOverlay = null;

        _updateCheckTimer?.Stop();
        _updateCheckTimer = null;

        _updateService?.Dispose();
        _updateService = null;

        _singleInstance?.Dispose();
        _singleInstance = null;

        base.OnExit(e);

        if (_restartRequested)
        {
            _restartRequested = false;
            var executablePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(executablePath))
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = executablePath,
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Failed to restart application: {ex}");
                }
            }
        }
    }
}
