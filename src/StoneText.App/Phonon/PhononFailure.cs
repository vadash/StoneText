using System.Globalization;
using System.Text.RegularExpressions;
using StoneText.App.Speech;

namespace StoneText.App.Phonon;

/// <summary>
/// ptts reports a failure as one stderr line and a non-zero exit, so the exit code and the wording
/// of that line are the whole evidence a chunk failed. The one distinction the line makes reliably
/// is whether it names a file path: ptts writes a path when it could not open an asset, which means
/// the voice or the checkpoint is unusable on this machine, and that is a local problem the user
/// can act on. Everything else is a synthesis failure. A clean exit that wrote audio is not a
/// failure at all, so the caller checks that first and never classifies a success. Cancellation
/// likewise never reaches this class: the child kills the process and rethrows.
/// </summary>
internal static partial class PhononFailure
{
    /// <summary>
    /// One chunk's failure category from what the child left behind. A clean exit is a local output
    /// failure whether the file is absent, empty, or short, because the file was the one thing the
    /// child owed; ptts's own exit code is only trusted for a non-zero status. The file's presence
    /// is not an input: the child returns before classifying when a clean exit left audio behind,
    /// and a clean exit that did not is the same failure whatever is on disk.
    /// </summary>
    public static TtsFailureCategory Classify(int exitCode, string standardError)
    {
        if (exitCode == 0)
            return TtsFailureCategory.LocalOutput;
        return NamesPath(standardError) ? TtsFailureCategory.VoiceUnusable : TtsFailureCategory.Synthesis;
    }

    /// <summary>The message a deadline expiry raises: the budget, the voice, and the tool.</summary>
    public static string DeadlineMessage(PhononProviderOptions options, string voiceId)
    {
        ArgumentNullException.ThrowIfNull(options);
        return $"ptts.exe missed its {options.Deadline.TotalMinutes.ToString("0.##", CultureInfo.InvariantCulture)}-minute deadline "
            + $"while synthesizing voice '{voiceId}' and was terminated.";
    }

    /// <summary>
    /// The message for a failed exit: ptts's own reason when it wrote one, so the user sees what the
    /// tool said rather than a paraphrase of it.
    /// </summary>
    public static string ExitMessage(string executable, int exitCode, string standardError) =>
        standardError.Length > 0
            ? $"{executable} exited with code {exitCode}: {standardError}"
            : $"{executable} exited with code {exitCode} and wrote no reason to stderr.";

    /// <summary>
    /// Whether the line names a filesystem path. ptts names the asset it could not open either as a
    /// Windows path with a drive letter, a UNC share, a POSIX path, or as text after <c>path:</c>.
    /// A quoted voice id or a bare name never matches, which is what keeps an unknown voice a
    /// synthesis failure.
    /// </summary>
    private static bool NamesPath(string standardError)
    {
        if (standardError.Length == 0)
            return false;
        return DrivePath().IsMatch(standardError)
            || UncPath().IsMatch(standardError)
            || PosixPath().IsMatch(standardError)
            || PathPrefix().IsMatch(standardError);
    }

    [GeneratedRegex(@"[A-Za-z]:[\\/]")]
    private static partial Regex DrivePath();

    [GeneratedRegex(@"(^|\s)\\\\[^\s]+")]
    private static partial Regex UncPath();

    [GeneratedRegex(@"(^|\s)/[^/\s]+/[^\s]*")]
    private static partial Regex PosixPath();

    [GeneratedRegex(@"\bpath:\s*[""']?[^\s""']+")]
    private static partial Regex PathPrefix();
}
