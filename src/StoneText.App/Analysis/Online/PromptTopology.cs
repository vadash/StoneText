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
format: 非JSON文本、评论与名称翻译 -> 省略，仅输出纯文本 JSON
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

    /// <summary>
    /// Stage 2 language rule. Its values are closed English enums and English evidence, so the
    /// source-language rule would contradict the schema. Only names inside evidence keep the source script.
    /// </summary>
    public const string EnglishEnumLanguageRules = """
<lang>
* **keys**: strictly english, matching the exact schema keys.
* **enums**: "match", "no_match", "high", "medium", "low" in english.
* **names**: keep the exact original script and spelling inside evidence.
* **evidence**: one english sentence.
</lang>
""";

    public const string ExecutionTrigger =
        "goal: return **only** one valid JSON object now.\n"
        + "* **reasoning**: null or one short note (max 5 words) about an ambiguous or corrected assignment.\n"
        + "* non-JSON wrappers, markdown fences, or prose -> omit, output raw JSON only.";

    public const string ExecutionTriggerNoReasoning =
        "goal: return **only** one valid JSON object now.\n"
        + "* non-JSON wrappers, markdown fences, or prose -> omit, output raw JSON only.";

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

    public static string AssembleUserConstraints(
        string rules,
        string schemaText,
        string languageRules = MirrorLanguageRules,
        string executionTrigger = ExecutionTrigger)
    {
        List<string> parts = [languageRules];
        if (rules.Length > 0)
        {
            parts.Add("<rules>\n" + rules + "\n</rules>");
        }

        parts.Add("<schema>\n" + schemaText + "\n</schema>");
        parts.Add(executionTrigger);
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
        foreach (string key in ShuffledCodes(width, Power(36, width), SentenceSeed(blockIndex)))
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

    /// <summary>
    /// Returns the first <paramref name="count"/> codes of a shuffled fixed-width base36 pool.
    /// The seed fixes the order, so identical inputs always mint identical codes.
    /// </summary>
    internal static IReadOnlyList<string> ShuffledCodes(int width, int count, int seed)
    {
        int poolSize = Power(36, width);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, poolSize);

        List<string> pool = new(poolSize);
        for (int value = 0; value < poolSize; value++)
        {
            pool.Add(Encode(value, width, LowerBase36));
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
    /// FNV-1a over UTF-16 code units. string.GetHashCode is randomized per process, so overlap
    /// seeds use this stable hash instead.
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
}
