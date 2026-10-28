using System.Security.Cryptography;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Workspace;

namespace StoneText.App.Workflow;

/// <summary>Casting: preferences, manual assignment, automatic passes, and readiness.</summary>
public sealed partial class BookWorkflow
{
    /// <summary>
    /// The one read of the whole cast, taken with the book gate held: the ordered roles, each
    /// role's assignment and user-visible problem reason (the casting note first, then the
    /// readiness problem), the readiness gate with its problem list, the standing
    /// automatic-casting count, the catalog the readiness was judged against, and the accent
    /// selection the last automatic pass recorded. The casting screen consumes one of these
    /// instead of re-reading the workflow per row, so it can never pair a role list with an
    /// assignment or a readiness answer from a different state of the book. Completing a book
    /// clears the cast on the conversion's background thread, and this read is what makes that
    /// clear observable as one step. Each role state also carries the fallback the role would
    /// switch to, because the conversion freezes it from this same read and the screen shows it.
    /// </summary>
    private CastSnapshot ReadCastCore()
    {
        IReadOnlyList<CastRole> roles = CastRolesCore(_analysis);
        CastReadiness readiness = ReadinessCore(roles, _catalog);
        var reasonByRole = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (CastRoleProblem problem in readiness.Problems)
            reasonByRole[problem.Role.RoleKey] = problem.Reason;
        CastRoleState[] states = roles
            .Select(role =>
            {
                CastAssignment? assignment = AssignmentOrNull(role);
                return new CastRoleState(
                    role,
                    assignment,
                    _castingNotes.TryGetValue(role.RoleKey, out string? note)
                        ? note
                        : reasonByRole.TryGetValue(role.RoleKey, out string? reason) ? reason : null,
                    FallbackForCore(role, roles, assignment));
            })
            .ToArray();
        return new CastSnapshot(
            roles,
            states,
            readiness,
            PendingAutoCastCountCore(_analysis, roles),
            _catalog,
            _castingAccents);
    }

    /// <summary>
    /// Records the manual voice assignment for one role. A role that is not a current cast role is
    /// refused, and so is a voice the cast cannot offer: one a fallback role holds, and anything
    /// that is not a fallback role's own gender-matched offline voice when the role taking it is a
    /// fallback. A successful assignment takes the voice from a role that held it manually — that
    /// role becomes unassigned and reads as such, because the user picked the voice for this role
    /// and a saved choice never silently relocates. Automatic holders are different: exactly the
    /// affected automatic characters are relocated in the deterministic processing order by the
    /// same precedence against the state as it now stands, or they are marked visibly unassigned
    /// with a reason when no eligible voice exists. The user's new choice and every unaffected
    /// assignment never move.
    /// </summary>
    public void AssignVoice(CastRole role, VoiceReference voice)
    {
        RequireConversionUnlocked("Assigning a voice");
        lock (_bookGate)
        {
            IReadOnlyList<CastRole> roles = CastRolesCore(_analysis);
            RequireRole(role, roles);
            CastRole? holder = HolderOfCore(voice, roles);
            if (holder is { Kind: CastRoleKind.FallbackFemale or CastRoleKind.FallbackMale }
                && holder.RoleKey != role.RoleKey)
            {
                throw new ArgumentException(
                    $"The voice {voice.Provider}/{voice.VoiceId} is reserved as the {holder.DisplayName} fallback.",
                    nameof(voice));
            }
            if (IsFallbackRole(role) && !IsFallbackVoiceCore(role.Kind, voice))
            {
                throw new ArgumentException(
                    $"The {role.DisplayName} fallback only holds a Phonon {FallbackGenderName(role.Kind)} voice.",
                    nameof(voice));
            }

            // A manual holder loses the voice rather than being moved: taking a voice is a user
            // decision about this role, and relocating another user's choice would rewrite it. An
            // automatic holder is left in place on purpose, so the repair below still sees it and
            // can move it somewhere else; removing it here would strand it silently.
            bool manualHolder = holder is not null
                && holder.RoleKey != role.RoleKey
                && AssignmentOrNull(holder) is { Provenance: VoiceProvenance.Manual };
            if (manualHolder)
            {
                _assignments.Remove(holder!.RoleKey);
                _castingNotes.Remove(holder.RoleKey);
            }
            _assignments[role.RoleKey] = new CastAssignment(voice, VoiceProvenance.Manual);
            _castingNotes.Remove(role.RoleKey);
            RepairAutomaticHoldersOf(voice);
        }
    }

    /// <summary>
    /// Runs one automatic casting pass over every character role without a manual assignment,
    /// with the current voice catalog and the given accent selection. Existing automatic
    /// choices are re-evaluated and seed the precedence's preservation step, so identical
    /// inputs yield identical outputs and repeating the pass never reshuffles. Deterministic,
    /// never synthesizes, never starts a conversion. Throws when no analysis has run.
    /// </summary>
    public AutoCastResult AutoCast(AccentSelection accents)
    {
        RequireConversionUnlocked("Running automatic casting");
        lock (_bookGate)
        {
            AnalysisResult analysis = RequireAnalysisForCasting();
            _castingAccents = accents;
            Dictionary<string, VoiceReference> seeds = AutomaticChoices();
            AutomaticCasting.CastingPlan plan = AutomaticCasting.Plan(
                analysis, CandidateRolesCore(analysis), assignmentsSnapshot(), _catalog, accents, seeds);
            return Apply(plan);
        }
    }

    /// <summary>
    /// Explicitly re-runs automatic casting under the current filter and pool: every automatic
    /// assignment is cleared first and re-planned with the previous choices seeding the
    /// preservation step, so among equally good candidates the previous automatic choice wins.
    /// Manual assignments are never moved. Throws when no analysis has run.
    /// </summary>
    public AutoCastResult RecastAutomatic(AccentSelection accents)
    {
        RequireConversionUnlocked("Re-running automatic casting");
        lock (_bookGate)
        {
            AnalysisResult analysis = RequireAnalysisForCasting();
            _castingAccents = accents;
            Dictionary<string, VoiceReference> seeds = AutomaticChoices();
            foreach (string roleKey in seeds.Keys)
                _assignments.Remove(roleKey);
            AutomaticCasting.CastingPlan plan = AutomaticCasting.Plan(
                analysis, CandidateRolesCore(analysis), assignmentsSnapshot(), _catalog, accents, seeds);
            return Apply(plan);
        }
    }

    private AnalysisResult RequireAnalysisForCasting() =>
        _analysis
        ?? throw new ArgumentException("Nothing to cast: analysis has not run for this conversion.", "accents");

    private Dictionary<string, CastAssignment> assignmentsSnapshot() =>
        new(_assignments, StringComparer.Ordinal);

    private Dictionary<string, VoiceReference> AutomaticChoices() => _assignments
        .Where(pair => pair.Value.Provenance == VoiceProvenance.Automatic)
        .ToDictionary(pair => pair.Key, pair => pair.Value.Voice, StringComparer.Ordinal);

    private List<CastRole> CandidateRolesCore(AnalysisResult analysis)
    {
        var candidates = new List<CastRole>();
        foreach (CastRole role in CastRolesCore(analysis))
        {
            if (role.Kind != CastRoleKind.Character)
                continue;
            if (AssignmentOrNull(role) is { Provenance: VoiceProvenance.Manual })
                continue;
            candidates.Add(role);
        }
        return candidates;
    }

    /// <summary>Applies a plan: filled roles take their voice with automatic provenance (their
    /// note clears), blocked roles become visibly unassigned carrying the reason and remedies.
    /// Manual assignments are never touched — the plan's candidates exclude them.</summary>
    private AutoCastResult Apply(AutomaticCasting.CastingPlan plan)
    {
        foreach ((CastRole role, VoiceReference voice) in plan.Filled)
        {
            _assignments[role.RoleKey] = new CastAssignment(voice, VoiceProvenance.Automatic);
            _castingNotes.Remove(role.RoleKey);
        }
        foreach (AutoCastBlock block in plan.Blocked)
        {
            // A blocked role reads visibly unassigned: only a manual assignment survives a
            // pass, and blocked candidates never hold one.
            _assignments.Remove(block.Role.RoleKey);
            _castingNotes[block.Role.RoleKey] = Note(block.Reason, block.Remedies);
        }
        return new AutoCastResult(
            plan.Filled.Count,
            plan.Blocked.Count,
            plan.Filled.Select(entry => entry.Role).ToArray(),
            plan.Blocked.ToArray());
    }

    private static string Note(string reason, IReadOnlyList<string> remedies) =>
        reason + " " + string.Join(" ", remedies);

    /// <summary>
    /// Relocates every automatic holder of the voice a manual assignment just took, in the
    /// deterministic processing order, by the precedence against the current
    /// assignments with the taken voice reserved. A holder with no eligible voice becomes
    /// visibly unassigned with its reason and remedies. Unaffected roles are never touched.
    /// </summary>
    private void RepairAutomaticHoldersOf(VoiceReference takenVoice)
    {
        if (_analysis is not { } analysis)
            return;
        List<CastRole> affected = CandidateRolesCore(analysis)
            .Where(role => AssignmentOrNull(role) is { Provenance: VoiceProvenance.Automatic } assignment
                && assignment.Voice == takenVoice)
            .ToList();
        if (affected.Count == 0)
            return;

        Dictionary<string, VoiceReference> seeds = AutomaticChoices();
        Dictionary<string, CastAssignment> snapshot = assignmentsSnapshot();
        foreach (CastRole role in affected)
            snapshot.Remove(role.RoleKey);
        // The taken voice is now a manual reservation and leaves every pool on its own; the
        // stranded holders' held voice is gone, so nothing seeds their preservation step. The
        // accent selection of the last casting pass governs the repair pools, defaulting to
        // the screen's US + UK start before any pass ran.
        AutomaticCasting.CastingPlan plan = AutomaticCasting.Plan(
            analysis, affected, snapshot, _catalog, _castingAccents, seeds);
        Apply(plan);
    }

    /// <summary>
    /// Forces an assignment past the reservation guard so readiness's independent conflict
    /// re-check stays observable; production callers always go through AssignVoice.
    /// </summary>
    internal void ForceAssignment(CastRole role, VoiceReference voice)
    {
        RequireConversionUnlocked("Forcing an assignment");
        lock (_bookGate)
        {
            RequireRole(role);
            _assignments[role.RoleKey] = new CastAssignment(voice, VoiceProvenance.Manual);
        }
    }

    /// <summary>
    /// The readiness gate over an already-taken role list and catalog: complete only when every
    /// considered role holds an assignment the catalog lists as available and no two roles hold
    /// the same voice, with the fallback reservations demanded exactly when the cast can need
    /// them. A cast containing any role on a provider that needs the network demands both
    /// reserved offline voices, because an Edge failure in that cast has to fall back to one of
    /// them; a cast entirely on an offline provider demands none, because nothing in it can fail
    /// on the network, and the two fallback rows are then not considered at all. Problems name
    /// exactly the deficient roles, one each, in cast order; a conflict outranks an availability
    /// problem, because either way the role needs a new voice. The two fallback rows are left out
    /// of the duplicate check because both may share one reserved voice by design. The catalog's
    /// age is never consulted: a role whose voice the catalog still lists is ready whether that
    /// catalog arrived a minute or a month ago, and only a voice the catalog no longer carries
    /// blocks. Distinctness is re-checked here independently of the assignment guard, so a stored
    /// duplicate can never read as ready. Called with the book gate held, over the very role list
    /// the snapshot returns.
    /// </summary>
    private CastReadiness ReadinessCore(IReadOnlyList<CastRole> roles, TtsCatalogResult? catalog)
    {
        bool fallbackRequired = roles.Any(role => !IsFallbackRole(role)
            && AssignmentOrNull(role) is { } held
            && _providers.Description(held.Voice.Provider) is { OnlineRequired: true });
        var problemByRole = new Dictionary<string, CastRoleProblem>();
        var assigned = new List<(CastRole Role, VoiceReference Voice)>();
        foreach (CastRole role in roles)
        {
            bool fallbackRow = IsFallbackRole(role);
            if (fallbackRow && !fallbackRequired)
                continue;
            CastAssignment? assignment = AssignmentOrNull(role);
            if (assignment is null)
            {
                problemByRole[role.RoleKey] = new CastRoleProblem(
                    role, CastProblemKind.Unassigned,
                    fallbackRow
                        ? $"{role.DisplayName} has no fallback voice chosen yet."
                        : $"{role.DisplayName} has no voice chosen yet.");
            }
            else
            {
                assigned.Add((role, assignment.Voice));
            }
        }

        // Both fallback rows may hold one reserved voice by design, so they stay out of the
        // duplicate grouping; a voice they hold is still checked against the catalog below.
        foreach (IGrouping<VoiceReference, (CastRole Role, VoiceReference Voice)> duplicate
            in assigned
                .Where(entry => !IsFallbackRole(entry.Role))
                .GroupBy(entry => entry.Voice)
                .Where(group => group.Count() > 1))
        {
            foreach (CastRole role in duplicate.Select(entry => entry.Role))
            {
                string other = duplicate.First(entry => entry.Role.RoleKey != role.RoleKey).Role.DisplayName;
                problemByRole[role.RoleKey] = new CastRoleProblem(
                    role, CastProblemKind.Conflict,
                    $"{duplicate.Key.VoiceId} is also the reserved voice of {other}.");
            }
        }

        foreach ((CastRole role, VoiceReference voice) in assigned)
        {
            if (problemByRole.ContainsKey(role.RoleKey))
                continue;
            VoiceCatalogRecord? record = catalog?.Records
                .FirstOrDefault(candidate => candidate.Reference == voice);
            if (record is null)
            {
                problemByRole[role.RoleKey] = new CastRoleProblem(
                    role, CastProblemKind.VoiceUnavailable,
                    catalog is null
                        ? $"{voice.VoiceId} cannot be confirmed: no voice catalog has been read yet."
                        : $"{voice.VoiceId} is no longer in the service catalog.");
            }
            else if (!record.Available)
            {
                problemByRole[role.RoleKey] = new CastRoleProblem(
                    role, CastProblemKind.VoiceUnavailable,
                    record.ProblemReason ?? $"{voice.VoiceId} is not usable.");
            }
        }

        CastRoleProblem[] problems = roles
            .SelectMany(role => problemByRole.TryGetValue(role.RoleKey, out CastRoleProblem? problem)
                ? [problem]
                : Array.Empty<CastRoleProblem>())
            .ToArray();
        return new CastReadiness(problems.Length == 0, problems);
    }

    private List<CastRole> CastRolesCore(AnalysisResult? analysis)
    {
        var roles = new List<CastRole>
        {
            new(CastRoleKind.Narrator, null, "Narrator", 0, null),
            new(CastRoleKind.FallbackFemale, null, "Edge fallback female", 0, null),
            new(CastRoleKind.FallbackMale, null, "Edge fallback male", 0, null),
            new(CastRoleKind.UnknownSpeaker, null, "Unknown speaker", 0, null),
        };
        if (analysis is not null)
        {
            roles.AddRange(analysis.Characters.Select(character => new CastRole(
                CastRoleKind.Character, character.CharacterId, character.DisplayName,
                character.PassageCount, character.Preference)));
        }
        else
        {
            roles.AddRange(_restoredCharacters.Select(character => new CastRole(
                CastRoleKind.Character, character.CharacterId, character.DisplayName,
                character.PassageCount, character.Preference)));
        }
        return roles;
    }

    private int PendingAutoCastCountCore(AnalysisResult? analysis, IReadOnlyList<CastRole> roles) =>
        analysis is null
            ? 0
            : roles.Count(role => role.Kind == CastRoleKind.Character
                && AssignmentOrNull(role) is not { Provenance: VoiceProvenance.Manual });

    /// <summary>
    /// The role that currently holds the voice, or null when no role does. The assignment guard
    /// and the screen's struck-through rows read holding from the same cast snapshot, so no two
    /// parts of the cast can disagree about who owns a voice.
    /// </summary>
    private CastRole? HolderOfCore(VoiceReference voice, IReadOnlyList<CastRole> roles) =>
        roles.FirstOrDefault(role => AssignmentOrNull(role)?.Voice == voice);

    internal static bool IsFallbackRole(CastRole role) =>
        role.Kind is CastRoleKind.FallbackFemale or CastRoleKind.FallbackMale;

    private static string FallbackGenderName(CastRoleKind kind) =>
        kind == CastRoleKind.FallbackFemale ? "female" : "male";

    /// <summary>
    /// Whether this fallback role may hold the voice: an offline voice whose catalog record names
    /// the same gender. The offline provider is the one that needs no network — Phonon today — so
    /// the fallback works exactly when Edge cannot be reached. A voice with no catalog record, a
    /// network provider's voice, and a record whose gender is unknown all fail, because none of
    /// them can voice the chunks this row exists for.
    /// </summary>
    private bool IsFallbackVoiceCore(CastRoleKind kind, VoiceReference voice)
    {
        VoiceGender gender = kind == CastRoleKind.FallbackFemale ? VoiceGender.Female : VoiceGender.Male;
        if (_catalog?.Records.FirstOrDefault(record => record.Reference == voice) is not { } record)
            return false;
        return record.Gender == gender
            && _providers.Description(voice.Provider) is { OnlineRequired: false };
    }

    private CastAssignment? AssignmentOrNull(CastRole role) =>
        _assignments.TryGetValue(role.RoleKey, out CastAssignment? assignment) ? assignment : null;

    /// <summary>
    /// The reserved voice this role's chunks switch to when its own provider fails, or null when
    /// no fallback can apply. Only a role whose provider needs the network has one: an offline
    /// provider cannot fail on the network, so its roles never fall back. A fallback row has none
    /// either, because it is the reservation, not a role that owns chunks. The gender of the
    /// role's assigned voice picks the reservation, and a voice whose catalog record is unknown or
    /// absent takes the female one, so a role never ends up with a male fallback it cannot match.
    /// A reservation that is not chosen yet resolves to null here; the readiness gate, not this
    /// resolver, is what demands it.
    /// </summary>
    private VoiceReference? FallbackForCore(CastRole role, IReadOnlyList<CastRole> roles, CastAssignment? assignment)
    {
        if (IsFallbackRole(role) || assignment is null)
            return null;
        if (_providers.Description(assignment.Voice.Provider) is not { OnlineRequired: true })
            return null;
        VoiceGender gender = _catalog?.Records
            .FirstOrDefault(record => record.Reference == assignment.Voice)?.Gender ?? VoiceGender.Unknown;
        CastRoleKind reservation = gender == VoiceGender.Male
            ? CastRoleKind.FallbackMale
            : CastRoleKind.FallbackFemale;
        CastRole? row = roles.FirstOrDefault(candidate => candidate.Kind == reservation);
        return row is null ? null : AssignmentOrNull(row)?.Voice;
    }

    private CastRole RequireRole(CastRole role, IReadOnlyList<CastRole>? roles = null) =>
        (roles ?? CastRolesCore(_analysis)).SingleOrDefault(candidate => candidate.RoleKey == role.RoleKey)
        ?? throw new ArgumentException($"Not a current cast role: {role.DisplayName}.");

    private CharacterReview RequireCharacter(string characterId)
    {
        AnalysisResult analysis = _analysis
            ?? throw new ArgumentException("No review characters: analysis has not run for this conversion.", nameof(characterId));
        return analysis.Characters.SingleOrDefault(row => row.CharacterId == characterId)
            ?? throw new ArgumentException($"Not a current review character: {characterId}.");
    }

    private static string[] DistinctInOrder(IEnumerable<string> values)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return values.Where(value => seen.Add(value)).ToArray();
    }

    /// <summary>
    /// Everything one frozen conversion run needs: the checkpoint and identity it validates
    /// against, the retained work, and the already-committed state a resume starts from. The
    /// recovery phase and finalization state are the record's own, so a resume keeps a record that
    /// already reached finalization from moving backwards.
    /// </summary>
    private sealed record FrozenConversionRequest(
        ConversionSnapshot Snapshot,
        ConversionWorkTree Tree,
        string SnapshotSha256,
        SynthesisIdentity FrozenIdentity,
        IReadOnlyList<SynthesisChunk> Chunks,
        IReadOnlyList<CommittedChunk> SeededChunks,
        IReadOnlyList<RecoveryChunk> SeededEntries,
        IReadOnlyList<RecoveryPart> SeededParts,
        bool Synthesize,
        int EffectiveConcurrency,
        bool ConcurrencyCapped,
        CancellationTokenSource RunCancellation,
        IProgress<ConversionProgress>? Progress,
        string? RecoveryPhase,
        RecoveryFinalization? Finalization);
}
