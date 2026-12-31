using System.Buffers.Binary;

namespace OpenCull.Core;

/// <summary>Replaces one standard XMP APP1 packet, copying every other JPEG byte unchanged.</summary>
public static class JpegXmpRating
{
    private static ReadOnlySpan<byte> Identifier => "http://ns.adobe.com/xap/1.0/\0"u8;
    private static ReadOnlySpan<byte> ExtendedIdentifier => "http://ns.adobe.com/xmp/extension/\0"u8;

    public static byte[] Update(byte[] jpeg, int rating)
    {
        ArgumentNullException.ThrowIfNull(jpeg);
        if (rating is < 0 or > 5) { throw new ArgumentOutOfRangeException(nameof(rating)); }
        if (rating == 0) { return jpeg.ToArray(); }
        var (start, end, packet) = Locate(jpeg);
        return ReplacePacket(jpeg, rating, start, end, packet);
    }

    // Stop at the first scan. Import never reads the compressed pixels for ratings.
    public static int Read(Stream input)
    {
        using var header = new MemoryStream();
        int Next()
        {
            var value = input.ReadByte();
            if (value < 0 || header.Length >= 16 * 1024 * 1024) { throw new InvalidDataException(UiText.Get("En-tête JPEG invalide.")); }
            header.WriteByte((byte)value);
            return value;
        }
        if (Next() != 255 || Next() != 216) { return 0; }
        while (true)
        {
            if (Next() != 255) { return 0; }
            var marker = Next();
            while (marker == 255) { marker = Next(); }
            if (marker == 218) { break; }
            if (marker == 217) { return 0; }
            if (marker is >= 208 and <= 215 or 1) { continue; }
            var length = (Next() << 8) + Next() - 2;
            if (length < 0) { throw new InvalidDataException(UiText.Get("Segment JPEG invalide.")); }
            var offset = (int)header.Position;
            header.SetLength(offset + length);
            input.ReadExactly(header.GetBuffer(), offset, length);
            header.Position += length;
        }
        var packet = Locate(header.ToArray()).Packet;
        return packet == null ? 0 : XmpRating.Read(packet);
    }

    private static (int Start, int End, byte[]? Packet) Locate(byte[] jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 255 || jpeg[1] != 216) { throw new InvalidDataException(UiText.Get("JPEG invalide.")); }
        var position = 2; var start = 2; var end = 2; byte[]? packet = null; var scanFound = false;
        while (position < jpeg.Length)
        {
            var markerStart = position;
            if (jpeg[position++] != 255) { throw new InvalidDataException(UiText.Get("Structure JPEG invalide.")); }
            while (position < jpeg.Length && jpeg[position] == 255) { position++; }
            if (position >= jpeg.Length) { throw new InvalidDataException(UiText.Get("JPEG tronqué.")); }
            var marker = jpeg[position++];
            if (marker == 218) { scanFound = true; break; }
            if (marker == 217) { break; }
            if (marker is >= 208 and <= 215 or 1) { continue; }
            if (position + 2 > jpeg.Length) { throw new InvalidDataException(UiText.Get("Segment JPEG tronqué.")); }
            var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(position, 2));
            if (length < 2 || position + length > jpeg.Length) { throw new InvalidDataException(UiText.Get("Longueur JPEG invalide.")); }
            var data = jpeg.AsSpan(position + 2, length - 2);
            if (marker == 225 && data.StartsWith(ExtendedIdentifier))
            { throw new InvalidDataException(UiText.Get("XMP étendu non pris en charge : JPEG conservé.")); }
            if (marker == 225 && data.StartsWith(Identifier))
            {
                if (packet is not null) { throw new InvalidDataException(UiText.Get("Plusieurs paquets XMP : JPEG conservé.")); }
                packet = data[Identifier.Length..].ToArray(); start = markerStart; end = position + length;
            }
            else if (packet is null && marker is >= 224 and <= 239)
            {
                // Keep existing JFIF/EXIF/application headers ahead of a newly inserted XMP packet.
                start = end = position + length;
            }
            position += length;
        }
        if (!scanFound) { throw new InvalidDataException(UiText.Get("JPEG sans données de pixels.")); }
        return (start, end, packet);
    }

    private static byte[] ReplacePacket(byte[] jpeg, int rating, int start, int end, byte[]? packet)
    {
        var updated = XmpRating.Update(packet, rating);
        var segmentLength = checked(2 + Identifier.Length + updated.Length);
        if (segmentLength > ushort.MaxValue) { throw new InvalidDataException(UiText.Get("XMP trop volumineux pour un paquet JPEG standard.")); }
        using var output = new MemoryStream();
        output.Write(jpeg.AsSpan(0, start));
        output.WriteByte(255); output.WriteByte(225);
        Span<byte> size = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(size, (ushort)segmentLength);
        output.Write(size); output.Write(Identifier); output.Write(updated);
        output.Write(jpeg.AsSpan(end));
        return output.ToArray();
    }
}
