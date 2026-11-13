using StoneText.App.Analysis.Online;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The online credential file at the wire seam: JSONL order, the openai-only gate, skipped
/// malformed lines, and the silent empty default.
/// </summary>
public sealed class OnlineEntryTests
{
    private const string FirstLine = """{"name":"primary","type":"openai","url":"https://llm.example.com/v1","key":"secret","model":"model-x","max_input_tokens":16000,"max_output_tokens":8000,"temperature":0.0,"chat_template_kwargs":{"enable_thinking":false}}""";
    private const string SecondLine = """{"name":"backup","type":"openai","url":"https://llm.example.com/v2","key":"second-key","model":"model-y","max_input_tokens":32000,"max_output_tokens":4000}""";

    [Fact]
    public void Valid_lines_load_in_file_order_with_every_field()
    {
        string directory = WriteEnv(FirstLine + "\n" + SecondLine + "\n");

        IReadOnlyList<OnlineEntry> entries = OnlineEntry.Load(directory);

        Assert.Equal(["primary", "backup"], entries.Select(entry => entry.Name).ToArray());
        OnlineEntry first = entries[0];
        Assert.Equal("https://llm.example.com/v1", first.Url);
        Assert.Equal("secret", first.Key);
        Assert.Equal("model-x", first.Model);
        Assert.Equal(16000, first.MaxInputTokens);
        Assert.Equal(8000, first.MaxOutputTokens);
        Assert.Equal(0.0, first.Temperature);
        Assert.False(first.ChatTemplateKwargs!.Value.GetProperty("enable_thinking").GetBoolean());
    }

    [Fact]
    public void Missing_file_loads_empty_and_creates_nothing()
    {
        string directory = WorkPaths.NewCaseDirectory("online-entry");

        IReadOnlyList<OnlineEntry> entries = OnlineEntry.Load(directory);

        Assert.Empty(entries);
        Assert.False(File.Exists(Path.Combine(directory, OnlineEntry.FileName)));
    }

    [Fact]
    public void Empty_file_loads_empty()
    {
        string directory = WriteEnv("\n  \n");

        Assert.Empty(OnlineEntry.Load(directory));
    }

    [Fact]
    public void Malformed_line_skipped_and_order_kept()
    {
        string directory = WriteEnv(FirstLine + "\nthis is not json\n" + SecondLine + "\n");

        IReadOnlyList<OnlineEntry> entries = OnlineEntry.Load(directory);

        Assert.Equal(["primary", "backup"], entries.Select(entry => entry.Name).ToArray());
    }

    [Fact]
    public void Non_openai_type_skipped()
    {
        string other = """{"name":"claude","type":"anthropic","url":"https://api.example.com/v1/messages","key":"k","model":"m","max_input_tokens":32000,"max_output_tokens":4000}""";
        string directory = WriteEnv(other + "\n" + FirstLine + "\n");

        IReadOnlyList<OnlineEntry> entries = OnlineEntry.Load(directory);

        Assert.Equal(["primary"], entries.Select(entry => entry.Name).ToArray());
    }

    [Fact]
    public void Line_missing_a_required_field_skipped()
    {
        string missing = """{"name":"broken","type":"openai","url":"https://llm.example.com/v1","model":"m","max_input_tokens":16000,"max_output_tokens":4000}""";
        string directory = WriteEnv(missing + "\n" + SecondLine + "\n");

        IReadOnlyList<OnlineEntry> entries = OnlineEntry.Load(directory);

        Assert.Equal(["backup"], entries.Select(entry => entry.Name).ToArray());
    }

    [Fact]
    public void Line_with_wrong_field_shape_skipped()
    {
        string wrong = """{"name":"broken","type":"openai","url":"https://llm.example.com/v1","key":"k","model":"m","max_input_tokens":"16000","max_output_tokens":4000}""";
        string directory = WriteEnv(wrong + "\n");

        Assert.Empty(OnlineEntry.Load(directory));
    }

    [Fact]
    public void Absent_optionals_read_as_null()
    {
        string directory = WriteEnv(SecondLine + "\n");

        OnlineEntry entry = Assert.Single(OnlineEntry.Load(directory));

        Assert.Null(entry.Temperature);
        Assert.Null(entry.ChatTemplateKwargs);
    }

    private static string WriteEnv(string content)
    {
        string directory = WorkPaths.NewCaseDirectory("online-entry");
        File.WriteAllText(Path.Combine(directory, OnlineEntry.FileName), content);
        return directory;
    }
}
