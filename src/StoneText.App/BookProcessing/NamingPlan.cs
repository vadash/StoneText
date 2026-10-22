namespace StoneText.App.BookProcessing;

/// <summary>
/// Fixed naming inputs for the later export stages: the <c>&lt;stem&gt;--&lt;uuid&gt;</c> folder
/// and the identical metadata file name used beside the audio and one level up. Creating those
/// output paths belongs to the conversion-lifecycle tickets, not to import.
/// </summary>
public sealed record NamingPlan(string Stem, string ConversionId)
{
    public string FolderName => $"{Stem}--{ConversionId}";

    public string MetadataFileName => $"{FolderName}.json";
}
