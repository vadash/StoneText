using StoneText.App.Previews;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Previews;

/// <summary>
/// The preview cache contract: one entry per provider and key under the data root, written through
/// a temporary file, and a hit only when the final file exists.
/// </summary>
public sealed class PreviewCacheTests
{
    private const string Container = "wav";

    private static readonly byte[] Bytes = [1, 2, 3, 4];

    [Fact]
    public void An_entry_lives_under_the_data_root_and_providers_are_separate()
    {
        string caseDir = WorkPaths.NewCaseDirectory("previews-layout");
        var cache = new PreviewCache(caseDir);
        PreviewCacheKey key = BaseKey();

        string path = CommitEntry(cache, key, Bytes);

        string previewsRoot = Path.Combine(caseDir, "previews");
        Assert.Equal(previewsRoot, cache.Root);
        Assert.Equal(Path.Combine(previewsRoot, key.ProviderId), cache.ProviderDirectory(key.ProviderId));
        Assert.Equal(cache.ProviderDirectory(key.ProviderId), Path.GetDirectoryName(path));
        Assert.True(File.Exists(path));
        Assert.NotEqual(cache.EntryPath(key, Container), cache.EntryPath(key with { ProviderId = "omnivoice" }, Container));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Changing_one_key_field_is_a_miss(int field)
    {
        string caseDir = WorkPaths.NewCaseDirectory("previews-key");
        var cache = new PreviewCache(caseDir);
        PreviewCacheKey key = BaseKey();
        CommitEntry(cache, key, Bytes);

        PreviewCacheKey changed = Changed(key, field);

        Assert.False(cache.TryGet(changed, Container, out _));
        Assert.True(cache.TryGet(key, Container, out string found));
        Assert.Equal(cache.EntryPath(key, Container), found);
    }

    [Fact]
    public void A_temporary_file_is_never_a_hit_and_commit_renames_it_into_place()
    {
        string caseDir = WorkPaths.NewCaseDirectory("previews-commit");
        var cache = new PreviewCache(caseDir);
        PreviewCacheKey key = BaseKey();

        string temporary = cache.NewTemporaryPath(key, Container);
        Directory.CreateDirectory(Path.GetDirectoryName(temporary)!);
        File.WriteAllBytes(temporary, Bytes);

        Assert.NotEqual(cache.EntryPath(key, Container), temporary);
        Assert.EndsWith(".tmp", temporary, StringComparison.Ordinal);
        Assert.False(cache.TryGet(key, Container, out _));

        cache.Commit(key, Container, temporary);

        Assert.True(cache.TryGet(key, Container, out string final));
        Assert.Equal(cache.EntryPath(key, Container), final);
        Assert.Equal(Bytes, File.ReadAllBytes(final));
        Assert.False(File.Exists(temporary));
    }

    [Fact]
    public void Temporary_paths_are_unique_so_a_preview_and_a_warm_up_never_share_one()
    {
        var cache = new PreviewCache(WorkPaths.NewCaseDirectory("previews-temp"));
        PreviewCacheKey key = BaseKey();

        string first = cache.NewTemporaryPath(key, Container);
        string second = cache.NewTemporaryPath(key, Container);

        Assert.NotEqual(first, second);
        Assert.Equal(cache.ProviderDirectory(key.ProviderId), Path.GetDirectoryName(first));
        Assert.Equal(cache.ProviderDirectory(key.ProviderId), Path.GetDirectoryName(second));
    }

    [Fact]
    public void Evict_makes_the_entry_a_miss_and_removes_the_file()
    {
        string caseDir = WorkPaths.NewCaseDirectory("previews-evict");
        var cache = new PreviewCache(caseDir);
        PreviewCacheKey key = BaseKey();
        string path = CommitEntry(cache, key, Bytes);

        cache.Evict(path);

        Assert.False(File.Exists(path));
        Assert.False(cache.TryGet(key, Container, out _));
        cache.Evict(path);
    }

    [Fact]
    public void Commit_creates_the_provider_folder_when_it_does_not_exist()
    {
        string caseDir = WorkPaths.NewCaseDirectory("previews-folder");
        var cache = new PreviewCache(caseDir);
        PreviewCacheKey key = BaseKey();
        string providerDirectory = cache.ProviderDirectory(key.ProviderId);
        Assert.False(Directory.Exists(providerDirectory));
        string temporary = Path.Combine(caseDir, "manual-previews-dir.tmp");
        File.WriteAllBytes(temporary, Bytes);

        cache.Commit(key, Container, temporary);

        Assert.True(Directory.Exists(providerDirectory));
        Assert.True(File.Exists(cache.EntryPath(key, Container)));
    }

    [Fact]
    public void An_empty_container_is_rejected()
    {
        var cache = new PreviewCache(WorkPaths.NewCaseDirectory("previews-container"));

        Assert.Throws<ArgumentException>(() => cache.EntryPath(BaseKey(), ""));
    }

    private static string CommitEntry(PreviewCache cache, PreviewCacheKey key, byte[] bytes)
    {
        string temporary = cache.NewTemporaryPath(key, Container);
        Directory.CreateDirectory(Path.GetDirectoryName(temporary)!);
        File.WriteAllBytes(temporary, bytes);
        cache.Commit(key, Container, temporary);
        return cache.EntryPath(key, Container);
    }

    private static PreviewCacheKey BaseKey() => new(
        ProviderId: "phonon",
        VoiceId: "en-US-male-1",
        PackageRevision: "r12",
        RuntimeRevision: "runtime-7",
        Device: "cuda",
        Sentence: "The quick brown fox jumps over the lazy dog.");

    private static PreviewCacheKey Changed(PreviewCacheKey key, int field) => field switch
    {
        0 => key with { ProviderId = key.ProviderId + "-other" },
        1 => key with { VoiceId = key.VoiceId + "-other" },
        2 => key with { PackageRevision = key.PackageRevision + "-other" },
        3 => key with { RuntimeRevision = key.RuntimeRevision + "-other" },
        4 => key with { Device = key.Device + "-other" },
        5 => key with { Sentence = key.Sentence + "!" },
        _ => throw new ArgumentOutOfRangeException(nameof(field)),
    };
}
