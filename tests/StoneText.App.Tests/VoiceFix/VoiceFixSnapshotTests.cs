using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Tests.Analysis;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.VoiceFix;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;
namespace StoneText.App.Tests.VoiceFix;

public sealed class VoiceFixSnapshotTests
{
    [Fact]
    public void Create_records_the_applied_pass_without_a_schema_bump()
    {
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("voice-fix-snapshot"),
            new ScriptedProvider(
                ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)),
            assignVoices: false);
        BookWorkflow workflow = ready.Workflow;
        ReadyWorkflow.AssignEveryRole(workflow);

        BookSnapshot book = workflow.ReadSnapshot();
        ConversionSnapshot snapshot = ConversionSnapshot.Create(
            book.Import!,
            book.Analysis!,
            [],
            book.Cast.Readiness,
            book.Cast.Roles,
            role => book.Cast.StateOf(role)?.Assignment,
            role => book.Cast.StateOf(role)?.Fallback,
            book.Cast.Round,
            new AccentSelection(Us: true, Uk: false, Other: true),
            SynthesisIdentity.Capture(
                new Dictionary<string, string>(),
                new TtsProviderRegistry([]),
                []),
            2,
            1,
            concurrencyCapped: true,
            OutputPolicy.Create(48000, 7, 200, 600),
            new SnapshotVoiceFix("applied", "primary", 1, 1));

        Assert.Equal(ConversionSnapshot.CurrentSchemaVersion, snapshot.SchemaVersion);
        Assert.Equal(7, snapshot.SchemaVersion);
        Assert.Equal(new SnapshotVoiceFix("applied", "primary", 1, 1), snapshot.VoiceFix);
        using JsonDocument document = JsonDocument.Parse(snapshot.Serialize());
        JsonElement voiceFix = document.RootElement.GetProperty("voice_fix");
        Assert.Equal("applied", voiceFix.GetProperty("status").GetString());
        Assert.Equal("primary", voiceFix.GetProperty("entry_name").GetString());
        Assert.Equal(1, voiceFix.GetProperty("blocks").GetInt32());
        Assert.Equal(1, voiceFix.GetProperty("corrections").GetInt32());
    }

    [Fact]
    public void Old_snapshot_json_without_voice_fix_still_loads_at_schema_7()
    {
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("voice-fix-snapshot-absent"),
            new ScriptedProvider(
                ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)),
            assignVoices: false);
        BookWorkflow workflow = ready.Workflow;
        ReadyWorkflow.AssignEveryRole(workflow);

        BookSnapshot book = workflow.ReadSnapshot();
        ConversionSnapshot snapshot = ConversionSnapshot.Create(
            book.Import!,
            book.Analysis!,
            [],
            book.Cast.Readiness,
            book.Cast.Roles,
            role => book.Cast.StateOf(role)?.Assignment,
            role => book.Cast.StateOf(role)?.Fallback,
            book.Cast.Round,
            new AccentSelection(Us: true, Uk: false, Other: true),
            SynthesisIdentity.Capture(
                new Dictionary<string, string>(),
                new TtsProviderRegistry([]),
                []),
            2,
            1,
            concurrencyCapped: true,
            OutputPolicy.Create(48000, 7, 200, 600));
        using JsonDocument document = JsonDocument.Parse(snapshot.Serialize());
        document.RootElement.GetProperty("schema_version");

        ConversionSnapshot reloaded = JsonSerializer.Deserialize<ConversionSnapshot>(
            snapshot.Serialize(), ConversionJson.Options)!;
        Assert.Null(reloaded.VoiceFix);
        Assert.Equal(7, reloaded.SchemaVersion);
        Assert.Equal(ConversionSnapshot.CurrentSchemaVersion, reloaded.SchemaVersion);
    }

    [Fact]
    public void Corrected_counts_reach_cast_roles_with_no_propagation_step()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-fix-cast");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AnalysisFixtures.MergeEpub(caseDirectory, "cast.epub");
        var workflow = BookWorkflowFixture.Open(
            dataRoot,
            () => Guid.NewGuid().ToString("D"),
            (job, cancellation, progress) =>
                AnalysisFixtures.FixtureAnalyze("booknlp_output_merge", job, cancellation, progress));
        workflow.Import(epub);
        workflow.Analyze();
        AnalysisResult before = workflow.ReadSnapshot().Analysis!;
        int annaBefore = workflow.ReadSnapshot().Cast.Roles.Single(role => role.CharacterId == "12").PassageCount;
        Assert.Equal(
            before.Characters.Single(row => row.CharacterId == "12").PassageCount,
            annaBefore);

        AnalysisResult after = VoiceFixApplier.Apply(
            before,
            [new VoiceFixAppliedBlock(
                new Chapter(0, "h", new string('x', 100000), "T"),
                new VoiceFixUserBlock(
                    "c",
                    "t",
                    [.. before.DialoguePassages()
                        .Where(passage => passage.Span.SpineIndex == 0)
                        .OrderBy(passage => passage.Span.CharStart)
                        .ThenBy(passage => passage.Span.CharEnd)
                        .Select((passage, index) => new VoiceFixPassage(index, passage.CharacterId, false, passage.Span))]),
                [new(0, "12")])]);
        Assert.NotSame(before, after);

        Assert.Equal(
            after.Characters.Single(row => row.CharacterId == "12").PassageCount,
            after.Characters.Single(row => row.CharacterId == "12").Spans.Count);
        Assert.Equal(
            after.Characters.Single(row => row.CharacterId == "3").PassageCount,
            after.Characters.Single(row => row.CharacterId == "3").Spans.Count);
    }
}
