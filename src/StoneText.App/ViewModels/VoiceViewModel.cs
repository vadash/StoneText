namespace StoneText.App.ViewModels;

/// <summary>
/// The Voice screen: the unnumbered helper screen beside Settings. This slice owns only the
/// empty state; ingress arrives in the next slice, so the screen reports no voice source yet.
/// </summary>
internal sealed class VoiceViewModel
{
    /// <summary>Whether a voice source file is held; false until ingress lands.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance", "CA1822:Mark members as static", Justification = "The view binds this instance property.")]
    public bool HasVoiceSource => false;
}
