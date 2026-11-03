namespace StoneText.App.Persistence;

/// <summary>
/// The required <c>log.level</c> value, least to most verbose. The logger maps it to its own
/// severity threshold; nothing here decides what a level writes.
/// </summary>
public enum LogLevelSetting
{
    Error,
    Warning,
    Info,
    Debug,
}
