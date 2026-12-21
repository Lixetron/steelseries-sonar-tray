using SonarQuickMixer.Mixing;
using SonarQuickMixer.Sonar;

namespace SonarQuickMixer.Tests.Mixing;

public sealed class MixerSnapshotCoordinatorTests
{
    private static SonarMixerSnapshot CreateSnapshot() =>
        new()
        {
            IsStreamerMode = false,
            EnabledChannels = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            Channels = new Dictionary<string, SonarChannelSettings>()
        };

    [Fact]
    public void ApplySnapshot_StartedBeforeLocalInteraction_IsNotApplied()
    {
        using var apiClient = new SonarApiClient();
        string? statusText = null;
        var coordinator = new MixerSnapshotCoordinator(
            apiClient,
            new MixerControlRegistry(),
            text => statusText = text);

        var requestVersion = coordinator.LocalInteractionVersion;
        coordinator.MarkLocalInteraction();
        coordinator.ApplySnapshot(CreateSnapshot(), requestVersion: requestVersion);

        Assert.True(MixerSnapshotCoordinator.IsSnapshotStale(requestVersion, coordinator.LocalInteractionVersion));
        Assert.Null(statusText);
        Assert.Null(coordinator.CachedSnapshot);
    }

    [Fact]
    public void ApplySnapshot_StartedAfterLocalInteraction_IsApplied()
    {
        using var apiClient = new SonarApiClient();
        var statusUpdates = 0;
        var coordinator = new MixerSnapshotCoordinator(
            apiClient,
            new MixerControlRegistry(),
            _ => statusUpdates++);

        coordinator.MarkLocalInteraction();
        var requestVersion = coordinator.LocalInteractionVersion;
        coordinator.ApplySnapshot(CreateSnapshot(), requestVersion: requestVersion);

        Assert.False(MixerSnapshotCoordinator.IsSnapshotStale(requestVersion, coordinator.LocalInteractionVersion));
        Assert.Equal(1, statusUpdates);
    }

    [Fact]
    public void ApplyCachedSnapshot_StartedBeforeLocalInteraction_IsNotApplied()
    {
        using var apiClient = new SonarApiClient();
        var statusUpdates = 0;
        var coordinator = new MixerSnapshotCoordinator(
            apiClient,
            new MixerControlRegistry(),
            _ => statusUpdates++);

        coordinator.ApplySnapshot(CreateSnapshot());
        var updatesBeforeMark = statusUpdates;
        Assert.Equal(1, updatesBeforeMark);

        coordinator.MarkLocalInteraction();
        coordinator.ApplyCachedSnapshotIfAvailable();

        Assert.Equal(updatesBeforeMark, statusUpdates);
    }
}
