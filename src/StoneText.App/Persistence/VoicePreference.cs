namespace StoneText.App.Persistence;

/// <summary>
/// One user preference for one catalog voice, identified by provider and voice id. The record
/// lives in <c>config.json</c> and outlives the catalog, so a preference for a voice the current
/// catalog no longer offers is kept until the user removes it. Neither flag changes a casting
/// assignment by itself; they only steer automatic casting and add row marks.
/// </summary>
public sealed record VoicePreference(string Provider, string VoiceId, bool Banned, string? Note);
