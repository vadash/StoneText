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
    public async Task A_pair_in_only_one_vote_merges_nothing()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Ann", ["Ann", "Rex"], "female"),
            new("Ann", ["Ann", "Rex"], "female"),
            new("Mary", ["Mary", "Rex"], "female"),
        ];
        int calls = 0;

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(characters, (prompt, temp) =>
        {
            calls++;
            return Task.FromResult<string?>(calls == 1 ? """{"merges":[[0,1]]}""" : """{"merges":[]}""");
        }, parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Equal(2, merged.Count);
        Assert.Equal("Ann", merged[0].CanonicalName);
        Assert.Equal("Mary", merged[1].CanonicalName);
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

    [Fact]
    public async Task A_pair_in_two_of_five_votes_does_not_merge()
    {
        IReadOnlyList<OnlineCharacter> characters = VotePair();
        int calls = 0;

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(characters, (prompt, temp) =>
        {
            calls++;
            return Task.FromResult<string?>(calls <= 2 ? """{"merges":[[0,1]]}""" : """{"merges":[]}""");
        }, parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Equal(2, merged.Count);
        Assert.Equal("Ann", merged[0].CanonicalName);
        Assert.Equal("Bob", merged[1].CanonicalName);
    }

    [Fact]
    public async Task A_pair_in_two_of_three_votes_merges()
    {
        IReadOnlyList<OnlineCharacter> characters = VotePair();
        int calls = 0;

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(characters, (prompt, temp) =>
        {
            calls++;
            if (calls <= 2)
            {
                return Task.FromResult<string?>("""{"merges":[[0,1]]}""");
            }

            return Task.FromResult<string?>(calls == 3 ? """{"merges":[]}""" : null);
        }, parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Single(merged);
        Assert.Equal("Ann", merged[0].CanonicalName);
    }

    [Fact]
    public async Task A_pair_in_two_of_four_votes_merges()
    {
        IReadOnlyList<OnlineCharacter> characters = VotePair();
        int calls = 0;

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(characters, (prompt, temp) =>
        {
            calls++;
            if (calls <= 2)
            {
                return Task.FromResult<string?>("""{"merges":[[0,1]]}""");
            }

            return Task.FromResult<string?>(calls <= 4 ? """{"merges":[]}""" : null);
        }, parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Single(merged);
        Assert.Equal("Ann", merged[0].CanonicalName);
    }

    [Fact]
    public async Task A_pair_in_three_of_five_votes_merges()
    {
        IReadOnlyList<OnlineCharacter> characters = VotePair();
        int calls = 0;

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(characters, (prompt, temp) =>
        {
            calls++;
            return Task.FromResult<string?>(calls <= 3 ? """{"merges":[[0,1]]}""" : """{"merges":[]}""");
        }, parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Single(merged);
        Assert.Equal("Ann", merged[0].CanonicalName);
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
    public async Task Three_surviving_votes_meet_quorum()
    {
        IReadOnlyList<OnlineCharacter> characters = VotePair();
        int calls = 0;

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(characters, (prompt, temp) =>
        {
            calls++;
            return calls <= 3
                ? Task.FromResult<string?>( """{"merges":[[0,1]]}""")
                : Task.FromResult<string?>(null);
        }, parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Single(merged);
        Assert.Equal("Ann", merged[0].CanonicalName);
    }

    [Fact]
    public async Task Two_surviving_votes_miss_quorum_and_keep_the_input_characters()
    {
        IReadOnlyList<OnlineCharacter> characters = VotePair();
        int calls = 0;

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(characters, (prompt, temp) =>
        {
            calls++;
            return calls <= 2
                ? Task.FromResult<string?>( """{"merges":[[0,1]]}""")
                : Task.FromResult<string?>(null);
        }, parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Equal(2, merged.Count);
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

    [Fact]
    public async Task A_single_surviving_vote_returns_the_original_characters()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Ann", ["Ann"], "female"),
            new("Bob", ["Bob"], "male"),
        ];
        int calls = 0;

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (prompt, temp) =>
            {
                calls++;
                if (calls == 1)
                {
                    return Task.FromResult<string?>( """{"merges":[[0,1]]}""");
                }

                throw new InvalidOperationException("vote blew up");
            },
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.Equal(characters.Count, merged.Count);
        Assert.Equal("Bob", merged[1].CanonicalName);
    }

    private static IReadOnlyList<OnlineCharacter> VotePair() =>
    [
        new("Ann", ["Ann", "Rex"], "female") { ExtractOutput = 0 },
        new("Bob", ["Bob", "Rex"], "male") { ExtractOutput = 1 },
        new("Ann", ["Ann", "Rex"], "female") { ExtractOutput = 2 },
    ];
}
