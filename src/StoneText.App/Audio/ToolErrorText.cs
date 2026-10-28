namespace StoneText.App.Audio;

/// <summary>
/// One tool failure's stderr, shortened for a message a user can read: FFmpeg writes its whole
/// diagnosis, while the sentence that names the file only needs the end of it.
/// </summary>
internal static class ToolErrorText
{
    private const int TailLimit = 600;

    /// <summary>
    /// Appends the tool's own words to a sentence: a period when it said nothing, otherwise an
    /// em dash and the end of its stderr, so one failure never reads as two messages.
    /// </summary>
    public static string Append(string sentence, string standardError) =>
        standardError.Length == 0 ? sentence + "." : sentence + " — " + Tail(standardError);

    /// <summary>The end of a tool's output, which is where FFmpeg puts the line that matters.</summary>
    public static string Tail(string value) =>
        value.Length <= TailLimit ? value : value[^TailLimit..];
}
