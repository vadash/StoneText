using System.Text;
using StoneText.App.OmniVoice;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Tests.Voice;
using StoneText.App.Voice;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.OmniVoice;

/// <summary>
/// The provider catalog merge at the provider seam: shipped rows plus the voice area rows, with a
/// combined revision that stays byte-identical when the area holds no packages.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class OmniVoiceCatalogMergeTests
{
    private static OmniVoiceProviderOptions Options(OmniVoiceFixture fixture, string? areaRoot) =>
        fixture.Options() with { CustomVoiceAreaRoot = areaRoot };

    private static string ValidJson(string id, string name, string note = "A warm narrator.") =>
        $$"""
        {
          "schema_version": 1,
          "id": "{{id}}",
          "provider": "omnivoice",
          "name": "{{name}}",
          "gender": "female",
          "accent": "us",
          "note": "{{note}}",
          "built_in": false,
          "clips": []
        }
        """;

    private static void WritePackage(string area, string folder, string json)
    {
        string directory = Path.Combine(area, folder);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "voice.json"), json, new UTF8Encoding(false));
        File.WriteAllBytes(Path.Combine(directory, "clip-000000.wav"), Pcm16Wav.Encode(new short[4800]));
        File.WriteAllText(Path.Combine(directory, "clip-000000.txt"), "Hello.");
    }

    [Fact]
    public void A_saved_voice_appears_beside_shipped_rows_with_a_combined_revision()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-merge-saved");
        string area = Path.Combine(WorkPaths.NewCaseDirectory("omnivoice-merge-area"), "voices", "omnivoice");
        WritePackage(area, "my-voice", ValidJson("my-voice", "My Voice"));
        using var provider = new OmniVoiceProvider(Options(fixture, area));

        TtsCatalogResult catalog = provider.Catalog(CancellationToken.None);
        TtsCatalogResult shipped = OmniVoiceCatalog.Read(fixture.CatalogPath);
        CustomVoiceAreaResult expected = CustomVoiceCatalog.Read(area, OmniVoiceProvider.ProviderId);

        Assert.Equal(shipped.Records.Count + 1, catalog.Records.Count);
        Assert.Equal(shipped.Records, catalog.Records.Take(shipped.Records.Count));
        VoiceCatalogRecord custom = Assert.Single(
            catalog.Records, record => record.Reference == new VoiceReference("omnivoice", "my-voice"));
        Assert.False(custom.BuiltIn);
        Assert.Equal("My Voice", custom.DisplayName);
        Assert.Equal("A warm narrator.", custom.Description);
        Assert.True(custom.Available);
        Assert.Equal(shipped.SourceRevision + "+" + expected.Revision, catalog.SourceRevision);
    }

    [Fact]
    public void No_area_root_reads_the_shipped_catalog_byte_identical()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-merge-no-area");
        using var provider = new OmniVoiceProvider(Options(fixture, null));

        TtsCatalogResult catalog = provider.Catalog(CancellationToken.None);
        TtsCatalogResult shipped = OmniVoiceCatalog.Read(fixture.CatalogPath);

        Assert.Equal(shipped.Records, catalog.Records);
        Assert.Equal(shipped.SourceRevision, catalog.SourceRevision);
    }

    [Fact]
    public void An_empty_area_reads_the_shipped_catalog_byte_identical()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-merge-empty-area");
        string area = Path.Combine(WorkPaths.NewCaseDirectory("omnivoice-merge-empty"), "voices", "omnivoice");
        Directory.CreateDirectory(area);
        using var provider = new OmniVoiceProvider(Options(fixture, area));

        TtsCatalogResult catalog = provider.Catalog(CancellationToken.None);
        TtsCatalogResult shipped = OmniVoiceCatalog.Read(fixture.CatalogPath);

        Assert.Equal(shipped.Records, catalog.Records);
        Assert.Equal(shipped.SourceRevision, catalog.SourceRevision);
    }

    [Fact]
    public void A_malformed_package_is_an_unavailable_row_that_still_rejects_synthesis()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-merge-malformed");
        string area = Path.Combine(WorkPaths.NewCaseDirectory("omnivoice-merge-bad"), "voices", "omnivoice");
        WritePackage(area, "broken", "{ this is not json");
        using var provider = new OmniVoiceProvider(Options(fixture, area));

        TtsCatalogResult catalog = provider.Catalog(CancellationToken.None);
        VoiceCatalogRecord broken = Assert.Single(
            catalog.Records, record => record.Reference == new VoiceReference("omnivoice", "broken"));
        Assert.False(broken.Available);
        Assert.Contains("broken", broken.ProblemReason, StringComparison.Ordinal);

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(broken.Reference, "Hello.", fixture.Destination("broken")),
            TtsSynthesisSettings.Default,
            CancellationToken.None));
        Assert.Equal(TtsFailureCategory.VoiceUnusable, failure.Category);
        Assert.Contains("broken", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_malformed_package_refuses_assignment_and_reads_unready_while_shipped_rows_assign()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("omnivoice-merge-malformed-assign");
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-merge-malformed-assign-fixture");
        string area = Path.Combine(caseDirectory, "voices", "omnivoice");
        WritePackage(area, "broken", "{ this is not json");
        using var omniVoice = new OmniVoiceProvider(Options(fixture, area));
        var providers = new TtsProviderRegistry(
            ScriptedProviderDescriptions.OfflineCastingProvider(), omniVoice);
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        BookWorkflow workflow = BookWorkflowFixture.Open(
            dataRoot, () => Guid.NewGuid().ToString("D"),
            (_, _, _, _) => throw new InvalidOperationException("the merge slice never runs the analysis"),
            providers);
        workflow.Import(EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello there.\"")
            .Build(caseDirectory, "omnivoice-merge-broken.epub"));
        workflow.RefreshCatalog(CancellationToken.None);

        BookSnapshot book = workflow.ReadSnapshot();
        VoiceCatalogRecord broken = Assert.Single(
            book.Catalog!.Records,
            record => record.Reference == new VoiceReference("omnivoice", "broken"));
        Assert.False(broken.Available);
        CastRole narrator = book.Cast.Roles.Single(role => role.Kind == CastRoleKind.Narrator);
        workflow.ForceAssignment(narrator, broken.Reference);

        CastReadiness readiness = workflow.ReadSnapshot().Cast.Readiness;
        Assert.False(readiness.Complete);
        CastRoleProblem problem = Assert.Single(
            readiness.Problems, candidate => candidate.Role.RoleKey == narrator.RoleKey);
        Assert.Contains("broken", problem.Reason, StringComparison.Ordinal);

        VoiceCatalogRecord shipped = book.Catalog!.Records.First(
            record => record.Reference == new VoiceReference("omnivoice", OmniVoiceFixture.Elowen));
        workflow.AssignVoice(narrator, shipped.Reference, CastingChoices.None);
        Assert.Equal(
            new CastAssignment(shipped.Reference, VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(narrator)?.Assignment);
    }

    [Fact]
    public async Task A_saved_voice_offers_its_note_in_the_picker_and_assigns_from_its_row()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("omnivoice-merge-picker");
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-merge-picker-fixture");
        string area = Path.Combine(caseDirectory, "voices", "omnivoice");
        WritePackage(area, "my-voice", ValidJson("my-voice", "My Voice", "Warm and steady."));
        using var omniVoice = new OmniVoiceProvider(Options(fixture, area));
        var providers = new TtsProviderRegistry(
            ScriptedProviderDescriptions.OfflineCastingProvider(), omniVoice);
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        BookWorkflow workflow = BookWorkflowFixture.Open(
            dataRoot, () => Guid.NewGuid().ToString("D"),
            (_, _, _, _) => throw new InvalidOperationException("the merge slice never runs the analysis"),
            providers);
        workflow.Import(EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello there.\"")
            .Build(caseDirectory, "omnivoice-merge-note.epub"));
        var document = TestSettings.Document(workflow.DataRoot);
        document.SetNote(new VoiceReference("omnivoice", "my-voice"), "Warm and steady.");
        var casting = TestViewModels.Casting(
            workflow, providers, action => action(), new ScriptedPreviewPlayer(), document);

        await casting.RefreshAsync();
        casting.StopWarmup();

        CastingRowViewModel row = casting.Rows.Single(
            candidate => candidate.Reference == new VoiceReference("omnivoice", "my-voice"));
        Assert.True(row.IsAvailable);
        Assert.Equal("Warm and steady.", row.NoteText);
        Assert.True(row.IsSelectable);

        CastRoleRowViewModel narrator = casting.RoleRows.Single(candidate => candidate.Kind == CastRoleKind.Narrator);
        casting.SelectedRoleRow = narrator;
        casting.SelectedRow = row;

        Assert.Equal(
            new CastAssignment(new VoiceReference("omnivoice", "my-voice"), VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(narrator.Role)?.Assignment);
        Assert.True(row.IsCurrentChoice);
    }
}
