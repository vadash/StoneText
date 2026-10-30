using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>
/// The one owner of the three retry and fallback questions: whether a provider's failure may be
/// retried, whether its voices may serve as a fallback voice, and whether a cast using it
/// requires fallback voices. Cast state, cast readiness, and the conversion fallback path read
/// it. Each answer reads the provider's own declaration and nothing else; a provider the registry
/// does not describe declares nothing and answers no, and policy is never inferred from network
/// access.
/// </summary>
internal static class ProviderPolicy
{
    /// <summary>
    /// Whether this failure may be retried. The provider must declare retryable failures, and the
    /// failure must be one a retry could change: a rejected request, an unusable voice, and a
    /// local write failure are the same on any voice, and a conversion failure is a fact about the
    /// audio rather than a provider that went away.
    /// </summary>
    internal static bool FailureMayBeRetried(TtsProviderDescription? provider, Exception failure) =>
        provider?.Policy.FailureMayBeRetried == true
        && failure is not ConversionFailedException
        && (failure is not TtsFailedException typed
            || typed.Category is not (TtsFailureCategory.InvalidRequest
                or TtsFailureCategory.VoiceUnusable
                or TtsFailureCategory.LocalOutput));

    /// <summary>Whether this provider's voices may serve as a fallback voice.</summary>
    internal static bool MayServeAsFallback(TtsProviderDescription? provider) =>
        provider?.Policy.MayServeAsFallback == true;

    /// <summary>Whether a cast using this provider requires fallback voices.</summary>
    internal static bool RequiresFallbackVoices(TtsProviderDescription? provider) =>
        provider?.Policy.RequiresFallbackVoices == true;
}
