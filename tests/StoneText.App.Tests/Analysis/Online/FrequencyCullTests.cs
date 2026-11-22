using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The pre-merge frequency cull: hallucinated and ultra-minor characters never reach the vote.
/// </summary>
public sealed class FrequencyCullTests
{
    [Fact]
    public void Culled_characters_below_threshold_keep_characters_at_threshold()
    {
        var characters = new OnlineCharacter[]
        {
            new("Alice", ["Alice"], "female"),
            new("Bob", ["Bob"], "male"),
            new("Eva", ["Eva"], "female"),
        };
        string text = "Alice said hello. Alice went home. Alice slept. Bob was never mentioned anywhere. Eva eva evaluation.";

        IReadOnlyList<OnlineCharacter> kept = FrequencyCull.Cull(characters, text);

        Assert.Single(kept);
        Assert.Equal("Alice", kept[0].CanonicalName);
    }


    [Fact]
    public void Viewpoint_flagged_entry_survives_the_cull_below_threshold()
    {
        var characters = new OnlineCharacter[]
        {
            new("Alice", ["Alice"], "female"),
            new("Protagonist", ["Protagonist"], "male") { ViewpointChapters = [4] },
        };
        string text = "Alice said hello. Alice went home. Alice slept.";

        IReadOnlyList<OnlineCharacter> kept = FrequencyCull.Cull(characters, text);

        Assert.Equal(["Alice", "Protagonist"], kept.Select(character => character.CanonicalName).ToArray());
        Assert.Equal([4], kept[1].ViewpointChapters.ToArray());
    }

    [Fact]
    public void Total_cull_keeps_the_input_roster_for_downstream_assign()
    {
        var characters = new OnlineCharacter[]
        {
            new("Alice", ["Alice"], "female"),
            new("Bob", ["Bob"], "male"),
        };

        IReadOnlyList<OnlineCharacter> kept = FrequencyCull.Cull(characters, "no names here");

        Assert.Equal(2, kept.Count);
    }

    [Fact]
    public void Short_variations_keep_the_singleton_roster()
    {
        var characters = new OnlineCharacter[] { new("I", ["I", "me"], "male") };

        IReadOnlyList<OnlineCharacter> kept = FrequencyCull.Cull(characters, "I me I me I me");

        Assert.Single(kept);
    }


    [Fact]
    public void A_stripped_role_only_row_still_dies_at_the_threshold()
    {
        var characters = new OnlineCharacter[]
        {
            new("Sulla", NameBlocklist.Strip(["Sulla", "he", "him"]), "male"),
            new("Guard1", NameBlocklist.Strip(["Guard1", "guard", "he"]), "unknown"),
        };
        string text = "guard guard guard he he he Sulla Sulla Sulla Guard1";

        IReadOnlyList<OnlineCharacter> kept = FrequencyCull.Cull(characters, text);

        Assert.Single(kept);
        Assert.Equal("Sulla", kept[0].CanonicalName);
    }

    [Fact]
    public void Variations_sum_toward_the_threshold()
    {
        var characters = new OnlineCharacter[] { new("Catherine", ["Catherine", "Cat"], "female") };
        string text = "Catherine arrived. Catherine spoke. Cat nodded. Cat smiled. Cat left.";

        IReadOnlyList<OnlineCharacter> kept = FrequencyCull.Cull(characters, text);

        Assert.Single(kept);
    }
}
