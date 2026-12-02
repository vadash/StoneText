namespace StoneText.App.Analysis.Online;

/// <summary>One LLM-facing message: the role plus the exact text sent on the wire.</summary>
public sealed record OnlinePromptMessage(string Role, string Content);

/// <summary>One few-shot example: the model input plus the ideal JSON output.</summary>
public sealed record OnlinePromptExample(string Input, string Output, string? Label = null);

