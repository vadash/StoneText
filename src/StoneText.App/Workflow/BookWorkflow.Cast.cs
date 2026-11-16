using System.Security.Cryptography;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Workspace;

namespace StoneText.App.Workflow;

/// <summary>Casting: preferences, manual assignment, randomize passes, and readiness.</summary>
public sealed partial class BookWorkflow
{
    /// <summary>
    /// The one read of the whole cast, taken with the book gate held: the ordered roles, each
    /// role's assignment and user-visible problem reason (the randomize note first, then the
    /// readiness problem), the readiness gate with its problem list, the recorded cast round, the
    /// catalog the readiness was judged against, and the accent selection the last randomize pass
    /// recorded. The casting screen consumes one of these instead of re-reading the workflow per
    /// row, so it can never pair a role list with an assignment or a readiness answer from a
    /// different state of the book. Completing a book clears the cast on the conversion's
    /// background thread, and this read is what makes that clear observable as one step. Each role
    /// state also carries the fallback the role would switch to, because the conversion freezes it
    /// from this same read and the screen shows it.
    /// </summary>
    private CastSnapshot ReadCastCore(BookFacts facts)
    {
        IReadOnlyList<CastRole> roles = CastRolesCore(facts, facts.Analysis);
        CastReadiness readiness = ReadinessCore(facts, roles, facts.Catalog);
        var reasonByRole = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (CastRoleProblem problem in readiness.Problems)
            reasonByRole[problem.Role.RoleKey] = problem.Reason;
        CastRoleState[] states = roles
            .Select(role =>
            {
                CastAssignment? assignment = AssignmentOrNull(facts, role);
                return new CastRoleState(
                    role,
                    assignment,
                    facts.CastingNotes.TryGetValue(role.RoleKey, out string? note)
                        ? note
                        : reasonByRole.TryGetValue(role.RoleKey, out string? reason) ? reason : null,
                    FallbackForCore(facts, role, roles, assignment));
            })
            .ToArray();
        return new CastSnapshot(
            roles,
            states,
            readiness,
            facts.CastRound,
            facts.Catalog,
            facts.AccentSelection);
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
    public void AssignVoice(CastRole role, VoiceReference voice, IReadOnlySet<string>? excludedProviders = null)
    {
        _state.RequireUnlocked("Assigning a voice");
        _state.Update(facts =>
        {
            CastSnapshot snapshot = ReadCastCore(facts);
            if (VoiceAssignability.Refusal(role, voice, snapshot, _providers) is { } refusal)
                throw new ArgumentException(refusal.Reason, refusal.ParameterName);
            CastRole? holder = HolderOfCore(facts, voice, snapshot.Roles);

            // A manual holder loses the voice rather than being moved: taking a voice is a user
            // decision about this role, and relocating another user's choice would rewrite it. An
            // automatic holder is left in place on purpose, so the repair below still sees it and
            // can move it somewhere else; removing it here would strand it silently.
            bool manualHolder = holder is not null
                && holder.RoleKey != role.RoleKey
                && AssignmentOrNull(facts, holder) is { Provenance: VoiceProvenance.Manual };
            if (manualHolder)
            {
                facts.Assignments.Remove(holder!.RoleKey);
                facts.CastingNotes.Remove(holder.RoleKey);
            }
            facts.Assignments[role.RoleKey] = new CastAssignment(voice, VoiceProvenance.Manual);
            facts.CastingNotes.Remove(role.RoleKey);
            RepairAutomaticHoldersOf(facts, voice, excludedProviders);
            ReconcileCarriedRow(facts, role.RoleKey, voice);
        });
    }

    /// <summary>
    /// Reconciles the carried row a manual choice lands on. A choice of another voice removes the
    /// row and its hint, because the user replaced the carried choice. A choice of the carried
    /// voice keeps the row and clears a prior drop, so the row reads as the user's own. A
    /// conflict-dropped row is left alone: its voice never joined the cast, so nothing was
    /// replaced.
    /// </summary>
    private static void ReconcileCarriedRow(BookFacts facts, string roleKey, VoiceReference voice)
    {
        if (facts.CarriedCast is not { } layer)
            return;
        CarriedCastRow? row = layer.Rows.FirstOrDefault(candidate =>
            candidate.RoleKey == roleKey && candidate.Voice is not null && candidate.DropReason is null);
        if (row is null)
            return;
        facts.CarriedCast = voice == row.Voice
            ? layer.WithRow(row with { UserDropped = false })
            : layer.WithoutRow(roleKey);
    }

    private static AnalysisResult RequireAnalysisForCasting(BookFacts facts, string parameterName) =>
        facts.Analysis
        ?? throw new ArgumentException("Nothing to cast: analysis has not run for this conversion.", parameterName);

    private static Dictionary<string, CastAssignment> assignmentsSnapshot(BookFacts facts) =>
        new(facts.Assignments, StringComparer.Ordinal);

    /// <summary>The roles a pass may fill: the characters that hold no manual choice, in cast
    /// order. The four static roles are chosen by hand and are never candidates.</summary>
    private static List<CastRole> CandidateRolesCore(BookFacts facts, AnalysisResult analysis)
    {
        var candidates = new List<CastRole>();
        foreach (CastRole role in CastRolesCore(facts, analysis))
        {
            if (role.Kind != CastRoleKind.Character)
                continue;
            if (AssignmentOrNull(facts, role) is { Provenance: VoiceProvenance.Manual })
                continue;
            candidates.Add(role);
        }
        return candidates;
    }

    /// <summary>Applies a plan: filled roles take their voice with automatic provenance (their
    /// note clears), blocked roles become visibly unassigned carrying the reason and remedies.
    /// Manual assignments are never touched — the plan's candidates exclude them.</summary>
    private static AutoCastResult Apply(BookFacts facts, AutomaticCasting.CastingPlan plan)
    {
        foreach ((CastRole role, VoiceReference voice) in plan.Filled)
        {
            facts.Assignments[role.RoleKey] = new CastAssignment(voice, VoiceProvenance.Automatic);
            facts.CastingNotes.Remove(role.RoleKey);
        }
        foreach (AutoCastBlock block in plan.Blocked)
        {
            // A blocked role reads visibly unassigned: only a manual assignment survives a
            // pass, and blocked candidates never hold one.
            facts.Assignments.Remove(block.Role.RoleKey);
            facts.CastingNotes[block.Role.RoleKey] = Note(block.Reason, block.Remedies);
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
    /// deterministic processing order, by the round-aware ranking against the current
    /// assignments with the taken voice reserved. A multilingual or banned voice is never a
    /// relocation target, so the repair cannot move a holder onto a voice automatic casting
    /// excludes, and neither is a voice from an excluded provider: the same volatile set the
    /// next press reads governs the repair, so a post-exclusion steal never replans a holder
    /// back onto an excluded provider. A holder with no eligible voice becomes visibly unassigned
    /// with its reason and remedies. Unaffected roles are never touched.
    /// </summary>
    private void RepairAutomaticHoldersOf(
        BookFacts facts, VoiceReference takenVoice, IReadOnlySet<string>? excludedProviders = null)
    {
        if (facts.Analysis is not { } analysis)
            return;
        List<CastRole> affected = CandidateRolesCore(facts, analysis)
            .Where(role => AssignmentOrNull(facts, role) is { Provenance: VoiceProvenance.Automatic } assignment
                && assignment.Voice == takenVoice)
            .ToList();
        if (affected.Count == 0)
            return;

        Dictionary<string, CastAssignment> snapshot = assignmentsSnapshot(facts);
        foreach (CastRole role in affected)
            snapshot.Remove(role.RoleKey);
        // The taken voice is now a manual reservation and leaves every pool on its own, so the
        // stranded holders are planned inside the recorded round: the repair is part of that
        // round, not a new one, and the accent selection of the last pass governs the pools.
        AutomaticCasting.CastingPlan plan = AutomaticCasting.Plan(
            analysis, affected, snapshot, facts.Catalog, facts.AccentSelection, facts.CastRound,
            _excludedVoices(), StaticVoicesCore(facts, analysis), CarriedHintsCore(facts), excludedProviders);
        Apply(facts, plan);
    }

    private static readonly IReadOnlyDictionary<string, VoiceReference> NoCarriedHints =
        new Dictionary<string, VoiceReference>();

    /// <summary>
    /// The automatic voices the last applied carry-over left on their roles. The next plan keeps
    /// one on a carried character while the voice stays eligible. Empty when no carry-over applied,
    /// so a book without one plans against no hints.
    /// </summary>
    private static IReadOnlyDictionary<string, VoiceReference> CarriedHintsCore(BookFacts facts) =>
        facts.CarriedCast?.AutomaticHints ?? NoCarriedHints;

    /// <summary>
    /// Forces an assignment past the reservation guard so a stored duplicate stays observable;
    /// production callers always go through AssignVoice.
    /// </summary>
    internal void ForceAssignment(CastRole role, VoiceReference voice)
    {
        _state.RequireUnlocked("Forcing an assignment");
        _state.Update(facts =>
        {
            RequireRole(facts, role);
            facts.Assignments[role.RoleKey] = new CastAssignment(voice, VoiceProvenance.Manual);
        });
    }

    /// <summary>
    /// The readiness gate over an already-taken role list and catalog: complete only when every
    /// role — all four static rows and every speaking role — holds an assignment from a provider
    /// that can run, which the catalog lists as available. Distinctness is never a requirement:
    /// automatic casting repeats a voice across characters once the eligible voices are exhausted,
    /// so two roles may hold one voice and the cast is still ready. Both fallback rows are always
    /// required, because every cast must be able to fall back. Problems name exactly the deficient
    /// roles, one each, in cast order. The checks run in this order: an unassigned role, then the
    /// role's provider availability with the reason that provider declared, then catalog membership
    /// and the record's own availability. Provider availability outranks the catalog, because a
    /// voice whose provider cannot run is not ready even when the catalog still lists it. The
    /// catalog's age is never consulted: a role whose voice the catalog still lists is ready
    /// whether that catalog arrived a minute or a month ago, and only a voice the catalog no
    /// longer carries blocks. Called with the book gate held, over the very role list the snapshot
    /// returns.
    /// </summary>
    private CastReadiness ReadinessCore(BookFacts facts, IReadOnlyList<CastRole> roles, TtsCatalogResult? catalog)
    {
        var problemByRole = new Dictionary<string, CastRoleProblem>();
        var assigned = new List<(CastRole Role, VoiceReference Voice)>();
        foreach (CastRole role in roles)
        {
            CastAssignment? assignment = AssignmentOrNull(facts, role);
            if (assignment is null)
            {
                problemByRole[role.RoleKey] = new CastRoleProblem(
                    role, CastProblemKind.Unassigned,
                    VoiceAssignability.IsFallbackRole(role)
                        ? $"{role.DisplayName} has no fallback voice chosen yet."
                        : $"{role.DisplayName} has no voice chosen yet.");
            }
            else
            {
                assigned.Add((role, assignment.Voice));
            }
        }

        foreach ((CastRole role, VoiceReference voice) in assigned)
        {
            if (problemByRole.ContainsKey(role.RoleKey))
                continue;
            VoiceFacts.VoiceFact voiceFacts = VoiceFacts.For(voice, catalog, _providers);
            if (!voiceFacts.ProviderAvailable)
            {
                problemByRole[role.RoleKey] = new CastRoleProblem(
                    role, CastProblemKind.VoiceUnavailable,
                    voiceFacts.AvailabilityReason
                        ?? $"{voice.VoiceId} cannot be used because its provider {voice.Provider} is unavailable.");
                continue;
            }
            VoiceCatalogRecord? record = voiceFacts.Record;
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

    private static List<CastRole> CastRolesCore(BookFacts facts, AnalysisResult? analysis)
    {
        var roles = new List<CastRole>
        {
            new(CastRoleKind.Narrator, null, "Narrator", 0, null),
            new(CastRoleKind.FallbackFemale, null, "Fallback female", 0, null),
            new(CastRoleKind.FallbackMale, null, "Fallback male", 0, null),
            new(CastRoleKind.UnknownSpeaker, null, "Unknown speaker", 0, null),
        };
        if (analysis is not null)
        {
            roles.AddRange(analysis.Characters.Select(character => new CastRole(
                CastRoleKind.Character, character.CharacterId, character.DisplayName,
                character.PassageCount, character.Preference, character.PreferenceSource)));
        }
        else
        {
            roles.AddRange(facts.RestoredCharacters.Select(character => new CastRole(
                CastRoleKind.Character, character.CharacterId, character.DisplayName,
                character.PassageCount, character.Preference)));
        }
        return roles;
    }

    /// <summary>
    /// The role that currently holds the voice, or null when no role does. The assignment guard
    /// and the screen's struck-through rows read holding from the same cast snapshot, so no two
    /// parts of the cast can disagree about who owns a voice.
    /// </summary>
    private static CastRole? HolderOfCore(BookFacts facts, VoiceReference voice, IReadOnlyList<CastRole> roles) =>
        roles.FirstOrDefault(role => AssignmentOrNull(facts, role)?.Voice == voice);

    private static CastAssignment? AssignmentOrNull(BookFacts facts, CastRole role) =>
        facts.Assignments.TryGetValue(role.RoleKey, out CastAssignment? assignment) ? assignment : null;

    /// <summary>
    /// The reserved voice this role's chunks switch to when its own provider fails, or null when
    /// no fallback can apply. Only a role whose provider declares that a cast using it requires
    /// fallback voices has one. A fallback row has none either, because it is the reservation,
    /// not a role that owns chunks. The gender of the
    /// role's assigned voice picks the reservation, and a voice whose catalog record is unknown or
    /// absent takes the female one, so a role never ends up with a male fallback it cannot match.
    /// A reservation that is not chosen yet resolves to null here; the readiness gate, not this
    /// resolver, is what demands it.
    /// </summary>
    private VoiceReference? FallbackForCore(
        BookFacts facts, CastRole role, IReadOnlyList<CastRole> roles, CastAssignment? assignment)
    {
        if (VoiceAssignability.IsFallbackRole(role)
            || VoiceAssignability.FallbackKindFor(assignment, facts.Catalog, _providers) is not { } reservation)
            return null;
        CastRole? row = roles.FirstOrDefault(candidate => candidate.Kind == reservation);
        return row is null ? null : AssignmentOrNull(facts, row)?.Voice;
    }

    private static CastRole RequireRole(BookFacts facts, CastRole role, IReadOnlyList<CastRole>? roles = null) =>
        VoiceAssignability.CurrentRole(role, roles ?? CastRolesCore(facts, facts.Analysis))
        ?? throw new ArgumentException(VoiceAssignability.RoleGone(role));

    private static CharacterReview RequireCharacter(BookFacts facts, string characterId)
    {
        AnalysisResult analysis = facts.Analysis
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
        SynthesisGroupWidths Widths,
        CancellationTokenSource RunCancellation,
        IProgress<ConversionProgress>? Progress,
        string? RecoveryPhase,
        RecoveryFinalization? Finalization);
}
