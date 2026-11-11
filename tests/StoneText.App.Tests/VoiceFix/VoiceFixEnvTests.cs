using System.Text;
using System.Text.Json;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.VoiceFix;
using Xunit;

namespace StoneText.App.Tests.VoiceFix;

/// <summary>
/// The provider env contract: JSONL order, seven required fields, the <c>type</c> dispatch key, a
/// verbatim URL, malformed-line skip with a warning naming the line, the silent offline default,
/// and the read-only guarantee.
/// </summary>
public sealed class VoiceFixEnvTests
{
    private const string FullLine =
        """{"name":"primary","type":"openai","url":"https://llm.example.com/v1/chat/completions?route=1","key":"secret","model":"model-x","max_input_tokens":16000,"max_output_tokens":8000,"temperature":0.0,"chat_template_kwargs":{"enable_thinking":false}}""";

    private const string SecondLine =
        """{"name":"backup","type":"anthropic","url":"https://api.example.com/v1/messages","key":"second-key","model":"claude-x","max_input_tokens":32000,"max_output_tokens":4000}""";

    [Fact]
    public void Valid_lines_load_in_file_order_with_every_field_and_verbatim_url()
    {
        string directory = WriteEnv(FullLine + "\n" + SecondLine + "\n");
        var warnings = new List<string>();

        IReadOnlyList<VoiceFixEntry> entries = VoiceFixEnv.Load(directory, warnings.Add);

        Assert.Empty(warnings);
        Assert.Equal(2, entries.Count);
        Assert.Equal("primary", entries[0].Name);
        Assert.Equal(VoiceFixEntryType.OpenAi, entries[0].Type);
        Assert.Equal("https://llm.example.com/v1/chat/completions?route=1", entries[0].Url);
        Assert.Equal("secret", entries[0].Key);
        Assert.Equal("model-x", entries[0].Model);
        Assert.Equal(16000, entries[0].MaxInputTokens);
        Assert.Equal(8000, entries[0].MaxOutputTokens);
        Assert.Equal("0.0", entries[0].Temperature!.Value.GetRawText());
        Assert.False(
            entries[0].ChatTemplateKwargs!.Value.GetProperty("enable_thinking").GetBoolean());
        Assert.Equal("backup", entries[1].Name);
        Assert.Equal(VoiceFixEntryType.Anthropic, entries[1].Type);
        Assert.Null(entries[1].Temperature);
        Assert.Null(entries[1].ChatTemplateKwargs);
    }

    [Fact]
    public void A_non_json_line_is_skipped_and_the_valid_lines_still_load_in_order()
    {
        string other = SecondLine;
        string directory = WriteEnv(FullLine + "\nthis is not json\n" + other + "\n");
        var warnings = new List<string>();

        IReadOnlyList<VoiceFixEntry> entries = VoiceFixEnv.Load(directory, warnings.Add);

        Assert.Equal(["primary", "backup"], entries.Select(entry => entry.Name).ToArray());
        string warning = Assert.Single(warnings);
        Assert.Contains(Path.Combine(directory, VoiceFixEnv.FileName), warning, StringComparison.Ordinal);
        Assert.Contains("line 2", warning, StringComparison.Ordinal);
        Assert.Contains("entry skipped", warning, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("type")]
    [InlineData("url")]
    [InlineData("key")]
    [InlineData("model")]
    [InlineData("max_input_tokens")]
    [InlineData("max_output_tokens")]
    public void A_line_missing_any_required_field_is_skipped_with_a_warning_naming_the_line(
        string field)
    {
        Dictionary<string, string> fields = Fields();
        string first = LineOf(fields);
        fields.Remove(field);
        string directory = WriteEnv(first + "\n" + LineOf(fields) + "\n");
        var warnings = new List<string>();

        IReadOnlyList<VoiceFixEntry> entries = VoiceFixEnv.Load(directory, warnings.Add);

        Assert.Single(entries);
        string warning = Assert.Single(warnings);
        Assert.Contains("line 2", warning, StringComparison.Ordinal);
        Assert.Contains(field, warning, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("name", "7")]
    [InlineData("url", "null")]
    [InlineData("key", "null")]
    [InlineData("model", "false")]
    [InlineData("max_input_tokens", "\"16000\"")]
    [InlineData("max_output_tokens", "8000.5")]
    public void A_required_field_of_the_wrong_type_is_skipped(
        string field, string value)
    {
        Dictionary<string, string> fields = Fields();
        fields[field] = value;
        string directory = WriteEnv(LineOf(fields) + "\n");
        var warnings = new List<string>();

        IReadOnlyList<VoiceFixEntry> entries = VoiceFixEnv.Load(directory, warnings.Add);

        Assert.Empty(entries);
        string warning = Assert.Single(warnings);
        Assert.Contains("line 1", warning, StringComparison.Ordinal);
        Assert.Contains(field, warning, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"gemini\"")]
    [InlineData("\"OpenAI\"")]
    [InlineData("20")]
    public void A_type_other_than_openai_or_anthropic_is_malformed(string type)
    {
        Dictionary<string, string> fields = Fields();
        fields["type"] = type;
        string directory = WriteEnv(LineOf(fields) + "\n");
        var warnings = new List<string>();

        IReadOnlyList<VoiceFixEntry> entries = VoiceFixEnv.Load(directory, warnings.Add);

        Assert.Empty(entries);
        string warning = Assert.Single(warnings);
        Assert.Contains("line 1", warning, StringComparison.Ordinal);
        Assert.Contains("type", warning, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("temperature", "\"hot\"")]
    [InlineData("chat_template_kwargs", "[]")]
    public void An_optional_field_of_the_wrong_shape_skips_the_line(
        string field, string value)
    {
        Dictionary<string, string> fields = Fields();
        fields[field] = value;
        string directory = WriteEnv(LineOf(fields) + "\n");
        var warnings = new List<string>();

        IReadOnlyList<VoiceFixEntry> entries = VoiceFixEnv.Load(directory, warnings.Add);

        Assert.Empty(entries);
        string warning = Assert.Single(warnings);
        Assert.Contains(field, warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Optional_top_p_never_changes_a_valid_line()
    {
        Dictionary<string, string> fields = Fields();
        fields["top_p"] = "0.9";
        string directory = WriteEnv(LineOf(fields) + "\n");
        var warnings = new List<string>();

        IReadOnlyList<VoiceFixEntry> entries = VoiceFixEnv.Load(directory, warnings.Add);

        Assert.Single(entries);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Blank_lines_between_entries_are_not_malformed()
    {
        string directory = WriteEnv("\n" + FullLine + "\n\n" + SecondLine + "\n");
        var warnings = new List<string>();

        IReadOnlyList<VoiceFixEntry> entries = VoiceFixEnv.Load(directory, warnings.Add);

        Assert.Equal(["primary", "backup"], entries.Select(entry => entry.Name).ToArray());
        Assert.Empty(warnings);
    }

    [Fact]
    public void Missing_file_is_the_silent_offline_default()
    {
        string directory = WorkPaths.NewCaseDirectory("voice-fix-env");
        var warnings = new List<string>();

        IReadOnlyList<VoiceFixEntry> entries = VoiceFixEnv.Load(directory, warnings.Add);

        Assert.Empty(entries);
        Assert.Empty(warnings);
        Assert.False(File.Exists(Path.Combine(directory, VoiceFixEnv.FileName)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n\t\r\n")]
    public void Empty_or_whitespace_only_file_is_the_silent_offline_default(string content)
    {
        string directory = WriteEnv(content);
        var warnings = new List<string>();

        IReadOnlyList<VoiceFixEntry> entries = VoiceFixEnv.Load(directory, warnings.Add);

        Assert.Empty(entries);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Zero_valid_entries_resolve_to_the_offline_default_with_line_warnings()
    {
        string directory = WriteEnv(
            "not json\n" + """{"name":"primary"}""" + "\n" + """{"name":"x","type":"other"}""" + "\n");
        var warnings = new List<string>();

        IReadOnlyList<VoiceFixEntry> entries = VoiceFixEnv.Load(directory, warnings.Add);

        Assert.Empty(entries);
        Assert.Equal(3, warnings.Count);
        Assert.Contains("line 1", warnings[0], StringComparison.Ordinal);
        Assert.Contains("line 2", warnings[1], StringComparison.Ordinal);
        Assert.Contains("line 3", warnings[2], StringComparison.Ordinal);
    }

    [Fact]
    public void Loading_never_creates_or_rewrites_the_env_file()
    {
        string directory = WorkPaths.NewCaseDirectory("voice-fix-env");
        string path = Path.Combine(directory, VoiceFixEnv.FileName);
        byte[] original = Encoding.UTF8.GetBytes(FullLine + "\n");
        File.WriteAllBytes(path, original);
        DateTime written = File.GetLastWriteTimeUtc(path);

        VoiceFixEnv.Load(directory);

        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
    }

    private static string WriteEnv(string content)
    {
        string directory = WorkPaths.NewCaseDirectory("voice-fix-env");
        File.WriteAllText(Path.Combine(directory, VoiceFixEnv.FileName), content);
        return directory;
    }

    private static Dictionary<string, string> Fields()
    {
        using JsonDocument document = JsonDocument.Parse(FullLine);
        return document.RootElement.EnumerateObject()
            .ToDictionary(property => property.Name, property => property.Value.GetRawText());
    }

    private static string LineOf(IReadOnlyDictionary<string, string> fields) =>
        "{" + string.Join(",", fields.Select(pair => $"\"{pair.Key}\":{pair.Value}")) + "}";
}
