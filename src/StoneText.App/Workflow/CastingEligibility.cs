using StoneText.App.Analysis;
using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>
/// The choices one casting action runs under, built by the casting screen and reused for that
/// pass's randomize, preview, and manual assignment. The workflow adds its own pass facts (the
/// round, the reserved voices, the carried hints) when it builds a <see cref="CastingPass"/>.
/// Accents and exclusions are volatile screen state; bans are the document's, never persisted by
/// a pass.
/// </summary>
public sealed record CastingChoices(AccentSelection Accents)
{
    private static readonly IReadOnlySet<VoiceReference> NoBanned = new HashSet<VoiceReference>();

    /// <summary>The voices the document bans from automatic casting; empty when none.</summary>
    public IReadOnlySet<VoiceReference> Banned { get; init; } = NoBanned;

    /// <summary>The providers this pass excludes; null means none.</summary>
    public IReadOnlySet<string>? ExcludedProviders { get; init; }

    /// <summary>Choices for an action that reads no accent bucket, such as a manual assignment.</summary>
    internal static CastingChoices None { get; } = new(new AccentSelection(Us: false, Uk: false, Other: false));
}

/// <summary>
/// The choices one automatic casting pass or one picker offer reads: the accent selection, the
/// banned voices, the excluded providers, the cast round, the carried hints, and the reserved
/// voices in force. Catalog, analysis, assignments, and providers stay per-call facts, because
/// they are what the pass reads, not what the user chose. The round and the carried hints matter
/// only to a plan's ranking; the pools depend on the other four inputs alone. The reserved set is
/// the caller's answer to "reserved for what": a plan reserves every static-role voice, while the
/// picker reserves only the fallback rows' voices so a narrator-held voice stays
/// hand-assignable.
/// </summary>
internal sealed record CastingPass(
    AccentSelection Accents,
    IReadOnlySet<VoiceReference> Banned,
    IReadOnlySet<string>? ExcludedProviders,
    int Round,
    IReadOnlyDictionary<string, VoiceReference> CarriedHints,
    IReadOnlySet<VoiceReference> Reserved);

/// <summary>
/// The one place that answers what the cast may do with a voice. The automatic axis is the
/// eligible-voice pool under the accent selection, the casting preference, the multilingual mark,
/// the banned voices, the reserved voices, and the excluded providers in force. The manual axis
/// is assignability: whether one role may be given one voice, with the user-visible reason when it
/// may not, so the assignment guard and the picker rows rule from one answer. Manual assignment is
/// never eligibility: provider availability and another role's current holder never narrow a
/// pool, and a banned, multilingual, or excluded-provider voice stays hand-assignable. Exclusion
/// is volatile because it lives only in the pass input, so a picker that wants those voices listed
/// builds its pass without exclusions, while a plan that excludes a provider never sees its
/// voices. Pools depend on the stream of records the catalog carries, never on how it was read.
/// </summary>
internal static class CastingEligibility
{
    /// <summary>
    /// One voice's whole manual-assignability answer for one role, judged from one facts pass: the
    /// refusal the assignment guard throws and the mark the picker row shows. Both derive from the
    /// same ordered checks, so a row can never look assignable and revert after the click.
    /// </summary>
    internal sealed record VoiceVerdict(VoiceRefusal? Refusal, VoiceMark Mark);

    /// <summary>
    /// The eligible pools for the preferences asked about, one pool per preference. A null
    /// catalog answers no pools, because there are no voices to judge. Each preference scans the
    /// catalog once; every caller that asks for the same preference in the same pass shares that
    /// list, and nothing here mutates it.
    /// </summary>
    internal static IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> Pools(
        TtsCatalogResult? catalog,
        IReadOnlyCollection<CastingPreference> preferences,
        CastingPass pass) => PoolsForAge(catalog, preferences, pass, VoiceAge.Unknown);

    /// <summary>
    /// The eligible pools for one role age bucket. The one hard age rule lives here: a child
    /// voice never enters a non-child role's pool, so no automatic phase can place one there,
    /// while a child role's pool keeps every age and casting ranks the matching bucket first.
    /// Manual assignment never reads a pool, so it stays unaffected.
    /// </summary>
    internal static IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> PoolsForAge(
        TtsCatalogResult? catalog,
        IReadOnlyCollection<CastingPreference> preferences,
        CastingPass pass,
        VoiceAge roleAge)
    {
        if (catalog is null)
            return new Dictionary<CastingPreference, IReadOnlyList<VoiceReference>>();
        HashSet<string> excludedProviders = ExcludedProviderSet(pass.ExcludedProviders);
        var pools = new Dictionary<CastingPreference, IReadOnlyList<VoiceReference>>();
        foreach (CastingPreference preference in preferences.Distinct())
        {
            pools[preference] = EligibleVoices(
                catalog, preference, pass.Accents, pass.Banned, pass.Reserved, excludedProviders, roleAge);
        }
        return pools;
    }

    /// <summary>
    /// How strongly a voice age suits a role age, lowest first: the matching bucket first, then
    /// the graceful widenings (young with adult, adult with young), then unknown, then the
    /// remaining buckets. A child role ranks child voices first and falls back through unknown
    /// before the adult buckets. The child-voice exclusion for non-child roles is a pool rule,
    /// not a tier, so the child tier here only ever ranks inside a child role's pool.
    /// </summary>
    internal static int AgeTier(VoiceAge roleAge, VoiceAge voiceAge) => (roleAge, voiceAge) switch
    {
        (VoiceAge.Child, VoiceAge.Child) => 0,
        (VoiceAge.Child, VoiceAge.Unknown) => 1,
        (VoiceAge.Child, VoiceAge.Young) => 2,
        (VoiceAge.Child, VoiceAge.Adult) => 3,
        (VoiceAge.Child, VoiceAge.Elderly) => 4,
        (VoiceAge.Young, VoiceAge.Young) => 0,
        (VoiceAge.Young, VoiceAge.Adult) => 1,
        (VoiceAge.Young, VoiceAge.Unknown) => 2,
        (VoiceAge.Young, VoiceAge.Elderly) => 3,
        (VoiceAge.Adult, VoiceAge.Adult) => 0,
        (VoiceAge.Adult, VoiceAge.Young) => 1,
        (VoiceAge.Adult, VoiceAge.Unknown) => 2,
        (VoiceAge.Adult, VoiceAge.Elderly) => 3,
        (VoiceAge.Elderly, VoiceAge.Elderly) => 0,
        (VoiceAge.Elderly, VoiceAge.Adult) => 1,
        (VoiceAge.Elderly, VoiceAge.Unknown) => 2,
        (VoiceAge.Elderly, VoiceAge.Young) => 3,
        (VoiceAge.Unknown, VoiceAge.Unknown) => 0,
        (VoiceAge.Unknown, VoiceAge.Young) => 1,
        (VoiceAge.Unknown, VoiceAge.Adult) => 2,
        (VoiceAge.Unknown, VoiceAge.Elderly) => 3,
        _ => 4,
    };

    /// <summary>
    /// Whether a catalog voice serves the casting preference. A metadata-unknown gender serves
    /// only an unrestricted role; the module owns this rule so the plan pool and the carry-over
    /// drop reason never restate it.
    /// </summary>
    internal static bool GenderMatches(VoiceGender gender, CastingPreference preference) => preference switch
    {
        CastingPreference.Male => gender == VoiceGender.Male,
        CastingPreference.Female => gender == VoiceGender.Female,
        _ => true,
    };

    /// <summary>
    /// The one accent decision for a catalog record: a built-in voice obeys the selection, while
    /// a custom voice always passes it, because the accent buckets exist to filter the built-in
    /// catalogs and a custom voice's own JSON accent is never screen state. Every accent read:
    /// pool membership, the drop reason, and the picker's display filter goes through here.
    /// </summary>
    internal static bool AccentAllows(AccentSelection accents, VoiceCatalogRecord record) =>
        !record.BuiltIn || accents.Allows(record.Accent);

    /// <summary>
    /// Why this catalog voice does not enter the eligible pool for a role with this casting
    /// preference, or null when it does. The module owns the record-level eligibility rules, so
    /// the carry-over drop reason reads this answer instead of restating the multilingual, ban,
    /// accent, and gender checks. The order is the drop reason's own: a multilingual voice reads
    /// as multilingual before it reads as banned.
    /// </summary>
    internal static string? IneligibleVoiceReason(
        VoiceCatalogRecord record,
        CastingPreference preference,
        AccentSelection accents,
        IReadOnlySet<VoiceReference> banned,
        VoiceAge roleAge = VoiceAge.Unknown)
    {
        if (record.Multilingual)
            return $"{record.Reference.VoiceId} is multilingual.";
        if (banned.Contains(record.Reference))
            return $"{record.Reference.VoiceId} is banned for this book.";
        if (!AccentAllows(accents, record))
            return $"{record.Reference.VoiceId} is outside the accent selection.";
        if (!GenderMatches(record.Gender, preference))
            return $"{record.Reference.VoiceId} does not match the {preference} casting preference.";
        if (roleAge != VoiceAge.Child && record.Age == VoiceAge.Child)
            return $"{record.Reference.VoiceId} is a child voice.";
        return null;
    }

    /// <summary>
    /// The provider ids automatic casting skips, matched without regard to case because screen
    /// labels and provider ids do not share casing. Null or empty means no provider is skipped,
    /// which is the plan the picker reads.
    /// </summary>
    private static HashSet<string> ExcludedProviderSet(IReadOnlySet<string>? excludedProviders) =>
        excludedProviders is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(excludedProviders, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// One shared eligible pool: the accent selection narrowed by the casting preference, minus
    /// the multilingual, banned, reserved, and excluded-provider voices. A voice a character holds
    /// stays eligible, because a character may repeat an already-used voice once the unused ones
    /// are exhausted.
    /// </summary>
    private static List<VoiceReference> EligibleVoices(
        TtsCatalogResult catalog,
        CastingPreference preference,
        AccentSelection accents,
        IReadOnlySet<VoiceReference> banned,
        IReadOnlySet<VoiceReference> reserved,
        HashSet<string> excludedProviders,
        VoiceAge roleAge)
    {
        return catalog.Records
            .Where(record => AccentAllows(accents, record))
            .Where(record => GenderMatches(record.Gender, preference))
            .Where(record => !record.Multilingual)
            .Where(record => !banned.Contains(record.Reference))
            .Where(record => !reserved.Contains(record.Reference))
            .Where(record => !excludedProviders.Contains(record.Reference.Provider))
            .Where(record => roleAge == VoiceAge.Child || record.Age != VoiceAge.Child)
            .Select(record => record.Reference)
            .Distinct()
            .ToList();
    }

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
    /// One voice's assignability for one role, judged from one cast snapshot so the guard and the
    /// picker rule on the same facts. The checks run in this order: the role must be a current cast
    /// role, the voice's provider must be available, a voice a fallback row holds is reserved to
    /// that row, and a fallback row holds only its own gender's offline voice. The provider check
    /// keeps a recovered row the provider cannot run from looking assignable and reverting after
    /// the click; the assignment guard refuses that voice too, because both read this one answer.
    /// The mark adds the catalog's own record availability as the display fact it is, and names
    /// the holder of a voice another role took.
    /// </summary>
    internal static VoiceVerdict Assess(
        CastRole forRole,
        VoiceReference voice,
        CastSnapshot snapshot,
        TtsProviderRegistry providers) =>
        Assess(forRole, voice, snapshot, providers, CastVoiceLookup.For(snapshot.RoleStates));

    /// <summary>
    /// The same verdict with the snapshot's holder lookup already built, so a picker rebuild or
    /// sync judges every row without walking the role list again.
    /// </summary>
    internal static VoiceVerdict Assess(
        CastRole forRole,
        VoiceReference voice,
        CastSnapshot snapshot,
        TtsProviderRegistry providers,
        CastVoiceLookup lookup)
    {
        VoiceFacts.VoiceFact facts = VoiceFacts.For(voice, snapshot.Catalog, providers);
        CastRole? fallbackOwner = lookup.FallbackOwnerOf(voice, forRole);
        bool roleGone = snapshot.StateOf(forRole) is null;
        bool outOfScope = IsFallbackRole(forRole) && !ServesFallback(forRole.Kind, facts);
        VoiceRefusal? refusal = roleGone
            ? new VoiceRefusal(RoleGone(forRole), ParameterName: null)
            : !facts.ProviderAvailable
                ? new VoiceRefusal(
                    facts.AvailabilityReason
                        ?? $"The voice {voice.Provider}/{voice.VoiceId} cannot be used because its provider cannot run.",
                    nameof(voice))
                : fallbackOwner is not null
                    ? new VoiceRefusal(
                        $"The voice {voice.Provider}/{voice.VoiceId} is reserved for the {fallbackOwner.DisplayName} role.",
                        nameof(voice))
                    : outOfScope
                        ? new VoiceRefusal(
                            $"The {forRole.DisplayName} role only holds a {GenderName(forRole.Kind)} fallback voice.",
                            nameof(voice))
                        : null;
        VoiceMark mark;
        if (roleGone || !facts.ProviderAvailable)
        {
            mark = new VoiceMark(VoiceMarkKind.Unavailable, null, refusal?.Reason);
        }
        else if (facts.Record is not { Available: true })
        {
            mark = new VoiceMark(
                VoiceMarkKind.Unavailable,
                null,
                facts.Record?.ProblemReason ?? "The voice is no longer in the service catalog.");
        }
        else if (fallbackOwner is not null)
        {
            mark = new VoiceMark(VoiceMarkKind.Reserved, fallbackOwner.DisplayName, refusal?.Reason);
        }
        else if (outOfScope)
        {
            mark = new VoiceMark(VoiceMarkKind.OutOfScope, null, refusal?.Reason);
        }
        else if (lookup.HolderOf(voice, forRole) is { } holder)
        {
            mark = new VoiceMark(VoiceMarkKind.Held, holder.DisplayName, null);
        }
        else
        {
            mark = VoiceMark.Eligible;
        }
        return new VoiceVerdict(refusal, mark);
    }

    /// <summary>
    /// The refusal for this voice and role, or null when the voice may be assigned. Callers that
    /// only need the guard's answer read this; the picker reads <see cref="Assess"/> once so one
    /// row sync never joins the voice facts twice.
    /// </summary>
    internal static VoiceRefusal? Refusal(
        CastRole forRole,
        VoiceReference voice,
        CastSnapshot snapshot,
        TtsProviderRegistry providers) => Assess(forRole, voice, snapshot, providers).Refusal;

    /// <summary>
    /// The one mark the picker shows for this voice and role: unavailable before reserved,
    /// reserved before out-of-scope, out-of-scope before held, and eligible otherwise. The role
    /// decision comes from <see cref="Assess"/>, so a row can never be struck for one reason and
    /// selectable for another.
    /// </summary>
    internal static VoiceMark Mark(
        CastRole forRole,
        VoiceReference voice,
        CastSnapshot snapshot,
        TtsProviderRegistry providers) => Assess(forRole, voice, snapshot, providers).Mark;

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
        if (assignment is null)
            return null;
        VoiceFacts.VoiceFact facts = VoiceFacts.For(assignment.Voice, catalog, providers);
        if (!facts.RequiresFallbackVoices)
            return null;
        VoiceGender gender = facts.Record?.Gender ?? VoiceGender.Unknown;
        return gender == VoiceGender.Male ? CastRoleKind.FallbackMale : CastRoleKind.FallbackFemale;
    }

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
        TtsProviderRegistry providers) =>
        ServesFallback(kind, VoiceFacts.For(voice, catalog, providers));

    private static bool ServesFallback(CastRoleKind kind, VoiceFacts.VoiceFact facts)
    {
        VoiceGender gender = kind == CastRoleKind.FallbackFemale ? VoiceGender.Female : VoiceGender.Male;
        return facts.Record is { } record && record.Gender == gender && facts.MayServeAsFallback;
    }

    /// <summary>
    /// The ordered holder lookup for one cast snapshot: the first role in snapshot order that
    /// holds a voice, and the first fallback role that does. A picker rebuild or sync builds it
    /// once and judges every row without scanning the role list again.
    /// </summary>
    internal sealed class CastVoiceLookup
    {
        private readonly Dictionary<VoiceReference, List<CastRole>> _holders;
        private readonly Dictionary<VoiceReference, List<CastRole>> _fallbackHolders;

        private CastVoiceLookup(
            Dictionary<VoiceReference, List<CastRole>> holders,
            Dictionary<VoiceReference, List<CastRole>> fallbackHolders)
        {
            _holders = holders;
            _fallbackHolders = fallbackHolders;
        }

        internal static CastVoiceLookup For(IReadOnlyList<CastRoleState> roleStates)
        {
            var holders = new Dictionary<VoiceReference, List<CastRole>>();
            var fallbackHolders = new Dictionary<VoiceReference, List<CastRole>>();
            foreach (CastRoleState state in roleStates)
            {
                if (state.Assignment is not { } assignment)
                    continue;
                Add(holders, assignment.Voice, state.Role);
                if (IsFallbackRole(state.Role))
                    Add(fallbackHolders, assignment.Voice, state.Role);
            }
            return new CastVoiceLookup(holders, fallbackHolders);
        }

        /// <summary>
        /// The role other than the given one that holds the voice, or null when none does. Any
        /// holder counts because the assignment seam takes the voice from an automatic holder too,
        /// by relocating it.
        /// </summary>
        internal CastRole? HolderOf(VoiceReference voice, CastRole forRole) =>
            FirstOtherThan(_holders, voice, forRole);

        /// <summary>
        /// The fallback role other than the given one that holds the voice, or null when none does.
        /// A fallback voice is reserved for its row, so no ordinary role may take it.
        /// </summary>
        internal CastRole? FallbackOwnerOf(VoiceReference voice, CastRole forRole) =>
            FirstOtherThan(_fallbackHolders, voice, forRole);

        private static CastRole? FirstOtherThan(
            Dictionary<VoiceReference, List<CastRole>> index,
            VoiceReference voice,
            CastRole forRole)
        {
            if (!index.TryGetValue(voice, out List<CastRole>? roles))
                return null;
            foreach (CastRole role in roles)
            {
                if (role.RoleKey != forRole.RoleKey)
                    return role;
            }
            return null;
        }

        private static void Add(
            Dictionary<VoiceReference, List<CastRole>> index,
            VoiceReference voice,
            CastRole role)
        {
            if (!index.TryGetValue(voice, out List<CastRole>? roles))
                index[voice] = [role];
            else
                roles.Add(role);
        }
    }

    private static string GenderName(CastRoleKind kind) =>
        kind == CastRoleKind.FallbackFemale ? "female" : "male";
}
