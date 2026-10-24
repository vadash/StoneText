using StoneText.App.Analysis;
using StoneText.App.Edge;

namespace StoneText.App.Workflow;

/// <summary>The kind of speaking role in the cast: the narrator, the unknown speaker, or a review character.</summary>
public enum CastRoleKind
{
    Narrator,
    UnknownSpeaker,
    Character,
}

/// <summary>
/// One speaking role of the book's cast. The narrator and the one unknown speaker are always
/// present and carry no casting preference; characters follow in the canonical review ranking
/// with their dialogue-passage count and current casting preference. Role identity across
/// renames and preference edits is the kind plus the character id.
/// </summary>
public sealed record CastRole(
    CastRoleKind Kind,
    string? CharacterId,
    string DisplayName,
    int PassageCount,
    CastingPreference? Preference)
{
    internal string RoleKey => Kind switch
    {
        CastRoleKind.Narrator => "narrator",
        CastRoleKind.UnknownSpeaker => "unknown-speaker",
        _ => CharacterId ?? throw new InvalidOperationException("A character role carries a character id."),
    };
}

/// <summary>How a voice assignment was produced: an explicit user choice, or a choice the
/// automatic casting pass made. Automatic choices never become user-settled and never reserve
/// the voice against later manual decisions.</summary>
public enum VoiceProvenance
{
    Manual,
    Automatic,
}

/// <summary>The accent filter automatic casting offers voices from: US, UK, and the remaining
/// unknown-accent bucket. Mirrors the casting screen's filter flags.</summary>
public sealed record AccentSelection(bool Us, bool Uk, bool Other);

/// <summary>Why one role could not receive an automatic voice assignment, with the remedies the
/// user can act on. The role carries the reason until it gains any assignment.</summary>
public sealed record AutoCastBlock(CastRole Role, VoiceReference? Voice, string Reason, IReadOnlyList<string> Remedies);

/// <summary>The outcome of one automatic casting pass: every candidate role's outcome in cast
/// order, split into filled assignments and visibly blocked roles.</summary>
public sealed record AutoCastResult(int FilledCount, int BlockedCount, IReadOnlyList<CastRole> Filled, IReadOnlyList<AutoCastBlock> Blocked);

/// <summary>The voice assignment held for one speaking role: provider-qualified identity plus provenance.</summary>
public sealed record CastAssignment(VoiceReference Voice, VoiceProvenance Provenance);

/// <summary>Why a speaking role does not currently hold a valid voice assignment.</summary>
public enum CastProblemKind
{
    Unassigned,
    VoiceUnavailable,
    AvailabilityUnverified,
    Conflict,
}

/// <summary>One deficient role in the readiness result: the role, the reason kind, and a user-visible reason.</summary>
public sealed record CastRoleProblem(CastRole Role, CastProblemKind Kind, string Reason);

/// <summary>
/// The readiness gate over the whole cast: complete only when every role holds an assignment
/// that is available in the current non-stale catalog and pairwise distinct. Problems name
/// exactly the deficient roles.
/// </summary>
public sealed record CastReadiness(bool Complete, IReadOnlyList<CastRoleProblem> Problems);

/// <summary>The outcome of one catalog refresh at the workflow seam.</summary>
public enum CatalogRefreshOutcome
{
    /// <summary>A fresh catalog was retrieved; it is the current one.</summary>
    Fresh,

    /// <summary>The refresh failed and the last success is kept, stale-marked.</summary>
    KeptStale,

    /// <summary>The refresh failed and no prior success exists to keep.</summary>
    Failed,
}

/// <summary>One catalog refresh outcome with the failure message when the refresh failed.</summary>
public sealed record CatalogRefreshResult(CatalogRefreshOutcome Outcome, string? FailureMessage);
