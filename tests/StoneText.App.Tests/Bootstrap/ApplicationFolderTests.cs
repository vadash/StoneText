using System.Security.Cryptography;
using System.Text;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Bootstrap;

/// <summary>
/// The application folder's runtime identity is the worker manifest itself: published bytes hash
/// into "sha256:&lt;hex&gt;", and a folder that stages no manifest reports that it published no
/// revision. Nothing else about the folder is asserted here; a missing asset is a use-time failure.
/// </summary>
public sealed class ApplicationFolderTests
{
    [Fact]
    public void WorkerRevision_is_the_manifest_hash_when_the_manifest_is_present()
    {
        string root = WorkPaths.NewCaseDirectory("application-folder-revision");
        byte[] manifest = Encoding.UTF8.GetBytes(
            """{"booknlp": {"provider": "booknlp"}, "omnivoice": {"provider": "omnivoice"}}""");
        File.WriteAllBytes(Path.Combine(root, "worker-manifest.json"), manifest);

        ApplicationFolder folder = ApplicationFolder.Open(root);

        Assert.Equal(
            "sha256:" + Convert.ToHexStringLower(SHA256.HashData(manifest)),
            folder.WorkerRevision);
    }

    [Fact]
    public void WorkerRevision_is_unpublished_when_the_manifest_is_absent()
    {
        string root = WorkPaths.NewCaseDirectory("application-folder-unpublished");

        ApplicationFolder folder = ApplicationFolder.Open(root);

        Assert.Equal("unpublished", folder.WorkerRevision);
    }
}
