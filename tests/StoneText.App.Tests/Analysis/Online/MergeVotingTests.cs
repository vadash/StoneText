using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The merge vote at the online-analysis seam: a deterministic token-link prepass shrinks
/// the candidate roster before five scripted votes elect the edgetts consensus groups, a
/// lone pair merges nothing, the most-voted keep wins, gender tags pass through untouched,
/// failed votes are replaced, and a missed quorum keeps the prepass roster. Once-claimed
/// variations never reach the prompt or a vote pair, while multi-block claims and equal
/// canonicals still count.
/// </summary>
public sealed class MergeVotingTests
{
    [Fact]
    public async Task Pre_pass_folds_the_r12a_duplicates_before_the_votes()
    {
        IReadOnlyList<OnlineCharacter> merged =
            await MergeVoting.MergeAsync(
                [.. R12Characters, .. R12Characters],
                (_, _) => Task.FromResult<string?>( """{"merges":[]}"""),
                parallel: 5,
                fixedTemperature: null,
                onVoteSettled: null,
                cancellationToken: CancellationToken.None,
                chapterText: "Sykora met Grant. Grant nodded. Sykora left. Grant smiled. Grant waved. Narika watched. Vora bowed. Vora spoke. Konia smiled.");

        Assert.Equal(
            ["Sykora", "Grant", "Baroness Arenta Konia", "Princess Narika of the Glory Banner", "Vora", "Helen", "Meena", "Ajax", "Brigadier Hyax"],
            merged.Select(character => character.CanonicalName).ToArray());
        Assert.Equal(
            ["Majesty", "Princess of the Taiikari", "Batty", "Princess Sykora", "dove", "the Princess", "Sykora", "Kora", "Wen"],
            ByName(merged, "Sykora").Variations.ToArray());
        Assert.Equal(
            ["Grantyde", "Prince Consort", "Grant Hyde", "Maekyonite", "dove", "sire", "hubby", "baby", "love", "Grant", "Grantyde of the Black Pike", "dearheart", "lover", "darling"],
            ByName(merged, "Grant").Variations.ToArray());
        Assert.Equal("female", ByName(merged, "Sykora").Gender);
        Assert.Equal("male", ByName(merged, "Grant").Gender);
    }

    [Fact]
    public async Task Token_link_folds_Sykora_and_Princess_Sykora()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Sykora", ["Majesty", "Princess of the Taiikari", "Batty", "Princess Sykora", "dove", "the Princess"], "female"),
            new("Princess Sykora", ["Sykora", "Kora", "Majesty", "Wen"], "female"),
        ];
        characters = [.. characters, .. characters];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None,
            chapterText: "Sykora spoke. Sykora left.");

        OnlineCharacter only = Assert.Single(merged);
        Assert.Equal("Sykora", only.CanonicalName);
        Assert.Contains("Princess Sykora", only.Variations);
        Assert.Contains("Kora", only.Variations);
        Assert.Equal("female", only.Gender);
    }

    [Fact]
    public async Task Token_link_folds_the_Grant_quad()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Grant", ["Grantyde", "Prince Consort", "Grant Hyde", "Maekyonite", "dove", "sire", "hubby", "baby", "love"], "male"),
            new("Grantyde", ["Grant", "Prince Consort", "Grantyde of the Black Pike"], "male"),
            new("Grantyde of Maekyon", ["Grantyde", "Grant", "Grantyde of the Black Pike"], "male"),
            new("Grant Hyde", ["Grant", "Grantyde", "dearheart", "lover", "baby", "darling"], "male"),
        ];
        characters = [.. characters, .. characters];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        OnlineCharacter only = Assert.Single(merged);
        Assert.Equal("Grantyde of Maekyon", only.CanonicalName);
        Assert.Contains("Grant", only.Variations);
        Assert.Contains("Grant Hyde", only.Variations);
        Assert.Equal("male", only.Gender);
    }

    [Fact]
    public async Task Token_link_folds_the_Konia_trio()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Arenta Konia", ["Baroness Konia", "Baroness Arenta Konia", "Konia", "snapdragon"], "female"),
            new("Baroness Konia", ["Konia", "Arenta Konia", "milady", "Baroness Arenta Konia"], "female"),
            new("Baroness Arenta Konia", ["Baroness Konia", "Konia"], "female"),
        ];
        characters = [.. characters, .. characters];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        OnlineCharacter only = Assert.Single(merged);
        Assert.Equal("Baroness Arenta Konia", only.CanonicalName);
        Assert.Contains("Arenta Konia", only.Variations);
        Assert.Contains("Baroness Konia", only.Variations);
    }

    [Fact]
    public async Task Majesty_sharers_do_not_fold()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Sykora", ["Majesty", "Princess Sykora", "Batty"], "female"),
            new("Princess Narika of the Glory Banner", ["Narika", "Majesty", "Princess Narika"], "female"),
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.Equal(
            ["Sykora", "Princess Narika of the Glory Banner"],
            merged.Select(character => character.CanonicalName).ToArray());
    }

    [Fact]
    public async Task Dove_sharers_do_not_fold()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Sykora", ["Majesty", "Princess Sykora", "dove"], "female"),
            new("Grant", ["Grantyde", "dove", "hubby"], "male"),
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.Equal(["Sykora", "Grant"], merged.Select(character => character.CanonicalName).ToArray());
    }

    [Fact]
    public async Task Lowercase_pet_names_do_not_fold()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Grant", ["Grantyde", "dove", "baby", "hubby", "love"], "male"),
            new("Sykora", ["dove", "baby", "wifey", "beloved"], "female"),
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.Equal(["Grant", "Sykora"], merged.Select(character => character.CanonicalName).ToArray());
    }

    [Fact]
    public async Task A_canonical_claim_in_one_extract_output_does_not_link()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Sykora", ["Majesty", "Princess Sykora", "Grantyde"], "female"),
            new("Grant", ["Grant", "Grantyde", "Prince Consort"], "male"),
            new("Grant", ["Grant", "Grantyde", "Prince Consort"], "male"),
            new("Grantyde", ["Grantyde", "Grant"], "male"),
            new("Grantyde", ["Grantyde", "Grant"], "male"),
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.Equal(
            ["Grantyde", "Sykora"],
            merged.Select(character => character.CanonicalName).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task A_canonical_claim_in_two_extract_outputs_links()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Sykora", ["Majesty", "Princess Sykora"], "female"),
            new("Princess Sykora", ["Sykora", "Kora"], "female"),
            new("Sykora", ["Majesty", "Princess Sykora"], "female"),
            new("Princess Sykora", ["Sykora", "Kora"], "female"),
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None,
            chapterText: "Sykora spoke. Sykora left.");

        OnlineCharacter only = Assert.Single(merged);
        Assert.Equal("Sykora", only.CanonicalName);
        Assert.Contains("Princess Sykora", only.Variations);
    }

    [Fact]
    public async Task Claims_inside_one_extract_output_count_once()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Sykora", ["Sykora", "Grantyde"], "female") { ExtractOutput = 0 },
            new("Sykora", ["Sykora", "Grantyde"], "female") { ExtractOutput = 0 },
            new("Grantyde", ["Grantyde", "Grant"], "male") { ExtractOutput = 1 },
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.Equal(
            ["Grantyde", "Sykora"],
            merged.Select(character => character.CanonicalName).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task Equal_canonicals_link_without_claim_frequency()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Vora", ["Vora"], "female"),
            new("vora", ["Vora"], "female"),
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        OnlineCharacter only = Assert.Single(merged);
        Assert.Equal("Vora", only.CanonicalName);
    }

    [Fact]
    public async Task A_single_output_Aikerim_claim_under_Protagonist_does_not_link()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Aikerim", ["Aikerim"], "female"),
            new("Domina", ["Domina", "Aikerim Adal"], "female"),
            new("Protagonist", ["Aikerim", "the Protagonist"], "unknown"),
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.Equal(
            ["Aikerim", "Domina", "Protagonist"],
            merged.Select(character => character.CanonicalName).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task A_single_output_Sulla_claim_under_Domina_does_not_link()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Sulla", ["Sulla"], "male"),
            new("Domina", ["Domina", "Sulla"], "female"),
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.Equal(
            ["Domina", "Sulla"],
            merged.Select(character => character.CanonicalName).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task Shared_variation_outside_both_canonicals_does_not_link()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Alexander Gray", ["Alexander Gray", "Alex"], "male"),
            new("Mary", ["Mary", "Alex"], "female"),
        ];
        characters = [.. characters, .. characters];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.Equal(
            ["Alexander Gray", "Mary"],
            merged.Select(character => character.CanonicalName).ToArray());
    }

    [Fact]
    public async Task Canonical_variation_identity_folds_below_the_token_length()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Erf", ["Erf"], "male"),
            new("Protagonist", ["Erf", "the Protagonist"], "unknown"),
        ];
        characters = [.. characters, .. characters];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        OnlineCharacter only = Assert.Single(merged);
        Assert.Equal("Erf", only.CanonicalName);
        Assert.Equal(["Erf", "the Protagonist"], only.Variations.ToArray());
    }

    [Fact]
    public async Task Canonical_variation_identity_ignores_trim_and_case()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Sykora", ["Batty"], "female"),
            new("Protagonist", ["  sykora  "], "unknown"),
        ];
        characters = [.. characters, .. characters];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        OnlineCharacter only = Assert.Single(merged);
        Assert.Equal("Sykora", only.CanonicalName);
        Assert.Equal(["Batty", "  sykora  "], only.Variations.ToArray());
    }

    [Fact]
    public async Task Canonical_variation_identity_leaves_Virnan_and_the_Protagonist_apart()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Virnan", ["Virnan", "the Virnan"], "female"),
            new("Protagonist", ["I", "Erf"], "unknown"),
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.Equal(
            ["Virnan", "Protagonist"],
            merged.Select(character => character.CanonicalName).ToArray());
        Assert.Equal(["Erf"], ByName(merged, "Protagonist").Variations.ToArray());
    }

    [Fact]
    public void The_r12a_roster_never_names_a_pet_name_or_court_title_as_a_canonical()
    {
        Assert.DoesNotContain(
            R12Characters,
            character => character.CanonicalName.Trim().Equals("dove", StringComparison.OrdinalIgnoreCase)
                || character.CanonicalName.Trim().Equals("Majesty", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Votes_run_on_the_shrunken_list_after_the_pre_pass()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Sykora", ["Majesty", "Batty", "Princess Sykora", "dove"], "female"),
            new("Princess Sykora", ["Sykora", "Kora", "Wen"], "female"),
            new("Ann", ["Ann", "Rex"], "female"),
            new("Bob", ["Bob", "Rex"], "male"),
        ];
        characters = [.. characters, .. characters];
        List<string> prompts = [];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(characters, (prompt, temp) =>
        {
            prompts.Add(string.Join("\n", prompt.Select(message => message.Content)));
            return Task.FromResult<string?>( """{"merges":[[1,2]]}""");
        }, parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None,
        chapterText: "Sykora spoke. Sykora left.");

        Assert.Equal(["Ann", "Sykora"], merged.Select(character => character.CanonicalName).ToArray());
        Assert.NotEmpty(prompts);
        Assert.All(prompts, prompt =>
        {
            string characterList = prompt[prompt.IndexOf("<character_list>", StringComparison.Ordinal)..];
            Assert.Equal(3, characterList.Split("canonicalName:").Length - 1);
            Assert.Contains("0. canonicalName: \"Sykora\"", characterList, StringComparison.Ordinal);
        });
    }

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
        Assert.Contains("Batty", ByName(merged, "Sykora").Variations);
    }

    [Fact]
    public async Task Viewpoint_chapters_union_through_the_merge_fold()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Erf", ["Erf"], "female") { ViewpointChapters = [2] },
            new("Protagonist", ["Protagonist", "Erf"], "male") { ViewpointChapters = [1, 3] },
            new("Erf", ["Erf"], "female") { ViewpointChapters = [2] },
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[[0,1,2]]}"""),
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
    public async Task Viewpoint_flagged_entry_never_folds_into_the_canonical_bypass()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Aikerim", ["Domina", "Aikerim"], "female"),
            new("Domina", ["Aikerim", "Domina"], "female"),
            new("Protagonist", ["Aikerim", "the Protagonist"], "unknown") { ViewpointChapters = [2] },
        ];
        characters = [characters[0], characters[1], characters[0], characters[1], characters[2]];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.Equal(["Aikerim", "Protagonist"], merged.Select(character => character.CanonicalName).ToArray());
        Assert.Contains("Domina", ByName(merged, "Aikerim").Variations);
        Assert.Equal(["Aikerim", "the Protagonist"], ByName(merged, "Protagonist").Variations.ToArray());
        Assert.Equal([2], ByName(merged, "Protagonist").ViewpointChapters.ToArray());
    }

    [Fact]
    public async Task Viewpoint_flagged_entry_still_folds_through_the_vote_quorum()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Aikerim", ["Aikerim"], "female"),
            new("Aikerim", ["Aikerim"], "female"),
            new("Protagonist", ["Aikerim"], "unknown") { ViewpointChapters = [4] },
        ];
        int calls = 0;

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(characters, (_, _) =>
        {
            calls++;
            return Task.FromResult<string?>( """{"merges":[[0,1]]}""");
        }, parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Equal(5, calls);
        OnlineCharacter only = Assert.Single(merged);
        Assert.Equal("Aikerim", only.CanonicalName);
        Assert.Equal("female", only.Gender);
        Assert.Equal([4], only.ViewpointChapters.ToArray());
    }

    [Fact]
    public async Task Unflagged_families_still_fold_while_a_flagged_neighbour_stays_apart()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Sykora", ["Majesty", "Batty", "Princess Sykora", "dove"], "female"),
            new("Princess Sykora", ["Sykora", "Kora", "Wen"], "female"),
            new("Grant", ["Grantyde", "dove", "hubby"], "male"),
            new("Grantyde", ["Grant", "Prince Consort"], "male"),
            new("Arenta Konia", ["Baroness Konia", "Konia", "snapdragon"], "female"),
            new("Baroness Konia", ["Konia", "Arenta Konia"], "female"),
            new("Baroness Arenta Konia", ["Baroness Konia", "Konia"], "female"),
            new("Protagonist", ["Sykora", "the Protagonist"], "unknown") { ViewpointChapters = [1] },
        ];
        characters = [.. characters.Take(7), .. characters.Take(7), characters[7]];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.Equal(
            ["Baroness Arenta Konia", "Grantyde", "Princess Sykora", "Protagonist"],
            merged.Select(character => character.CanonicalName).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["Sykora", "the Protagonist"], ByName(merged, "Protagonist").Variations.ToArray());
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
            new("Alex", ["Alex"], "male"),
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[[0,1]]}"""), parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Single(merged);
        Assert.Equal("Alexander Gray", merged[0].CanonicalName);
    }

    [Fact]
    public async Task Role_label_canonical_is_demoted_below_a_proper_name()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Protagonist", ["Protagonist", "the leading man", "Rex"], "male"),
            new("Protagonist", ["Protagonist", "the leading man", "Rex"], "male"),
            new("Erf", ["Erf", "Rex"], "male"),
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
            new("Bo", ["Bo", "Rex"], "male"),
            new("Bo", ["Bo", "Rex"], "male"),
            new("Bartholomew", ["Bartholomew", "Rex"], "male"),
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
            new("Ann", ["Ann", "Rex"], "female"),
            new("Ann", ["Ann", "Rex"], "female"),
            new("Anne", ["Anne", "Rex"], "female"),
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
            new("Ann", ["Ann", "Rex"], "female"),
            new("Ann", ["Ann", "Rex"], "female"),
            new("Bob", ["Bob", "Rex"], "male"),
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
    public async Task Canonical_election_ignores_the_voted_keep_index()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Alex", ["Alex"], "male"),
            new("Alexander Gray", ["Alexander Gray", "Alex"], "male"),
            new("Alex", ["Alex"], "male"),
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
            new("System", ["System", "Console"], "female"),
            new("System", ["System", "Console"], "female"),
            new("Interface", ["Interface", "Console"], "unknown"),
            new("Tower", ["the Tower's voice"], "unknown"),
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[[0,1]]}"""), parallel: 5, fixedTemperature: null, onVoteSettled: null, cancellationToken: CancellationToken.None);

        Assert.Equal(2, merged.Count);
        Assert.Equal("Interface", merged[0].CanonicalName);
        Assert.Equal("female", merged[0].Gender);
        Assert.Equal(["Interface", "Console"], merged[0].Variations.ToArray());
        Assert.Equal("unknown", merged[1].Gender);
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

    [Fact]
    public async Task Once_claimed_variations_are_hidden_from_the_merge_prompt()
    {
        List<string> prompts = [];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            JunkTriangle(),
            (prompt, _) =>
            {
                prompts.Add(string.Join("\n", prompt.Select(message => message.Content)));
                return Task.FromResult<string?>( """{"merges":[]}""");
            },
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.Equal(3, merged.Count);
        Assert.NotEmpty(prompts);
        Assert.All(prompts, prompt =>
        {
            Assert.Contains("0. canonicalName: \"Aikerim\", variations: []", prompt, StringComparison.Ordinal);
            Assert.Contains("1. canonicalName: \"Domina\", variations: []", prompt, StringComparison.Ordinal);
            Assert.Contains("2. canonicalName: \"Protagonist\", variations: []", prompt, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task A_once_claimed_shared_form_never_counts_at_consensus()
    {
        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            JunkTriangle(),
            (_, _) => Task.FromResult<string?>( """{"merges":[[1,2]]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.Equal(
            ["Aikerim", "Domina", "Protagonist"],
            merged.Select(character => character.CanonicalName).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task Multi_block_variations_stay_in_the_merge_prompt_and_count_at_consensus()
    {
        List<string> prompts = [];
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Sykora", ["Sykora", "Batty"], "female") { ExtractOutput = 0 },
            new("Grant", ["Grant", "Batty", "Majesty"], "male") { ExtractOutput = 1 },
            new("Sykora", ["Sykora", "Batty"], "female") { ExtractOutput = 2 },
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (prompt, _) =>
            {
                prompts.Add(string.Join("\n", prompt.Select(message => message.Content)));
                return Task.FromResult<string?>( """{"merges":[[0,1]]}""");
            },
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.NotEmpty(prompts);
        Assert.All(prompts, prompt =>
        {
            Assert.Contains("variations: [\"Sykora\",\"Batty\"]", prompt, StringComparison.Ordinal);
            Assert.DoesNotContain("Majesty", prompt, StringComparison.Ordinal);
        });
        Assert.Single(merged);
        Assert.Equal("Sykora", merged[0].CanonicalName);
        Assert.Contains("Batty", merged[0].Variations);
    }

    [Fact]
    public async Task Equal_canonicals_count_at_consensus_without_a_shared_variation()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Vora", [], "female") { ExtractOutput = 0 },
            new("Vora", [], "female") { ExtractOutput = 1, ViewpointChapters = [2] },
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (_, _) => Task.FromResult<string?>( """{"merges":[[0,1]]}"""),
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        OnlineCharacter only = Assert.Single(merged);
        Assert.Equal("Vora", only.CanonicalName);
        Assert.Equal([2], only.ViewpointChapters.ToArray());
    }

    [Fact]
    public async Task An_entry_whose_variations_are_all_stripped_still_votes_on_its_canonical()
    {
        List<string> prompts = [];
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Sykora", ["Batty"], "female") { ExtractOutput = 0 },
            new("Sykora", ["Majesty"], "female") { ExtractOutput = 1, ViewpointChapters = [3] },
        ];

        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            characters,
            (prompt, _) =>
            {
                prompts.Add(string.Join("\n", prompt.Select(message => message.Content)));
                return Task.FromResult<string?>( """{"merges":[[0,1]]}""");
            },
            parallel: 5,
            fixedTemperature: null,
            onVoteSettled: null,
            cancellationToken: CancellationToken.None);

        Assert.NotEmpty(prompts);
        Assert.All(prompts, prompt =>
        {
            Assert.Contains("0. canonicalName: \"Sykora\", variations: []", prompt, StringComparison.Ordinal);
            Assert.Contains("1. canonicalName: \"Sykora\", variations: []", prompt, StringComparison.Ordinal);
        });
        OnlineCharacter only = Assert.Single(merged);
        Assert.Equal("Sykora", only.CanonicalName);
        Assert.Equal([3], only.ViewpointChapters.ToArray());
    }

    /// <summary>
    /// The r17a shape: every form is claimed in exactly one extract output, so neither the
    /// prompt strip nor the consensus bar can trust any shared name.
    /// </summary>
    private static IReadOnlyList<OnlineCharacter> JunkTriangle() =>
    [
        new("Aikerim", ["Aikerim"], "female") { ExtractOutput = 0 },
        new("Domina", ["Domina", "Aikerim Adal"], "female") { ExtractOutput = 1 },
        new("Protagonist", ["Aikerim", "the Protagonist"], "unknown") { ExtractOutput = 2 },
    ];

    /// <summary>
    /// A vote pair with a multi-block shared variation. "Rex" is not a canonical, so the
    /// prepass keeps Ann and Bob apart while both Ann blocks claim the form.
    /// </summary>
    private static IReadOnlyList<OnlineCharacter> VotePair() =>
    [
        new("Ann", ["Ann", "Rex"], "female") { ExtractOutput = 0 },
        new("Bob", ["Bob", "Rex"], "male") { ExtractOutput = 1 },
        new("Ann", ["Ann", "Rex"], "female") { ExtractOutput = 2 },
    ];

    private static OnlineCharacter ByName(IReadOnlyList<OnlineCharacter> characters, string name) =>
        characters.Single(character => character.CanonicalName == name);

    private static readonly IReadOnlyList<OnlineCharacter> R12Characters =
    [
        new("Sykora", ["Majesty", "Princess of the Taiikari", "Batty", "Princess Sykora", "dove", "the Princess"], "female"),
        new("Princess Sykora", ["Sykora", "Kora", "Majesty", "Wen"], "female"),
        new("Grant", ["Grantyde", "Prince Consort", "Grant Hyde", "Maekyonite", "dove", "sire", "hubby", "baby", "love"], "male"),
        new("Grantyde", ["Grant", "Prince Consort", "Grantyde of the Black Pike"], "male"),
        new("Grantyde of Maekyon", ["Grantyde", "Grant", "Grantyde of the Black Pike"], "male"),
        new("Grant Hyde", ["Grant", "Grantyde", "dearheart", "lover", "baby", "darling"], "male"),
        new("Arenta Konia", ["Baroness Konia", "Baroness Arenta Konia", "Konia", "snapdragon"], "female"),
        new("Baroness Konia", ["Konia", "Arenta Konia", "milady", "Baroness Arenta Konia"], "female"),
        new("Baroness Arenta Konia", ["Baroness Konia", "Konia"], "female"),
        new("Princess Narika of the Glory Banner", ["Narika", "Majesty", "Princess Narika"], "female"),
        new("Narika", ["Narika", "Princess Narika"], "female"),
        new("Majordomo Vora", ["Vora"], "unknown"),
        new("Vora", ["the majordomo", "majordomo", "Majordomo Vora", "Majordomo"], "unknown"),
        new("Helen", [], "female"),
        new("Meena", [], "female"),
        new("Ajax", ["Jax", "Jaxy", "sire", "marine"], "male"),
        new("Brigadier Hyax", ["Hyax"], "female"),
        new("Hyax", ["Brigadier"], "female"),
    ];
}
