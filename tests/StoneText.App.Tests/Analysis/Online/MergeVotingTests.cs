using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The merge vote at the online-analysis seam: five scripted votes elect the edgetts
/// consensus groups, a lone pair merges nothing, the most-voted keep wins, gender tags
/// pass through untouched, failed votes are replaced, and fewer than two surviving votes
/// keep the original characters.
/// </summary>
public sealed class MergeVotingTests
{
    [Fact]
    public async Task Five_votes_on_the_canned_list_reproduce_the_edgetts_response_groups()
    {
        IReadOnlyList<OnlineCharacter> merged =
            await MergeVoting.MergeAsync(CannedCharacters, (_, _) => Task.FromResult<string?>(CannedMergesJson), parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Equal(30, merged.Count);
        Assert.Equal(
            ["Simon Belias", "Diamante Collodi", "Elsa Nightingale", "Ludwig Bert", "Fake Carlo", "Fake Coil"],
            merged.Take(6).Select(character => character.CanonicalName).ToArray());
        Assert.Equal(
            ["Simon Belias", "Simon", "Mr. Belias", "Your Majesty", "Simon Magnos", "the Overlord", "prophet"],
            ByName(merged, "Simon Belias").Variations.ToArray());
        Assert.Equal(
            ["Diamante Collodi", "Diamante", "their host", "my diamond"],
            ByName(merged, "Diamante Collodi").Variations.ToArray());
        Assert.Equal(
            ["Elsa Nightingale", "a viper", "Silk", "Velvet", "Elsa", "spider", "Assassin", "sisters", "the Rogue", "The Rogue"],
            ByName(merged, "Elsa Nightingale").Variations.ToArray());
        Assert.Equal(
            ["Ludwig Bert", "Bert", "Mr. Bert", "puppet"],
            ByName(merged, "Ludwig Bert").Variations.ToArray());
        Assert.Equal(
            ["Fake Carlo", "Carlo of Muse", "the man", "the puppet", "the Carlo impostor", "the false Crafter", "one of the two Carlos", "the other duplicate", "Carlos", "the puppet Carlo", "fake Carlo", "puppet Crafter"],
            ByName(merged, "Fake Carlo").Variations.ToArray());
        Assert.Equal(
            ["Fake Coil", "Jym Coil", "the Coil impostor", "the fake Coil", "Jym", "Coil", "the man", "the inventor", "her husband", "his husband", "Mr. Coil"],
            ByName(merged, "Fake Coil").Variations.ToArray());
        Assert.Equal("female", ByName(merged, "System").Gender);
        Assert.Empty(ByName(merged, "System").Variations);
    }

    [Fact]
    public async Task Viewpoint_chapters_union_through_the_merge_fold()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Erf", ["Erf"], "female") { ViewpointChapters = [2] },
            new("Protagonist", ["Protagonist"], "male") { ViewpointChapters = [1, 3] },
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[[0,1]]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None,
            chapterText: "Erf met the Protagonist.");

        OnlineCharacter only = Assert.Single(merged);
        Assert.Equal("Erf", only.CanonicalName);
        Assert.Equal([1, 2, 3], only.ViewpointChapters.ToArray());
    }

    [Fact]
    public async Task Banned_pronoun_variations_never_reach_the_merge_prompt_or_the_merged_roster()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Sulla", ["Sulla", "he", " him ", "the general"], "male"),
            new("Erf", ["Erf", "she", "her"], "female"),
        ];
        List<string> prompts = [];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(characters, (prompt, temp) =>
        {
            prompts.Add(string.Join("\n", prompt.Select(message => message.Content)));
            return Task.FromResult<string?>( """{"merges":[]}""");
        }, parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Equal(2, merged.Count);
        Assert.All(prompts, prompt => Assert.DoesNotContain("\"he\"", prompt, StringComparison.OrdinalIgnoreCase));
        Assert.All(prompts, prompt => Assert.DoesNotContain("\"him\"", prompt, StringComparison.OrdinalIgnoreCase));
        Assert.All(prompts, prompt => Assert.DoesNotContain("\"she\"", prompt, StringComparison.OrdinalIgnoreCase));
        Assert.All(prompts, prompt => Assert.DoesNotContain("\"her\"", prompt, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(["Sulla", "the general"], merged[0].Variations.ToArray());
        Assert.Equal(["Erf"], merged[1].Variations.ToArray());
    }

    [Fact]
    public async Task Shared_pronoun_no_longer_merges_two_characters()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Sulla", ["Sulla", "he"], "male"),
            new("Erf", ["Erf", "he"], "male"),
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(characters, (prompt, temp) =>
        {
            bool sharedPronoun = prompt.Any(message =>
                message.Content.Contains("variations: [\"he\"", StringComparison.Ordinal)
                || message.Content.Contains("\"Sulla\",\"he\"", StringComparison.Ordinal)
                || message.Content.Contains("\"Erf\",\"he\"", StringComparison.Ordinal));
            return Task.FromResult<string?>(sharedPronoun ? """{"merges":[[0,1]]}""" : """{"merges":[]}""");
        }, parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Equal(2, merged.Count);
        Assert.Equal(["Sulla"], merged[0].Variations.ToArray());
        Assert.Equal(["Erf"], merged[1].Variations.ToArray());
    }

    [Fact]
    public async Task Canonical_election_prefers_the_fuller_proper_name_over_the_keep_vote()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Alexander Gray", ["Alexander Gray", "Alex"], "male"),
            new("Alex", ["Alex"], "male"),
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[[1,0]]}"""), parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Single(merged);
        Assert.Equal("Alexander Gray", merged[0].CanonicalName);
    }

    [Fact]
    public async Task Role_label_canonical_is_demoted_below_a_proper_name()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Protagonist", ["Protagonist", "Erf"], "male"),
            new("Erf", ["Erf"], "male"),
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[[0,1]]}"""), parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Single(merged);
        Assert.Equal("Erf", merged[0].CanonicalName);
    }

    [Fact]
    public async Task Canonical_score_counts_chapter_frequency()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Bo", ["Bo"], "male"),
            new("Bartholomew", ["Bartholomew"], "male"),
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[[1,0]]}"""), parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None,
            chapterText: "Bo nodded. Bo spoke. Bo left. Bo smiled.");

        Assert.Single(merged);
        Assert.Equal("Bo", merged[0].CanonicalName);
    }

    [Fact]
    public async Task Canonical_score_ties_go_to_the_longest_name()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Ann", ["Ann"], "female"),
            new("Anne", ["Anne"], "female"),
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[[0,1]]}"""), parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Single(merged);
        Assert.Equal("Anne", merged[0].CanonicalName);
    }

    [Fact]
    public async Task Canonical_score_ties_stay_with_the_first_seen_name()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Ann", ["Ann"], "female"),
            new("Bob", ["Bob"], "male"),
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[[1,0]]}"""), parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Single(merged);
        Assert.Equal("Ann", merged[0].CanonicalName);
    }

    [Fact]
    public async Task A_pair_in_only_one_vote_merges_nothing()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Alexander Gray", ["Alexander Gray", "Alex"], "male"),
            new("Mary", ["Mary"], "female"),
        ];
        int calls = 0;

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(characters, (prompt, temp) =>
        {
            calls++;
            return Task.FromResult<string?>(calls == 1 ? """{"merges":[[0,1]]}""" : """{"merges":[]}""");
        }, parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Equal(2, merged.Count);
        Assert.Equal("Alexander Gray", merged[0].CanonicalName);
        Assert.Equal("Mary", merged[1].CanonicalName);
    }

    [Fact]
    public async Task Canonical_election_ignores_the_voted_keep_index()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Alex", ["Alex"], "male"),
            new("Alexander Gray", ["Alexander Gray", "Alex"], "male"),
        ];
        int calls = 0;

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(characters, (prompt, temp) =>
        {
            calls++;
            return Task.FromResult<string?>(calls <= 3 ? """{"merges":[[1,0]]}""" : """{"merges":[[0,1]]}""");
        }, parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Single(merged);
        Assert.Equal("Alexander Gray", merged[0].CanonicalName);
        Assert.Equal(["Alexander Gray", "Alex"], merged[0].Variations.ToArray());
    }

    [Fact]
    public async Task Proper_name_keep_absorbs_the_descriptor_row()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Alexander Gray", ["Alexander Gray", "Alex"], "male"),
            new("Alex", ["Alex", "the clerk"], "male"),
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[[0,1]]}"""), parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Single(merged);
        Assert.Equal("Alexander Gray", merged[0].CanonicalName);
        Assert.Equal(["Alexander Gray", "Alex", "the clerk"], merged[0].Variations.ToArray());
        Assert.Equal("male", merged[0].Gender);
    }

    [Fact]
    public async Task Female_survives_a_merge_and_unknown_stays_unknown()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("System", ["System"], "female"),
            new("Interface", ["Interface"], "unknown"),
            new("Tower", ["the Tower's voice"], "unknown"),
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[[0,1]]}"""), parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Equal(2, merged.Count);
        Assert.Equal("Interface", merged[0].CanonicalName);
        Assert.Equal("female", merged[0].Gender);
        Assert.Equal(["Interface"], merged[0].Variations.ToArray());
        Assert.Equal("unknown", merged[1].Gender);
    }

    [Fact]
    public async Task Failed_votes_are_replaced_by_fresh_temps_until_the_quota_fills()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Alexander Gray", ["Alexander Gray", "Alex"], "male"),
            new("Alex", ["Alex"], "male"),
        ];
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
        Assert.Equal("Alexander Gray", merged[0].CanonicalName);
        Assert.Equal(7, calls);
        Assert.Equal(seenTemps.Count, seenTemps.Distinct().Count());
    }

    [Fact]
    public async Task No_surviving_votes_returns_the_original_characters()
    {
        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            CannedCharacters,
            (_, _) => Task.FromResult<string?>(null), parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Equal(CannedCharacters.Count, merged.Count);
        Assert.Equal(CannedCharacters.Select(character => character.CanonicalName).ToArray(), merged.Select(character => character.CanonicalName).ToArray());
    }

    [Fact]
    public async Task Three_surviving_votes_meet_quorum()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Alexander Gray", ["Alexander Gray", "Alex"], "male"),
            new("Alex", ["Alex"], "male"),
        ];
        int calls = 0;

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(characters, (prompt, temp) =>
        {
            calls++;
            return calls <= 3
                ? Task.FromResult<string?>( """{"merges":[[0,1]]}""")
                : Task.FromResult<string?>(null);
        }, parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Single(merged);
        Assert.Equal("Alexander Gray", merged[0].CanonicalName);
    }

    [Fact]
    public async Task Two_surviving_votes_miss_quorum_and_keep_the_input_characters()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Alexander Gray", ["Alexander Gray", "Alex"], "male"),
            new("Alex", ["Alex"], "male"),
        ];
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
            new("Alexander Gray", ["Alexander Gray", "Alex"], "male"),
            new("Alex", ["Alex"], "male"),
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
            new("Alexander Gray", ["Alexander Gray", "Alex"], "male"),
            new("Alex", ["Alex"], "male"),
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
        int calls = 0;

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            CannedCharacters,
            (prompt, temp) =>
            {
                calls++;
                if (calls == 1)
                {
                    return Task.FromResult<string?>(CannedMergesJson);
                }

                throw new InvalidOperationException("vote blew up");
            },
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.Equal(CannedCharacters.Count, merged.Count);
        Assert.Equal("Simon", merged[2].CanonicalName);
    }

    private static OnlineCharacter ByName(IReadOnlyList<OnlineCharacter> characters, string name) =>
        characters.Single(character => character.CanonicalName == name);

    private const string CannedMergesJson = """{"merges":[[2,4],[9,13],[10,18,20],[19,21],[28,32],[5,29]]}""";

    private static readonly IReadOnlyList<OnlineCharacter> CannedCharacters =
    [
        new("Voltobauta", ["Voltobauta", "the Necromancer", "the vampire captain", "the pirate king"], "male"),
        new("Captain Peter", ["Captain Peter", "Peter", "the captain"], "male"),
        new("Simon", ["Simon", "Simon Belias", "Mr. Belias", "Your Majesty", "master", "Simon Magnos", "I", "he", "him", "his", "the Overlord", "prophet"], "male"),
        new("Magda", ["Magda", "the woman", "Miss Magda", "his wife", "her", "Magda Florenz", "she", "wife"], "female"),
        new("Simon Belias", ["Simon Belias", "Simon", "you"], "male"),
        new("Jym Coil", ["Jym Coil", "Jym", "Coil", "the man", "the inventor", "her husband", "his husband", "Mr. Coil", "sir"], "male"),
        new("Shopkeeper", ["Shopkeeper", "the man"], "unknown"),
        new("Study Writer", ["Study Writer", "they"], "unknown"),
        new("Shabram", ["Shabram", "she", "her", "Mom", "spymistress"], "female"),
        new("Diamante Collodi", ["Diamante Collodi", "Diamante", "their host", "my diamond"], "male"),
        new("Velvet", ["Velvet", "Elsa", "Elsa Nightingale", "she", "her", "spider", "Assassin", "hers"], "female"),
        new("Agrat", ["Agrat", "Her", "she", "her", "Agrat Bat Mahlat", "archfiend Agrat Bat Mahlat"], "female"),
        new("Imp", ["one of the imps", "imp", "Imp", "the demon", "he", "him"], "male"),
        new("Diamante", ["Diamante"], "male"),
        new("Hector", ["Hector"], "unknown"),
        new("Duchar", ["Duchar", "the undead"], "male"),
        new("Cassandra", ["Cassandra"], "female"),
        new("Hyde Stevenson", ["Hyde Stevenson", "the man", "the puppet man", "Stevenson"], "male"),
        new("Elsa Nightingale", ["Elsa Nightingale", "a viper", "Silk"], "female"),
        new("Ludwig Bert", ["Ludwig Bert", "Bert", "Mr. Bert"], "male"),
        new("Silk", ["Silk", "she", "her", "sisters", "hers", "the Rogue", "The Rogue"], "female"),
        new("Bert", ["Bert", "Ludwig Bert", "puppet"], "male"),
        new("Aleph", ["Aleph"], "unknown"),
        new("Chrom Cruak", ["Chrom Cruak"], "unknown"),
        new("Peter Wonder", ["Peter Wonder", "Wonder", "he", "him"], "male"),
        new("Eole", ["Eole", "Lady Eole", "she", "her"], "female"),
        new("Aegio", ["Aegio", "he", "him", "son", "boy"], "male"),
        new("Gentleman", ["Gentleman", "the gentleman", "older, well-dressed gentleman"], "male"),
        new("Fake Carlo", ["Fake Carlo", "Carlo of Muse", "the man", "the puppet", "the Carlo impostor", "the false Crafter", "one of the two Carlos", "the other duplicate"], "male"),
        new("Fake Coil", ["Fake Coil", "Jym Coil", "the Coil impostor", "the fake Coil"], "male"),
        new("Silk and Velvet", ["Silk and Velvet", "the twins"], "female"),
        new("System", ["System"], "female"),
        new("Carlos", ["Carlos", "one of the two Carlos", "the puppet Carlo", "fake Carlo", "puppet Crafter"], "unknown"),
        new("Tower", ["the voice in the walls", "the Tower's voice", "the Godmind of the Mechanical Tower", "the Crafter Archetype"], "unknown"),
        new("Gear Champion", ["Gear Champion", "the machine", "colossal humanoid form"], "unknown"),
        new("Phul", ["Phul", "Dark Eidolon", "syncretic Dark Eidolon"], "unknown"),
        new("Scientist", ["Scientist", "one of the scientists", "another", "human scientists"], "unknown"),
    ];
}
