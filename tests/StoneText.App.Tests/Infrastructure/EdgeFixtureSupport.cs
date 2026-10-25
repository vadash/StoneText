using StoneText.App.Edge;
using StoneText.App.Tests.Edge;
using StoneText.App.Workflow;

namespace StoneText.App.Tests.Infrastructure;

/// <summary>The Edge fixture-worker wiring the conversion and contract tests share: tight IPC
/// budgets around the canned fixture operations, and the distinct fixture-catalog voices a ready
/// cast uses.</summary>
internal static class EdgeFixtureSupport
{
    /// <summary>Canned fixture operations finish in about a second; tight budgets turn any wedged
    /// worker into a fast typed failure naming the worker's own stderr instead of a hang.</summary>
    public static EdgeProviderOptions Options(string mode) => EdgeCatalogTests.Options(mode) with
    {
        HandshakeTimeout = TimeSpan.FromSeconds(20),
        TotalTimeout = TimeSpan.FromSeconds(45),
    };

    public static string VoiceFor(CastRole role) => role.Kind switch
    {
        CastRoleKind.Narrator => "en-US-AriaNeural",
        CastRoleKind.UnknownSpeaker => "en-GB-RyanNeural",
        _ => "en-AU-NatashaNeural",
    };
}
