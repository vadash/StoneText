using StoneText.App.Speech;

namespace StoneText.App.Conversion;

/// <summary>
/// One role's fallback transition, reported so the run can warn about the switch and note the
/// recovery. The assigned voice is the voice the role returns to when a probe succeeds.
/// </summary>
internal sealed record FallbackChange(
    string Role,
    VoiceReference Fallback,
    VoiceReference Assigned,
    bool Recovered);

/// <summary>
/// One chunk's fallback decision: the role's current fallback voice, or null while the role still
/// uses its assigned voice, and whether this chunk must probe the primary voice once.
/// </summary>
internal sealed record FallbackDecision(VoiceReference? Voice, bool Probe);

/// <summary>
/// The per-run fallback state: which reserved offline voice each role may switch to, which roles
/// are currently on fallback, and when a role may probe its assigned voice again. A role switches
/// only after its assigned voice exhausted its retries, and every later chunk of that role uses the
/// recorded reservation until a cooldown probe restores the assigned voice. The state is guarded
/// so concurrent workers of one role can never claim the same probe or pick different voices.
/// </summary>
internal sealed class FallbackPlan
{
    /// <summary>Fallback chunks after a switch or a failed probe before the next probe is due.</summary>
    public const int ProbeChunkCount = 20;

    /// <summary>Time on fallback after a switch or a failed probe before the next probe is due.</summary>
    public static readonly TimeSpan ProbeInterval = TimeSpan.FromMinutes(5);

    private sealed class RoleState
    {
        public required VoiceReference Voice { get; init; }
        public DateTimeOffset SwitchedAt { get; set; }
        public int Chunks { get; set; }
        public bool ProbeInFlight { get; set; }
    }

    private readonly IReadOnlyDictionary<string, VoiceReference> _reserved;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private readonly Dictionary<string, RoleState> _switched = new(StringComparer.Ordinal);

    public FallbackPlan(
        IReadOnlyDictionary<string, VoiceReference> reserved,
        Func<DateTimeOffset>? clock = null)
    {
        _reserved = reserved;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>The voice a role has already switched to, or null while it still speaks its assigned voice.</summary>
    public VoiceReference? Switched(string role)
    {
        lock (_gate)
            return _switched.TryGetValue(role, out RoleState? state) ? state.Voice : null;
    }

    /// <summary>The voice a role may switch to, or null when its assigned voice needs no fallback.</summary>
    public VoiceReference? Reserved(string role) =>
        _reserved.TryGetValue(role, out VoiceReference? reserved) ? reserved : null;

    /// <summary>
    /// Switches a role to its reserved voice and answers that voice. The first caller records the
    /// switch and every later caller reads the same one, so a role never switches twice and two
    /// workers can never pick different voices for it.
    /// </summary>
    public VoiceReference? SwitchTo(string role) => Switch(role).Voice;

    /// <summary>
    /// Switches a role to its reserved voice, answering the voice and whether this call made the
    /// switch. The switch starts the cooldown window with the switching chunk as its first
    /// fallback chunk.
    /// </summary>
    public (VoiceReference? Voice, bool Switched) Switch(string role)
    {
        if (!_reserved.TryGetValue(role, out VoiceReference? reserved))
            return (null, false);
        lock (_gate)
        {
            if (_switched.TryGetValue(role, out RoleState? existing))
                return (existing.Voice, false);
            _switched[role] = new RoleState
            {
                Voice = reserved,
                SwitchedAt = _clock(),
                Chunks = 1,
            };
            return (reserved, true);
        }
    }

    /// <summary>
    /// Decides the voice for one chunk of a role. A role that has not switched answers null and
    /// uses its assigned voice. A role on fallback answers its fallback voice; when the cooldown
    /// window reached its chunk or time limit and no other worker already claimed the probe, the
    /// decision also names this chunk as the one probe. A role whose probe is in flight keeps
    /// using fallback without claiming a second probe.
    /// </summary>
    public FallbackDecision Decide(string role)
    {
        lock (_gate)
        {
            if (!_switched.TryGetValue(role, out RoleState? state))
                return new FallbackDecision(null, Probe: false);
            bool due = state.Chunks >= ProbeChunkCount
                || _clock() - state.SwitchedAt >= ProbeInterval;
            if (due && !state.ProbeInFlight)
            {
                state.ProbeInFlight = true;
                return new FallbackDecision(state.Voice, Probe: true);
            }
            state.Chunks++;
            return new FallbackDecision(state.Voice, Probe: false);
        }
    }

    /// <summary>
    /// Counts a fallback chunk that a concurrent worker selected before this role's switch or
    /// cooldown reset completed, so the next probe still waits for the full window.
    /// </summary>
    public void RecordFallbackChunk(string role)
    {
        lock (_gate)
        {
            if (_switched.TryGetValue(role, out RoleState? state))
                state.Chunks++;
        }
    }

    /// <summary>
    /// Settles the one claimed probe. A success restores the assigned voice by removing the role's
    /// fallback state. A failure restarts the cooldown window from now, with the probe's own chunk
    /// as its first fallback chunk, so the next probe waits a full window.
    /// </summary>
    public void CompleteProbe(string role, bool succeeded)
    {
        lock (_gate)
        {
            if (!_switched.TryGetValue(role, out RoleState? state) || !state.ProbeInFlight)
                return;
            if (succeeded)
            {
                _switched.Remove(role);
                return;
            }
            state.SwitchedAt = _clock();
            state.Chunks = 1;
            state.ProbeInFlight = false;
        }
    }
}
