# Imaging

Read-only JPEG inspection/display, EXIF and orientation handling, frozen bitmaps, and a bounded in-memory LRU cache.
GroupingFeatureReader extracts capture time, RGB histograms, coarse spatial color, and a difference hash.
Standalone Fujifilm RAF files use the camera JPEG at its embedded resolution. Other RAW files and
RAFs without usable previews are decoded locally by Magick.NET / LibRaw into transient JPEG streams. Paired RAW files use their JPEG companion. No image metadata is written.

Inspection still copies every pixel to validate the JPEG, using a pooled scratch strip of about
1 MiB (or one wider scanline) and cancellation between strips. Decoder-native memory is additional.
Inventory uses up to six workers and preserves input order. For JPEGs up to 16 MiB,
one pooled read feeds the content hash, validation and grouping. RAW development is
serialized to bound native memory. Analysis uses the same transient stream as inspection.
Refresh rechecks file content before reusing a successful inspection. Display bitmaps and
developed RAW streams share one bounded cache. No previews are written to the source folder.

Run `dotnet run -c Release --project tests/OpenCull.Ui.Tests -- --benchmark-import`
from the repository root to time synthetic JPEG and DNG inventories, grouping and refresh.
The benchmark compares every feature with a separate decode and excludes fixture generation.
