using SonarQuickMixer.Mixing;
using SonarQuickMixer.Sonar;

namespace SonarQuickMixer.Tests.Mixing;

public sealed class VolumeSendCoordinatorTests
{
    [Fact]
    public void ShouldApplyResponse_MatchingPending_ReturnsTrue()
    {
        Assert.True(VolumeSendCoordinator.ShouldApplyResponse(
            "game", SonarMixerPath.Monitoring, 0.5f,
            "game", SonarMixerPath.Monitoring, 0.5004f));
    }

    [Fact]
    public void ShouldApplyResponse_PendingChannelChanged_ReturnsFalse()
    {
        Assert.False(VolumeSendCoordinator.ShouldApplyResponse(
            "game", SonarMixerPath.Monitoring, 0.5f,
            "chat", SonarMixerPath.Monitoring, 0.5f));
    }

    [Fact]
    public void ShouldApplyResponse_PendingPathOrVolumeChanged_ReturnsFalse()
    {
        Assert.False(VolumeSendCoordinator.ShouldApplyResponse(
            "game", SonarMixerPath.Monitoring, 0.5f,
            "game", SonarMixerPath.Streaming, 0.5f));
        Assert.False(VolumeSendCoordinator.ShouldApplyResponse(
            "game", SonarMixerPath.Monitoring, 0.5f,
            "game", SonarMixerPath.Monitoring, 0.6f));
        Assert.False(VolumeSendCoordinator.ShouldApplyResponse(
            "game", SonarMixerPath.Monitoring, 0.5f,
            null, SonarMixerPath.Monitoring, 0.5f));
    }
}
