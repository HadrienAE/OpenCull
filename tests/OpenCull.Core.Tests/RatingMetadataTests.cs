using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using OpenCull.Core;

namespace OpenCull.Core.Tests;

public sealed class RatingMetadataTests
{
    [Fact]
    public async Task NewImportsPreferRawSidecarAndFallBackToEmbeddedJpegStars()
    {
        var root = Directory.CreateTempSubdirectory("OpenCullImportRating-");
        try
        {
            var path = Path.Combine(root.FullName, "photo.jpg");
            await PhotoBrowserTests.OnDispatcherAsync(() =>
            {
                PhotoBrowserTests.CreateJpeg(path, 40, 30);
                return Task.CompletedTask;
            });
            File.WriteAllBytes(path, JpegXmpRating.Update(File.ReadAllBytes(path), 2));
            File.WriteAllText(Path.ChangeExtension(path, ".nef"), "opaque RAW");
            var inventory = new InventoryService(new OpenCull.Imaging.WpfJpegInspector());
            async Task<int> Scan() => Assert.Single((await inventory.ScanAsync(root.FullName, new(false, [".nef"])))
                .Entries, entry => entry.Photo != null).Photo!.Rating;
            Assert.Equal(2, await Scan());
            File.WriteAllBytes(Path.ChangeExtension(path, ".xmp"), XmpRating.Update(null, 4));
            Assert.Equal(4, await Scan());
            File.WriteAllText(Path.ChangeExtension(path, ".xmp"), "invalid");
            Assert.Equal(2, await Scan());
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task JpegMetadataUpdatePreservesDecodedPixels()
    {
        var root = Path.Combine(Path.GetTempPath(), "OpenCullRatingPixels-" + Guid.NewGuid()); Directory.CreateDirectory(root);
        try
        {
            await PhotoBrowserTests.OnDispatcherAsync(async () =>
            {
                var beforePath = Path.Combine(root, "before.jpg"); var afterPath = Path.Combine(root, "after.jpg");
                PhotoBrowserTests.CreateJpeg(beforePath, 240, 160);
                var original = File.ReadAllBytes(beforePath); var updated = JpegXmpRating.Update(original, 5);
                File.WriteAllBytes(afterPath, updated);
                var loader = new OpenCull.Imaging.JpegDisplayService();
                var before = await loader.LoadAsync(beforePath, 0); var after = await loader.LoadAsync(afterPath, 0);
                var stride = (before.Bitmap.PixelWidth * before.Bitmap.Format.BitsPerPixel + 7) / 8;
                var first = new byte[stride * before.Bitmap.PixelHeight]; var second = new byte[first.Length];
                before.Bitmap.CopyPixels(first, stride, 0); after.Bitmap.CopyPixels(second, stride, 0);
                Assert.Equal(first, second); Assert.Equal(original, StripStandardXmp(updated));
            });
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ExtendedDuplicateAndOversizedJpegPacketsAreRejected()
    {
        static byte[] App1(byte[] payload)
        {
            var segment = new byte[payload.Length + 4]; segment[0] = 255; segment[1] = 225;
            BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(2), checked((ushort)(payload.Length + 2)));
            payload.CopyTo(segment, 4); return segment;
        }
        static byte[] Jpeg(params byte[][] packets) => new byte[] { 255, 216 }.Concat(packets.SelectMany(bytes => bytes)).Concat(new byte[] { 255, 218, 0, 2, 0, 255, 217 }).ToArray();
        var header = "http://ns.adobe.com/xap/1.0/\0"u8.ToArray();
        var packet = App1(header.Concat(XmpRating.Update(null, 3)).ToArray());
        Assert.Throws<InvalidDataException>(() => JpegXmpRating.Update(Jpeg(packet, packet), 4));
        Assert.Throws<InvalidDataException>(() => JpegXmpRating.Update(Jpeg(App1("http://ns.adobe.com/xmp/extension/\0data"u8.ToArray())), 4));
        const string xml = "<rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><rdf:Description rdf:about=''><text>{0}</text></rdf:Description></rdf:RDF>";
        var padding = new string('a', 65533 - header.Length - Encoding.UTF8.GetByteCount(string.Format(xml, "")));
        var full = App1(header.Concat(Encoding.UTF8.GetBytes(string.Format(xml, padding))).ToArray());
        Assert.Throws<InvalidDataException>(() => JpegXmpRating.Update(Jpeg(full), 4));
    }
    private const string Sample = "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><rdf:Description rdf:about='' xmlns:xmp='http://ns.adobe.com/xap/1.0/' xmlns:crs='http://ns.adobe.com/camera-raw-settings/1.0/' xmp:Rating='2' crs:Exposure2012='+0.7'><!--keep--><crs:ToneCurvePV2012><rdf:Seq><rdf:li>0, 0</rdf:li><rdf:li>255, 255</rdf:li></rdf:Seq></crs:ToneCurvePV2012></rdf:Description></rdf:RDF></x:xmpmeta>";

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void RatingUpdatePreservesDevelopSettingsAndOtherProperties(int rating)
    {
        var original = Encoding.UTF8.GetBytes(Sample);
        var updated = XmpRating.Update(original, rating);
        var before = XDocument.Parse(Sample); var after = XDocument.Parse(Encoding.UTF8.GetString(updated));
        XNamespace xmp = XmpRating.Namespace;
        Assert.Equal(rating.ToString(), after.Descendants().Attributes(xmp + "Rating").Single().Value);
        before.Descendants().Attributes(xmp + "Rating").Remove(); after.Descendants().Attributes(xmp + "Rating").Remove();
        Assert.True(XNode.DeepEquals(before, after));
        Assert.Equal(original, Encoding.UTF8.GetBytes(Sample));
        var fresh = Encoding.UTF8.GetString(XmpRating.Update(null, rating));
        Assert.Equal(rating.ToString(), XDocument.Parse(fresh).Descendants(xmp + "Rating").Single().Value);
    }

    [Fact]
    public void ZeroPreservesExistingBytesIncludingUnsupportedMetadataAndDoesNotCreateXmp()
    {
        var original = Encoding.UTF8.GetBytes("not even XML");
        Assert.Equal(original, XmpRating.Update(original, 0));
        Assert.Empty(XmpRating.Update(null, 0));
        Assert.Equal(original, JpegXmpRating.Update(original, 0));
    }

    [Theory]
    [InlineData("broken XML")]
    [InlineData("<!DOCTYPE x [<!ENTITY e SYSTEM 'file:///sensitive'>]><x>&e;</x>")]
    [InlineData("<x/>")]
    public void InvalidOrExternalEntityMetadataIsRejected(string xml)
    {
        var error = Record.Exception(() => XmpRating.Update(Encoding.UTF8.GetBytes(xml), 3));
        Assert.NotNull(error);
        Assert.True(error is XmlException or InvalidDataException);
    }

    [Fact]
    public void ElementRatingsAndNonstandardPrefixesWorkButDuplicatesAreRejected()
    {
        var elementForm = Sample.Replace(" xmp:Rating='2'", "").Replace("<!--keep-->", "<xmp:Rating>2</xmp:Rating>");
        var updated = XDocument.Parse(Encoding.UTF8.GetString(XmpRating.Update(Encoding.UTF8.GetBytes(elementForm), 5)));
        Assert.Equal("5", updated.Descendants(XName.Get("Rating", XmpRating.Namespace)).Single().Value);
        var duplicate = Sample.Replace("<!--keep-->", "<xmp:Rating>3</xmp:Rating>");
        Assert.Throws<InvalidDataException>(() => XmpRating.Update(Encoding.UTF8.GetBytes(duplicate), 4));
        Assert.Throws<InvalidDataException>(() => XmpRating.Update([], 4));
    }

    [Fact]
    public void JpegScanAndEveryNonXmpSegmentRemainByteIdentical()
    {
        // Application headers, a scan header, escaped entropy bytes, and EOI are opaque to the writer.
        byte[] jpeg = [255, 216, 255, 224, 0, 4, 74, 70, 255, 225, 0, 6, 69, 88, 73, 70, 255, 218, 0, 2, 1, 2, 255, 0, 7, 255, 217];
        var withRating = JpegXmpRating.Update(jpeg, 3);
        Assert.Equal(jpeg, StripStandardXmp(withRating));
        Assert.Equal(jpeg, StripStandardXmp(JpegXmpRating.Update(withRating, 5)));
        Assert.Equal(new byte[] { 255, 216, 255, 224 }, withRating.Take(4));
        Assert.Throws<InvalidDataException>(() => JpegXmpRating.Update([255, 216, 255, 225, 255, 255], 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => JpegXmpRating.Update(jpeg, 6));
    }

    internal static byte[] StripStandardXmp(byte[] jpeg)
    {
        using var output = new MemoryStream(); output.Write(jpeg.AsSpan(0, 2));
        var position = 2;
        while (position < jpeg.Length)
        {
            if (jpeg[position + 1] == 218) { output.Write(jpeg.AsSpan(position)); break; }
            var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(position + 2, 2));
            var segment = jpeg.AsSpan(position, length + 2);
            if (!(segment[1] == 225 && segment[4..].StartsWith("http://ns.adobe.com/xap/1.0/\0"u8))) { output.Write(segment); }
            position += segment.Length;
        }
        return output.ToArray();
    }
}
