namespace StoneText.App.Voice;

/// <summary>
/// One review row: its flat display index, its group, its packed clip, and its live review
/// state. The flat index keeps row commands independent of grouping.
/// </summary>
internal sealed class VoiceClipRow(int index, int groupIndex, VoicePackedClip clip)
{
    public int Index { get; } = index;

    public int GroupIndex { get; } = groupIndex;

    public VoicePackedClip Clip { get; } = clip;

    public double Start => Clip.Start;

    public double Duration => Clip.Duration;

    public string Transcript { get; internal set; } = clip.Transcript;

    public bool IsKept { get; internal set; }

    public bool IsGolden { get; internal set; }
}

/// <summary>
/// One speaker's review group. Keep and golden state never cross the group boundary: keeping a
/// row stars the first kept row of this group only, unkeeping the starred row moves this group's
/// star to its first kept row, and the star clears when this group keeps nothing.
/// </summary>
internal sealed class VoiceClipGroup
{
    private readonly List<VoiceClipRow> _rows = [];

    internal VoiceClipGroup(VoiceSpeakerGroup speaker)
    {
        Speaker = speaker.Speaker;
        Number = speaker.Number;
        SpeechSeconds = speaker.SpeechSeconds;
    }

    public string Speaker { get; }

    public string Number { get; }

    public double SpeechSeconds { get; }

    public IReadOnlyList<VoiceClipRow> Rows => _rows;

    public int KeptCount => _rows.Count(row => row.IsKept);

    public bool HasGolden => _rows.Any(row => row.IsGolden);

    public int GoldenCount => HasGolden ? 1 : 0;

    internal void Add(VoiceClipRow row) => _rows.Add(row);

    internal void SetGolden(VoiceClipRow golden)
    {
        foreach (VoiceClipRow row in _rows)
            row.IsGolden = false;
        golden.IsGolden = true;
        golden.IsKept = true;
    }

    internal void EnsureGolden()
    {
        if (_rows.Any(row => row.IsGolden && row.IsKept))
            return;
        foreach (VoiceClipRow row in _rows)
            row.IsGolden = false;
        VoiceClipRow? first = _rows.FirstOrDefault(row => row.IsKept);
        if (first is not null)
            first.IsGolden = true;
    }
}

/// <summary>
/// The grouped clip review: ranked speaker groups of packed clips, flattened rows for the row
/// commands, and the count of speakers the top and minimum filters hid. Transcript edits commit
/// verbatim and never re-run transcription.
/// </summary>
internal sealed class VoiceClipReview
{
    private readonly List<VoiceClipGroup> _groups = [];
    private readonly List<VoiceClipRow> _rows = [];

    public IReadOnlyList<VoiceClipGroup> Groups => _groups;

    public IReadOnlyList<VoiceClipRow> Rows => _rows;

    public int HiddenSpeakers { get; private set; }

    public int TotalSpeakers { get; private set; }

    public int KeptCount => _rows.Count(row => row.IsKept);

    public bool HasGolden => _rows.Any(row => row.IsGolden);

    public int GoldenCount => _groups.Count(group => group.HasGolden);

    public void SetPacking(VoicePackingResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        _groups.Clear();
        _rows.Clear();
        HiddenSpeakers = result.HiddenSpeakers;
        TotalSpeakers = result.TotalSpeakers;
        for (int groupIndex = 0; groupIndex < result.Groups.Count; groupIndex++)
        {
            VoiceSpeakerGroup speaker = result.Groups[groupIndex];
            var group = new VoiceClipGroup(speaker);
            _groups.Add(group);
            foreach (VoicePackedClip clip in speaker.Clips)
            {
                var row = new VoiceClipRow(_rows.Count, groupIndex, clip);
                _rows.Add(row);
                group.Add(row);
            }
        }
    }

    public VoiceClipRow? RowAt(int index) =>
        index >= 0 && index < _rows.Count ? _rows[index] : null;

    public void SetKeep(int index, bool keep)
    {
        if (RowAt(index) is not { } row)
            return;
        row.IsKept = keep;
        _groups[row.GroupIndex].EnsureGolden();
    }

    public void SetGolden(int index)
    {
        if (RowAt(index) is not { } row)
            return;
        _groups[row.GroupIndex].SetGolden(row);
    }

    public void EditTranscript(int index, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (RowAt(index) is { } row)
            row.Transcript = text;
    }
}
