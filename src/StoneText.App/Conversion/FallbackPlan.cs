using System.Collections.Concurrent;
using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.Conversion;

/// <summary>
/// The per-run fallback state: which reserved offline voice each role may switch to, and which
/// roles have already switched. A role switches at most once, and only after both attempts on its
/// online voice failed, so every later chunk of that role is voiced by the reservation the frozen
/// checkpoint recorded. The switch is idempotent under concurrency, because the workers of one lane
/// may reach it at the same time.
/// </summary>
internal sealed class FallbackPlan
{
    private readonly IReadOnlyDictionary<string, VoiceReference> _reserved;
    private readonly ConcurrentDictionary<string, VoiceReference> _switched = new(StringComparer.Ordinal);

    public FallbackPlan(IReadOnlyDictionary<string, VoiceReference> reserved) => _reserved = reserved;

    /// <summary>The voice a role has already switched to, or null while it still speaks its assigned voice.</summary>
    public VoiceReference? Switched(string role) =>
        _switched.TryGetValue(role, out VoiceReference? voice) ? voice : null;

    /// <summary>The voice a role may switch to, or null when its assigned voice needs no fallback.</summary>
    public VoiceReference? Reserved(string role) =>
        _reserved.TryGetValue(role, out VoiceReference? reserved) ? reserved : null;

    /// <summary>
    /// Switches a role to its reserved voice and answers that voice. The first caller records the
    /// switch and every later caller reads the same one, so a role never switches twice and two
    /// workers can never pick different voices for it.
    /// </summary>
    public VoiceReference? SwitchTo(string role) =>
        _reserved.TryGetValue(role, out VoiceReference? reserved)
            ? _switched.GetOrAdd(role, reserved)
            : null;

    /// <summary>
    /// Whether a failure is one the role's fallback voice can cover. Only an online provider is
    /// retried or replaced, and only for a failure the service might not repeat: a rejected
    /// request, an unusable voice, and a local write failure are the same on any voice, and a
    /// conversion failure is a fact about the audio rather than a provider that went away.
    /// </summary>
    public static bool IsRetryable(TtsProviderDescription? provider, Exception failure) =>
        provider is { OnlineRequired: true }
        && failure is not ConversionFailedException
        && (failure is not TtsFailedException typed
            || typed.Category is not (TtsFailureCategory.InvalidRequest
                or TtsFailureCategory.VoiceUnusable
                or TtsFailureCategory.LocalOutput));
}
