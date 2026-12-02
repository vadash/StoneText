using System.Linq;
using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The deterministic comparison core used by candidate pairing: case-folded, FormC-normalized,
/// punctuation-free, with one leading "the " removed.
/// </summary>
public sealed class GroundedLinkerTests
{
    [Fact]
    public void Normalize_core_composes_equivalent_unicode_forms()
    {
        Assert.Equal("café", GroundedLinker.NormalizeCore("Cafe\u0301"));
    }

    [Theory]
    [InlineData("Fan", "Brother Fan")]
    [InlineData("Brother Fan", "Fan")]
    [InlineData("Ava", "Ava Bernstein")]
    [InlineData("Kai", "Kai Smith")]
    public void Short_whole_name_token_pairs_a_proper_cluster(string left, string right)
    {
        GroundedCandidate candidate = Assert.Single(GroundedLinker.BuildCandidates(
            [Cluster(0, left, 0), Cluster(1, right, 1)]));

        Assert.Equal(GroundedTrigger.ShortToken, candidate.Trigger);
    }

    [Theory]
    [InlineData("Fan", "Fantasy")]
    [InlineData("Sol", "Consol")]
    [InlineData("X", "Xavier")]
    [InlineData("Sir", "Sir Alfred")]
    public void Short_trigger_requires_a_whole_non_title_token(string left, string right) =>
        Assert.Empty(GroundedLinker.BuildCandidates([Cluster(0, left, 0), Cluster(1, right, 1)]));

    [Fact]
    public void Short_trigger_requires_both_clusters_proper() =>
        Assert.Empty(GroundedLinker.BuildCandidates(
            [Cluster(0, "Guard", 0, proper: false), Cluster(1, "Guard Captain", 1, proper: false)]));

    [Fact]
    public void Short_trigger_skips_a_shared_block_pair() =>
        Assert.Empty(GroundedLinker.BuildCandidates(
            [Cluster(0, "Fan", 0), Cluster(1, "Brother Fan", 0)]));

    [Fact]
    public void Short_token_ranks_below_token()
    {
        IReadOnlyList<GroundedCandidate> candidates = GroundedLinker.BuildCandidates(
            [
                Cluster(0, "Fan", 0),
                Cluster(1, "Brother Fan", 1),
                Cluster(2, "Mara", 2),
                Cluster(3, "Mara Stone", 3),
            ]);

        Assert.Equal(
            [GroundedTrigger.Token, GroundedTrigger.ShortToken],
            candidates.Select(candidate => candidate.Trigger));
    }

    [Fact]
    public void Stage_two_renders_short_token_as_token()
    {
        GroundedCandidate candidate = Assert.Single(GroundedLinker.BuildCandidates(
            [Cluster(0, "Fan", 0), Cluster(1, "Brother Fan", 1)]));

        Assert.Equal(GroundedTrigger.ShortToken, candidate.Trigger);
        Assert.Contains("\"trigger\":\"token\"", StageTwoPrompt.BuildPairsJson([candidate]));
    }

    private static SpeakerCluster Cluster(
        int ordinal,
        string name,
        int blockIndex,
        bool proper = true)
    {
        var cluster = new SpeakerCluster(ordinal, name.ToLowerInvariant(), isSystem: false, isFoldable: true);
        cluster.Add(
            new StageOneOccurrence(
                blockIndex,
                ordinal,
                "S" + ordinal,
                name,
                [],
                [],
                "female",
                false,
                [0],
                ["sample"],
                [new SourceSpan(ordinal, 0, 1)],
                Proper: proper),
            ordinal);
        return cluster;
    }
}
