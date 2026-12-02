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
}
