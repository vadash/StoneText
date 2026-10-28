using StoneText.App.BookProcessing;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Workspace;

/// <summary>
/// Layout contract of the conversion workspace: one import owns exactly one work tree under the
/// DATA root, with exactly four areas, and the work tree answers every path its consumers use.
/// </summary>
public sealed class ConversionWorkspaceLayoutTests
{
    private static readonly string[] SortedWorkAreas = ["analysis", "native", "preview", "tmp"];

    [Fact]
    public void CreateConversionTree_creates_exactly_the_four_areas_under_data_work_id()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("workspace-layout");
        string dataRoot = Path.Combine(caseDirectory, "data");
        var workspace = new ConversionWorkspace(dataRoot);

        ConversionWorkTree tree = workspace.CreateConversionTree("00000000-0000-0000-0000-000000000001");

        Assert.Equal(Path.Combine(dataRoot, "work"), workspace.WorkParent);
        Assert.Equal(Path.Combine(workspace.WorkParent, "00000000-0000-0000-0000-000000000001"), tree.Root);
        Assert.Equal("00000000-0000-0000-0000-000000000001", tree.ConversionId);
        Assert.Equal(
            SortedWorkAreas,
            Directory.GetDirectories(tree.Root).Select(Path.GetFileName).OrderBy(name => name).ToArray());
    }

    [Fact]
    public void CreateConversionTree_refuses_a_pre_existing_work_folder_and_keeps_its_contents()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("workspace-refusal");
        string dataRoot = Path.Combine(caseDirectory, "data");
        string workRoot = Path.Combine(dataRoot, "work", "00000000-0000-0000-0000-000000000002");
        Directory.CreateDirectory(workRoot);
        string sentinel = Path.Combine(workRoot, "sentinel.txt");
        File.WriteAllText(sentinel, "keep me");
        var workspace = new ConversionWorkspace(dataRoot);

        ImportFailedException failure = Assert.Throws<ImportFailedException>(
            () => workspace.CreateConversionTree("00000000-0000-0000-0000-000000000002"));

        Assert.Equal(
            $"Conversion work folder already exists, refusing to overwrite: {workRoot}",
            failure.Message);
        Assert.True(File.Exists(sentinel));
    }

    [Fact]
    public void Work_tree_answers_every_path_from_its_own_root()
    {
        string workRoot = Path.Combine(Path.GetTempPath(), "stonetext-layout", "conv");
        ConversionWorkTree tree = ConversionWorkTree.Open(workRoot);

        Assert.Equal(Path.Combine(tree.Root, "tmp"), tree.Temp);
        Assert.Equal(Path.Combine(tree.Root, "analysis"), tree.AnalysisDirectory);
        Assert.Equal(Path.Combine(tree.Root, "analysis", "epub"), tree.Extraction);
        Assert.Equal(Path.Combine(tree.Root, "analysis", "input.json"), tree.Analysis.InputFile);
        Assert.Equal(Path.Combine(tree.Root, "analysis", "output"), tree.Analysis.OutputDirectory);
        Assert.Equal(Path.Combine(tree.Root, "analysis", "result.json"), tree.Analysis.ResultFile);
        Assert.Equal(Path.Combine(tree.Root, "native"), tree.Native);
        Assert.Equal(Path.Combine(tree.Root, "native", "chunk-000000.mp3"), tree.NativeAudio("chunk-000000", "mp3"));
        Assert.Equal(Path.Combine(tree.Root, "native", "chunk-000000.json"), tree.NativeRecord("chunk-000000"));
        Assert.Equal(Path.Combine(tree.Root, "snapshot.json"), tree.Snapshot);
        Assert.Equal(Path.Combine(tree.Root, "recovery.json"), tree.Recovery);
        Assert.Equal(Path.Combine(tree.Root, "tmp", "scratch"), tree.At("tmp", "scratch"));
    }

    [Fact]
    public void Preview_file_naming_carries_generation_voice_id_and_the_provider_container()
    {
        ConversionWorkTree tree = ConversionWorkTree.Open(Path.Combine(Path.GetTempPath(), "stonetext-layout", "conv"));

        Assert.Equal(
            Path.Combine(tree.Root, "preview", "preview-7-edge-female-neutral.mp3"),
            tree.PreviewFile(7, "edge-female-neutral", "mp3"));
        Assert.Equal(
            Path.Combine(tree.Root, "preview", "preview-7-phonon-female-neutral.wav"),
            tree.PreviewFile(7, "phonon-female-neutral", "wav"));
    }
}
