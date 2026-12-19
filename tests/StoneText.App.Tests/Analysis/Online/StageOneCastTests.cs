using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The cumulative known cast gathers proper-name actors across a wave; names that differ only by
/// case are the same naming preference line.
/// </summary>
public sealed class StageOneCastTests
{
    [Fact]
    public void Known_cast_groups_case_variants_into_one_line()
    {
        IReadOnlyList<StageOneCastSpeaker> cast = StageOneCast.BuildKnownCast(
        [
            new StageOneCastActor(0, 0, "Sykora", "female", [], 2, 0, 1),
            new StageOneCastActor(1, 1, "SYKORA", "female", [], 1, 0, 0),
        ]);

        StageOneCastSpeaker speaker = Assert.Single(cast);
        Assert.Equal("Sykora", speaker.Name);
    }

    [Fact]
    public void Narrator_speaker_is_not_a_cast_actor()
    {
        var block = new ChapterBlock(
            0,
            0,
            [new KeyedSentence("He called it “work.”", new SourceSpan(0, 0, 20), "k1")],
            0,
            []);
        StageOneResult reply = StageOneResult.Parse(
            """
            {
              "speakers": [
                { "id": "N", "name": "Narrator", "gender": "unknown", "viewpoint": false }
              ],
              "assignments": { "k1": "N" }
            }
            """,
            "stage1/block-0");

        Assert.Empty(reply.Speakers);
        Assert.Empty(StageOneCast.ActiveSpeakers(block, reply));
    }

    [Fact]
    public void Active_speakers_copy_the_viewpoint_flag()
    {
        var block = new ChapterBlock(
            0,
            0,
            [
                new KeyedSentence("\"One,\" Alice said.", new SourceSpan(0, 0, 18), "k1"),
                new KeyedSentence("\"Two,\" Bob said.", new SourceSpan(0, 19, 34), "k2"),
            ],
            0,
            []);
        StageOneResult reply = StageOneResult.Parse(
            """
            {"speakers":[
              {"id":"S1","name":"Alice","gender":"female","viewpoint":true},
              {"id":"S2","name":"Bob","gender":"male","viewpoint":false}
            ],"assignments":{"k1":"S1","k2":"S2"}}
            """,
            "stage1/block-0");

        IReadOnlyList<StageOneCastActor> actors = StageOneCast.ActiveSpeakers(block, reply);

        Assert.True(actors.Single(actor => actor.Name == "Alice").Viewpoint);
        Assert.False(actors.Single(actor => actor.Name == "Bob").Viewpoint);
    }

    [Fact]
    public void Known_cast_viewpoint_needs_at_least_half_the_passages()
    {
        IReadOnlyList<StageOneCastSpeaker> stray = StageOneCast.BuildKnownCast(
        [
            new StageOneCastActor(0, 0, "Alice", "female", [], 1, 0, 0, Viewpoint: true),
            new StageOneCastActor(1, 1, "Alice", "female", [], 3, 0, 2),
        ]);
        Assert.False(Assert.Single(stray).Viewpoint);

        IReadOnlyList<StageOneCastSpeaker> tied = StageOneCast.BuildKnownCast(
        [
            new StageOneCastActor(0, 0, "Alice", "female", [], 2, 0, 1, Viewpoint: true),
            new StageOneCastActor(1, 1, "Alice", "female", [], 2, 0, 1),
        ]);
        Assert.True(Assert.Single(tied).Viewpoint);
    }

    [Fact]
    public void Recent_and_scene_cast_propagate_the_viewpoint_flag()
    {
        var block = new ChapterBlock(
            0,
            0,
            [new KeyedSentence("\"Hello,\" Alice said.", new SourceSpan(0, 0, 21), "k1")],
            0,
            []);
        StageOneResult reply = StageOneResult.Parse(
            """
            {"speakers":[{"id":"S1","name":"Alice","gender":"female","viewpoint":true,"proper":true}],
             "assignments":{"k1":"S1"}}
            """,
            "stage1/block-0");
        var replies = new Dictionary<int, StageOneResult> { [0] = reply };

        StageOneCastSpeaker recent = Assert.Single(
            StageOneCast.BuildRecentCast([new StageOneChapterCast(0, [block], replies, new HashSet<int>())]));
        StageOneCastSpeaker scene = Assert.Single(StageOneCast.BuildSceneCast(block, replies));

        Assert.True(recent.Viewpoint);
        Assert.True(scene.Viewpoint);
    }

    [Fact]
    public void Projection_treats_lowercase_u_and_padded_codes_as_resolved()
    {
        var block = new ChapterBlock(
            0,
            0,
            [
                new KeyedSentence("\"One,\" someone said.", new SourceSpan(0, 0, 20), "k1"),
                new KeyedSentence("\"Two,\" Alice said.", new SourceSpan(0, 21, 39), "k2"),
                new KeyedSentence("A faded stencil.", new SourceSpan(0, 40, 56), "k3"),
            ],
            0,
            []);
        var reply = new StageOneResult(
            [new StageOneSpeaker("S1", "Alice", [], "female", false)],
            new Dictionary<string, string> { ["k1"] = " u ", ["k2"] = " S1 ", ["k3"] = " n " });

        StageOneLocalResult local = StageOneProjection.Build(
            [block],
            new Dictionary<int, StageOneResult> { [0] = reply });

        StageOneOccurrence occurrence = Assert.Single(local.Occurrences);
        Assert.Equal("Alice", occurrence.Name);
        Assert.Equal(1, local.NarratorSentences);
        Assert.Single(local.UnknownSpans);
    }
}
