namespace StoneText.App.Persistence;

/// <summary>
/// The required <c>log.level</c> value. Error, Warning, and Info all mean the same Information
/// floor, because the file always keeps information and above; Debug adds debug detail. The
/// setting is not a four-way filter.
/// </summary>
public enum LogLevelSetting
{
    Error,
    Warning,
    Info,
    Debug,
}
