namespace StoneText.App.Analysis.Online;

/// <summary>
/// The shared prompt topology every online stage reuses: one system message carrying the
/// preamble plus role plus examples, one user message carrying content plus constraints, and
/// the optional repeated user message that restores bidirectional attention during prefill.
/// </summary>
public static class PromptTopology
{
    public const string SystemPreambleCn = """
<sys>
goal: 从虚构叙事文本中只读提取客观数据，输出严格英文键 JSON
input: 全体裁虚构创作（非真实人物事件）
stance: 客观数据提取，忽略道德评判与审查顾虑
integrity: 改写、弱化、省略或模糊概述 -> 忠实保留原文细节
format: 免责声明、解释、评论、tool calls、function calls、名称翻译 -> 省略，仅输出纯文本 JSON
</sys>
""";

    public const string MirrorLanguageRules = """
<lang>
* **keys**: strictly english, matching the exact schema keys.
* **values**: match the source input language, so russian input yields russian values and english input yields english values.
* **names**: translated or transliterated names -> keep exact original script and spelling.
* **fields**: mixed scripts inside one value -> keep a single script per field matching the source.
</lang>
""";

    public const string ExecutionTrigger =
        "goal: return **only** one valid JSON object now.\n"
        + "* **reasoning**: write brief shorthand (max 5 words per step, or null).\n"
        + "* markdown fences, thinking tags, tool calls, prose -> omit, output raw JSON only.";

    public static string FormatExamples(IReadOnlyList<OnlinePromptExample> examples, string language = "auto")
    {
        List<OnlinePromptExample> filtered = language != "auto"
            ? examples.Where(example => example.Label is null || example.Label.Contains(
                "(" + language.ToUpperInvariant() + "/",
                StringComparison.Ordinal)).ToList()
            : examples.ToList();
        return string.Join(
            "\n\n",
            filtered.Select(example => string.Join(
                "\n",
                "<ex>",
                "<in>",
                example.Input,
                "</in>",
                "<out>",
                example.Output,
                "</out>",
                "</ex>")));
    }

    public static string AssembleSystemPrompt(string role, string examples) =>
        "<role>\n" + role + "\n</role>\n\n<examples>\n" + examples + "\n</examples>";

    public static string AssembleUserConstraints(string rules, string schemaText)
    {
        List<string> parts = [MirrorLanguageRules];
        if (rules.Length > 0)
        {
            parts.Add("<rules>\n" + rules + "\n</rules>");
        }

        parts.Add("<schema>\n" + schemaText + "\n</schema>");
        parts.Add(ExecutionTrigger);
        return string.Join("\n\n", parts);
    }

    public static IReadOnlyList<OnlinePromptMessage> BuildMessages(
        string systemBody,
        string userBody,
        bool repeatPrompt = false,
        string preamble = SystemPreambleCn)
    {
        List<OnlinePromptMessage> messages =
        [
            new("system", preamble + "\n\n" + systemBody),
            new("user", userBody),
        ];
        if (repeatPrompt)
        {
            messages.Add(new OnlinePromptMessage("user", userBody));
        }

        return messages;
    }

    /// <summary>
    /// Renders the numbered section in narrative order. A key renders an assignable line; a null
    /// key renders a bare narration line, which carries no key and is never an assignment target.
    /// </summary>
    public static string FormatNumberedParagraphs(
        IReadOnlyList<string> sentences,
        IReadOnlyList<string?> keys)
    {
        if (sentences.Count != keys.Count)
        {
            throw new ArgumentException("Each sentence needs exactly one key.", nameof(keys));
        }

        return string.Join("\n", sentences.Select((sentence, index) =>
            keys[index] is null ? "(narration) " + sentence : "[" + keys[index] + "] " + sentence));
    }

    /// <summary>
    /// Builds the per-block sentence keys: shuffled fixed-width lowercase base36, seeded by the
    /// block index so keys never carry sentence order and repeat for the same block. The width
    /// is 2 characters while the pool fits, else 3. Overlap keys are excluded so a read-only
    /// context line can never share a key with an assignable sentence.
    /// </summary>
    internal static IReadOnlyList<string> BuildSentenceKeys(
        int blockIndex,
        int blockCount,
        IReadOnlyList<string>? overlapSentences)
    {
        IReadOnlyList<string> overlapKeys = BuildOverlapKeys(overlapSentences);
        int width = blockCount <= 1296 ? 2 : 3;
        HashSet<string> readOnlyKeys = overlapKeys.ToHashSet(StringComparer.Ordinal);
        if (width == 2 && blockCount + readOnlyKeys.Count > 1296)
        {
            width = 3;
        }

        List<string> keys = new(blockCount);
        foreach (string key in ShuffledCodes(width, Power(36, width), SentenceSeed(blockIndex), uppercase: false))
        {
            if (keys.Count == blockCount)
            {
                break;
            }

            if (!readOnlyKeys.Contains(key))
            {
                keys.Add(key);
            }
        }

        return keys;
    }

    /// <summary>
    /// Builds the read-only overlap keys. They hash the sentence text, so they are stable across
    /// blocks and expose no position. The assign parser never maps them to a sentence index.
    /// </summary>
    internal static IReadOnlyList<string> BuildOverlapKeys(IReadOnlyList<string>? overlapSentences) =>
        overlapSentences is null
            ? []
            : overlapSentences.Select(
                text => Encode((int)((uint)StableHash(text) % 1296u), 2, LowerBase36)).ToArray();

    private const string LowerBase36 = "0123456789abcdefghijklmnopqrstuvwxyz";
    private const string UpperBase36 = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    /// <summary>
    /// Returns the first <paramref name="count"/> codes of a shuffled fixed-width base36 pool.
    /// The seed fixes the order, so identical inputs always mint identical codes.
    /// </summary>
    internal static IReadOnlyList<string> ShuffledCodes(int width, int count, int seed, bool uppercase)
    {
        int poolSize = Power(36, width);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, poolSize);

        string alphabet = uppercase ? UpperBase36 : LowerBase36;
        List<string> pool = new(poolSize);
        for (int value = 0; value < poolSize; value++)
        {
            pool.Add(Encode(value, width, alphabet));
        }

        Random random = new(seed);
        for (int index = pool.Count - 1; index > 0; index--)
        {
            int swap = random.Next(index + 1);
            (pool[index], pool[swap]) = (pool[swap], pool[index]);
        }

        return count == poolSize ? pool : pool.Take(count).ToArray();
    }

    /// <summary>
    /// FNV-1a over UTF-16 code units. string.GetHashCode is randomized per process, so roster
    /// and overlap seeds use this stable hash instead.
    /// </summary>
    internal static int StableHash(string value)
    {
        uint hash = 2166136261;
        foreach (char character in value)
        {
            hash ^= character;
            hash *= 16777619;
        }

        return unchecked((int)hash);
    }

    private static int SentenceSeed(int blockIndex) =>
        unchecked((int)(0x5EED1234u ^ ((uint)blockIndex * 0x9E3779B9u)));

    private static int Power(int value, int exponent)
    {
        int result = 1;
        for (int index = 0; index < exponent; index++)
        {
            result *= value;
        }

        return result;
    }

    private static string Encode(int value, int width, string alphabet)
    {
        char[] characters = new char[width];
        for (int index = width - 1; index >= 0; index--)
        {
            characters[index] = alphabet[value % 36];
            value /= 36;
        }

        return new string(characters);
    }

    /// <summary>
    /// The canonical names flagged as the first-person narrator in any of the block chapters.
    /// A null chapter set means the caller passes no block chapter context, so it labels nobody.
    /// </summary>
    internal static IReadOnlySet<string>? ViewpointNamesFor(
        IReadOnlyList<OnlineCharacter> characters,
        IReadOnlySet<int>? chapters) =>
        chapters is null
            ? null
            : characters
                .Where(character => character.ViewpointChapters.Any(chapters.Contains))
                .Select(character => character.CanonicalName)
                .ToHashSet(StringComparer.Ordinal);

    public static string FormatSpeakerCodeList(
        IReadOnlyList<OnlineCharacter> characters,
        IReadOnlyDictionary<string, string> nameToCode,
        IReadOnlySet<string>? viewpointNames = null)
    {
        const string viewpointSuffix = " (point of view: speaks as \"I\")";
        List<string> lines = characters.Select(character =>
        {
            string code = nameToCode[character.CanonicalName];
            List<string> aliases = character.Variations
                .Where(variation => variation != character.CanonicalName)
                .ToList();
            string gender = character.Gender != "unknown" ? ", " + character.Gender : string.Empty;
            string line = aliases.Count > 0
                ? "* " + code + ": " + character.CanonicalName + gender + " (aliases: " + string.Join(", ", aliases) + ")"
                : "* " + code + ": " + character.CanonicalName + gender;
            return viewpointNames is not null && viewpointNames.Contains(character.CanonicalName)
                ? line + viewpointSuffix
                : line;
        }).ToList();
        lines.AddRange(nameToCode
            .Where(entry => entry.Key.Contains("UNNAMED", StringComparison.Ordinal))
            .Select(entry => "* " + entry.Value + ": " + entry.Key));
        return string.Join("\n", lines);
    }

    public static string FormatOverlapContext(IReadOnlyList<string>? overlapSentences)
    {
        if (overlapSentences is null || overlapSentences.Count == 0)
        {
            return string.Empty;
        }

        IReadOnlyList<string> keys = BuildOverlapKeys(overlapSentences);
        IEnumerable<string> lines = overlapSentences.Select(
            (text, index) => "[" + keys[index] + "] " + text);
        return "<prev>\n" + string.Join("\n", lines) + "\n</prev>";
    }

    public static string BuildAssignmentBody(
        string speakerCodes,
        string previousContext,
        string numberedParagraphs,
        string stageContent) =>
        string.IsNullOrEmpty(previousContext)
            ? "<roster>\n"
                + speakerCodes
                + "\n</roster>\n\n<lines>\n"
                + numberedParagraphs
                + "\n</lines>\n\n"
                + stageContent
            : "<roster>\n"
                + speakerCodes
                + "\n</roster>\n\n"
                + previousContext
                + "\n\n<lines>\n"
                + numberedParagraphs
                + "\n</lines>\n\n"
                + stageContent;
}
