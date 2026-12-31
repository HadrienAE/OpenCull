using System.IO;
using OpenCull.Core;

namespace OpenCull.Core.Tests;

public sealed class InventoryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "OpenCullTests-" + Guid.NewGuid());
    private readonly Inspector _inspector = new();

    public InventoryTests() => Directory.CreateDirectory(_folder);

    [Fact]
    public async Task PairsIgnoreCaseButNeverCrossDirectories()
    {
        Create("A.JPG", "a.NEF", "sub/A.jpg", "other/A.nef");
        var result = await Scan(true);
        Assert.Equal(3, result.Entries.Count);
        var pair = Assert.Single(result.Entries, entry => entry.Status == "Paire complète");
        Assert.NotNull(pair.Photo);
        Assert.EndsWith("a.NEF", pair.Photo.RawPath);
        Assert.Single(result.Entries, entry => entry.Status == "JPEG isolé");
        Assert.Single(result.Entries, entry => entry.Status == "RAW isolé");
        Assert.Equal(2, _inspector.Paths.Count);
        Assert.All(_inspector.Paths, path => Assert.EndsWith(".jpg", path.ToLowerInvariant()));
    }

    [Theory]
    [InlineData("a.jpeg")]
    [InlineData("a.cr3")]
    public async Task MultipleCandidatesNeverChooseACompanion(string extra)
    {
        Create("a.jpg", "a.nef", extra);
        var entry = Assert.Single((await Scan()).Entries);
        Assert.Equal("Appairage ambigu", entry.Status);
        Assert.Null(entry.Photo);
        Assert.Contains("a.nef", entry.RawPaths);
        Assert.Contains("a.jpg", entry.JpegPaths);
    }

    [Fact]
    public async Task DefaultTraversalIsNotRecursiveAndUnknownFilesAreIgnored()
    {
        Create("a.jpg", "notes.txt", "a.xmp", "sub/b.jpg");
        var result = await Scan();
        Assert.Single(result.Entries);
        Assert.Equal(3, result.FilesExamined);
    }

    [Fact]
    public async Task CustomRawExtensionsAreRespected()
    {
        Create("a.jpg", "a.custom", "b.nef");
        var result = await new InventoryService(_inspector).ScanAsync(_folder, new(false, [".custom"]));
        Assert.Equal("Paire complète", Assert.Single(result.Entries).Status);
    }

    [Fact]
    public async Task BrokenJpegIsReportedWithoutDiscardingOtherPairs()
    {
        Create("bad.jpg", "bad.nef", "good.jpg", "good.nef");
        _inspector.BrokenName = "bad.jpg";
        var result = await Scan();
        var bad = Assert.Single(result.Entries, entry => entry.Status == "JPEG illisible");
        Assert.Null(bad.Photo);
        Assert.Contains("Invalid JPEG", bad.Details);
        Assert.Single(result.Entries, entry => entry.Photo is not null);
    }

    [Fact]
    public async Task MissingFolderIsAnExplicitAnomaly()
    {
        var result = await new InventoryService(_inspector).ScanAsync(
            Path.Combine(_folder, "missing"), new(false, []));
        Assert.Equal("Erreur d'accès", Assert.Single(result.Entries).Status);
    }

    [Fact]
    public async Task CancellationDuringReadingPropagates()
    {
        Create("a.jpg", "b.jpg");
        using var cancellation = new CancellationTokenSource();
        _inspector.OnInspect = cancellation.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new InventoryService(_inspector).ScanAsync(_folder, new(false, []), cancellationToken: cancellation.Token));
    }

    [Theory]
    [InlineData(".jpg")]
    [InlineData("nef")]
    [InlineData("../raw")]
    public async Task InvalidRawExtensionsAreRejected(string extension)
    {
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await new InventoryService(_inspector).ScanAsync(_folder, new(false, [extension])));
    }

    [Fact]
    public async Task InventoryLeavesAllFileContentsUnchanged()
    {
        Create("a.jpg", "a.nef", "b.xmp");
        var before = Directory.GetFiles(_folder).ToDictionary(path => path, File.ReadAllBytes);
        await Scan();
        Assert.Equal(before.Count, Directory.GetFiles(_folder).Length);
        foreach (var (path, bytes) in before)
        {
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
    }

    private Task<InventoryResult> Scan(bool recursive = false) =>
        new InventoryService(_inspector).ScanAsync(_folder, new(recursive, [".nef", ".cr3"]));

    private void Create(params string[] names)
    {
        foreach (var name in names)
        {
            var path = Path.Combine(_folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "fictional test data");
        }
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private sealed class Inspector : IJpegInspector
    {
        public List<string> Paths { get; } = [];
        public string? BrokenName { get; set; }
        public Action? OnInspect { get; set; }

        public JpegInfo Inspect(string path, CancellationToken cancellationToken = default)
        {
            Paths.Add(path);
            OnInspect?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            if (Path.GetFileName(path) == BrokenName)
            {
                throw new IOException("Invalid JPEG");
            }

            return new(2, 3);
        }
    }
}
