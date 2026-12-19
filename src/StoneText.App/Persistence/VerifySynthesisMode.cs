using StoneText.App.Bootstrap;

namespace StoneText.App.Persistence;

/// <summary>The post-synthesis Whisper audit a conversion runs: off skips verification entirely,
/// flagged audits only chunks near the speaking-rate band edges or after a quality retry, and
/// local audits every freshly committed local chunk.</summary>
public enum VerifySynthesisMode
{
    Off,
    Flagged,
    Local,
}

/// <summary>The <c>verify_synthesis</c> setting's written names and their strict read-back.</summary>
internal static class VerifySynthesisModeNames
{
    public const string OffName = "off";

    public const string FlaggedName = "flagged";

    public const string LocalName = "local";

    public static string Name(VerifySynthesisMode mode) => mode switch
    {
        VerifySynthesisMode.Off => OffName,
        VerifySynthesisMode.Flagged => FlaggedName,
        VerifySynthesisMode.Local => LocalName,
        _ => throw new BootstrapFailedException(
            "verify_synthesis is not a supported value; use 'off', 'flagged', or 'local'."),
    };

    public static bool TryParse(string? raw, out VerifySynthesisMode mode)
    {
        switch (raw)
        {
            case OffName:
                mode = VerifySynthesisMode.Off;
                return true;
            case FlaggedName:
                mode = VerifySynthesisMode.Flagged;
                return true;
            case LocalName:
                mode = VerifySynthesisMode.Local;
                return true;
            default:
                mode = VerifySynthesisMode.Flagged;
                return false;
        }
    }
}
