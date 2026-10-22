using System.Text.Json;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// The deterministic attribution book: two included chapters plus an excluded cover. Chapter
/// texts are exactly what the importer extracts, heading included, so the canned BookNLP output
/// in tests/fixtures/analysis/booknlp_output lines up to the character offset.
/// </summary>
internal static class AnalysisFixtures
{
    public const string Chapter1Body = "Tom said, \"Hello there. How are you?\" Anna answered, \"I am fine.\"";
    public const string Chapter2Body = "Tom spoke again, \"Yes.\" \"Really?\" asked Anna. Sylas listened quietly and said nothing at all.";

    public const string Chapter1Text = "Ignored Heading" + Chapter1Body;
    public const string Chapter2Text = "Ignored Heading" + Chapter2Body;

    public static string InputJson() => JsonSerializer.Serialize(new
    {
        protocol_version = 1,
        conversion_id = "fixture",
        chapters = new object[]
        {
            new { spine_index = 1, source_href = "Text/ch01.xhtml", text = Chapter1Text },
            new { spine_index = 2, source_href = "Text/ch02.xhtml", text = Chapter2Text },
        },
    });
}
