namespace StoneText.App.Bootstrap;

/// <summary>
/// A fatal launch failure whose message names the offending file, field, or path and is shown to
/// the user before the app exits. No fallback configuration or data root exists.
/// </summary>
public sealed class BootstrapFailedException(string message) : Exception(message);
