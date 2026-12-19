using StoneText.App.Stt;

namespace StoneText.App.Voice;

/// <summary>
/// The tunables for one voice-source packing run. The pause split is the gap that ends a piece,
/// the top and minimum filters decide which speakers reach the review, and the cap bounds one
/// speaker's saved pool. Defaults are the helper's documented defaults.
/// </summary>
internal sealed record VoicePackingSettings(
    int PauseSplitMs = 800,
    int TopSpeakers = 5,
    int MinClipsPerSpeaker = 5,
    int MaxClipsPerSpeaker = 50)
{
    internal static VoicePackingSettings FromConfig(Persistence.AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new(
            config.SpeakerPauseSplitMs,
            config.TopSpeakers,
            config.MinClipsPerSpeaker,
            config.MaxClipsPerSpeaker);
    }
}

/// <summary>One speech span for one speaker on the merged timeline, with its verbatim words.</summary>
internal sealed record VoicePiece(string Speaker, double Start, double End, string Transcript)
{
    public double Duration => End - Start;
}

/// One packed reference clip: the pieces in timeline order. Piece texts keep their end marks so
/// the joined transcript reads as sentences; only the clip's final mark is stripped, except a
/// question mark. The duration includes one 300 ms join between neighbours plus a 300 ms
/// lead-in and lead-out, so the built file stays within the 5-9 second gate. Empty piece texts
/// never add stray spaces. SpeechSeconds sums the piece spans only, and CharsPerSecond is the
/// transcript length over those seconds, because a clip spoken far from a typical pace makes
/// an unstable reference for duration estimation.
/// </summary>
internal sealed record VoicePackedClip(int Index, IReadOnlyList<VoicePiece> Pieces)
{
    public double Start => Pieces[0].Start;

    public double SpeechSeconds => Pieces.Sum(piece => piece.Duration);

    public double CharsPerSecond => SpeechSeconds > 0 ? Transcript.Length / SpeechSeconds : 0;

    public bool HasNormalPace =>
        CharsPerSecond >= VoiceClipPacker.MinNormalCharsPerSecond
        && CharsPerSecond <= VoiceClipPacker.MaxNormalCharsPerSecond;

    public double Duration =>
        SpeechSeconds + VoiceClipPacker.JoinSeconds * (Pieces.Count + 1);

    public string Transcript
    {
        get
        {
            string joined = string.Join(
                " ", Pieces.Select(piece => piece.Transcript).Where(text => text.Length > 0));
            int end = joined.Length;
            while (end > 0 && !char.IsLetterOrDigit(joined[end - 1]) && joined[end - 1] != '?')
                end--;
            return joined.Substring(0, end);
        }
    }

}

/// <summary>One speaker's review group: rank number, speech seconds, and its packed clips.</summary>
internal sealed record VoiceSpeakerGroup(
    string Speaker,
    string Number,
    double SpeechSeconds,
    IReadOnlyList<VoicePackedClip> Clips);

/// <summary>
/// The ranked groups the review publishes plus the speakers the top and minimum filters hid.
/// Hidden speakers stay in the result count and are never deleted from the source.
/// </summary>
internal sealed record VoicePackingResult(
    IReadOnlyList<VoiceSpeakerGroup> Groups,
    int HiddenSpeakers,
    int TotalSpeakers);

/// Pure per-speaker cutting and packing. Words are grouped by their diarization label, then each
/// word end pads up to 90 ms into following silence (clamped 20 ms before the next word),
/// because measured trailing phones decay past the whisper boundary; ranking still uses the
/// unpadded speech seconds. Pieces cut on sentence punctuation or a pause over the configured
/// threshold, and their transcripts keep the original casing and punctuation, keeping end
/// marks so the joined clip reads as sentences; only the clip's final mark strips, except a
/// question mark. Words flagged overlapped or unassigned never enter a piece: each one flushes
/// the current piece so overlapped speech cannot join a reference clip. A lone single-word
/// piece under 0.8 seconds
/// is a bare interjection ("Oh", "Yes") with no voiceprint, so it never becomes clip material.
/// Pieces pack per speaker in timeline order toward a 6-7 second optimal band: the earliest
/// unused piece starts a clip, then the earliest piece that still fits joins while the clip is
/// under five seconds or stays within seven. The nine-second cap applies to the built file, so
/// it counts the 300 ms joins and the 300 ms lead-in and lead-out the save adds to every clip.
/// A clip shorter than five seconds is a short tail and is
/// discarded, a lone piece that would build past nine seconds is skipped, and each speaker keeps at most the
/// configured number of clips with normal-pace clips (9 to 20 chars per speech second) ranked
/// before outlier-pace clips, timeline order otherwise, so the first kept clip, which takes
/// the golden star, speaks at a typical pace. Speakers rank by speech seconds only; the top-N
/// filter then drops speakers below the minimum clip count, and the hidden count feeds the one
/// review note line. Same input, same groups.
internal static class VoiceClipPacker
{
    internal const double JoinSeconds = 0.3;
    internal const double MinClipSeconds = 5.0;
    internal const double OptimalClipSeconds = 6.0;
    internal const double PreferredMaxClipSeconds = 7.0;
    internal const double MaxClipSeconds = 9.0;
    internal const double EndPadSeconds = 0.09;
    internal const double MinPadGapSeconds = 0.05;
    internal const double EndPadClampSeconds = 0.02;
    internal const double MinSingleWordPieceSeconds = 0.8;
    internal const double MinNormalCharsPerSecond = 9.0;
    internal const double MaxNormalCharsPerSecond = 20.0;

    private const double Epsilon = 1e-9;
    private static readonly char[] StopMarks =
        ['.', '!', '?', '…', ',', ';', ':', '—', '–', '-'];

    private static readonly char[] ClosingMarks = ['"', '\'', '”', '’', ')', ']', '}'];

    internal static VoicePackingResult Pack(
        IReadOnlyList<SttProtocol.SttWord> words, VoicePackingSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(words);
        settings ??= new VoicePackingSettings();

        var piecesBySpeaker = new Dictionary<string, List<VoicePiece>>(StringComparer.Ordinal);
        var speechBySpeaker = new Dictionary<string, double>(StringComparer.Ordinal);
        var skippingBySpeaker = new Dictionary<string, bool>(StringComparer.Ordinal);
        var firstSeen = new Dictionary<string, int>(StringComparer.Ordinal);
        double pauseSeconds = Math.Max(0, settings.PauseSplitMs) / 1000.0;
        var run = new List<SttProtocol.SttWord>();
        string? runSpeaker = null;

        void FlushRun()
        {
            if (run.Count == 0)
                return;
            bool skipping = skippingBySpeaker.GetValueOrDefault(runSpeaker!);
            piecesBySpeaker[runSpeaker!].AddRange(CutPieces(runSpeaker!, run, pauseSeconds, ref skipping));
            skippingBySpeaker[runSpeaker!] = skipping;
            run.Clear();
        }

        List<SttProtocol.SttWord> padded = PadEndTimes(words);
        for (int i = 0; i < padded.Count; i++)
        {
            SttProtocol.SttWord word = padded[i];
            if (string.IsNullOrWhiteSpace(word.Text))
                continue;
            // Explicit "" means diarized but unattributed, so the word is dropped. A null
            // speaker is a pre-diarization transcript and keeps packing as before.
            if (word.Overlap || word.Speaker == "")
            {
                FlushRun();
                continue;
            }
            string speaker = word.Speaker ?? "";
            if (run.Count > 0 && !string.Equals(speaker, runSpeaker, StringComparison.Ordinal))
                FlushRun();
            if (firstSeen.TryAdd(speaker, i))
            {
                piecesBySpeaker.Add(speaker, []);
                speechBySpeaker.Add(speaker, 0);
            }
            runSpeaker = speaker;
            run.Add(word);
            speechBySpeaker[speaker] += Math.Max(0, words[i].End - words[i].Start);
        }
        FlushRun();

        var ranked = firstSeen
            .Select(entry => new
            {
                Speaker = entry.Key,
                FirstSeen = entry.Value,
                SpeechSeconds = speechBySpeaker[entry.Key],
                Pieces = piecesBySpeaker[entry.Key],
            })
            .OrderByDescending(entry => entry.SpeechSeconds)
            .ThenBy(entry => entry.FirstSeen)
            .Select(entry => new RankedSpeaker(
                entry.Speaker,
                entry.SpeechSeconds,
                PackPieces(entry.Pieces, Math.Max(0, settings.MaxClipsPerSpeaker))))
            .ToList();

        int top = Math.Max(0, settings.TopSpeakers);
        int minClips = Math.Max(0, settings.MinClipsPerSpeaker);
        List<RankedSpeaker> visible = ranked
            .Take(top)
            .Where(speaker => speaker.Clips.Count >= minClips)
            .ToList();
        var groups = new List<VoiceSpeakerGroup>(visible.Count);
        for (int i = 0; i < visible.Count; i++)
        {
            RankedSpeaker speaker = visible[i];
            groups.Add(new VoiceSpeakerGroup(
                speaker.Speaker,
                (i + 1).ToString("D3", System.Globalization.CultureInfo.InvariantCulture),
                speaker.SpeechSeconds,
                speaker.Clips));
        }
        return new VoicePackingResult(groups, ranked.Count - groups.Count, ranked.Count);
    }

    /// <summary>
    /// Pads each word end into following silence, because measured trailing phones decay past
    /// the whisper boundary: the last word gains the full pad, any other word gains it only
    /// past a short gap and never closer than the clamp before the next word, so padding takes
    /// silence or reverb and never another word's onset.
    /// </summary>
    private static List<SttProtocol.SttWord> PadEndTimes(IReadOnlyList<SttProtocol.SttWord> words)
    {
        var padded = new List<SttProtocol.SttWord>(words.Count);
        for (int i = 0; i < words.Count; i++)
        {
            SttProtocol.SttWord word = words[i];
            if (i + 1 < words.Count && words[i + 1].Start - word.End > MinPadGapSeconds)
                word = word with
                {
                    End = Math.Min(word.End + EndPadSeconds, words[i + 1].Start - EndPadClampSeconds),
                };
            else if (i + 1 == words.Count)
                word = word with { End = word.End + EndPadSeconds };
            padded.Add(word);
        }
        return padded;
    }

    /// <summary>
    /// Normalizes a piece transcript for reference use: whitespace runs collapse to single
    /// spaces and the text is trimmed. Original casing and punctuation stay because they are
    /// prosody cues the clone reads. End marks stay: the piece boundary is the punctuation, so
    /// stripping here would erase every comma and period from the joined clip transcript.
    /// </summary>
    private static string NormalizeTranscript(string text) =>
        string.Join(" ", text.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries));

    private static List<VoicePiece> CutPieces(
        string speaker, IReadOnlyList<SttProtocol.SttWord> words, double pauseSeconds, ref bool skipping)
    {
        var pieces = new List<VoicePiece>();
        var pending = new List<SttProtocol.SttWord>();

        void Flush()
        {
            if (pending.Count == 0)
                return;
            if (pending.Count == 1 && pending[0].End - pending[0].Start < MinSingleWordPieceSeconds)
            {
                // A lone interjection ("Oh", "Yes") carries no voiceprint and would join a
                // later clip as a foreign-sounding fragment, so it never becomes clip material.
                pending.Clear();
                return;
            }
            pieces.Add(new VoicePiece(
                speaker,
                pending[0].Start,
                pending[^1].End,
                NormalizeTranscript(string.Join(" ", pending.Select(word => word.Text)))));
            pending.Clear();
        }

        foreach (SttProtocol.SttWord word in words)
        {
            if (skipping)
            {
                // A span over nine seconds with no stop is already dropped. Cutting resumes
                // after the next stop, so the skipped sentence never opens the next piece.
                if (EndsSentence(word.Text))
                    skipping = false;
                continue;
            }
            if (pending.Count > 0 && word.Start - pending[^1].End > pauseSeconds)
                Flush();
            pending.Add(word);
            bool stop = EndsSentence(word.Text);
            if (word.End - pending[0].Start > MaxClipSeconds)
            {
                if (stop)
                {
                    Flush();
                }
                else
                {
                    pending.Clear();
                    skipping = true;
                }
            }
            else if (stop)
            {
                Flush();
            }
        }
        Flush();
        return pieces;
    }

    private static List<VoicePackedClip> PackPieces(List<VoicePiece> pieces, int maxClips)
    {
        var clips = new List<VoicePackedClip>();
        if (pieces.Count == 0 || maxClips == 0)
            return clips;
        var used = new bool[pieces.Count];
        for (int seed = 0; seed < pieces.Count; seed++)
        {
            if (used[seed])
                continue;
            double seedDuration = pieces[seed].Duration;
            if (seedDuration + 2 * JoinSeconds > MaxClipSeconds + Epsilon)
                continue;

            var selected = new List<int> { seed };
            double total = seedDuration;
            int last = seed;
            while (true)
            {
                if (total + Epsilon >= OptimalClipSeconds)
                    break;
                int best = -1;
                for (int candidate = last + 1; candidate < pieces.Count; candidate++)
                {
                    if (used[candidate])
                        continue;
                    double duration = pieces[candidate].Duration;
                    if (duration > MaxClipSeconds + Epsilon ||
                        total + JoinSeconds + duration + 2 * JoinSeconds > MaxClipSeconds + Epsilon)
                        continue;
                    best = candidate;
                    break;
                }
                if (best < 0)
                    break;
                double next = total + JoinSeconds + pieces[best].Duration;
                if (total + Epsilon >= MinClipSeconds && next > PreferredMaxClipSeconds + Epsilon)
                    break;
                selected.Add(best);
                total = next;
                last = best;
            }

            if (total + Epsilon < MinClipSeconds)
                continue;
            foreach (int index in selected)
                used[index] = true;
            clips.Add(new VoicePackedClip(
                clips.Count, selected.Select(index => pieces[index]).ToList()));
        }
        // Normal-pace clips rank before outlier-pace clips so cap selection and the auto
        // golden star avoid extreme paces; the stable sort keeps timeline order within
        // each pace class.
        return clips
            .OrderBy(clip => !clip.HasNormalPace)
            .Take(maxClips)
            .Select((clip, index) => new VoicePackedClip(index, clip.Pieces))
            .ToList();
    }

    /// <summary>
    /// A stop is terminal punctuation, allowing closing quotes or brackets after it, so
    /// <c>us."</c> closes a piece while a dash inside a word does not.
    /// </summary>
    private static bool EndsSentence(string text)
    {
        int end = text.Length - 1;
        while (end >= 0 && ClosingMarks.Contains(text[end]))
            end--;
        return end >= 0 && StopMarks.Contains(text[end]);
    }

    private sealed record RankedSpeaker(
        string Speaker, double SpeechSeconds, List<VoicePackedClip> Clips);
}
