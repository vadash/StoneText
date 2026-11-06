namespace StoneText.App.Voice;

/// <summary>One reviewable reference clip: its order, audio window, and verbatim transcript.</summary>
internal sealed record ReferenceClip(int Index, double Start, double Duration, string Transcript);
