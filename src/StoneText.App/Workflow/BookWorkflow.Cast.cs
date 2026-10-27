using System.Security.Cryptography;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Persistence;
using StoneText.App.Workspace;

namespace StoneText.App.Workflow;

/// <summary>Casting: preferences, manual assignment, automatic passes, and readiness.</summary>
public sealed partial class BookWorkflow
{
    /// <summary>
    /// The accent selection of the last automatic casting pass, which also governs the pools a
    /// later manual-takeover repair relocates from. Starts at the casting screen's US + UK filter.
    /// </summary>
    public AccentSelection CastingAccents { get; private set; } = new(Us: true, Uk: true, Other: false);

    /// <summary>Records the current accent selection; the conversion checkpoint freezes it.</summary>
    public void SetCastingAccents(AccentSelection accents)
    {
        RequireConversionUnlocked("Changing the accent selection");
        CastingAccents = accents;
    }

    /// <summary>
    /// The ordered cast roles: the narrator, the one unknown speaker, then the ranked characters
    /// of the live analysis with their dialogue-passage counts and current casting preference.
    /// </summary>
    public IReadOnlyList<CastRole> CastRoles
    {
        get
        {
            lock (_castGate)
                return CastRolesCore(CurrentAnalysis);
        }
    }

    /// <summary>
    /// One consistent read of the whole cast state: the ordered roles, each role's assignment and
    /// user-visible problem reason (the casting note first, then the readiness problem), the
    /// readiness gate with its problem list, and the standing automatic-casting count — all taken
    /// from one lock-protected read. Completing a book clears the cast on the conversion's
    /// background thread, so a screen that re-read the workflow per row could pair a role list
    /// with an assignment or readiness answer from a half-cleared book (a role that no longer
    /// exists). One snapshot can never disagree with itself, and its roles are the only roles it
    /// will ever be asked about.
    /// </summary>
    internal CastSnapshot ReadCastSnapshot()
    {
        lock (_castGate)
        {
            AnalysisResult? analysis = CurrentAnalysis;
            IReadOnlyList<CastRole> roles = CastRolesCore(analysis);
            CastReadiness readiness = ReadinessCore(roles, CurrentCatalog);
            var reasonByRole = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (CastRoleProblem problem in readiness.Problems)
                reasonByRole[problem.Role.RoleKey] = problem.Reason;
            CastRoleState[] states = roles
                .Select(role => new CastRoleState(
                    role,
                    AssignmentOrNull(role),
                    _castingNotes.TryGetValue(role.RoleKey, out string? note)
                        ? note
                        : reasonByRole.TryGetValue(role.RoleKey, out string? reason) ? reason : null))
                .ToArray();
            return new CastSnapshot(
                roles,
                states,
                readiness,
                PendingAutoCastCountCore(analysis, roles),
                CurrentCatalog);
        }
    }

    /// <summary>The manual voice assignment held for the role, or null when the role is still empty.</summary>
    public CastAssignment? Assignment(CastRole role)
    {
        lock (_castGate)
        {
            RequireRole(role);
            return AssignmentOrNull(role);
        }
    }

    /// <summary>
    /// Whether the voice is a reserved voice of a role other than the given one. Only a
    /// user-chosen (manual) voice is reserved: automatic holdings never block a later manual
    /// decision, so a manual assignment may take over an automatic voice directly.
    /// </summary>
    public bool IsVoiceReserved(VoiceReference voice, CastRole forRole)
    {
        lock (_castGate)
            return IsVoiceReservedCore(voice, forRole, CastRolesCore(CurrentAnalysis));
    }

    /// <summary>
    /// Records the manual voice assignment for one role. A voice reserved by another role is
    /// refused without any state change, and a role that is not a current cast role is refused.
    /// A successful assignment takes over the voice from every automatic holder: exactly the
    /// affected automatic characters are relocated in the deterministic processing order by the
    /// same five-step precedence against the state as it now stands (the taken voice is reserved
    /// and no longer offered), or they are marked visibly unassigned with a reason when no
    /// eligible voice exists. The user's new choice and every unaffected assignment never move.
    /// </summary>
    public void AssignVoice(CastRole role, VoiceReference voice)
    {
        RequireConversionUnlocked("Assigning a voice");
        lock (_castGate)
        {
            RequireRole(role);
            if (IsVoiceReservedCore(voice, role, CastRolesCore(CurrentAnalysis)))
                throw new ArgumentException(
                    $"The voice {voice.Provider}/{voice.VoiceId} is a reserved voice of another role.", nameof(voice));
            _assignments[role.RoleKey] = new CastAssignment(voice, VoiceProvenance.Manual);
            _castingNotes.Remove(role.RoleKey);
            RepairAutomaticHoldersOf(voice);
        }
    }

    /// <summary>
    /// The characters whose automatic casting would fill or refill them: every character role
    /// whose assignment is not manual. Zero without an analysis.
    /// </summary>
    public int PendingAutoCastCount
    {
        get
        {
            lock (_castGate)
            {
                AnalysisResult? analysis = CurrentAnalysis;
                return PendingAutoCastCountCore(analysis, CastRolesCore(analysis));
            }
        }
    }

    /// <summary>
    /// The per-role automatic-casting note: the block reason with its remedies while the role
    /// stands visibly unassigned or stranded, null otherwise. Cleared when the role gains any
    /// assignment. Ordinary reopening and rendering never changes it.
    /// </summary>
    public string? CastingNote(CastRole role)
    {
        lock (_castGate)
        {
            RequireRole(role);
            return _castingNotes.TryGetValue(role.RoleKey, out string? note) ? note : null;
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
        lock (_castGate)
        {
            AnalysisResult analysis = RequireAnalysisForCasting();
            CastingAccents = accents;
            Dictionary<string, VoiceReference> seeds = AutomaticChoices();
            AutomaticCasting.CastingPlan plan = AutomaticCasting.Plan(
                analysis, CandidateRolesCore(analysis), assignmentsSnapshot(), CurrentCatalog, accents, seeds);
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
        lock (_castGate)
        {
            AnalysisResult analysis = RequireAnalysisForCasting();
            CastingAccents = accents;
            Dictionary<string, VoiceReference> seeds = AutomaticChoices();
            foreach (string roleKey in seeds.Keys)
                _assignments.Remove(roleKey);
            AutomaticCasting.CastingPlan plan = AutomaticCasting.Plan(
                analysis, CandidateRolesCore(analysis), assignmentsSnapshot(), CurrentCatalog, accents, seeds);
            return Apply(plan);
        }
    }

    private AnalysisResult RequireAnalysisForCasting() =>
        CurrentAnalysis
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
    /// deterministic processing order, by the same five-step precedence against the current
    /// assignments with the taken voice reserved. A holder with no eligible voice becomes
    /// visibly unassigned with its reason and remedies. Unaffected roles are never touched.
    /// </summary>
    private void RepairAutomaticHoldersOf(VoiceReference takenVoice)
    {
        if (CurrentAnalysis is not { } analysis)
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
            analysis, affected, snapshot, CurrentCatalog, CastingAccents, seeds);
        Apply(plan);
    }

    /// <summary>
    /// Forces an assignment past the reservation guard so readiness's independent conflict
    /// re-check stays observable; production callers always go through AssignVoice.
    /// </summary>
    internal void ForceAssignment(CastRole role, VoiceReference voice)
    {
        RequireConversionUnlocked("Forcing an assignment");
        lock (_castGate)
        {
            RequireRole(role);
            _assignments[role.RoleKey] = new CastAssignment(voice, VoiceProvenance.Manual);
        }
    }

    /// <summary>
    /// The readiness gate over all roles: complete only when every role holds an assignment that
    /// is available in the current non-stale catalog and pairwise distinct. Problems name exactly
    /// the deficient roles, one each, in cast order; a conflict outranks an availability problem,
    /// because either way the role needs a new voice. Distinctness is re-checked here
    /// independently of the AssignVoice guard, so a stored duplicate can never read as ready.
    /// </summary>
    public CastReadiness Readiness
    {
        get
        {
            lock (_castGate)
                return ReadinessCore(CastRolesCore(CurrentAnalysis), CurrentCatalog);
        }
    }

    /// <summary>
    /// The readiness gate over an already-taken role list and catalog: complete only when every
    /// role holds an assignment that is available in the current non-stale catalog and pairwise
    /// distinct. Problems name exactly the deficient roles, one each, in cast order; a conflict
    /// outranks an availability problem, because either way the role needs a new voice.
    /// Distinctness is re-checked here independently of the AssignVoice guard, so a stored
    /// duplicate can never read as ready. Split out so the composite snapshot computes the same
    /// gate over the very role list it returns.
    /// </summary>
    private CastReadiness ReadinessCore(IReadOnlyList<CastRole> roles, EdgeCatalogResult? catalog)
    {
        bool availabilityVerified = catalog is { IsStale: false };
        var problemByRole = new Dictionary<string, CastRoleProblem>();
        var assigned = new List<(CastRole Role, VoiceReference Voice)>();
        foreach (CastRole role in roles)
        {
            CastAssignment? assignment = AssignmentOrNull(role);
            if (assignment is null)
                problemByRole[role.RoleKey] = new CastRoleProblem(
                    role, CastProblemKind.Unassigned, $"{role.DisplayName} has no voice chosen yet.");
            else
                assigned.Add((role, assignment.Voice));
        }

        foreach (IGrouping<VoiceReference, (CastRole Role, VoiceReference Voice)> duplicate
            in assigned.GroupBy(entry => entry.Voice).Where(group => group.Count() > 1))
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
            if (!availabilityVerified)
            {
                problemByRole[role.RoleKey] = new CastRoleProblem(
                    role, CastProblemKind.AvailabilityUnverified,
                    $"{voice.VoiceId} could not be checked against a current voice catalog.");
                continue;
            }
            VoiceCatalogRecord? record = catalog!.Records
                .FirstOrDefault(candidate => candidate.Reference == voice);
            if (record is null)
            {
                problemByRole[role.RoleKey] = new CastRoleProblem(
                    role, CastProblemKind.VoiceUnavailable,
                    $"{voice.VoiceId} is no longer in the service catalog.");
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

    private bool IsVoiceReservedCore(VoiceReference voice, CastRole forRole, IReadOnlyList<CastRole> roles)
    {
        RequireRole(forRole, roles);
        return roles.Any(other => other.RoleKey != forRole.RoleKey
            && AssignmentOrNull(other) is { Provenance: VoiceProvenance.Manual } manual
            && manual.Voice == voice);
    }

    private CastAssignment? AssignmentOrNull(CastRole role) =>
        _assignments.TryGetValue(role.RoleKey, out CastAssignment? assignment) ? assignment : null;

    private CastRole RequireRole(CastRole role, IReadOnlyList<CastRole>? roles = null) =>
        (roles ?? CastRoles).SingleOrDefault(candidate => candidate.RoleKey == role.RoleKey)
        ?? throw new ArgumentException($"Not a current cast role: {role.DisplayName}.");

    private CharacterReview RequireCharacter(string characterId)
    {
        AnalysisResult analysis = CurrentAnalysis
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
        IEdgeSpeechProvider? SynthesisProvider,
        int EffectiveConcurrency,
        bool ConcurrencyCapped,
        CancellationTokenSource RunCancellation,
        IProgress<ConversionProgress>? Progress,
        string? RecoveryPhase,
        RecoveryFinalization? Finalization);
}
