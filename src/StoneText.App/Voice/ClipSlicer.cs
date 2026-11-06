using StoneText.App.Stt;

namespace StoneText.App.Voice;

/// <summary>Pure word-to-clip slicing: cuts only at sentence-ended words once a span reaches 5 s,
/// so short fragments merge forward; a span past 9 s with no sentence end is dropped whole and
/// the slicer then skips to the next sentence start, so no clip ever begins mid-sentence.</summary>
internal static class ClipSlicer
{
    private const double MinDuration = 5.0;
    private const double MaxDuration = 9.0;
    private const double Pad = 0.15;

    private static readonly char[] SentenceMarks = ['.', '?', '!', '…'];

    private static readonly char[] ClosingMarks = ['"', '\'', '”', '’', ')', ']', '}'];

    internal static IReadOnlyList<ReferenceClip> Slice(IReadOnlyList<SttProtocol.SttWord> words)
    {
        var clips = new List<ReferenceClip>();
        if (words is null || words.Count == 0)
            return clips;

        var pending = new List<SttProtocol.SttWord>();
        double spanStart = 0;
        bool skipping = false;
        foreach (SttProtocol.SttWord word in words)
        {
            if (string.IsNullOrWhiteSpace(word.Text))
                continue;
            if (skipping)
            {
                if (EndsSentence(word.Text))
                    skipping = false;
                continue;
            }
            if (pending.Count == 0)
                spanStart = word.Start;
            pending.Add(word);
            if (word.End - spanStart >= MinDuration && EndsSentence(word.Text))
            {
                clips.Add(Build(clips.Count, pending));
                pending.Clear();
            }
            else if (word.End - spanStart > MaxDuration)
            {
                // Overlong without a sentence end: drop the span, then skip to the next sentence
                // start so the following clip never opens inside a sentence.
                pending.Clear();
                skipping = !EndsSentence(word.Text);
            }
        }
        return clips;
    }

    /// <summary>
    /// A sentence end is terminal punctuation, allowing closing quotes or brackets after it, so
    /// <c>us."</c> closes a sentence while <c>;</c> and <c>:</c> do not.
    /// </summary>
    private static bool EndsSentence(string text)
    {
        int end = text.Length - 1;
        while (end >= 0 && ClosingMarks.Contains(text[end]))
            end--;
        return end >= 0 && SentenceMarks.Contains(text[end]);
    }

    private static ReferenceClip Build(int index, List<SttProtocol.SttWord> pending)
    {
        double start = Math.Max(0, pending[0].Start - Pad);
        double duration = pending[^1].End + Pad - start;
        return new ReferenceClip(index, start, duration, string.Join(" ", pending.Select(word => word.Text)));
    }
}
