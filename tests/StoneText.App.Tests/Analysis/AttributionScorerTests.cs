using StoneText.App.Analysis;
using Xunit;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// The attribution verdict over hand-adjudicated training chapters: fixed-minus-regressed
/// per 100 baseline errors with a regression cap of regressed at most one third of fixed.
/// </summary>
public sealed class AttributionScorerTests
{
    [Fact]
    public void Fixed_and_regressed_counts_come_from_quote_indexed_maps()
    {
        var truth = new Dictionary<int, string> { [1] = "A", [2] = "B", [3] = "C", [4] = "D" };
        var baseline = new Dictionary<int, string> { [1] = "X", [2] = "B", [3] = "Y", [4] = "Z" };
        var candidate = new Dictionary<int, string> { [1] = "A", [2] = "B", [3] = "C", [4] = "Z" };

        AttributionScore score = AttributionScorer.Score(truth, baseline, candidate);

        Assert.Equal(2, score.Fixed);
        Assert.Equal(0, score.Regressed);
        Assert.Equal(3, score.BaselineErrors);
        Assert.Equal(200.0 / 3.0, score.FixedPer100);
        Assert.Equal(0.0, score.RegressedPer100);
        Assert.Equal(200.0 / 3.0, score.Net);
        Assert.True(score.PassesCap);
    }

    [Fact]
    public void Prior_art_shape_fails_the_cap()
    {
        var truth = new Dictionary<int, string>();
        var baseline = new Dictionary<int, string>();
        var candidate = new Dictionary<int, string>();
        for (int quote = 0; quote < 122; quote++)
        {
            truth[quote] = "Speaker" + quote;
            baseline[quote] = quote < 100 ? "Wrong" + quote : "Speaker" + quote;
            candidate[quote] = quote < 27 ? "Speaker" + quote
                : quote < 100 ? "Wrong" + quote
                : "Wrong" + quote;
        }

        AttributionScore score = AttributionScorer.Score(truth, baseline, candidate);

        Assert.Equal(27, score.Fixed);
        Assert.Equal(22, score.Regressed);
        Assert.Equal(100, score.BaselineErrors);
        Assert.Equal(27.0, score.FixedPer100);
        Assert.Equal(22.0, score.RegressedPer100);
        Assert.Equal(5.0, score.Net);
        Assert.False(score.PassesCap);
    }

    [Fact]
    public void Regressed_exactly_one_third_of_fixed_passes()
    {
        var truth = new Dictionary<int, string> { [1] = "A", [2] = "B", [3] = "C", [4] = "D" };
        var baseline = new Dictionary<int, string> { [1] = "X", [2] = "Y", [3] = "Z", [4] = "D" };
        var candidate = new Dictionary<int, string> { [1] = "A", [2] = "B", [3] = "C", [4] = "X" };

        AttributionScore score = AttributionScorer.Score(truth, baseline, candidate);

        Assert.Equal(3, score.Fixed);
        Assert.Equal(1, score.Regressed);
        Assert.True(score.PassesCap);
    }

    [Fact]
    public void Regressed_one_over_one_third_of_fixed_fails()
    {
        var truth = new Dictionary<int, string> { [1] = "A", [2] = "B", [3] = "C", [4] = "D", [5] = "E" };
        var baseline = new Dictionary<int, string> { [1] = "X", [2] = "Y", [3] = "Z", [4] = "D", [5] = "E" };
        var candidate = new Dictionary<int, string> { [1] = "A", [2] = "B", [3] = "C", [4] = "X", [5] = "Y" };

        AttributionScore score = AttributionScorer.Score(truth, baseline, candidate);

        Assert.Equal(3, score.Fixed);
        Assert.Equal(2, score.Regressed);
        Assert.False(score.PassesCap);
    }

    [Fact]
    public void No_baseline_errors_with_no_regressions_passes()
    {
        var truth = new Dictionary<int, string> { [1] = "A", [2] = "B" };
        var baseline = new Dictionary<int, string> { [1] = "A", [2] = "B" };
        var candidate = new Dictionary<int, string> { [1] = "A", [2] = "B" };

        AttributionScore score = AttributionScorer.Score(truth, baseline, candidate);

        Assert.Equal(0, score.BaselineErrors);
        Assert.Equal(0, score.Fixed);
        Assert.Equal(0, score.Regressed);
        Assert.Equal(0.0, score.Net);
        Assert.True(score.PassesCap);
    }

    [Fact]
    public void No_baseline_errors_with_a_regression_fails()
    {
        var truth = new Dictionary<int, string> { [1] = "A", [2] = "B" };
        var baseline = new Dictionary<int, string> { [1] = "A", [2] = "B" };
        var candidate = new Dictionary<int, string> { [1] = "A", [2] = "X" };

        AttributionScore score = AttributionScorer.Score(truth, baseline, candidate);

        Assert.Equal(0, score.BaselineErrors);
        Assert.Equal(1, score.Regressed);
        Assert.False(score.PassesCap);
    }

    [Fact]
    public void Both_wrong_and_missing_candidate_count_as_neither()
    {
        var truth = new Dictionary<int, string> { [1] = "A", [2] = "B", [3] = "C" };
        var baseline = new Dictionary<int, string> { [1] = "X", [2] = "Y", [3] = "C" };
        var candidate = new Dictionary<int, string> { [1] = "Q", [3] = "C" };

        AttributionScore score = AttributionScorer.Score(truth, baseline, candidate);

        Assert.Equal(2, score.BaselineErrors);
        Assert.Equal(0, score.Fixed);
        Assert.Equal(0, score.Regressed);
        Assert.True(score.PassesCap);
    }

    [Fact]
    public void Per_100_rates_use_baseline_error_count_as_denominator()
    {
        var truth = new Dictionary<int, string> { [1] = "A", [2] = "B", [3] = "C", [4] = "D", [5] = "E" };
        var baseline = new Dictionary<int, string> { [1] = "X", [2] = "Y", [3] = "Z", [4] = "W", [5] = "E" };
        var candidate = new Dictionary<int, string> { [1] = "A", [2] = "Y", [3] = "Z", [4] = "W", [5] = "E" };

        AttributionScore score = AttributionScorer.Score(truth, baseline, candidate);

        Assert.Equal(4, score.BaselineErrors);
        Assert.Equal(1, score.Fixed);
        Assert.Equal(0, score.Regressed);
        Assert.Equal(25.0, score.FixedPer100);
        Assert.Equal(0.0, score.RegressedPer100);
        Assert.Equal(25.0, score.Net);
        Assert.True(score.PassesCap);
    }
}
