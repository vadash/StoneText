using StoneText.App.BookProcessing;
using Xunit;

namespace StoneText.App.Tests;

/// <summary>
/// Safe-stem naming-input tests for cases the Windows filesystem cannot represent as a real
/// source file name (reserved DOS devices, control and invalid characters, trailing dots and
/// spaces). Filesystem-expressible hostile names are covered through the workflow seam.
/// </summary>
public sealed class SafeStemNamingTests
{
    [Theory]
    [InlineData("con", "book-con")]
    [InlineData("CON", "book-CON")]
    [InlineData("Con.epub", "book-Con")]
    [InlineData("aux", "book-aux")]
    [InlineData("nul", "book-nul")]
    [InlineData("prn", "book-prn")]
    [InlineData("com1", "book-com1")]
    [InlineData("lpt9", "book-lpt9")]
    [InlineData("com0", "book-com0")]
    [InlineData("con.epub", "book-con")]
    [InlineData("auxiliary", "auxiliary")]
    [InlineData("convention", "convention")]
    public void Reserved_device_names_get_book_prefix(string input, string expected) =>
        Assert.Equal(expected, SafeStem.FromFileName(input));

    [Theory]
    // No slashes or backslashes here: a real file name cannot contain them, and the
    // file-name-based entry point would treat them as directory separators.
    [InlineData("a<b>c:d\"e|f?g*h", "a_b_c_d_e_f_g_h")]
    [InlineData("ok..  ", "ok")]
    [InlineData("  ", "book")]
    [InlineData("...", "book")]
    [InlineData("", "book")]
    public void Invalid_and_trailing_characters_are_sanitized(string input, string expected) =>
        Assert.Equal(expected, SafeStem.Sanitize(input));

    [Fact]
    public void Control_characters_become_underscores()
    {
        // 0x01 and 0x7F are control characters; C0 and DEL both become underscores.
        string input = "a" + (char)0x01 + "b" + (char)0x1F + "c" + (char)0x7F + "d";
        Assert.Equal("a_b_c_d", SafeStem.Sanitize(input));
        // Format characters (Cf, e.g. bidirectional marks) are valid file name characters and stay.
        string formatMarks = "a" + (char)0x202A + "b" + (char)0x202C + "c";
        Assert.Equal(formatMarks, SafeStem.Sanitize(formatMarks));
    }

    [Fact]
    public void Lone_surrogate_becomes_underscore()
    {
        string input = "a\uDE00b";
        Assert.Equal("a_b", SafeStem.Sanitize(input));
    }

    [Fact]
    public void Names_compact_to_eighty_unicode_scalars()
    {
        Assert.Equal(new string('あ', 80), SafeStem.Sanitize(new string('あ', 200)));
        // Compaction is by Unicode scalar, so astral characters count as one.
        Assert.Equal(Repeat("\U0001F600", 80), SafeStem.Sanitize(Repeat("\U0001F600", 120)));
    }

    [Fact]
    public void Compaction_reapplies_trailing_and_device_rules()
    {
        // First 80 runes are "nul" followed by dots; stripping the trailing dots would recreate
        // the reserved device name, so the prefix rule is reapplied after compaction.
        Assert.Equal("book-nul", SafeStem.Sanitize("nul" + new string('.', 90)));
        Assert.Equal(new string('あ', 80), SafeStem.Sanitize(new string('あ', 85) + new string('.', 90)));
    }

    [Fact]
    public void Extensionless_and_multi_extension_names_keep_stem_rules()
    {
        Assert.Equal("noext", SafeStem.FromFileName("noext"));
        Assert.Equal("x.tar", SafeStem.FromFileName("x.tar.epub"));
        Assert.Equal("My Book", SafeStem.FromFileName("My Book.epub"));
    }

    private static string Repeat(string text, int count)
    {
        var builder = new System.Text.StringBuilder(text.Length * count);
        for (int index = 0; index < count; index++)
            builder.Append(text);
        return builder.ToString();
    }
}
