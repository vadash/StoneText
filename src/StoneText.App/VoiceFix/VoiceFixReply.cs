using System.Text.Json;
using System.Text.RegularExpressions;

namespace StoneText.App.VoiceFix;

internal sealed record VoiceFixCorrection(int Index, string Code);

internal sealed record VoiceFixValidation(
    IReadOnlyList<VoiceFixCorrection> Corrections,
    bool IsDegenerate);

internal static partial class VoiceFixReply
{
    [GeneratedRegex(@"\[(?:[^\[\]]|\[[^\[\]]*\])*\]", RegexOptions.Singleline)]
    private static partial Regex OutermostArray();

    public static VoiceFixValidation Validate(
        string reply,
        string? finishReason,
        IReadOnlyList<VoiceFixPassage> passages,
        IReadOnlySet<string> roster,
        string blockName,
        Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(reply);
        ArgumentNullException.ThrowIfNull(passages);
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(blockName);
        ArgumentNullException.ThrowIfNull(log);

        if (string.Equals(finishReason, "length", StringComparison.Ordinal))
        {
            log(DegenerateLine(blockName, null, "finish:length truncation"));
            return new VoiceFixValidation([], true);
        }
        if (!TryParseArray(reply, out JsonElement array))
        {
            log(DegenerateLine(blockName, null, "no parseable array"));
            return new VoiceFixValidation([], true);
        }
        if (array.GetArrayLength() == 0)
        {
            return new VoiceFixValidation([], false);
        }

        var kept = new List<VoiceFixCorrection>();
        var winners = new Dictionary<int, VoiceFixCorrection>();
        var winnersOrder = new List<int>();
        bool sawInvalid = false;
        foreach (JsonElement item in array.EnumerateArray())
        {
            VoiceFixCorrection? correction = Classify(item, passages, roster, blockName, log, out bool invalid);
            if (invalid)
            {
                sawInvalid = true;
                continue;
            }
            if (correction is null)
            {
                continue;
            }
            if (!winners.ContainsKey(correction.Index))
            {
                winnersOrder.Add(correction.Index);
            }
            winners[correction.Index] = correction;
        }
        foreach (int index in winnersOrder)
        {
            kept.Add(winners[index]);
        }
        if (kept.Count == 0 && sawInvalid)
        {
            return new VoiceFixValidation([], true);
        }
        return new VoiceFixValidation(kept, false);
    }

    private static bool TryParseArray(string reply, out JsonElement array)
    {
        array = default;
        if (string.IsNullOrWhiteSpace(reply))
        {
            return false;
        }
        foreach (Match match in OutermostArray().Matches(reply))
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(match.Value);
            }
            catch (JsonException)
            {
                continue;
            }
            using (document)
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Array)
                {
                    array = root.Clone();
                    return true;
                }
                if (root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("corrections", out JsonElement corrections)
                    && corrections.ValueKind == JsonValueKind.Array)
                {
                    array = corrections.Clone();
                    return true;
                }
            }
        }
        return false;
    }

    private static VoiceFixCorrection? Classify(
        JsonElement item,
        IReadOnlyList<VoiceFixPassage> passages,
        IReadOnlySet<string> roster,
        string blockName,
        Action<string> log,
        out bool invalid)
    {
        invalid = false;
        if (item.ValueKind != JsonValueKind.Object)
        {
            invalid = true;
            log(DropLine(blockName, "?", "invalid", "non-object element"));
            return null;
        }
        if (!HasExactKeys(item))
        {
            invalid = true;
            log(DropLine(blockName, IndexText(item), "invalid", "keys must be exactly {i, code}"));
            return null;
        }
        JsonElement indexElement = item.GetProperty("i");
        JsonElement codeElement = item.GetProperty("code");
        if (indexElement.ValueKind != JsonValueKind.Number
            || !indexElement.TryGetInt32(out int index)
            || indexElement.GetRawText().Contains('.'))
        {
            invalid = true;
            log(DropLine(blockName, IndexText(item), "invalid", "i is not an integer"));
            return null;
        }
        if (index < 0)
        {
            log(DropLine(blockName, index.ToString(System.Globalization.CultureInfo.InvariantCulture), "no-op", "negative index"));
            return null;
        }
        if (index >= passages.Count)
        {
            invalid = true;
            log(DropLine(blockName, index.ToString(System.Globalization.CultureInfo.InvariantCulture), "invalid", "i out of range"));
            return null;
        }
        if (codeElement.ValueKind != JsonValueKind.String)
        {
            invalid = true;
            log(DropLine(blockName, index.ToString(System.Globalization.CultureInfo.InvariantCulture), "invalid", "code is not a string"));
            return null;
        }
        string code = codeElement.GetString()!;
        if (code.Length == 0 || !code.All(char.IsDigit))
        {
            invalid = true;
            log(DropLine(blockName, index.ToString(System.Globalization.CultureInfo.InvariantCulture), "invalid", "code is not a digit string"));
            return null;
        }
        VoiceFixPassage passage = passages[index];
        if (passage.IsNarrator)
        {
            log(DropLine(blockName, index.ToString(System.Globalization.CultureInfo.InvariantCulture), "narrator", "addresses narrator segment"));
            return null;
        }
        if (!roster.Contains(code))
        {
            log(DropLine(blockName, index.ToString(System.Globalization.CultureInfo.InvariantCulture), "no-op", "code outside roster"));
            return null;
        }
        if (string.Equals(passage.SpeakerId, code, StringComparison.Ordinal))
        {
            log(DropLine(blockName, index.ToString(System.Globalization.CultureInfo.InvariantCulture), "no-op", "same speaker as current"));
            return null;
        }
        return new VoiceFixCorrection(index, code);
    }

    private static bool HasExactKeys(JsonElement item)
    {
        bool sawI = false;
        bool sawCode = false;
        foreach (JsonProperty property in item.EnumerateObject())
        {
            if (property.NameEquals("i"))
            {
                if (sawI)
                {
                    return false;
                }
                sawI = true;
            }
            else if (property.NameEquals("code"))
            {
                if (sawCode)
                {
                    return false;
                }
                sawCode = true;
            }
            else
            {
                return false;
            }
        }
        return sawI && sawCode;
    }

    private static string IndexText(JsonElement item)
    {
        if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("i", out JsonElement index))
        {
            return index.ValueKind switch
            {
                JsonValueKind.Number => index.GetRawText(),
                JsonValueKind.String => index.GetString() ?? "?",
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Null => "null",
                _ => "?",
            };
        }
        return "?";
    }

    private static string DropLine(string blockName, string index, string kind, string reason) =>
        $"voice-fix block '{blockName}': drop i={index} class={kind} reason={reason}";

    private static string DegenerateLine(string blockName, string? index, string reason) =>
        index is null
            ? $"voice-fix block '{blockName}': degenerate reason={reason}"
            : $"voice-fix block '{blockName}': degenerate i={index} reason={reason}";
}
