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
}
