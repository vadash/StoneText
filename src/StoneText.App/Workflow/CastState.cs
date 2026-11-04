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
/// Role identity across renames and preference edits is the kind plus the character id.
/// </summary>
public sealed record CastRole(
    CastRoleKind Kind,
    string? CharacterId,
    string DisplayName,
    int PassageCount,
    CastingPreference? Preference,
    PreferenceSource PreferenceSource = PreferenceSource.None)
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

/// <summary>The voice assignment held for one speaking role: provider-qualified identity plus provenance.</summary>
public sealed record CastAssignment(VoiceReference Voice, VoiceProvenance Provenance);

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
    /// Applies each static role's remembered voice to the kept manual assignments. A role that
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
            if (role.Kind == CastRoleKind.Character || assignments.ContainsKey(role.RoleKey))
                continue;
            RememberedVoice? choice = remembered.FirstOrDefault(candidate =>
                string.Equals(candidate.RoleKey, role.RoleKey, StringComparison.Ordinal));
            if (choice is null)
                continue;
            var voice = new VoiceReference(choice.Provider, choice.VoiceId);
            if (!catalog.Records.Any(record => record.Reference == voice))
                continue;
            if (VoiceAssignability.IsFallbackRole(role)
                && !VoiceAssignability.IsFallbackVoice(role.Kind, voice, catalog, providers))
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

/// <summary>
/// The one voice-assignability decision the cast shares: whether a voice may go to a role, and
/// the user-visible reason when it may not. The assignment guard refuses with this answer, and
/// the casting picker marks a row selectable by the same answer, so a row can never look
/// assignable and revert after the click. A catalog record's availability is not part of this
/// answer: it says whether the voice still exists, which the row shows as a display fact, while
/// this answer says who may hold the voice.
/// </summary>
internal static class VoiceAssignability
{
    /// <summary>The user-visible reason a role is no longer part of the cast, worded once.</summary>
    internal static string RoleGone(CastRole role) => $"Not a current cast role: {role.DisplayName}.";

    /// <summary>
    /// The role in this list with the given identity, or null when the list does not hold it.
    /// Role identity is the kind plus the character id, so this lookup is the one owner of
    /// matching a caller's role against a role list.
    /// </summary>
    internal static CastRole? CurrentRole(CastRole role, IReadOnlyList<CastRole> roles) =>
        roles.SingleOrDefault(candidate => candidate.RoleKey == role.RoleKey);

    /// <summary>
    /// The refusal for this voice and role, or null when the voice may be assigned, judged from
    /// one cast snapshot so the guard and the picker rule on the same facts. The checks run in
    /// this order: the role must be a current cast role, the voice's provider must be available,
    /// a voice a fallback row holds is reserved to that row, and a fallback row holds only its
    /// own gender's offline voice. The provider check keeps a recovered row the provider cannot
    /// run from looking assignable and reverting after the click; the assignment guard refuses
    /// that voice too, because both read this one answer. This is the one owner of the decision:
    /// the assignment guard throws the answer's reason, and the picker row's selectability is the
    /// answer's absence.
    /// </summary>
    internal static VoiceRefusal? Refusal(
        CastRole forRole,
        VoiceReference voice,
        CastSnapshot snapshot,
        TtsProviderRegistry providers)
    {
        if (snapshot.StateOf(forRole) is null)
            return new VoiceRefusal(RoleGone(forRole), ParameterName: null);
        if (providers.Description(voice.Provider) is { Available: false } description)
        {
            return new VoiceRefusal(
                description.AvailabilityReason
                    ?? $"The voice {voice.Provider}/{voice.VoiceId} cannot be used because its provider cannot run.",
                nameof(voice));
        }
        if (FallbackOwnerOf(snapshot.RoleStates, voice, forRole) is { } fallbackOwner)
        {
            return new VoiceRefusal(
                $"The voice {voice.Provider}/{voice.VoiceId} is reserved for the {fallbackOwner.DisplayName} role.",
                nameof(voice));
        }
        if (IsFallbackRole(forRole) && !IsFallbackVoice(forRole.Kind, voice, snapshot.Catalog, providers))
        {
            return new VoiceRefusal(
                $"The {forRole.DisplayName} role only holds a {GenderName(forRole.Kind)} fallback voice.",
                nameof(voice));
        }
        return null;
    }

    /// <summary>
    /// The one mark the picker shows for this voice and role: unavailable before reserved,
    /// reserved before out-of-scope, out-of-scope before held, and eligible otherwise. The role
    /// decision comes from <see cref="Refusal"/>, so a row can never be struck for one reason and
    /// selectable for another; a catalog record's own availability is added here as the display
    /// fact it is. The holder name is the role a taken voice reads in use against.
    /// </summary>
    internal static VoiceMark Mark(
        CastRole forRole,
        VoiceReference voice,
        CastSnapshot snapshot,
        TtsProviderRegistry providers)
    {
        VoiceRefusal? refusal = Refusal(forRole, voice, snapshot, providers);
        if (snapshot.StateOf(forRole) is null || providers.Description(voice.Provider) is { Available: false })
            return new VoiceMark(VoiceMarkKind.Unavailable, null, refusal?.Reason);
        VoiceCatalogRecord? record = snapshot.Catalog?.Records
            .FirstOrDefault(candidate => candidate.Reference == voice);
        if (record is not { Available: true })
        {
            return new VoiceMark(
                VoiceMarkKind.Unavailable,
                null,
                record?.ProblemReason ?? "The voice is no longer in the service catalog.");
        }
        if (FallbackOwnerOf(snapshot.RoleStates, voice, forRole) is { } fallbackOwner)
            return new VoiceMark(VoiceMarkKind.Reserved, fallbackOwner.DisplayName, refusal?.Reason);
        if (IsFallbackRole(forRole) && !IsFallbackVoice(forRole.Kind, voice, snapshot.Catalog, providers))
            return new VoiceMark(VoiceMarkKind.OutOfScope, null, refusal?.Reason);
        if (snapshot.HeldByOther(voice, forRole))
        {
            string? holder = snapshot.RoleStates.FirstOrDefault(state =>
                state.Role.RoleKey != forRole.RoleKey && state.Assignment?.Voice == voice)?.Role.DisplayName;
            return new VoiceMark(VoiceMarkKind.Held, holder, null);
        }
        return VoiceMark.Eligible;
    }

    /// <summary>
    /// The role-wide rule a fallback row states once above the columns, or empty for every other
    /// role. It is one line, never repeated on the rows it refuses.
    /// </summary>
    internal static string ScopeText(CastRole? role) => role?.Kind switch
    {
        CastRoleKind.FallbackFemale => "Only a female fallback voice can be picked.",
        CastRoleKind.FallbackMale => "Only a male fallback voice can be picked.",
        _ => "",
    };

    /// <summary>
    /// The fallback role other than the given one that holds the voice, or null when none does.
    /// A fallback voice is reserved for its row, so no ordinary role may take it.
    /// </summary>
    internal static CastRole? FallbackOwnerOf(
        IReadOnlyList<CastRoleState> roleStates,
        VoiceReference voice,
        CastRole forRole) =>
        roleStates.FirstOrDefault(state => state.Role.RoleKey != forRole.RoleKey
            && state.Assignment?.Voice == voice
            && IsFallbackRole(state.Role))?.Role;

    internal static bool IsFallbackRole(CastRole role) =>
        role.Kind is CastRoleKind.FallbackFemale or CastRoleKind.FallbackMale;

    /// <summary>
    /// The fallback row this one assignment needs, or null when this answer does not apply to it.
    /// Null comes back for no assignment, for a provider that does not declare that a cast using
    /// it requires fallback voices, and for a provider id the registry does not describe, because
    /// no requirement is known then. The answer is per assignment, so a fallback row's own
    /// assignment still answers; the callers exclude fallback rows with the role guard, because a
    /// reservation owns no chunks. A catalog record naming the voice male picks the male row. A
    /// female record, an unknown gender, a missing record, and a catalog not read yet all pick the
    /// female row, the default, so an ungendered voice still gets a reservation.
    /// </summary>
    internal static CastRoleKind? FallbackKindFor(
        CastAssignment? assignment,
        TtsCatalogResult? catalog,
        TtsProviderRegistry providers)
    {
        if (assignment is null
            || !ProviderPolicy.RequiresFallbackVoices(providers.Description(assignment.Voice.Provider)))
            return null;
        VoiceGender gender = catalog?.Records
            .FirstOrDefault(record => record.Reference == assignment.Voice)?.Gender ?? VoiceGender.Unknown;
        return gender == VoiceGender.Male ? CastRoleKind.FallbackMale : CastRoleKind.FallbackFemale;
    }

    private static string GenderName(CastRoleKind kind) =>
        kind == CastRoleKind.FallbackFemale ? "female" : "male";

    /// <summary>
    /// Whether a fallback role of this kind may hold the voice: a voice from a provider that
    /// declares its voices may serve as a fallback voice, whose catalog record names the same
    /// gender. A voice with no catalog record, a provider that does not declare fallback service,
    /// and a record whose gender is unknown all fail, because none of them can voice the chunks
    /// this row exists for.
    /// </summary>
    internal static bool IsFallbackVoice(
        CastRoleKind kind,
        VoiceReference voice,
        TtsCatalogResult? catalog,
        TtsProviderRegistry providers)
    {
        VoiceGender gender = kind == CastRoleKind.FallbackFemale ? VoiceGender.Female : VoiceGender.Male;
        if (catalog?.Records.FirstOrDefault(record => record.Reference == voice) is not { } record)
            return false;
        return record.Gender == gender
            && ProviderPolicy.MayServeAsFallback(providers.Description(voice.Provider));
    }
}
