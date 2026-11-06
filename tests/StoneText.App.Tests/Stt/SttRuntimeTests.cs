using System.Security.Cryptography;
using System.Text;
using StoneText.App.Stt;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Stt;

/// <summary>
/// The staged runtime facts come from the worker manifest's own stt section: the revision
/// hashes that section's raw bytes, so any staging change moves it, and the model revision is
/// the snapshot the worker loads. A missing file or section reports the runtime as unpublished
/// instead of inventing one, and only this reader interprets that section.
/// </summary>
public sealed class SttRuntimeTests
{
    private const string Section = """{"provider": "stt", "modelRevision": "ef77d90526ccd62cde3808ee70626a01e5cf83e4"}""";

    [Fact]
    public void Read_hashes_the_manifest_section_and_reads_the_model_revision()
    {
        string directory = WorkPaths.NewCaseDirectory("stt-runtime");
        File.WriteAllText(
            Path.Combine(directory, "worker-manifest.json"),
            $$"""
            {
              "stt": {{Section}},
              "booknlp": {"provider": "booknlp"}
            }
            """,
            new UTF8Encoding(false));

        SttRuntime runtime = SttRuntime.Read(directory);

        Assert.Equal(
            "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Section))),
            runtime.RuntimeRevision);
        Assert.Equal("ef77d90526ccd62cde3808ee70626a01e5cf83e4", runtime.ModelRevision);
    }

    [Fact]
    public void A_manifest_without_the_section_is_unpublished()
    {
        string directory = WorkPaths.NewCaseDirectory("stt-runtime-absent");
        File.WriteAllText(
            Path.Combine(directory, "worker-manifest.json"),
            """{"booknlp": {"provider": "booknlp"}}""",
            new UTF8Encoding(false));

        SttRuntime runtime = SttRuntime.Read(directory);

        Assert.Equal("unpublished", runtime.RuntimeRevision);
        Assert.Null(runtime.ModelRevision);
    }

    [Fact]
    public void A_missing_manifest_is_unpublished()
    {
        SttRuntime runtime = SttRuntime.Read(WorkPaths.NewCaseDirectory("stt-runtime-missing"));

        Assert.Equal("unpublished", runtime.RuntimeRevision);
        Assert.Null(runtime.ModelRevision);
    }

    [Fact]
    public void A_malformed_manifest_is_unpublished_instead_of_crashing_startup()
    {
        string directory = WorkPaths.NewCaseDirectory("stt-runtime-malformed");
        File.WriteAllText(
            Path.Combine(directory, "worker-manifest.json"), "{ not json", new UTF8Encoding(false));

        SttRuntime runtime = SttRuntime.Read(directory);

        Assert.Equal("unpublished", runtime.RuntimeRevision);
        Assert.Null(runtime.ModelRevision);
    }
}
