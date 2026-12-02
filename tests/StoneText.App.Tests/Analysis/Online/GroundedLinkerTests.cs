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
}
