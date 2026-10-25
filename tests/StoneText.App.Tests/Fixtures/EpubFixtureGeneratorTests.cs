using System.Security.Cryptography;
using System.Text.Json.Nodes;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Fixtures;

/// <summary>
/// Guards the committed smoke fixture EPUBs in <c>tests/fixtures/epub</c>: the desktop smoke imports
/// those committed bytes and never authors an EPUB, so they must always be exactly what
/// <see cref="EpubFixtureSet.WriteAll"/> produces. The committed EPUBs are tied to the pinned SDK's
/// deflate output; regeneration is the deliberate response to a mismatch. To regenerate:
/// <c>$env:STONETEXT_REGENERATE_EPUB_FIXTURES='1'; dotnet test tests/StoneText.App.Tests --filter
/// FullyQualifiedName~EpubFixtureGeneratorTests</c>, then unset the variable and rerun to prove byte
/// equality.
/// </summary>
public sealed class EpubFixtureGeneratorTests
{
    private const string RegenerateVariable = "STONETEXT_REGENERATE_EPUB_FIXTURES";

    private const string RegenerationCommand =
        "$env:STONETEXT_REGENERATE_EPUB_FIXTURES='1'; dotnet test tests/StoneText.App.Tests "
        + "--filter FullyQualifiedName~EpubFixtureGeneratorTests";

    [Fact]
    public void Committed_fixture_set_is_exactly_what_the_generator_writes()
    {
        string generatedDirectory = WorkPaths.NewCaseDirectory("epub-fixtures");
        EpubFixtureSet.WriteAll(generatedDirectory);

        string[] names = [.. EpubFixtureSet.FileNames, EpubFixtureSet.DescriptorFileName];
        if (Environment.GetEnvironmentVariable(RegenerateVariable) == "1")
        {
            Directory.CreateDirectory(EpubFixtureSet.CommittedDirectory);
            foreach (string name in names)
            {
                File.Copy(
                    Path.Combine(generatedDirectory, name),
                    Path.Combine(EpubFixtureSet.CommittedDirectory, name),
                    overwrite: true);
            }
        }

        var differences = new List<string>();
        foreach (string name in names)
        {
            string committedPath = Path.Combine(EpubFixtureSet.CommittedDirectory, name);
            string generatedPath = Path.Combine(generatedDirectory, name);
            if (!File.Exists(committedPath))
            {
                differences.Add($"{EpubFixtureSet.RelativeDirectory}/{name}: not committed");
                continue;
            }

            if (!File.ReadAllBytes(committedPath).AsSpan().SequenceEqual(File.ReadAllBytes(generatedPath)))
                differences.Add($"{EpubFixtureSet.RelativeDirectory}/{name}: committed bytes differ from generator output");
        }

        Assert.True(
            differences.Count == 0,
            $"Committed fixture set is stale ({string.Join("; ", differences)}). Regenerate with: {RegenerationCommand}");

        // The descriptor must describe the committed books, never a previous generation: its
        // recorded lengths and hashes are recomputed from the committed bytes.
        JsonNode descriptor = JsonNode.Parse(
            File.ReadAllText(Path.Combine(EpubFixtureSet.CommittedDirectory, EpubFixtureSet.DescriptorFileName)))!;
        JsonObject books = descriptor["books"]!.AsObject();
        Assert.Equal([.. EpubFixtureSet.FileNames], books.Select(book => book.Key).ToArray());
        foreach (string name in EpubFixtureSet.FileNames)
        {
            byte[] bytes = File.ReadAllBytes(Path.Combine(EpubFixtureSet.CommittedDirectory, name));
            JsonNode entry = books[name]!;
            Assert.Equal(bytes.LongLength, entry["bytes"]!.GetValue<long>());
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), entry["sha256"]!.GetValue<string>());
        }
    }
}
