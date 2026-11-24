using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The internal merge-vote mechanics: quorum and pair thresholds, malformed-vote replacement,
/// failed-vote retry temperatures, bounded fan-out, fixed temperature, and survivor behavior.
/// Observable roster, span, canonical-name, gender, and viewpoint outcomes belong to the
/// OnlineAnalysisRunner chapter seam.
/// </summary>
public sealed class MergeVotingTests
{

    [Fact]
    public async Task Missed_quorum_keeps_the_pre_merged_roster()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Sykora", ["Majesty", "Batty", "Princess Sykora", "dove"], "female"),
            new("Princess Sykora", ["Sykora", "Kora", "Wen"], "female"),
            new("Ann", ["Ann"], "female"),
        ];
        characters = [.. characters, .. characters];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>(null),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None,
            chapterText: "Sykora spoke. Sykora left.");

        Assert.Equal(["Sykora", "Ann"], merged.Select(character => character.CanonicalName).ToArray());
        Assert.Contains("Batty", merged.Single(character => character.CanonicalName == "Sykora").Variations);
    }

    [Fact]
    public async Task Malformed_groups_are_dropped_and_the_valid_group_still_counts()
    {
        IReadOnlyList<OnlineCharacter> characters = [.. VotePair(), new("Cy", ["Cy"], "male")];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>(
                """{"merges":[[0,1],[2],[-1,2],["x",1],5]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.Equal(["Ann", "Cy"], merged.Select(character => character.CanonicalName).ToArray());
    }

    [Fact]
    public async Task A_vote_of_only_malformed_groups_still_fails()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Ann", ["Ann"], "female"),
            new("Bob", ["Bob"], "male"),
        ];
        int calls = 0;

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(characters, (prompt, temp) =>
        {
            calls++;
            return Task.FromResult<string?>("""{"merges":[[0],[1],[-1,0],5]}""");
        }, parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Equal(2, merged.Count);
        Assert.True(calls > 5, $"all-malformed votes must be replaced; {calls} attempts ran");
    }

    [Theory]
    [InlineData(1, 1, false)]
    [InlineData(2, 2, false)]
    [InlineData(3, 3, true)]
    [InlineData(1, 5, false)]
    [InlineData(2, 5, false)]
    [InlineData(2, 3, true)]
    [InlineData(2, 4, true)]
    [InlineData(3, 5, true)]
    public async Task Pair_consensus_depends_on_the_surviving_vote_count(
        int agreeingVotes,
        int survivingVotes,
        bool merges)
    {
        IReadOnlyList<OnlineCharacter> characters = VotePair();
        int calls = 0;

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) =>
            {
                int call = Interlocked.Increment(ref calls);
                return Task.FromResult<string?>(
                    call <= agreeingVotes
                        ? """{"merges":[[0,1]]}"""
                        : call <= survivingVotes
                            ? """{"merges":[]}"""
                            : null);
            },
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.Equal(merges ? 1 : 2, merged.Count);
        if (merges)
        {
            Assert.Equal("Ann", merged[0].CanonicalName);
        }
        else
        {
            Assert.Equal(["Ann", "Bob"], merged.Select(character => character.CanonicalName));
        }
    }

    [Fact]
    public async Task Failed_votes_are_replaced_by_fresh_temps_until_the_quota_fills()
    {
        IReadOnlyList<OnlineCharacter> characters = VotePair();
        List<double> seenTemps = [];
        int calls = 0;

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(characters, (prompt, temp) =>
        {
            calls++;
            seenTemps.Add(temp);
            if (calls == 1)
            {
                throw new InvalidOperationException("vote blew up");
            }

            if (calls == 2)
            {
                return Task.FromResult<string?>(null);
            }

            return Task.FromResult<string?>( """{"merges":[[0,1]]}""");
        }, parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Single(merged);
        Assert.Equal("Ann", merged[0].CanonicalName);
        Assert.Equal(7, calls);
        Assert.Equal(seenTemps.Count, seenTemps.Distinct().Count());
    }

    [Fact]
    public async Task No_surviving_votes_returns_the_original_characters()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Ann", ["Ann"], "female"),
            new("Bob", ["Bob"], "male"),
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>(null), parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Equal(characters.Count, merged.Count);
        Assert.Equal(characters.Select(character => character.CanonicalName).ToArray(), merged.Select(character => character.CanonicalName).ToArray());
    }

    [Fact]
    public async Task Vote_fan_out_stays_within_the_parallel_cap()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Ann", ["Ann"], "female"),
            new("Bob", ["Bob"], "male"),
        ];
        int active = 0;
        int peak = 0;
        object gate = new();

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            async (prompt, temp) =>
            {
                int current = Interlocked.Increment(ref active);
                lock (gate)
                {
                    peak = Math.Max(peak, current);
                }
                try
                {
                    await Task.Delay(20, CancellationToken.None).ConfigureAwait(false);
                    return """{"merges":[]}""";
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            },
            parallel: 8,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.Equal(2, merged.Count);
        Assert.True(peak <= 8, $"vote fan-out peak {peak} exceeds cap 8");
        Assert.True(peak > 5, $"vote fan-out peak {peak} shows no overcap");
    }

    [Fact]
    public async Task Fixed_temperature_reuses_one_value_for_every_attempt()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Ann", ["Ann"], "female"),
            new("Bob", ["Bob"], "male"),
        ];
        List<double> seenTemps = [];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (prompt, temp) =>
            {
                seenTemps.Add(temp);
                return Task.FromResult<string?>( """{"merges":[]}""");
            },
            parallel: 5,
            fixedTemperature: 0.0,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.Equal(2, merged.Count);
        Assert.NotEmpty(seenTemps);
        Assert.All(seenTemps, temp => Assert.Equal(0.0, temp));
    }

    private static IReadOnlyList<OnlineCharacter> VotePair() =>
    [
        new("Ann", ["Ann", "Rex"], "female") { ExtractOutput = 0 },
        new("Bob", ["Bob", "Rex"], "male") { ExtractOutput = 1 },
        new("Ann", ["Ann", "Rex"], "female") { ExtractOutput = 2 },
    ];
}
