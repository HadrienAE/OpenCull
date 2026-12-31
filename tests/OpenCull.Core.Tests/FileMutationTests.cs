using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCull.Core;
using OpenCull.Imaging;
using OpenCull.Persistence;

namespace OpenCull.Core.Tests;

public sealed class FileMutationTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "OpenCullMutations-" + Guid.NewGuid());
    private string Jpeg => Path.Combine(_folder, "photo.jpg");
    private string Raw => Path.Combine(_folder, "photo.nef");
    private string Project => Path.Combine(_folder, "files.ocproj");
    private SessionDocument Document => new(_folder, new(false, [".nef"]), [new("photo", "Paire complète", Jpeg, Raw, "", new(Jpeg, Raw))], 2, Jpeg, false);
    public FileMutationTests() { Directory.CreateDirectory(_folder); WriteJpeg(1); File.WriteAllText(Raw, "opaque RAW bytes"); }

    [Fact]
    public void OrientationCompositionHandlesAllEightExistingOrientations()
    {
        for (ushort initial = 1; initial <= 8; initial++)
        {
            var rotated = initial;
            for (var index = 0; index < 4; index++) { rotated = JpegOrientation.Compose(rotated, PhotoTransform.RotateClockwise); }
            Assert.Equal(initial, rotated);
            Assert.Equal(initial, JpegOrientation.Compose(JpegOrientation.Compose(initial, PhotoTransform.RotateClockwise), PhotoTransform.RotateCounterclockwise));
            Assert.Equal(initial, JpegOrientation.Compose(JpegOrientation.Compose(initial, PhotoTransform.MirrorHorizontal), PhotoTransform.MirrorHorizontal));
            Assert.Equal(initial, JpegOrientation.Compose(JpegOrientation.Compose(initial, PhotoTransform.MirrorVertical), PhotoTransform.MirrorVertical));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public async Task RealJpegTransformsPreserveCompressedScanAndOtherExif(int orientation)
    {
        WriteJpeg((ushort)orientation);
        var before = File.ReadAllBytes(Jpeg);
        foreach (var operation in Enum.GetValues<PhotoTransform>())
        {
            var changed = JpegOrientation.Transform(before, operation);
            Assert.Equal(ScanBytes(before), ScanBytes(changed));
            var path = Path.Combine(_folder, operation + ".jpg");
            File.WriteAllBytes(path, changed);
            var photo = await new JpegDisplayService().LoadAsync(path, 0);
            var expected = JpegOrientation.Compose((ushort)orientation, operation);
            Assert.Equal(expected, photo.Exif.Orientation);
            Assert.Equal("Test Camera", photo.Exif.Camera);
            Assert.Equal("Test Lens", photo.Exif.Lens);
            Assert.Equal(expected >= 5 ? 5 : 7, photo.Bitmap.PixelWidth);
            Assert.Equal(expected >= 5 ? 7 : 5, photo.Bitmap.PixelHeight);
        }
    }

    [Fact]
    public async Task AddsOrientationWithoutLosingAnExistingExifDirectory()
    {
        WriteJpeg(null);
        var before = File.ReadAllBytes(Jpeg);
        File.WriteAllBytes(Jpeg, JpegOrientation.Transform(before, PhotoTransform.MirrorHorizontal));
        var photo = await new JpegDisplayService().LoadAsync(Jpeg, 0);
        Assert.Equal(2, photo.Exif.Orientation);
        Assert.Equal("Test Camera", photo.Exif.Camera);
        Assert.Equal("Test Lens", photo.Exif.Lens);
        Assert.Equal(ScanBytes(before), ScanBytes(File.ReadAllBytes(Jpeg)));
        PhotoBrowserTests.CreateJpeg(Jpeg, 7, 5);
        before = File.ReadAllBytes(Jpeg);
        File.WriteAllBytes(Jpeg, JpegOrientation.Transform(before, PhotoTransform.RotateClockwise));
        Assert.Equal(6, (await new JpegDisplayService().LoadAsync(Jpeg, 0)).Exif.Orientation);
        Assert.Equal(ScanBytes(before), ScanBytes(File.ReadAllBytes(Jpeg)));
    }

    [Fact]
    public async Task PhysicalTransformKeepsOriginalBackupAndRawBytes()
    {
        using var store = await SqliteSessionStore.CreateAsync(Project, Document);
        var service = new PhotoTransformService(store);
        var plan = await service.PlanAsync(Document, [Jpeg], PhotoTransform.RotateClockwise);
        var before = File.ReadAllBytes(Jpeg); var raw = File.ReadAllBytes(Raw);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync(plan, Document, false));
        Assert.Null(await store.ReadMutationAsync());
        await service.ExecuteAsync(plan, Document, true);
        Assert.Equal(before, File.ReadAllBytes(plan.Files[0].Backup!));
        Assert.Equal(raw, File.ReadAllBytes(Raw));
        Assert.Equal(6, (await new JpegDisplayService().LoadAsync(Jpeg, 0)).Exif.Orientation);
        Assert.True((await store.ReadMutationAsync())!.Finalized);
    }

    [Fact]
    public async Task RecoversReplacementBeforeCompletionWasJournalled()
    {
        using var store = await SqliteSessionStore.CreateAsync(Project, Document);
        var plan = await new PhotoTransformService(store).PlanAsync(Document, [Jpeg], PhotoTransform.MirrorVertical);
        await Assert.ThrowsAsync<IOException>(() => new PhotoTransformService(new FailCompletion(store)).ExecuteAsync(plan, Document, true));
        var pending = (await store.ReadMutationAsync())!;
        Assert.Equal(MutationState.Started, pending.Files[0].State);
        await Assert.ThrowsAsync<IOException>(() => store.SaveDecisionAsync(Jpeg, PhotoCategory.Rejected, 0));
        await new PhotoTransformService(store).ExecuteAsync(pending, await store.ReadAsync(), true, resume: true);
        Assert.True((await store.ReadMutationAsync())!.Finalized);
        Assert.Equal(4, (await new JpegDisplayService().LoadAsync(Jpeg, 0)).Exif.Orientation);
    }

    [Fact]
    public async Task PreservesInterruptedTemporaryBytesAndRejectsNewSidecars()
    {
        using var store = await SqliteSessionStore.CreateAsync(Project, Document);
        var service = new PhotoTransformService(store);
        var plan = await service.PlanAsync(Document, [Jpeg], PhotoTransform.RotateClockwise);
        await store.BeginMutationAsync(plan);
        plan = plan with { Files = plan.Files.Select(file => file with { State = MutationState.Started }).ToArray() };
        await store.SaveMutationAsync(plan);
        File.WriteAllText(plan.Files[0].Temporary!, "partial output");
        await service.ExecuteAsync(plan, Document, true, resume: true);
        Assert.Single(Directory.GetFiles(_folder, "*.interrupted-*"));
        var next = await service.PlanAsync(await store.ReadAsync(), [Jpeg], PhotoTransform.RotateCounterclockwise);
        File.WriteAllText(Path.ChangeExtension(Jpeg, ".xmp"), "existing adjustments");
        var currentDocument = await store.ReadAsync();
        await Assert.ThrowsAsync<IOException>(() => service.ExecuteAsync(next, currentDocument, true));
        await store.AbandonMutationAsync(next.Id);
    }

    private sealed class FailCompletion(SqliteSessionStore store) : IFileMutationJournal
    {
        public Task BeginMutationAsync(FileMutationBatch plan) => store.BeginMutationAsync(plan);
        public Task SaveMutationAsync(FileMutationBatch plan) => plan.Files.Any(file => file.State == MutationState.Completed)
            ? Task.FromException(new IOException("Injected journal failure")) : store.SaveMutationAsync(plan);
        public Task CommitMutationAsync(FileMutationBatch plan) => store.CommitMutationAsync(plan);
    }

    private void WriteJpeg(ushort? orientation)
    {
        var metadata = new BitmapMetadata("jpg");
        metadata.SetQuery("/app1/ifd/{ushort=271}", "Test"); metadata.SetQuery("/app1/ifd/{ushort=272}", "Camera");
        metadata.SetQuery("/app1/ifd/exif/{ushort=42036}", "Test Lens");
        if (orientation is { } value) { metadata.SetQuery("/app1/ifd/{ushort=274}", value); }
        var pixels = Enumerable.Range(0, 7 * 5 * 3).Select(index => (byte)(index * 11)).ToArray();
        var bitmap = BitmapSource.Create(7, 5, 96, 96, PixelFormats.Rgb24, null, pixels, 21);
        var encoder = new JpegBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap, null, metadata, null));
        using var output = File.Create(Jpeg); encoder.Save(output);
    }
    private static byte[] ScanBytes(byte[] bytes)
    {
        var offset = 2;
        while (offset < bytes.Length)
        {
            Assert.Equal(255, bytes[offset]);
            if (bytes[offset + 1] == 218) { return bytes[offset..]; }
            offset += 2 + (bytes[offset + 2] << 8 | bytes[offset + 3]);
        }
        throw new InvalidDataException("No scan found");
    }
    public void Dispose() => Directory.Delete(_folder, recursive: true);
}
