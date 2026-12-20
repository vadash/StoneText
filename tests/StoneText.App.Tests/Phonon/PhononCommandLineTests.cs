using StoneText.App.Persistence;
using StoneText.App.Phonon;
using StoneText.App.ProcessControl;
using Xunit;

namespace StoneText.App.Tests.Phonon;

/// <summary>
/// The command line is the whole contract with ptts: the text is positional, every pinned fact
/// travels as its own flag, and the chunk is written to the caller's destination. A pinned child
/// must also run the thread count its slot allows, because one thread per sibling is what that
/// affinity was planned for.
/// </summary>
public sealed class PhononCommandLineTests
{
    [Fact]
    public void Every_option_precedes_the_separator_and_the_text_is_last()
    {
        PhononProviderOptions options = Options(@"C:\app folder\runtime\phonon");

        string line = PhononCommandLine.Arguments(
            options, new ChildLaunchSlot(0xCL, 2), "abc123", @"C:\tmp\chunk.wav", "Hello.");

        // The launcher supplies the executable itself, so the line starts at the first option and
        // ends with the text after the separator that stops ptts parsing it as an option.
        Assert.Equal(
            "-m \"C:\\app folder\\runtime\\phonon\\model\""
            + " --voice-catalog \"C:\\app folder\\runtime\\phonon\""
            + " --lang en --device cpu -v abc123 --quant q8_0 --weights model.q8.gguf"
            + " --threads 2 -o C:\\tmp\\chunk.wav"
            + " -- Hello.",
            line);
        // The text is an argument, not an option: ptts reads a positional TEXT and has no flag.
        Assert.DoesNotContain("--text", line, StringComparison.Ordinal);
    }

    [Fact]
    public void A_text_with_a_leading_hyphen_still_arrives_as_the_positional_text()
    {
        // Speech shaping strips the brackets from a bracketed line, so the text ptts receives can
        // begin with a hyphen; without the separator ptts reads '-4' as an option and exits 2.
        PhononProviderOptions options = Options(@"C:\runtime\phonon");

        string line = PhononCommandLine.Arguments(
            options, new ChildLaunchSlot(0xCL, 2), "abc123", @"C:\tmp\chunk.wav", "-4,398 Karmic Causality");

        Assert.EndsWith(" -o C:\\tmp\\chunk.wav -- \"-4,398 Karmic Causality\"", line, StringComparison.Ordinal);
    }

    [Fact]
    public void The_thread_count_comes_from_the_slot_and_a_self_choosing_slot_still_gets_one()
    {
        PhononProviderOptions options = Options(@"C:\runtime\phonon");

        string pinned = PhononCommandLine.Arguments(
            options, new ChildLaunchSlot(0x30L, 2), "abc123", @"C:\tmp\chunk.wav", "Hello.");
        string selfChoosing = PhononCommandLine.Arguments(
            options, new ChildLaunchSlot(0, 0), "abc123", @"C:\tmp\chunk.wav", "Hello.");

        Assert.Contains(" --threads 2 ", pinned, StringComparison.Ordinal);
        // ptts would take a thread count of 0 as "no threads at all"; the plan always names one,
        // so the fallback only has to stay positive.
        Assert.Contains(" --threads 1 ", selfChoosing, StringComparison.Ordinal);
    }

    [Fact]
    public void A_text_with_spaces_and_quotes_arrives_as_one_argument()
    {
        PhononProviderOptions options = Options(@"C:\runtime\phonon");

        string line = PhononCommandLine.Arguments(
            options, new ChildLaunchSlot(0xCL, 2), "abc123", @"C:\tmp\chunk.wav", "He said \"hi\" to me.");

        Assert.EndsWith(" -- \"He said \\\"hi\\\" to me.\"", line, StringComparison.Ordinal);
    }

    [Fact]
    public void The_cuda_variant_takes_the_sibling_folder_and_omits_the_cpu_only_quantization()
    {
        PhononProviderOptions options = Options(@"C:\runtime\phonon") with
        {
            Variant = PhononRuntimeVariant.ForDevice(PhononDevice.Cuda, @"C:\runtime\phonon"),
            Language = "fr",
        };

        string line = PhononCommandLine.Arguments(
            options, new ChildLaunchSlot(0xCL, 2), "abc123", @"C:\tmp\chunk.wav", "Bonjour.");

        Assert.Contains("-m C:\\runtime\\phonon-cuda\\model", line, StringComparison.Ordinal);
        Assert.Contains("--voice-catalog C:\\runtime\\phonon-cuda", line, StringComparison.Ordinal);
        Assert.Contains("--device cuda", line, StringComparison.Ordinal);
        Assert.Contains("--weights model.safetensors", line, StringComparison.Ordinal);
        Assert.DoesNotContain("--quant", line, StringComparison.Ordinal);
        Assert.Contains("--lang fr", line, StringComparison.Ordinal);
    }

    [Fact]
    public void A_custom_voice_catalog_override_names_the_staged_catalog_instead()
    {
        // ptts resolves a JSONL row's filename against the catalog folder it is given, so a custom
        // voice runs against the staged directory while everything else on the line stays pinned.
        PhononProviderOptions options = Options(@"C:\runtime\phonon");

        string line = PhononCommandLine.Arguments(
            options, new ChildLaunchSlot(0xCL, 2), "custom-id", @"C:\tmp\chunk.wav", "Hello.",
            voiceCatalog: @"C:\data\catalog\phonon");

        Assert.Contains("--voice-catalog C:\\data\\catalog\\phonon", line, StringComparison.Ordinal);
        Assert.DoesNotContain("--voice-catalog C:\\runtime\\phonon", line, StringComparison.Ordinal);
        Assert.Contains("-v custom-id", line, StringComparison.Ordinal);
    }

    private static PhononProviderOptions Options(string runtimeDirectory) => new()
    {
        Variant = PhononRuntimeVariant.ForDevice(PhononDevice.Cpu, runtimeDirectory),
        LaunchPlan = ChildLaunchPlan.ForSynthesis(ProcessorTopology.Read(), 2),
        Deadline = TimeSpan.FromMinutes(1),
    };
}
