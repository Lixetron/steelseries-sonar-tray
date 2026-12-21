using SonarQuickMixer.Sonar;

namespace SonarQuickMixer.Midi;

/// <summary>
/// Shared helpers for absolute-fader conflict checks during MIDI Learn / mapping.
/// </summary>
public static class MidiConflictValidator
{
    public static bool RequiresConflictConfirmation(
        MidiMappingStore store,
        MidiBinding candidate,
        out IReadOnlyList<MidiBinding> conflicts)
    {
        conflicts = [];
        if (!ParticipatesInConflict(candidate))
        {
            return false;
        }

        conflicts = store.FindConflictingAbsoluteFaders(
            candidate.ChannelId,
            candidate.Path,
            candidate.BindingKey);

        return conflicts.Count > 0;
    }

    /// <summary>Checks conflicts against an in-memory binding list (e.g. a projected save batch).</summary>
    public static bool RequiresConflictConfirmation(
        IReadOnlyList<MidiBinding> bindings,
        MidiBinding candidate,
        out IReadOnlyList<MidiBinding> conflicts)
    {
        conflicts = [];
        if (!ParticipatesInConflict(candidate))
        {
            return false;
        }

        var normalized = SonarChannels.NormalizeChannel(candidate.ChannelId);
        conflicts = bindings
            .Where(b =>
                b.HasSonarChannel
                && b.Mode == MidiValueMode.Absolute
                && !b.IsMotorized
                && b.Action == MidiBindingAction.Volume
                && !b.IsNote
                && b.Path == candidate.Path
                && string.Equals(
                    SonarChannels.NormalizeChannel(b.ChannelId),
                    normalized,
                    StringComparison.OrdinalIgnoreCase)
                && !string.Equals(b.BindingKey, candidate.BindingKey, StringComparison.OrdinalIgnoreCase))
            .ToList();

        return conflicts.Count > 0;
    }

    private static bool ParticipatesInConflict(MidiBinding candidate) =>
        candidate.HasSonarChannel
        && candidate.Mode == MidiValueMode.Absolute
        && !candidate.IsMotorized
        && !candidate.IsNote
        && candidate.Action == MidiBindingAction.Volume;
}
