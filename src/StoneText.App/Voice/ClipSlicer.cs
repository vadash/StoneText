using StoneText.App.Stt;

namespace StoneText.App.Voice;

/// <summary>Pure word-to-clip slicing: cuts only at punctuation-ended words once a span
/// reaches 5 s, so short fragments merge forward; a span past 9 s with no cut point is
/// dropped whole, never cut mid-word.</summary>
internal static class ClipSlicer
{
    private const double MinDuration = 5.0;
    private const double MaxDuration = 9.0;
    private const double Pad = 0.15;

    internal static IReadOnlyList<ReferenceClip> Slice(IReadOnlyList<SttProtocol.SttWord> words)
    {
        var clips = new List<ReferenceClip>();
        if (words is null || words.Count == 0)
            return clips;

        var pending = new List<SttProtocol.SttWord>();
        double spanStart = 0;
        foreach (SttProtocol.SttWord word in words)
        {
            if (string.IsNullOrWhiteSpace(word.Text))
                continue;
            if (pending.Count == 0)
                spanStart = word.Start;
            pending.Add(word);
            if (word.End - spanStart >= MinDuration && EndsCut(word.Text))
            {
                clips.Add(Build(clips.Count, pending));
                pending.Clear();
            }
            else if (word.End - spanStart > MaxDuration)
            {
                // Overlong without a cut point: the whole span is dropped, never cut mid-word.
                pending.Clear();
            }
        }
        return clips;
    }

    private static bool EndsCut(string text) =>
        text.Length > 0 && ".?!;:…".Contains(text[^1]);

    private static ReferenceClip Build(int index, List<SttProtocol.SttWord> pending)
    {
        double start = Math.Max(0, pending[0].Start - Pad);
        double duration = pending[^1].End + Pad - start;
        return new ReferenceClip(index, start, duration, string.Join(" ", pending.Select(word => word.Text)));
    }
}
