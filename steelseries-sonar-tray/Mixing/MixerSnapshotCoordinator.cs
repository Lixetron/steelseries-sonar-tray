using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using SonarQuickMixer.Localization;
using SonarQuickMixer.Sonar;

namespace SonarQuickMixer.Mixing;

public sealed class MixerSnapshotCoordinator
{
    private static readonly string[] MasterProportionalChannels = SonarChannels.MasterProportional;

    private readonly SonarApiClient _apiClient;
    private readonly MixerControlRegistry _registry;
    private readonly Action<string> _setStatusText;
    private readonly Func<bool>? _isMuteMixRequestInProgress;
    private readonly HashSet<string> _enabledChannels = new(StringComparer.OrdinalIgnoreCase);

    private bool _isUpdatingFromApi;
    private bool _mixerSyncInProgress;
    private string? _cachedStatusText;
    private SonarMixerSnapshot? _cachedMixerSnapshot;
    private long _cachedSnapshotVersion;
    private long _localInteractionVersion;

    public MixerSnapshotCoordinator(
        SonarApiClient apiClient,
        MixerControlRegistry registry,
        Action<string> setStatusText,
        Func<bool>? isMuteMixRequestInProgress = null)
    {
        _apiClient = apiClient;
        _registry = registry;
        _setStatusText = setStatusText;
        _isMuteMixRequestInProgress = isMuteMixRequestInProgress;
    }

    public bool IsUpdatingFromApi => _isUpdatingFromApi;
    public bool IsSyncInProgress => _mixerSyncInProgress;
    public SonarMixerSnapshot? CachedSnapshot => _cachedMixerSnapshot;
    public long LocalInteractionVersion => _localInteractionVersion;

    public void MarkLocalInteraction() => _localInteractionVersion++;

    internal static bool IsSnapshotStale(long requestVersion, long currentVersion) =>
        requestVersion != currentVersion;

    public bool IsChannelEnabled(string channel) => _enabledChannels.Contains(channel);

    public bool HasCachedConnectionStatus() =>
        !string.IsNullOrWhiteSpace(_cachedStatusText) && _apiClient.IsConnected;

    public void RestoreOrShowConnectingStatus()
    {
        _setStatusText(HasCachedConnectionStatus()
            ? _cachedStatusText!
            : Loc.Get("mixer.status.connecting"));
    }

    /// <summary>Re-renders the cached status line after a language switch.</summary>
    public void RefreshLocalizedStatus()
    {
        if (!_apiClient.IsConnected)
        {
            _setStatusText(Loc.Get("mixer.status.unavailable"));
            return;
        }

        if (_cachedMixerSnapshot is not null)
        {
            _cachedStatusText = BuildStatusText(_cachedMixerSnapshot);
            _setStatusText(_cachedStatusText);
            return;
        }

        RestoreOrShowConnectingStatus();
    }

    public void ClearCachedStatusText()
    {
        _cachedStatusText = null;
        _cachedMixerSnapshot = null;
    }

    public void ApplyCachedSnapshotIfAvailable()
    {
        if (_cachedMixerSnapshot is null
            || IsSnapshotStale(_cachedSnapshotVersion, _localInteractionVersion))
        {
            return;
        }

        ApplyUiState(_cachedMixerSnapshot, applyVolumes: true);
    }

    public async Task<SonarMixerSnapshot?> FetchSnapshotAsync()
    {
        try
        {
            if (!await _apiClient.EnsureConnectedAsync().ConfigureAwait(false))
            {
                return null;
            }

            return await _apiClient.GetMixerSnapshotAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public async Task SyncSnapshotAsync(bool applyVolumes = true)
    {
        if (_mixerSyncInProgress)
        {
            return;
        }

        _mixerSyncInProgress = true;
        var requestVersion = _localInteractionVersion;
        try
        {
            var snapshot = await _apiClient.GetMixerSnapshotAsync().ConfigureAwait(true);
            if (!_apiClient.IsConnected || IsSnapshotStale(requestVersion, _localInteractionVersion))
            {
                return;
            }

            ApplyUiState(snapshot, applyVolumes);
        }
        finally
        {
            _mixerSyncInProgress = false;
        }
    }

    public void ApplySnapshot(SonarMixerSnapshot snapshot, bool applyVolumes = true, long? requestVersion = null)
    {
        if (requestVersion is { } version && IsSnapshotStale(version, _localInteractionVersion))
        {
            return;
        }

        ApplyUiState(snapshot, applyVolumes);
    }

    public void ApplyProportionalChannelsUi(SonarMixerPath path, double oldMaster, double newMaster)
    {
        if (oldMaster <= 0.01)
        {
            return;
        }

        var ratio = newMaster / oldMaster;
        _isUpdatingFromApi = true;
        try
        {
            foreach (var channel in GetActiveProportionalChannels())
            {
                var channelSlider = _registry.FindSlider(channel, path);
                if (channelSlider is null)
                {
                    continue;
                }

                channelSlider.Value = Math.Clamp(Math.Round(channelSlider.Value * ratio, 1), 0, 100);
            }

            _registry.UpdateDisplayedValues();
        }
        finally
        {
            _isUpdatingFromApi = false;
        }
    }

    public void ApplyChannelSettingsToUi(
        IReadOnlyDictionary<string, SonarChannelSettings> settings,
        bool applyVolumes = true,
        Action? onLevelsChanged = null)
    {
        // Mute/mix clicks are optimistic; skipping them while their PUT is in flight avoids
        // a stale GET flipping the toggle back before the response arrives.
        var applyMuteMix = _isMuteMixRequestInProgress?.Invoke() != true;
        _isUpdatingFromApi = true;
        try
        {
            foreach (var (slider, binding) in _registry.SliderBindings)
            {
                if (!IsChannelEnabled(binding.Channel))
                {
                    continue;
                }

                if (!settings.TryGetValue(binding.Channel, out var channelSettings))
                {
                    continue;
                }

                var state = binding.Path == SonarMixerPath.Streaming
                    ? channelSettings.Streaming
                    : channelSettings.Monitoring;

                if (state is null)
                {
                    continue;
                }

                if (applyVolumes && state.Volume is float volume)
                {
                    slider.Value = Math.Round(volume * 100, 1);
                }

                if (applyMuteMix && _registry.FindMuteToggleForSlider(slider) is ToggleButton muteToggle)
                {
                    muteToggle.IsChecked = state.Muted == true;
                }

                if (applyMuteMix && _registry.FindMixToggleForSlider(slider) is ToggleButton mixToggle)
                {
                    mixToggle.IsChecked = state.MixIncluded != false;
                }

                _registry.UpdateSliderVisual(slider);
            }

            if (applyVolumes)
            {
                _registry.UpdateDisplayedValues();
            }
        }
        finally
        {
            _isUpdatingFromApi = false;
        }

        onLevelsChanged?.Invoke();
    }

    /// <summary>
    /// Optimistic single-channel UI update from MIDI / media keys without a full Sonar GET.
    /// </summary>
    public void ApplyExternalVolumeToUi(string channelId, SonarMixerPath path, float volume, bool isMuted)
    {
        var channel = SonarChannels.NormalizeChannel(channelId);
        var slider = _registry.FindSlider(channel, path);
        if (slider is null)
        {
            return;
        }

        _isUpdatingFromApi = true;
        try
        {
            slider.Value = Math.Clamp(Math.Round(volume * 100, 1), 0, 100);

            if (_isMuteMixRequestInProgress?.Invoke() != true
                && _registry.FindMuteToggleForSlider(slider) is ToggleButton muteToggle)
            {
                muteToggle.IsChecked = isMuted;
            }

            _registry.UpdateSliderVisual(slider);
            _registry.UpdateDisplayedValues();
        }
        finally
        {
            _isUpdatingFromApi = false;
        }
    }

    private void ApplyUiState(SonarMixerSnapshot? snapshot, bool applyVolumes)
    {
        if (snapshot is null)
        {
            return;
        }

        _cachedMixerSnapshot = snapshot;
        _cachedSnapshotVersion = _localInteractionVersion;
        _enabledChannels.Clear();
        foreach (var channel in snapshot.EnabledChannels)
        {
            _enabledChannels.Add(channel);
        }

        ApplyChannelVisibility(snapshot);
        ApplyStreamerModeLayout(snapshot.IsStreamerMode);
        ApplyChannelSettingsToUi(snapshot.Channels, applyVolumes);

        if (!_apiClient.IsConnected)
        {
            ClearCachedStatusText();
            _setStatusText(Loc.Get("mixer.status.unavailable"));
        }
        else
        {
            _cachedStatusText = BuildStatusText(snapshot);
            _setStatusText(_cachedStatusText);
        }
    }

    private string BuildStatusText(SonarMixerSnapshot snapshot)
    {
        if (!_apiClient.IsConnected)
        {
            return Loc.Get("mixer.status.unavailable");
        }

        var modeLabel = Loc.Get(snapshot.IsStreamerMode ? "mixer.status.streamerMode" : "mixer.status.classicMode");
        var channelCount = snapshot.EnabledChannels.Count;
        return _apiClient.Port is int port
            ? Loc.Format("mixer.status.summaryWithPort", modeLabel, channelCount, port)
            : Loc.Format("mixer.status.summary", modeLabel, channelCount);
    }

    private void ApplyChannelVisibility(SonarMixerSnapshot snapshot)
    {
        foreach (var (channel, section) in _registry.ChannelSections)
        {
            section.Visibility = snapshot.IsChannelEnabled(channel)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private void ApplyStreamerModeLayout(bool streamerMode)
    {
        var visibility = streamerMode ? Visibility.Visible : Visibility.Collapsed;
        foreach (var element in _registry.StreamerOnlyElements)
        {
            element.Visibility = visibility;
        }
    }

    private IEnumerable<string> GetActiveProportionalChannels()
    {
        foreach (var channel in MasterProportionalChannels)
        {
            if (IsChannelEnabled(channel))
            {
                yield return channel;
            }
        }
    }
}
