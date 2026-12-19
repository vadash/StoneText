using System.Runtime.CompilerServices;
using StoneText.App.Analysis;
using StoneText.App.Persistence;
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
/// Role identity across renames and preference edits is the kind plus the character id. A
/// character's coarse age bucket travels with the role so automatic casting can prefer a
/// matching voice age, and an optional per-role speed factor (0.85..1.25, null or 1.0 for the
/// provider default) travels with it into the frozen conversion.
/// </summary>
public sealed record CastRole(
    CastRoleKind Kind,
    string? CharacterId,
    string DisplayName,
    int PassageCount,
    CastingPreference? Preference,
    PreferenceSource PreferenceSource = PreferenceSource.None,
    VoiceAge Age = VoiceAge.Unknown,
    double? Speed = null)
{
    internal string RoleKey => Kind switch
    {
        CastRoleKind.Narrator => "narrator",
        CastRoleKind.UnknownSpeaker => "unknown-speaker",
        CastRoleKind.FallbackFemale => "fallback-female",
        CastRoleKind.FallbackMale => "fallback-male",
        _ => CharacterId ?? throw new InvalidOperationException("A character role carries a character id."),
    };

    internal bool IsSystemRole => Kind == CastRoleKind.Character
        && (string.Equals(DisplayName, "System", StringComparison.OrdinalIgnoreCase)
            || string.Equals(CharacterId, "System", StringComparison.OrdinalIgnoreCase));
}

/// <summary>How a voice assignment was produced: an explicit user choice, or a choice a randomize
/// pass made. Automatic choices never become user-settled and never reserve the voice against
/// later manual decisions.</summary>
public enum VoiceProvenance
{
    Manual,
    Automatic,
}

/// <summary>The accent selection a randomize pass offers voices from: US, UK, and the remaining
/// unknown-accent bucket. Mirrors the casting screen's three flags.</summary>
public sealed record AccentSelection(bool Us, bool Uk, bool Other)
{
    /// <summary>Whether this selection allows a voice of this accent. An accent that is neither
    /// US nor UK, including an unknown accent, follows the other-accent flag.</summary>
    public bool Allows(VoiceAccent accent) => accent switch
    {
        VoiceAccent.Us => Us,
        VoiceAccent.Uk => Uk,
        _ => Other,
    };
}

/// <summary>Why one role could not receive an automatic voice assignment, with the remedies the
/// user can act on. The role carries the reason until it gains any assignment.</summary>
public sealed record AutoCastBlock(CastRole Role, VoiceReference? Voice, string Reason, IReadOnlyList<string> Remedies);

/// <summary>The outcome of one randomize pass: every candidate role's outcome in cast order, split
/// into filled assignments and visibly blocked roles.</summary>
public sealed record AutoCastResult(int FilledCount, int BlockedCount, IReadOnlyList<CastRole> Filled, IReadOnlyList<AutoCastBlock> Blocked);

/// <summary>
/// What the next Randomize press would apply: the character plan with the next round's ranking,
/// and whether applying it would change the cast. A press with no change opens no round
/// and writes nothing, so the offer's <see cref="Changes"/> is the press's own gate.
/// </summary>
public sealed record RandomizeOffer(AutoCastResult Plan, bool Changes);

/// <summary>The voice assignment held for one speaking role: provider-qualified identity plus
/// provenance, and the optional per-role speed factor (0.85..1.25; null or 1.0 is the provider
/// default and freezes and synthesizes exactly as no speed was set).</summary>
public sealed record CastAssignment(VoiceReference Voice, VoiceProvenance Provenance, double? Speed = null);

/// <summary>
/// The cast carry-over rule a successful analysis applies. The cast the previous analysis planned
/// belongs to the old character list, so every automatic choice is dropped; a manual choice is
/// kept while its role survives, because it names a person rather than a plan, and dropped when
/// the character it named is gone from the new analysis. The rule returns a new dictionary and
/// never mutates its argument, and only a successful analysis applies it, so a failed analysis
/// leaves the cast exactly as it was.
/// </summary>
internal static class CastReset
{
    internal static IReadOnlyDictionary<string, CastAssignment> AfterAnalysis(
        IReadOnlyDictionary<string, CastAssignment> assignments, IReadOnlyList<CastRole> roles)
    {
        var kept = new Dictionary<string, CastAssignment>(StringComparer.Ordinal);
        foreach (CastRole role in roles)
        {
            if (assignments.TryGetValue(role.RoleKey, out CastAssignment? assignment)
                && assignment.Provenance == VoiceProvenance.Manual)
                kept[role.RoleKey] = assignment;
        }
        return kept;
    }

    /// <summary>
    /// Applies each static role's remembered voice (and the System character's, under the
    /// "system" key) to the kept manual assignments. A role that
    /// already kept a manual choice is left alone; a remembered voice the catalog no longer carries
    /// leaves its role unassigned. A fallback row additionally obeys the manual-pick rule, so a
    /// remembered voice it could not be given by hand leaves it unassigned too. When another kept
    /// assignment holds the remembered voice, that assignment is removed first so the static role
    /// reclaims it. A missing catalog applies none. The returned dictionary is new; the argument is
    /// never mutated.
    /// </summary>
    internal static IReadOnlyDictionary<string, CastAssignment> ApplyRemembered(
        IReadOnlyDictionary<string, CastAssignment> kept,
        IReadOnlyList<CastRole> roles,
        IReadOnlyList<RememberedVoice> remembered,
        TtsCatalogResult? catalog,
        TtsProviderRegistry providers)
    {
        if (catalog is null || remembered.Count == 0)
            return kept;

        var assignments = new Dictionary<string, CastAssignment>(kept, StringComparer.Ordinal);
        foreach (CastRole role in roles)
        {
            bool isSystemCharacter = role.IsSystemRole;
            if ((role.Kind == CastRoleKind.Character && !isSystemCharacter) || assignments.ContainsKey(role.RoleKey))
                continue;
            RememberedVoice? choice = remembered.FirstOrDefault(candidate =>
                string.Equals(candidate.RoleKey, role.RoleKey, StringComparison.Ordinal)
                || (isSystemCharacter && string.Equals(candidate.RoleKey, "system", StringComparison.Ordinal)));
            if (choice is null)
                continue;
            var voice = new VoiceReference(choice.Provider, choice.VoiceId);
            if (VoiceFacts.RecordFor(catalog, voice) is null)
                continue;
            if (CastingEligibility.IsFallbackRole(role)
                && !CastingEligibility.IsFallbackVoice(role.Kind, voice, catalog, providers))
                continue;
            foreach (string holder in assignments
                .Where(pair => pair.Value.Voice == voice)
                .Select(pair => pair.Key)
                .ToArray())
            {
                assignments.Remove(holder);
            }
            assignments[role.RoleKey] = new CastAssignment(voice, VoiceProvenance.Manual);
        }
        return assignments;
    }
}

/// <summary>Why a speaking role does not currently hold a valid voice assignment.</summary>
public enum CastProblemKind
{
    Unassigned,
    VoiceUnavailable,
}

/// <summary>One deficient role in the readiness result: the role, the reason kind, and a user-visible reason.</summary>
public sealed record CastRoleProblem(CastRole Role, CastProblemKind Kind, string Reason);

/// <summary>
/// The readiness gate over the whole cast: complete only when every role holds an assignment
/// whose provider can run and that the catalog lists as available. A repeated voice is ready;
/// distinctness is never a requirement. Problems name exactly the deficient roles.
/// </summary>
public sealed record CastReadiness(bool Complete, IReadOnlyList<CastRoleProblem> Problems);

/// <summary>
/// One role's whole cast state as one read of the workflow saw it: the role, its assignment, its
/// user-visible problem (the randomize note first, then the readiness problem), and the
/// reserved voice this role's chunks switch to when its own provider fails. The fallback is null
/// when the role is one of the fallback rows itself, and when its provider does not declare that
/// a cast using it requires fallback voices.
/// </summary>
internal sealed record CastRoleState(
    CastRole Role,
    CastAssignment? Assignment,
    string? Problem,
    VoiceReference? Fallback = null);

/// <summary>
/// One consistent read of the whole cast: the ordered roles, each role's assignment and problem,
/// the readiness gate with its problem list, the recorded cast round, the voice catalog the
/// readiness was judged against, and the accent selection the last randomize pass used. The casting
/// screen consumes one of these instead of re-reading the workflow per row, so it can never pair a
/// role list with an assignment or a readiness answer from a different state of the book, including
/// a book that is being cleared on a conversion's background thread. The round starts at 0, meaning
/// no randomize pass has run; each press that changes the cast records the round it planned.
/// </summary>
internal sealed record CastSnapshot(
    IReadOnlyList<CastRole> Roles,
    IReadOnlyList<CastRoleState> RoleStates,
    CastReadiness Readiness,
    int Round,
    TtsCatalogResult? Catalog,
    AccentSelection Accents)
{
    private static readonly ConditionalWeakTable<CastSnapshot, Dictionary<string, CastRoleState>> RoleIndexes = new();

    /// <summary>
    /// The state of the role with this identity, or null when this snapshot does not have it. The
    /// role-key index is built once per snapshot, so a picker sync reads each row without scanning
    /// the role list again.
    /// </summary>
    public CastRoleState? StateOf(CastRole role)
    {
        Dictionary<string, CastRoleState> index = RoleIndexes.GetValue(
            this,
            static snapshot =>
            {
                var built = new Dictionary<string, CastRoleState>(StringComparer.Ordinal);
                foreach (CastRoleState state in snapshot.RoleStates)
                    built.TryAdd(state.Role.RoleKey, state);
                return built;
            });
        return index.TryGetValue(role.RoleKey, out CastRoleState? state) ? state : null;
    }

    /// <summary>
    /// Whether any role other than the given one holds the voice, whatever the provenance of
    /// that hold. An automatic hold counts because the assignment seam takes the voice from it
    /// too, by relocating its holder.
    /// </summary>
    public bool HeldByOther(VoiceReference voice, CastRole forRole) =>
        RoleStates.Any(state => state.Role.RoleKey != forRole.RoleKey
            && state.Assignment?.Voice == voice);
}

/// <summary>
/// What one catalog read returned: the catalog the workflow now holds and one user-visible line
/// per held provider that contributed nothing to this read. A line already names its provider:
/// an unavailable provider's line carries the reason it declared, and a provider whose read
/// failed carries the failure message. An empty list means every held provider's catalog
/// arrived. An empty catalog beside problems means nothing was read, because a provider that
/// cannot run contributes no records. It never reports freshness, because nothing in the cast is
/// judged by the catalog's age. <see cref="SucceededProviders"/> names the providers whose fresh
/// catalog landed in this read, and <see cref="ProviderRevisions"/> holds every held provider's
/// revision the workflow knows, a retained provider's revision included, so a caller can key
/// derived data (a preview recording) on the catalog it was produced from.
/// </summary>
public sealed record CatalogRead(
    TtsCatalogResult? Catalog,
    IReadOnlyList<string> ProviderProblems,
    IReadOnlyList<string> SucceededProviders,
    IReadOnlyDictionary<string, string> ProviderRevisions);

/// <summary>
/// A refused voice assignment: the user-visible reason and, when the refusal blames the voice
/// argument, the parameter name the guard's exception reports.
/// </summary>
internal sealed record VoiceRefusal(string Reason, string? ParameterName);

/// <summary>
/// The one state a picker row shows for the selected role: eligible, held by another role,
/// reserved for a fallback row, outside a fallback role's scope, or unusable because the catalog
/// no longer carries it. The mark is a display fact about a fixed row, never a reason to remove
/// the row, and it says nothing about the row's own preview.
/// </summary>
internal enum VoiceMarkKind
{
    Eligible,
    Held,
    Reserved,
    OutOfScope,
    Unavailable,
}

/// <summary>
/// One picker row's mark for the selected role: the kind, the holder a held or reserved voice
/// names, and the user-visible reason the mark carries. A strike means the voice cannot be
/// picked; the dimmed state means it is not this role's business.
/// </summary>
internal sealed record VoiceMark(VoiceMarkKind Kind, string? Holder, string? Reason)
{
    internal static VoiceMark Eligible { get; } = new(VoiceMarkKind.Eligible, null, null);

    internal bool IsStruck => Kind is VoiceMarkKind.Reserved or VoiceMarkKind.Unavailable;

    internal bool IsDimmed => Kind == VoiceMarkKind.OutOfScope;

    internal string Text => Kind switch
    {
        VoiceMarkKind.Held => Holder is { Length: > 0 } holder ? $"in use · {holder}" : "in use",
        VoiceMarkKind.Reserved => "in use",
        _ => "",
    };
}

