using StoneText.App.BookProcessing;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Workspace;

/// <summary>
/// Layout contract of the conversion workspace: one import owns exactly one work tree under the
/// DATA root, with exactly four areas, and every work-tree path consumers use is computed here.
/// </summary>
public sealed class ConversionWorkspaceLayoutTests
{
    private static readonly string[] WorkAreas = ["analysis", "native", "tmp", "preview"];

    private static readonly string[] SortedWorkAreas = ["analysis", "native", "preview", "tmp"];

    [Fact]
    public void CreateConversionTree_creates_exactly_the_four_areas_under_data_work_id()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("workspace-layout");
        string dataRoot = Path.Combine(caseDirectory, "data");
        var workspace = new ConversionWorkspace(dataRoot);

        string workRoot = workspace.CreateConversionTree("00000000-0000-0000-0000-000000000001");

        Assert.Equal(Path.Combine(dataRoot, "work"), workspace.WorkParent);
        Assert.Equal(Path.Combine(workspace.WorkParent, "00000000-0000-0000-0000-000000000001"), workRoot);
        Assert.Equal(WorkAreas, ConversionWorkspace.WorkAreas);
        Assert.Equal(
            SortedWorkAreas,
            Directory.GetDirectories(workRoot).Select(Path.GetFileName).OrderBy(name => name).ToArray());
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
    public void Work_tree_paths_are_computed_from_the_layout_constants()
    {
        string workRoot = Path.Combine("data", "work", "conv");

        Assert.Equal(Path.Combine(workRoot, "tmp"), ConversionWorkspace.TempPath(workRoot));
        Assert.Equal(Path.Combine(workRoot, "analysis", "epub"), ConversionWorkspace.ExtractionDirectory(workRoot));
        ConversionWorkspace.AnalysisLocations paths = ConversionWorkspace.AnalysisPaths(workRoot);
        Assert.Equal(Path.Combine(workRoot, "analysis", "input.json"), paths.InputFile);
        Assert.Equal(Path.Combine(workRoot, "analysis", "output"), paths.OutputDirectory);
        Assert.Equal(Path.Combine(workRoot, "analysis", "result.json"), paths.ResultFile);
    }

    [Fact]
    public void Preview_file_naming_carries_generation_and_voice_id()
    {
        string workRoot = Path.Combine("data", "work", "conv");

        Assert.Equal(
            Path.Combine(workRoot, "preview", "preview-7-edge-female-neutral.mp3"),
            ConversionWorkspace.PreviewFilePath(workRoot, 7, "edge-female-neutral"));
    }
}
