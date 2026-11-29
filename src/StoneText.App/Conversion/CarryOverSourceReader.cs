using System.Diagnostics;
using System.Text.Json;
using Serilog;
using StoneText.App.Workflow;

namespace StoneText.App.Conversion;

/// <summary>
/// Reads one exported book metadata document as a carry-over source. The document is accepted by
/// what it carries, not by what it declares: a foreign schema version and unknown top-level or
/// nested fields pass, because the private shape below names only the two arrays the carry-over
/// step needs. Both exported copies read the same, so the reader never depends on the location.
/// A refusal names the missing array or the file that is not a book metadata document, and the
/// screen shows that reason verbatim.
/// </summary>
internal static class CarryOverSourceReader
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly ILogger Log =
        Serilog.Log.ForContext("SourceContext", typeof(CarryOverSourceReader).FullName!);

    public static CarryOverSource Read(string path)
    {
        string fileName = Path.GetFileName(path);
        Log.Information(
            "Carry over {BookEvent}: reading {Path} ({FileName}).",
            "carry-over-start",
            path,
            fileName);
        var elapsed = Stopwatch.StartNew();
        try
        {
            MetadataDocument? document;
            try
            {
                using FileStream stream = File.OpenRead(path);
                document = JsonSerializer.Deserialize<MetadataDocument>(stream, Options);
            }
            catch (JsonException)
            {
                throw new CarryOverSourceException(NotMetadata(fileName));
            }
            if (document is null)
                throw new CarryOverSourceException(NotMetadata(fileName));
            if (document.Characters is null)
                throw new CarryOverSourceException("Carry over cast refused: the document has no characters array.");
            if (document.Assignments is null)
                throw new CarryOverSourceException("Carry over cast refused: the document has no assignments array.");
            var source = new CarryOverSource(fileName, document.Characters, document.Assignments, path);
            Log.Information(
                "Carry over {BookEvent}: {FileName} in {ElapsedMs} ms, {Characters} characters, {Assignments} assignments.",
                "carry-over-complete",
                fileName,
                elapsed.ElapsedMilliseconds,
                source.Characters.Count,
                source.Assignments.Count);
            return source;
        }
        catch (CarryOverSourceException failure)
        {
            Log.Warning(
                failure,
                "Carry over {BookEvent}: {Path} ({FileName}) refused.",
                "carry-over-refused",
                path,
                fileName);
            throw;
        }
    }

    private static string NotMetadata(string fileName) =>
        $"Carry over cast refused: \"{fileName}\" is not a book metadata document.";

    /// <summary>
    /// The only two members a metadata document must carry. Every other member of the exported
    /// shape, and every field a later version adds, is ignored by construction.
    /// </summary>
    private sealed record MetadataDocument(
        IReadOnlyList<CarriedCharacter>? Characters,
        IReadOnlyList<CarriedAssignment>? Assignments);
}

/// <summary>
/// A picked document the carry-over reader refused; the message is the visible refusal reason.
/// </summary>
internal sealed class CarryOverSourceException(string message) : Exception(message);
