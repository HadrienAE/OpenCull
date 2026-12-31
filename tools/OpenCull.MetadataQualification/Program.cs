using System.Security.Cryptography;
using System.Text.Json;
using OpenCull.Core;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: OpenCull.MetadataQualification <read-only JPEG/RAF source folder> <new output folder>");
    return 2;
}
var source = Path.GetFullPath(args[0]); var output = Path.GetFullPath(args[1]);
if (Directory.Exists(output) || File.Exists(output) || ValidationPaths.IsWithin(source, output) || ValidationPaths.IsWithin(output, source))
{ throw new InvalidOperationException("Choose a new output folder outside the source tree."); }
var files = Directory.GetFiles(source);
var candidates = files.Where(path => Path.GetExtension(path).Equals(".jpg", StringComparison.OrdinalIgnoreCase)
    || Path.GetExtension(path).Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
    .Select(jpeg => new
    {
        Jpeg = jpeg,
        Raw = files.SingleOrDefault(path => Path.GetExtension(path).Equals(".raf", StringComparison.OrdinalIgnoreCase)
        && Path.GetFileNameWithoutExtension(path).Equals(Path.GetFileNameWithoutExtension(jpeg), StringComparison.OrdinalIgnoreCase))
    })
    .Where(pair => pair.Raw is not null).OrderByDescending(pair => File.Exists(Path.ChangeExtension(pair.Jpeg, ".xmp"))).ThenBy(pair => pair.Jpeg).ToArray();
var pair = candidates.FirstOrDefault() ?? throw new InvalidOperationException("No unambiguous JPEG/RAF pair found.");
ValidationPaths.CheckNoLinks(pair.Jpeg); ValidationPaths.CheckNoLinks(pair.Raw!);
if (files.Count(path => (Path.GetExtension(path).Equals(".jpg", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(path).Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
    && Path.GetFileNameWithoutExtension(path).Equals(Path.GetFileNameWithoutExtension(pair.Jpeg), StringComparison.OrdinalIgnoreCase)) != 1)
{ throw new InvalidDataException("Ambiguous JPEG companions; choose a different fixture source."); }
var jpeg = File.ReadAllBytes(pair.Jpeg);
var sidecarPath = files.FirstOrDefault(path => path.Equals(Path.ChangeExtension(pair.Raw, ".xmp"), StringComparison.OrdinalIgnoreCase));
if (sidecarPath is not null) { ValidationPaths.CheckNoLinks(sidecarPath); }
var sidecar = sidecarPath is not null ? File.ReadAllBytes(sidecarPath) : null;
var rawHash = await ValidationPaths.HashAsync(pair.Raw!, default);
var jpegHash = Convert.ToHexString(SHA256.HashData(jpeg));
var cases = new List<object>();
Directory.CreateDirectory(output);
Directory.CreateDirectory(Path.Combine(output, "jpeg")); Directory.CreateDirectory(Path.Combine(output, "raw"));
for (var rating = 0; rating <= 5; rating++)
{
    var stem = rating == 0 ? "preserve-zero" : "rating-" + rating;
    var expected = rating == 0 ? 3 : rating;
    var jpegPath = Path.Combine(output, "jpeg", stem + ".jpg");
    var rawPath = Path.Combine(output, "raw", stem + ".RAF");
    var xmpPath = Path.ChangeExtension(rawPath, ".xmp");
    var jpegInput = rating == 0 ? JpegXmpRating.Update(jpeg, 3) : jpeg;
    var xmpInput = rating == 0 ? XmpRating.Update(sidecar, 3) : sidecar;
    File.WriteAllBytes(jpegPath, JpegXmpRating.Update(jpegInput, rating));
    File.Copy(pair.Raw!, rawPath, overwrite: false);
    File.WriteAllBytes(xmpPath, XmpRating.Update(xmpInput, rating));
    if (await ValidationPaths.HashAsync(rawPath, default) != rawHash) { throw new IOException("Copied RAW hash mismatch."); }
    cases.Add(new { Path = jpegPath, ExpectedRating = expected, Case = stem, Format = "JPEG embedded XMP" });
    cases.Add(new { Path = rawPath, ExpectedRating = expected, Case = stem, Format = "RAF with XMP sidecar" });
}
if (await ValidationPaths.HashAsync(pair.Jpeg, default) != jpegHash || await ValidationPaths.HashAsync(pair.Raw!, default) != rawHash
    || sidecarPath is not null && !File.ReadAllBytes(sidecarPath).SequenceEqual(sidecar!))
{ throw new IOException("Source changed during fixture generation."); }
var report = new
{
    SourceJpeg = pair.Jpeg,
    SourceRaw = pair.Raw,
    JpegSha256 = jpegHash,
    RawSha256 = rawHash,
    SourceFilesUnchanged = true,
    Cases = cases,
    LightroomQualification = "Pending real import; not a compatibility claim"
};
File.WriteAllText(Path.Combine(output, "manifest.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine("Qualification fixtures: " + output);
Console.WriteLine("Source hashes unchanged. Import the jpeg and raw folders into the separate test catalog and compare manifest.json.");
return 0;
