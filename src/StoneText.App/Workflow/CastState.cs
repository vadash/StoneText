using StoneText.App.Analysis;
using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>
/// The kind of speaking role in the cast: the narrator, one of the two reserved fallback roles,
/// the unknown speaker, or a review character. A fallback role holds the offline voice a failed
/// Edge request falls back to, so it is a reservation rather than a role that owns chunks.
/// </summary>
public enum CastRoleKind
{
    Narrator,
    UnknownSpeaker,
    Character,
    FallbackFemale,
    FallbackMale,
}

/// <summary>
/// One speaking role of the book's cast. The narrator, the two fallback roles, and the one
/// unknown speaker are always present and carry no casting preference; characters follow in the
/// canonical review ranking with their dialogue-passage count and current casting preference.
/// Role identity across renames and preference edits is the kind plus the character id.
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
        CastRoleKind.FallbackFemale => "fallback-female",
        CastRoleKind.FallbackMale => "fallback-male",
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
    Conflict,
}

/// <summary>One deficient role in the readiness result: the role, the reason kind, and a user-visible reason.</summary>
public sealed record CastRoleProblem(CastRole Role, CastProblemKind Kind, string Reason);

/// <summary>
/// The readiness gate over the whole cast: complete only when every role holds an assignment
/// that the catalog lists as available and that no other role holds. Problems name exactly the
/// deficient roles.
/// </summary>
public sealed record CastReadiness(bool Complete, IReadOnlyList<CastRoleProblem> Problems);

/// <summary>
/// One role's whole cast state as one read of the workflow saw it: the role, its assignment, its
/// user-visible problem (the automatic-casting note first, then the readiness problem), and the
/// reserved voice this role's chunks switch to when its own provider fails. The fallback is null
/// when the role is one of the fallback rows itself, and when its provider needs no network,
/// because the fallback exists only for the failure of a provider that talks to a service.
/// </summary>
internal sealed record CastRoleState(
    CastRole Role,
    CastAssignment? Assignment,
    string? Problem,
    VoiceReference? Fallback = null);

/// <summary>
/// One consistent read of the whole cast: the ordered roles, each role's assignment and problem,
/// the readiness gate with its problem list, the standing automatic-casting count, the voice
/// catalog the readiness was judged against, and the accent selection the last automatic pass
/// used. The casting screen consumes one of these instead of re-reading the workflow per row, so
/// it can never pair a role list with an assignment or a readiness answer from a different state
/// of the book — including a book that is being cleared on a conversion's background thread.
/// </summary>
internal sealed record CastSnapshot(
    IReadOnlyList<CastRole> Roles,
    IReadOnlyList<CastRoleState> RoleStates,
    CastReadiness Readiness,
    int PendingAutoCastCount,
    TtsCatalogResult? Catalog,
    AccentSelection Accents)
{
    /// <summary>The state of the role with this identity, or null when this snapshot does not have it.</summary>
    public CastRoleState? StateOf(CastRole role) =>
        RoleStates.FirstOrDefault(state => state.Role.RoleKey == role.RoleKey);

    /// <summary>
    /// Whether any role other than the given one holds the voice, whatever the provenance of
    /// that hold. An automatic hold counts because the assignment seam takes the voice from it
    /// too, by relocating its holder.
    /// </summary>
    public bool HeldByOther(VoiceReference voice, CastRole forRole) =>
        RoleStates.Any(state => state.Role.RoleKey != forRole.RoleKey
            && state.Assignment?.Voice == voice);

    /// <summary>
    /// The fallback role that holds the voice, or null when no fallback role other than the
    /// given one does. A fallback voice is reserved for its row, so it can never be assigned to
    /// an ordinary role.
    /// </summary>
    public CastRole? FallbackOwnerOf(VoiceReference voice, CastRole forRole) =>
        RoleStates.FirstOrDefault(state => state.Role.RoleKey != forRole.RoleKey
            && state.Assignment?.Voice == voice
            && state.Role.Kind is CastRoleKind.FallbackFemale or CastRoleKind.FallbackMale)?.Role;
}

/// <summary>
/// What one catalog read returned: the catalog the workflow now holds, and the failure message
/// when this read failed and the previous catalog was kept. It never reports freshness, because
/// nothing in the cast is judged by the catalog's age.
/// </summary>
public sealed record CatalogRead(TtsCatalogResult? Catalog, string? FailureMessage);
