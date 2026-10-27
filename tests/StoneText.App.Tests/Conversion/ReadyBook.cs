using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Text;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>The ready fixture book the conversion tests freeze: two chapters, one attributed
/// character, one unknown passage, and narration between the spans.</summary>
internal static class ReadyBook
{
    public const string ChapterOne = "It began quietly. \"Hello there.\" The room answered. \"Who is it?\" Silence.";
    public const string ChapterTwo = "Later. \"Again.\" End.";

    public const string NarratorVoice = "voice-narrator";
    public const string UnknownVoice = "voice-unknown";
    public const string TomVoice = "voice-tom";

    /// <summary>The attributed passage text of chapter one, which the analysis spans cover.</summary>
    public const string ChapterOneDialogue = "Hello there.";

    /// <summary>The unattributed passage text of chapter one.</summary>
    public const string ChapterOneUnknown = "Who is it?";

    /// <summary>The unattributed passage text of chapter two.</summary>
    public const string ChapterTwoUnknown = "Again";

    /// <summary>
    /// The canned analysis over the imported chapter texts: one attributed character passage and
    /// one unknown passage in chapter one, one unknown passage in chapter two. The spans are
    /// located by the passage text, so they follow the importer's exact extraction.
    /// </summary>
    public static AnalysisResult AnalysisForChapters(IReadOnlyList<Chapter> chapters)
    {
        Chapter first = chapters.Single(chapter => chapter.SpineIndex == 0);
        Chapter second = chapters.Single(chapter => chapter.SpineIndex == 1);
        SourceSpan attributed = Locate(first, ChapterOneDialogue);
        SourceSpan unknown = Locate(first, ChapterOneUnknown);
        SourceSpan secondUnknown = Locate(second, ChapterTwoUnknown);
        return ConversionTestSupport.AnalysisFor(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character(
                    "1",
                    $"[{ConversionTestSupport.Span(attributed.SpineIndex, attributed.CharStart, attributed.CharEnd)}]",
                    "Tom")),
            $"[{ConversionTestSupport.Span(unknown.SpineIndex, unknown.CharStart, unknown.CharEnd)},"
            + $"{ConversionTestSupport.Span(secondUnknown.SpineIndex, secondUnknown.CharStart, secondUnknown.CharEnd)}]");
    }

    private static SourceSpan Locate(Chapter chapter, string text)
    {
        int start = chapter.Text.IndexOf(text, StringComparison.Ordinal);
        if (start < 0)
            throw new InvalidOperationException($"The fixture passage '{text}' is not in chapter {chapter.SpineIndex}.");
        return new SourceSpan(chapter.SpineIndex, chapter.SourceHref, start, start + text.Length);
    }

}
