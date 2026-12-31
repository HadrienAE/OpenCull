using System.Buffers.Binary;

namespace OpenCull.Core;

public enum PhotoTransform { RotateClockwise, RotateCounterclockwise, MirrorHorizontal, MirrorVertical }

/// <summary>Changes only EXIF orientation; JPEG scan bytes and unrelated metadata remain byte-identical.</summary>
public static class JpegOrientation
{
    private static readonly (int A, int B, int C, int D)[] Matrices =
        [(1, 0, 0, 1), (-1, 0, 0, 1), (-1, 0, 0, -1), (1, 0, 0, -1), (0, 1, 1, 0), (0, -1, 1, 0), (0, -1, -1, 0), (0, 1, -1, 0)];

    public static ushort Compose(ushort orientation, PhotoTransform transform)
    {
        if (orientation is < 1 or > 8 || !Enum.IsDefined(transform)) { throw new ArgumentOutOfRangeException(nameof(orientation)); }
        var left = Matrices[transform switch { PhotoTransform.RotateClockwise => 5, PhotoTransform.RotateCounterclockwise => 7, PhotoTransform.MirrorHorizontal => 1, _ => 3 }];
        var right = Matrices[orientation - 1];
        var result = (left.A * right.A + left.B * right.C, left.A * right.B + left.B * right.D,
            left.C * right.A + left.D * right.C, left.C * right.B + left.D * right.D);
        return (ushort)(Array.IndexOf(Matrices, result) + 1);
    }

    public static byte[] Transform(byte[] jpeg, PhotoTransform transform)
    {
        if (jpeg.Length < 4 || jpeg[0] != 255 || jpeg[1] != 216) { throw new IOException(UiText.Get("JPEG invalide.")); }
        var start = -1; var end = -1; byte[]? payload = null;
        var position = 2; var scanFound = false;
        while (position < jpeg.Length)
        {
            var markerStart = position;
            if (jpeg[position++] != 255) { throw new IOException(UiText.Get("Structure JPEG invalide.")); }
            while (position < jpeg.Length && jpeg[position] == 255) { position++; }
            if (position >= jpeg.Length) { throw new IOException(UiText.Get("JPEG tronqué.")); }
            var marker = jpeg[position++];
            if (marker == 218) { scanFound = true; break; }
            if (marker == 217) { break; }
            if (marker is >= 208 and <= 215 or 1) { continue; }
            if (position + 2 > jpeg.Length) { throw new IOException(UiText.Get("Segment JPEG tronqué.")); }
            var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(position, 2));
            if (length < 2 || position + length > jpeg.Length) { throw new IOException(UiText.Get("Longueur JPEG invalide.")); }
            var bytes = jpeg.AsSpan(position + 2, length - 2);
            if (marker == 225)
            {
                if (bytes.StartsWith("http://ns.adobe.com/"u8)) { throw new IOException(UiText.Get("XMP intégré présent : orientation laissée intacte.")); }
                if (bytes.StartsWith("Exif\0\0"u8))
                {
                    if (payload is not null) { throw new IOException(UiText.Get("Plusieurs blocs EXIF : orientation ambiguë.")); }
                    start = markerStart; end = position + length; payload = bytes.ToArray();
                }
            }
            position += length;
        }
        if (!scanFound) { throw new IOException(UiText.Get("JPEG sans données de pixels.")); }
        if (payload is null)
        {
            payload = [69, 120, 105, 102, 0, 0, 73, 73, 42, 0, 8, 0, 0, 0, 1, 0, 18, 1, 3, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0];
            start = end = 2;
        }
        var little = payload.Length >= 14 && payload[6] == 73 && payload[7] == 73;
        if (payload.Length < 14 || !little && !(payload[6] == 77 && payload[7] == 77) || Read16(payload, 8, little) != 42)
        { throw new IOException(UiText.Get("En-tête TIFF EXIF invalide.")); }
        var directory = checked(6 + Read32(payload, 10, little));
        if (directory < 14) { throw new IOException(UiText.Get("Répertoire EXIF invalide.")); }
        var count = Read16(payload, directory, little);
        var directoryEnd = checked(directory + 2 + count * 12);
        _ = Read32(payload, directoryEnd, little);
        var offset = -1; ushort orientation = 1;
        for (var index = 0; index < count; index++)
        {
            var entry = directory + 2 + index * 12;
            if (Read16(payload, entry, little) != 274) { continue; }
            if (offset != -1 || Read16(payload, entry + 2, little) != 3 || Read32(payload, entry + 4, little) != 1)
            { throw new IOException(UiText.Get("Orientation EXIF ambiguë.")); }
            orientation = Read16(payload, entry + 8, little); offset = entry + 8;
        }
        var changed = Compose(orientation, transform);
        if (offset >= 0) { Write16(payload, offset, changed, little); }
        else
        {
            // Append a new IFD0; existing TIFF-relative offsets and payload bytes never move.
            var append = payload.Length + (payload.Length % 2);
            var extended = new byte[checked(append + 2 + (count + 1) * 12 + 4)];
            payload.CopyTo(extended, 0);
            Write32(extended, 10, append - 6, little);
            Write16(extended, append, (ushort)(count + 1), little);
            var entries = new List<byte[]>();
            for (var index = 0; index < count; index++) { entries.Add(payload.AsSpan(directory + 2 + index * 12, 12).ToArray()); }
            var added = new byte[12]; Write16(added, 0, 274, little); Write16(added, 2, 3, little); Write32(added, 4, 1, little); Write16(added, 8, changed, little);
            entries.Add(added); entries.Sort((a, b) => Read16(a, 0, little).CompareTo(Read16(b, 0, little)));
            for (var index = 0; index < entries.Count; index++) { entries[index].CopyTo(extended, append + 2 + index * 12); }
            payload.AsSpan(directoryEnd, 4).CopyTo(extended.AsSpan(append + 2 + entries.Count * 12));
            payload = extended;
        }
        if (payload.Length + 2 > ushort.MaxValue) { throw new IOException(UiText.Get("Bloc EXIF trop grand ; fichier laissé intact.")); }
        var output = new byte[checked(jpeg.Length - (end - start) + payload.Length + 4)];
        jpeg.AsSpan(0, start).CopyTo(output);
        output[start] = 255; output[start + 1] = 225;
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(start + 2, 2), (ushort)(payload.Length + 2));
        payload.CopyTo(output, start + 4); jpeg.AsSpan(end).CopyTo(output.AsSpan(start + 4 + payload.Length));
        return output;
    }
    private static ushort Read16(byte[] bytes, int offset, bool little)
    {
        if (offset < 0 || offset > bytes.Length - 2) { throw new IOException(UiText.Get("EXIF tronqué.")); }
        return little ? BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset, 2)) : BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(offset, 2));
    }
    private static int Read32(byte[] bytes, int offset, bool little)
    {
        if (offset < 0 || offset > bytes.Length - 4) { throw new IOException(UiText.Get("EXIF tronqué.")); }
        return checked((int)(little ? BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, 4)) : BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset, 4))));
    }
    private static void Write16(byte[] bytes, int offset, ushort value, bool little)
    { if (little) { BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset, 2), value); } else { BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(offset, 2), value); } }
    private static void Write32(byte[] bytes, int offset, int value, bool little)
    { if (little) { BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset, 4), (uint)value); } else { BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset, 4), (uint)value); } }
}
