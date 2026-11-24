using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Smoke;

/// <summary>
/// The smoke run-directory marker: a data root beside an evidence folder resolves the newest
/// run directory, while absent or empty evidence resolves nothing.
/// </summary>
public sealed class SmokeVisualProofTests
{
    [Fact]
    public void Data_root_without_an_evidence_sibling_resolves_nothing()
    {
        string root = WorkPaths.NewCaseDirectory("smoke-proof-no-evidence");

        Assert.Null(SmokeVisualProof.TryResolveRunDirectory(Path.Combine(root, "data")));
    }

    [Fact]
    public void Data_root_beside_evidence_resolves_the_newest_run_directory()
    {
        string root = WorkPaths.NewCaseDirectory("smoke-proof-runs");
        string evidence = Path.Combine(root, "evidence");
        string older = Path.Combine(evidence, "20261114-000000-aaaaaaaa");
        string newer = Path.Combine(evidence, "20261115-000000-bbbbbbbb");
        Directory.CreateDirectory(older);
        Directory.CreateDirectory(newer);
        Directory.SetCreationTimeUtc(older, new DateTime(2026, 11, 14, 0, 0, 0, DateTimeKind.Utc));
        Directory.SetCreationTimeUtc(newer, new DateTime(2026, 11, 15, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(newer, SmokeVisualProof.TryResolveRunDirectory(Path.Combine(root, "tag-data")));
    }

    [Fact]
    public void Empty_evidence_folder_resolves_nothing()
    {
        string root = WorkPaths.NewCaseDirectory("smoke-proof-empty");
        Directory.CreateDirectory(Path.Combine(root, "evidence"));

        Assert.Null(SmokeVisualProof.TryResolveRunDirectory(Path.Combine(root, "data")));
    }

}

