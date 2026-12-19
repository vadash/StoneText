using System.Runtime.ExceptionServices;
using StoneText.App.Conversion;
using StoneText.App.Tests.Conversion;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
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
        var model = TestViewModels.MainWindow(ready.Workflow, new TtsProviderRegistry(provider), MarshalInline, TestSettings.For(ready.Workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(ready.Workflow.DataRoot));
        return (ready, model, provider);
    }

    /// <summary>
    /// The deterministic half of the proof, with no timing in it: a snapshot taken before the book
    /// completes keeps answering for its own five roles after the completion cleared the workflow.
    /// The pre-fix screen asked the workflow per row instead, and that lookup refuses a role the
    /// cleared book no longer has — every time, not intermittently.
    /// </summary>
    [Fact]
    public async Task A_snapshot_taken_before_completion_keeps_answering_for_its_own_roles()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-snapshot-containment");
        (ReadyWorkflow ready, MainWindowViewModel model, ScriptedProvider _) = ReadyModel(caseDirectory);

        CastSnapshot before = ready.Workflow.ReadSnapshot().Cast;
        Assert.Equal(
            [CastRoleKind.Narrator, CastRoleKind.FallbackFemale, CastRoleKind.FallbackMale,
                CastRoleKind.UnknownSpeaker, CastRoleKind.Character],
            before.Roles.Select(role => role.Kind).ToArray());
        Assert.True(before.Readiness.Complete);
        Assert.All(before.Roles, role => Assert.NotNull(before.StateOf(role)?.Assignment));

        await model.StartConversionAsync();

        // The book is complete and its cast is gone from the workflow.
        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.Null(ready.Workflow.ReadSnapshot().Analysis);
        Assert.Equal(4, ready.Workflow.ReadSnapshot().Cast.Roles.Count);

        // The hazard the snapshot closes, stated as the workflow's own contract: the role the
        // earlier list named is no longer a current role, so a freshly read snapshot cannot
        // resolve it. A per-row re-read of the workflow could hit exactly this while a
        // conversion cleared the cast on its own thread.
        CastRole vanished = before.Roles[4];
        Assert.Equal(CastRoleKind.Character, vanished.Kind);
        Assert.DoesNotContain(ready.Workflow.ReadSnapshot().Cast.Roles, role => role.RoleKey == vanished.RoleKey);
        Assert.Null(ready.Workflow.ReadSnapshot().Cast.StateOf(vanished));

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
        // Every role was assigned by the test fixture through the manual path, so no automatic
        // round ran: the round is zero both before and after the clear.
        Assert.Equal(0, before.Round);

        // The freshly taken snapshot describes the cleared book just as coherently.
        CastSnapshot after = ready.Workflow.ReadSnapshot().Cast;
        AssertCoherent(after);
        Assert.Equal(4, after.Roles.Count);
        Assert.All(after.RoleStates, state => Assert.Null(state.Assignment));
        Assert.Equal(0, after.Round);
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
                    CastSnapshot snapshot = ready.Workflow.ReadSnapshot().Cast;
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
        // The ready book's cast is the four fixed rows and its one character, so the first read
        // proves the reader is racing a live cast rather than an empty one.
        int firstRoles = await firstRead.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(5, firstRoles);

        try
        {
            // The model publishes progress through a Progress<T>, which captures the context current
            // when the run constructs it. Production has a dispatcher there; a test thread has none,
            // so a report would land on the pool after the run's task completed and race the screen
            // reads below instead of being observed by them. Running posted continuations inline
            // makes every report part of the reporting thread's own work, as a drained dispatcher
            // queue is before the app's next screen read.
            SynchronizationContext? ambient = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new InlineSynchronizationContext());
            try
            {
                await model.StartConversionAsync();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(ambient);
            }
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
        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(10, status.CompletedChunks);
        Assert.Equal(10, status.TotalChunks);
        Assert.Empty(failures);

        CastSnapshot after = ready.Workflow.ReadSnapshot().Cast;
        AssertCoherent(after);
        Assert.Equal(
            [
                (CastRoleKind.Narrator, (string?)null),
                (CastRoleKind.FallbackFemale, (string?)null),
                (CastRoleKind.FallbackMale, (string?)null),
                (CastRoleKind.UnknownSpeaker, (string?)null),
            ],
            after.Roles.Select(role => (role.Kind, role.CharacterId)).ToArray());
        Assert.All(after.RoleStates, state => Assert.Null(state.Assignment));
        Assert.Equal(0, after.Round);
        Assert.NotNull(after.Catalog);
        // The screen followed the same clear: the completed book left no live import, so the role
        // list shows its import prompt instead of the fixed rows.
        Assert.Empty(model.Casting.RoleRows);
        Assert.True(model.Casting.ShowRoleListPrompt);
        Assert.Equal("Import a book to cast", model.Casting.RoleListPromptText);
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

    /// <summary>
    /// A context that runs every posted continuation on the posting thread. Installing it around
    /// one run gives the screen's progress reports the same ordering a dispatcher's queue gives
    /// them in the app, without a message loop.
    /// </summary>
    private sealed class InlineSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback completion, object? state) => completion(state);

        public override void Send(SendOrPostCallback completion, object? state) => completion(state);
    }
}
