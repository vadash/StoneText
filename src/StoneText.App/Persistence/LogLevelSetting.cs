namespace StoneText.App.Persistence;

/// <summary>
/// The required <c>log.level</c> value, least to most verbose. The file always keeps
/// information and above; the setting only decides whether debug lands on disk too.
/// </summary>
public enum LogLevelSetting
{
    Error,
    Warning,
    Info,
    Debug,
}
