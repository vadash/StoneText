namespace StoneText.App.Persistence;

/// <summary>
/// One static role's remembered manual voice, identified by provider and voice id. The role key is
/// one of <c>narrator</c>, <c>fallback-female</c>, <c>fallback-male</c>, or
/// <c>unknown-speaker</c>; characters are never remembered, because a BookNLP cluster id is not
/// stable across analyses.
/// </summary>
public sealed record RememberedVoice(string RoleKey, string Provider, string VoiceId);
