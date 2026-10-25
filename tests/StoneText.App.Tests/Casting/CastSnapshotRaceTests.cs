using System.Runtime.ExceptionServices;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The one-read cast snapshot at the seam where a book completes: the conversion clears the whole
/// cast on a background thread the moment it finishes, while the casting screen reads the cast
/// from wherever it is. A reader that listed the roles and then looked each one up in the workflow
/// could pair that list with a half-cleared book — the pre-existing intermittent
/// NullReferenceException and "not a current cast role" refusals this locks down. A snapshot is
/// self-contained: it answers for exactly its own roles, forever, whatever the book does later.
/// </summary>
public sealed class CastSnapshotRaceTests
{
    private static void MarshalInline(Action action) => action();

    private static (ReadyWorkflow Ready, MainWindowViewModel Model, ScriptedProvider Provider) ReadyModel(
        string caseDirectory)
    {
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);
        var model = new MainWindowViewModel(ready.Workflow, provider, MarshalInline);
        return (ready, model, provider);
    }

    /// <summary>
    /// The deterministic half of the proof, with no timing in it: a snapshot taken before the book
    /// completes keeps answering for its own three roles after the completion cleared the workflow.
    /// The pre-fix screen asked the workflow per row instead, and that lookup refuses a role the
    /// cleared book no longer has — every time, not intermittently.
    /// </summary>
    [Fact]
    public async Task A_snapshot_taken_before_completion_keeps_answering_for_its_own_roles()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-snapshot-containment");
        (ReadyWorkflow ready, MainWindowViewModel model, ScriptedProvider _) = ReadyModel(caseDirectory);

        CastSnapshot before = ready.Workflow.ReadCastSnapshot();
        Assert.Equal(
            [CastRoleKind.Narrator, CastRoleKind.UnknownSpeaker, CastRoleKind.Character],
            before.Roles.Select(role => role.Kind).ToArray());
        Assert.True(before.Readiness.Complete);
        Assert.All(before.Roles, role => Assert.NotNull(before.StateOf(role)?.Assignment));

        await model.StartConversionAsync();

        // The book is complete and its cast is gone from the workflow.
        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ConversionStatus.Phase);
        Assert.Null(ready.Workflow.CurrentAnalysis);
        Assert.Equal(2, ready.Workflow.CastRoles.Count);

        // The hazard the snapshot closes, stated as the workflow's own contract: the role the
        // earlier list named is no longer a current role, so asking the live book about it is
        // refused. That refusal — and the null dereference when the role list itself moved
        // between two reads — is exactly what a per-row re-read of the workflow could hit while
        // a conversion cleared the cast on its own thread.
        CastRole vanished = before.Roles[2];
        Assert.Equal(CastRoleKind.Character, vanished.Kind);
        Assert.DoesNotContain(ready.Workflow.CastRoles, role => role.RoleKey == vanished.RoleKey);
        Assert.Throws<ArgumentException>(() => ready.Workflow.Assignment(vanished));
        Assert.Throws<ArgumentException>(() => ready.Workflow.CastingNote(vanished));

        // The earlier snapshot is unchanged and still resolves every role it names: this is the
        // lookup the cleared book cannot answer, and the snapshot never has to ask it.
        Assert.All(before.Roles, role =>
        {
            CastRoleState? state = before.StateOf(role);
            Assert.NotNull(state);
            Assert.NotNull(state!.Assignment);
            Assert.Null(state.Problem);
        });
        Assert.True(before.Readiness.Complete);
        // Every role was assigned by the test fixture through the manual path, so the standing
        // automatic-casting count is zero both before and after the clear.
        Assert.Equal(0, before.PendingAutoCastCount);

        // The freshly taken snapshot describes the cleared book just as coherently.
        CastSnapshot after = ready.Workflow.ReadCastSnapshot();
        AssertCoherent(after);
        Assert.Equal(2, after.Roles.Count);
        Assert.All(after.RoleStates, state => Assert.Null(state.Assignment));
        Assert.Equal(0, after.PendingAutoCastCount);
    }

    /// <summary>
    /// The concurrent half: the run is driven through the ViewModel on an inline marshaller while
    /// a second thread reads the snapshot in a tight loop from before the start until the run has
    /// settled. No exception may escape either side, every read must be coherent with itself, and
    /// the final state must be the completed book.
    /// </summary>
    [Fact]
    public async Task Completing_the_book_never_exposes_a_half_cleared_cast_to_a_concurrent_reader()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-snapshot-race");
        (ReadyWorkflow ready, MainWindowViewModel model, ScriptedProvider _) = ReadyModel(caseDirectory);
        var failures = new List<string>();
        model.ConversionFailed += failures.Add;

        var firstRead = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int stop = 0;
        int reads = 0;
        Exception? readerFailure = null;
        var reader = new Thread(() =>
        {
            try
            {
                while (Volatile.Read(ref stop) == 0)
                {
                    CastSnapshot snapshot = ready.Workflow.ReadCastSnapshot();
                    AssertCoherent(snapshot);
                    Interlocked.Increment(ref reads);
                    firstRead.TrySetResult(snapshot.Roles.Count);
                }
            }
            catch (Exception unexpected)
            {
                // Re-raised on the test thread, so a reader-side defect fails the test by name
                // instead of vanishing with the background thread.
                readerFailure = unexpected;
                firstRead.TrySetException(unexpected);
            }
        })
        {
            IsBackground = true,
            Name = "cast-snapshot-reader",
        };

        reader.Start();
        // The ready book's cast is the narrator, the unknown speaker, and its one character, so
        // the first read proves the reader is racing a live cast rather than an empty one.
        int firstRoles = await firstRead.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(3, firstRoles);

        try
        {
            await model.StartConversionAsync();
        }
        finally
        {
            Volatile.Write(ref stop, 1);
            Assert.True(reader.Join(TimeSpan.FromSeconds(60)), "The cast-snapshot reader never stopped.");
        }
        if (readerFailure is not null)
            ExceptionDispatchInfo.Capture(readerFailure).Throw();
        Assert.True(reads > 1, "The reader never kept reading through the run.");

        // The run settled on the completed book: the cast was cleared as one write, and the
        // cleared state reads as consistently as the live one did throughout.
        ConversionStatus status = ready.Workflow.ConversionStatus;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(8, status.CompletedChunks);
        Assert.Equal(8, status.TotalChunks);
        Assert.Null(ready.Workflow.CurrentImport);
        Assert.False(ready.Workflow.IsConversionStarted);
        Assert.Empty(failures);
        Assert.Equal(
            "Book complete: 2 of 2 chapter parts and both metadata copies saved. "
            + "The working data was removed; import an EPUB to start another book.",
            model.ConversionStageText);

        CastSnapshot after = ready.Workflow.ReadCastSnapshot();
        AssertCoherent(after);
        Assert.Equal(
            [(CastRoleKind.Narrator, (string?)null), (CastRoleKind.UnknownSpeaker, (string?)null)],
            after.Roles.Select(role => (role.Kind, role.CharacterId)).ToArray());
        Assert.All(after.RoleStates, state => Assert.Null(state.Assignment));
        Assert.Equal(0, after.PendingAutoCastCount);
        Assert.Null(after.Catalog);
        // The screen followed the same clear: the two speaking roles remain and hold no voice.
        Assert.Equal(2, model.Casting.RoleRows.Count);
        Assert.All(model.Casting.RoleRows, row => Assert.Equal("not chosen", row.AssignmentText));
    }

    /// <summary>
    /// One snapshot must agree with itself: its roles and its per-role states are the same list in
    /// the same order with unique identities, each of its roles resolves back to its own state,
    /// and every readiness problem names a role the snapshot holds.
    /// </summary>
    private static void AssertCoherent(CastSnapshot snapshot)
    {
        Assert.Equal(snapshot.Roles.Count, snapshot.RoleStates.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < snapshot.Roles.Count; i++)
        {
            CastRole role = snapshot.Roles[i];
            Assert.Same(role, snapshot.RoleStates[i].Role);
            Assert.True(seen.Add(role.RoleKey), $"The snapshot names the role {role.RoleKey} twice.");
            Assert.Same(role, snapshot.StateOf(role)?.Role);
        }
        foreach (CastRoleProblem problem in snapshot.Readiness.Problems)
        {
            Assert.True(seen.Contains(problem.Role.RoleKey),
                $"The readiness problem for {problem.Role.RoleKey} is not a role the snapshot holds.");
        }
    }
}
