namespace StoneText.App.Persistence;

/// <summary>
/// One static role's remembered manual voice, identified by provider and voice id. The role key is
/// one of <c>narrator</c>, <c>fallback-female</c>, <c>fallback-male</c>, <c>unknown-speaker</c>, or
/// <c>system</c>; ordinary characters are never remembered, because a BookNLP cluster id is not
/// stable across analyses, while the System character row is the one named exception.
/// </summary>
public sealed record RememberedVoice(string RoleKey, string Provider, string VoiceId);
