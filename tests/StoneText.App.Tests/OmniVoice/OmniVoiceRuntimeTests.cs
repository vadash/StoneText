using System.Security.Cryptography;
using System.Text;
using StoneText.App.OmniVoice;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.OmniVoice;

/// <summary>
/// The staged runtime facts come from the worker manifest's own omnivoice section: the revision
/// hashes that section's raw bytes, so any staging change moves it, and the model revision is the
/// snapshot the worker loads. A missing file or section reports the runtime as unpublished instead
/// of inventing one, and only this reader interprets that section.
/// </summary>
public sealed class OmniVoiceRuntimeTests
{
    private const string Section = """{"provider": "omnivoice", "modelRevision": "c5fdb5ccb189668d56333f77ba2629f4cd7535f4"}""";

    [Fact]
    public void Read_hashes_the_manifest_section_and_reads_the_model_revision()
    {
        string directory = WorkPaths.NewCaseDirectory("omnivoice-runtime");
        File.WriteAllText(
            Path.Combine(directory, "worker-manifest.json"),
            $$"""
            {
              "omnivoice": {{Section}},
              "booknlp": {"provider": "booknlp"}
            }
            """,
            new UTF8Encoding(false));

        OmniVoiceRuntime runtime = OmniVoiceRuntime.Read(directory);

        Assert.Equal(
            "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Section))),
            runtime.RuntimeRevision);
        Assert.Equal("c5fdb5ccb189668d56333f77ba2629f4cd7535f4", runtime.ModelRevision);
    }

    [Fact]
    public void A_manifest_without_the_section_is_unpublished()
    {
        string directory = WorkPaths.NewCaseDirectory("omnivoice-runtime-absent");
        File.WriteAllText(
            Path.Combine(directory, "worker-manifest.json"),
            """{"booknlp": {"provider": "booknlp"}}""",
            new UTF8Encoding(false));

        OmniVoiceRuntime runtime = OmniVoiceRuntime.Read(directory);

        Assert.Equal("unpublished", runtime.RuntimeRevision);
        Assert.Null(runtime.ModelRevision);
    }

    [Fact]
    public void A_missing_manifest_is_unpublished()
    {
        OmniVoiceRuntime runtime = OmniVoiceRuntime.Read(WorkPaths.NewCaseDirectory("omnivoice-runtime-missing"));

        Assert.Equal("unpublished", runtime.RuntimeRevision);
        Assert.Null(runtime.ModelRevision);
    }

    [Fact]
    public void A_malformed_manifest_is_unpublished_instead_of_crashing_startup()
    {
        string directory = WorkPaths.NewCaseDirectory("omnivoice-runtime-malformed");
        File.WriteAllText(
            Path.Combine(directory, "worker-manifest.json"), "{ not json", new UTF8Encoding(false));

        OmniVoiceRuntime runtime = OmniVoiceRuntime.Read(directory);

        Assert.Equal("unpublished", runtime.RuntimeRevision);
        Assert.Null(runtime.ModelRevision);
    }
}
