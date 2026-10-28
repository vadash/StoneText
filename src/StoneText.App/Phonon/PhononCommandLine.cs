using StoneText.App.Audio;
using StoneText.App.ProcessControl;

namespace StoneText.App.Phonon;

/// <summary>
/// The ptts command line for one chunk. Every value ptts would otherwise guess is passed
/// explicitly, so a chunk's audio depends on the pinned bundle alone and never on a Hugging Face
/// default. The text is positional: ptts has no text flag, and quoting is Windows command-line
/// quoting, not shell quoting.
/// </summary>
internal static class PhononCommandLine
{
    /// <summary>
    /// The full command line, executable first, then the text, then the flags. This is the shape a
    /// log line or a bug report shows; the child process itself takes the executable separately and
    /// is started from <see cref="Arguments"/>.
    /// </summary>
    public static string Build(
        PhononProviderOptions options, ChildLaunchSlot slot, string voiceId, string destinationPath, string text) =>
        string.Join(' ', ToolProcess.QuoteArgument(Executable(options)), Arguments(options, slot, voiceId, destinationPath, text));

    /// <summary>
    /// Everything after the executable, which the child launcher supplies itself: passing the
    /// executable here as well would hand ptts a second positional argument and make it reject the
    /// text as unexpected.
    /// </summary>
    public static string Arguments(
        PhononProviderOptions options, ChildLaunchSlot slot, string voiceId, string destinationPath, string text)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(slot);

        // A slot that lets the child choose its own thread count has none planned, and ptts reads
        // --threads 0 as no threads at all, so the fallback is one thread. Every plan the app
        // builds names a count, so this only protects a hand-built slot.
        int threads = slot.ThreadCount > 0 ? slot.ThreadCount : 1;
        return string.Join(' ', new[]
        {
            ToolProcess.QuoteArgument(text),
            "-m", ToolProcess.QuoteArgument(options.ModelPath),
            "--voice-catalog", ToolProcess.QuoteArgument(options.VoiceCatalogArgument),
            "--lang", options.Language,
            "--device", options.Device,
            "-v", ToolProcess.QuoteArgument(voiceId),
            "--quant", options.Quantization,
            "--weights", ToolProcess.QuoteArgument(options.ModelWeights),
            "--threads", threads.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-o", ToolProcess.QuoteArgument(destinationPath),
        });
    }

    private static string Executable(PhononProviderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.ExecutablePath;
    }
}
