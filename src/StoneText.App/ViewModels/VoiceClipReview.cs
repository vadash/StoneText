using StoneText.App.Voice;

namespace StoneText.App.ViewModels;

internal sealed class VoiceClipRow
{
    public VoiceClipRow(int index, double start, double duration, string transcript, bool isKept, bool isGolden)
    {
        Index = index;
        Start = start;
        Duration = duration;
        Transcript = transcript;
        IsKept = isKept;
        IsGolden = isGolden;
    }

    public int Index { get; }
    public double Start { get; }
    public double Duration { get; }
    public string Transcript { get; internal set; }
    public bool IsKept { get; internal set; }
    public bool IsGolden { get; internal set; }
}

/// <summary>The clip review list: the first 30 rows arrive kept with the star on the first
/// kept row; unkeeping the starred row moves the star to the first kept row, or clears it
/// when none is kept. Exactly one star; transcript edits commit verbatim with no STT.</summary>
internal sealed class VoiceClipReview
{
    private const int PrekeptRows = 30;
    private readonly List<VoiceClipRow> _rows = new();

    public IReadOnlyList<VoiceClipRow> Rows => _rows;

    public int KeptCount => _rows.Count(row => row.IsKept);

    public bool HasGolden => _rows.Any(row => row.IsGolden);

    public void SetClips(IReadOnlyList<ReferenceClip> clips)
    {
        ArgumentNullException.ThrowIfNull(clips);
        _rows.Clear();
        foreach (ReferenceClip clip in clips)
            _rows.Add(new VoiceClipRow(clip.Index, clip.Start, clip.Duration, clip.Transcript, _rows.Count < PrekeptRows, false));
        VoiceClipRow? first = FirstKept();
        if (first is not null)
            first.IsGolden = true;
    }

    public void SetKeep(int index, bool keep)
    {
        if (index < 0 || index >= _rows.Count)
            return;
        _rows[index].IsKept = keep;
        if (_rows.All(row => !row.IsGolden || !row.IsKept))
        {
            foreach (VoiceClipRow row in _rows)
                row.IsGolden = false;
            VoiceClipRow? first = FirstKept();
            if (first is not null)
                first.IsGolden = true;
        }
    }

    public void SetGolden(int index)
    {
        if (index < 0 || index >= _rows.Count)
            return;
        foreach (VoiceClipRow row in _rows)
            row.IsGolden = false;
        _rows[index].IsGolden = true;
        _rows[index].IsKept = true;
    }

    public void EditTranscript(int index, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (index < 0 || index >= _rows.Count)
            return;
        _rows[index].Transcript = text;
    }

    private VoiceClipRow? FirstKept() => _rows.FirstOrDefault(row => row.IsKept);
}
