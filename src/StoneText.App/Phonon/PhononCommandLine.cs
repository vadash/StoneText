using StoneText.App.Audio;
using StoneText.App.ProcessControl;

namespace StoneText.App.Phonon;

/// <summary>
/// The ptts command line for one chunk. Every value ptts would otherwise guess is passed
/// explicitly, so a chunk's audio depends on the pinned bundle alone and never on a Hugging Face
/// default. The text is positional: ptts has no text flag, and quoting is Windows command-line
/// quoting, not shell quoting. Every option comes first, then <c>--</c>, then the text, because
/// speech shaping can leave a leading hyphen (a bracketed line such as <c>[-4,398 ...]</c> loses
/// its brackets) that ptts would otherwise parse as an option. <c>-m</c> is a checkpoint path, and
/// <c>--weights</c> resolves relative to that root, so the weights value is the bare file name;
/// ptts rejects an absolute one.
/// </summary>
internal static class PhononCommandLine
{
    /// <summary>
    /// Everything after the executable, which the child launcher supplies itself: passing the
    /// executable here as well would hand ptts a second positional argument and make it reject the
    /// text as unexpected. A custom voice passes <paramref name="voiceCatalog"/>, the staged
    /// directory its JSONL row's filename resolves against, because ptts reads only paths inside
    /// the catalog folder it is given; built-in voices leave it null for the runtime catalog.
    /// </summary>
    public static string Arguments(
        PhononProviderOptions options,
        ChildLaunchSlot slot,
        string voiceId,
        string destinationPath,
        string text,
        string? voiceCatalog = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(slot);

        // A slot that lets the child choose its own thread count has none planned, and ptts reads
        // --threads 0 as no threads at all, so the fallback is one thread. Every plan the app
        // builds names a count, so this only protects a hand-built slot.
        int threads = slot.ThreadCount > 0 ? slot.ThreadCount : 1;
        var arguments = new List<string>
        {
            "-m", ToolProcess.QuoteArgument(options.Variant.ModelPath),
            "--voice-catalog", ToolProcess.QuoteArgument(voiceCatalog ?? options.VoiceCatalogArgument),
            "--lang", options.Language,
            "--device", options.Variant.Device,
            "-v", ToolProcess.QuoteArgument(voiceId),
        };
        if (options.Variant.Quantization is { } quantization)
        {
            arguments.Add("--quant");
            arguments.Add(quantization);
        }
        arguments.Add("--weights");
        arguments.Add(ToolProcess.QuoteArgument(options.Variant.WeightsFile));
        arguments.Add("--threads");
        arguments.Add(threads.ToString(System.Globalization.CultureInfo.InvariantCulture));
        arguments.Add("-o");
        arguments.Add(ToolProcess.QuoteArgument(destinationPath));
        arguments.Add("--");
        arguments.Add(ToolProcess.QuoteArgument(text));
        return string.Join(' ', arguments);
    }
}
