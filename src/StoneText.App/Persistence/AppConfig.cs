namespace StoneText.App.Persistence;

/// <summary>Validated <c>config.json</c> values. No hidden defaults exist; every field is required.</summary>
public sealed record AppConfig(
    string DataRoot,
    int EdgeConcurrency,
    int ExportConcurrency,
    int ExportBitrateBps,
    int ExportCompressionLevel);
