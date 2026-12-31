using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCull.Core;
using OpenCull.Imaging;

namespace OpenCull.Core.Tests;

public sealed class WpfJpegInspectorTests
{
    [Fact]
    public void ReadsSyntheticJpegAndReleasesFileWithoutModifyingIt()
    {
        var path = Path.Combine(Path.GetTempPath(), $"OpenCull-{Guid.NewGuid()}.jpg");
        try
        {
            var bitmap = BitmapSource.Create(2, 3, 96, 96, PixelFormats.Rgb24, null, new byte[18], 6);
            var encoder = new JpegBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var output = File.Create(path))
            {
                encoder.Save(output);
            }

            var before = File.ReadAllBytes(path);
            var info = new WpfJpegInspector().Inspect(path);
            Assert.Equal(2, info.Width);
            Assert.Equal(3, info.Height);
            Assert.Equal(before, File.ReadAllBytes(path));
            using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task NonJpegContentIsReportedAsAnomalyByRealInventory()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"OpenCull-{Guid.NewGuid()}");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "broken.jpg");
        try
        {
            File.WriteAllText(path, "Not a JPEG");
            var result = await new InventoryService(new WpfJpegInspector())
                .ScanAsync(folder, new(false, []));
            var entry = Assert.Single(result.Entries);
            Assert.Equal("JPEG illisible", entry.Status);
            Assert.Null(entry.Photo);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
