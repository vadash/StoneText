using StoneText.App.Phonon;
using Xunit;

namespace StoneText.App.Tests.Phonon;

/// <summary>
/// The round-robin slot counter wraps through every integer value, so its remainder must use
/// unsigned arithmetic and always name a slot in the plan.
/// </summary>
public sealed class PhononSlotTests
{
    [Theory]
    [InlineData(-1, 3, 0)]
    [InlineData(int.MaxValue, 3, 1)]
    [InlineData(int.MinValue, 3, 2)]
    [InlineData(int.MinValue, 4, 0)]
    [InlineData(int.MinValue, 5, 3)]
    public void An_overflowed_counter_still_selects_a_slot_in_range(int sequence, int slotCount, int expected)
    {
        Assert.Equal(expected, PhononChild.SlotIndex(sequence, slotCount));
    }
}
