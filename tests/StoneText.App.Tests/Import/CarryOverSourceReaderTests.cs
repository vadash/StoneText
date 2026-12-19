using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoneText.App.Conversion;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Import;

/// <summary>
/// A carried-over cast reads from any exported book metadata document the user picked: the reader
/// accepts a foreign schema version and unknown fields, refuses a document without one of its two
/// arrays with a reason the screen shows verbatim, and never depends on where the copy sits.
/// </summary>
public sealed class CarryOverSourceReaderTests
{
    private static string Document(
        bool characters = true,
        bool assignments = true,
        int schemaVersion = 99)
    {
        var root = new JsonObject
        {
            ["schema_version"] = schemaVersion,
            ["conversion_id"] = "0f0f0f0f-0f0f-0f0f-0f0f-0f0f0f0f0f0f",
            ["future_field"] = new JsonObject { ["anything"] = new JsonArray(1, 2, 3) },
            ["cast"] = new JsonObject { ["us"] = true, ["uk"] = false, ["other"] = false },
        };
        if (characters)
        {
            root["characters"] = new JsonArray(
                new JsonObject
                {
                    ["character_id"] = "1",
                    ["display_name"] = "Tom",
                    ["aliases"] = new JsonArray("Thomas", "Tommy"),
                    ["original_ids"] = new JsonArray("1", "7"),
                    ["preference"] = "male",
                    ["passage_count"] = 12,
                    ["samples"] = new JsonArray("Tom said hello."),
                    ["unknown_nested"] = new JsonObject { ["kept"] = false },
                },
                new JsonObject
                {
                    ["character_id"] = "2",
                    ["display_name"] = "Ada",
                    ["aliases"] = new JsonArray(),
                    ["preference"] = "female",
                    ["passage_count"] = 3,
                });
        }
        if (assignments)
        {
            root["assignments"] = new JsonArray(
                new JsonObject
                {
                    ["role"] = "narrator",
                    ["character_id"] = "1",
                    ["provider"] = "edge",
                    ["voice_id"] = "voice-tom",
                    ["provenance"] = "manual",
                    ["unknown_note"] = "ignored",
                },
                new JsonObject
                {
                    ["role"] = "fallback-female",
                    ["character_id"] = null,
                    ["provider"] = "phonon",
                    ["voice_id"] = "voice-fallback",
                    ["provenance"] = "automatic",
                });
        }
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static string WriteDocument(string caseDirectory, string fileName, string content)
    {
        string path = Path.Combine(caseDirectory, fileName);
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    [Fact]
    public void A_document_with_a_foreign_schema_and_unknown_fields_is_accepted()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carry-over-reader-foreign");
        string path = WriteDocument(caseDirectory, "ready--carried.json", Document());

        CarryOverSource source = CarryOverSourceReader.Read(path);

        Assert.Equal("ready--carried.json", source.FileName);
        Assert.Equal(2, source.Characters.Count);
        CarriedCharacter tom = source.Characters[0];
        Assert.Equal("Tom", tom.DisplayName);
        Assert.Equal(["Thomas", "Tommy"], tom.Aliases);
        Assert.Equal("male", tom.Preference);
        Assert.Equal(12, tom.PassageCount);
        Assert.Equal(["Tom said hello."], tom.Samples);
        Assert.Null(source.Characters[1].Samples);
        Assert.Equal(2, source.Assignments.Count);
        CarriedAssignment narrator = source.Assignments[0];
        Assert.Equal("narrator", narrator.Role);
        Assert.Equal("edge", narrator.Provider);
        Assert.Equal("voice-tom", narrator.VoiceId);
        Assert.Equal("manual", narrator.Provenance);
    }

    [Fact]
    public void A_document_without_a_characters_array_is_refused_with_its_reason()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carry-over-reader-no-characters");
        string path = WriteDocument(caseDirectory, "no-characters.json", Document(characters: false));

        CarryOverSourceException failure =
            Assert.Throws<CarryOverSourceException>(() => CarryOverSourceReader.Read(path));

        Assert.Equal(
            "Carry over cast refused: the document has no characters array.",
            failure.Message);
    }

    [Fact]
    public void A_document_without_an_assignments_array_is_refused_with_its_reason()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carry-over-reader-no-assignments");
        string path = WriteDocument(caseDirectory, "no-assignments.json", Document(assignments: false));

        CarryOverSourceException failure =
            Assert.Throws<CarryOverSourceException>(() => CarryOverSourceReader.Read(path));

        Assert.Equal(
            "Carry over cast refused: the document has no assignments array.",
            failure.Message);
    }

    [Fact]
    public void The_same_bytes_are_accepted_from_both_written_copies()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carry-over-reader-copies");
        string booksParent = BookOutput.BooksParent(caseDirectory);
        string folderName = BookOutput.FolderName("ready", "0f0f0f0f-0f0f-0f0f-0f0f-0f0f0f0f0f0f");
        string audioCopy = BookOutput.AudioMetadataPath(booksParent, folderName);
        string parentCopy = BookOutput.ParentMetadataPath(booksParent, folderName);
        Directory.CreateDirectory(Path.GetDirectoryName(audioCopy)!);
        File.WriteAllText(audioCopy, Document());
        File.WriteAllText(parentCopy, Document());

        CarryOverSource fromAudio = CarryOverSourceReader.Read(audioCopy);
        CarryOverSource fromParent = CarryOverSourceReader.Read(parentCopy);

        Assert.Equal(Path.GetFileName(audioCopy), fromAudio.FileName);
        Assert.Equal(Path.GetFileName(parentCopy), fromParent.FileName);
        Assert.Equal(Characters(fromAudio), Characters(fromParent));
        Assert.Equal(Assignments(fromAudio), Assignments(fromParent));
    }

    private static string[] Characters(CarryOverSource source) =>
        [.. source.Characters.Select(character =>
            $"{character.CharacterId}|{character.DisplayName}|{string.Join(",", character.Aliases)}"
            + $"|{character.Preference}|{character.PassageCount}")];

    private static string[] Assignments(CarryOverSource source) =>
        [.. source.Assignments.Select(assignment =>
            $"{assignment.Role}|{assignment.CharacterId}|{assignment.Provider}"
            + $"|{assignment.VoiceId}|{assignment.Provenance}")];
}
