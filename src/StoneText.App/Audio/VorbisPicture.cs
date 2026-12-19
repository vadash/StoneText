using System.Buffers.Binary;
using System.Text;

namespace StoneText.App.Audio;

/// <summary>
/// Builds the FLAC PICTURE block carried in a Vorbis comment as
/// <c>METADATA_BLOCK_PICTURE</c>: picture type 3 (front cover), the image MIME type, an empty
/// description, the pixel dimensions when the image header declares them, depth 24 for a
/// photographic cover, and the image bytes. Unknown dimensions stay zero, which players read as
/// unspecified. The media type is sniffed from the image magic bytes first, so a package that
/// misdeclares its cover still embeds under the type the bytes actually are.
/// </summary>
internal static class VorbisPicture
{
    public static byte[] Build(byte[] imageBytes, string? declaredMediaType)
    {
        ArgumentNullException.ThrowIfNull(imageBytes);
        string mediaType = MediaTypeFor(imageBytes, declaredMediaType);
        (int width, int height) = Dimensions(imageBytes, mediaType);
        byte[] mime = Encoding.ASCII.GetBytes(mediaType);
        using var stream = new MemoryStream(32 + mime.Length + imageBytes.Length);
        WriteBe32(stream, 3);
        WriteBe32(stream, mime.Length);
        stream.Write(mime);
        WriteBe32(stream, 0);
        WriteBe32(stream, width);
        WriteBe32(stream, height);
        WriteBe32(stream, 24);
        WriteBe32(stream, 0);
        WriteBe32(stream, imageBytes.Length);
        stream.Write(imageBytes);
        return stream.ToArray();
    }

    /// <summary>The image media type of a cover: sniffed from its magic bytes, else the declared
    /// image type, else JPEG.</summary>
    public static string MediaTypeFor(byte[] imageBytes, string? declaredMediaType)
    {
        if (imageBytes.Length >= 8
            && imageBytes[0] == 0x89 && imageBytes[1] == 0x50 && imageBytes[2] == 0x4E && imageBytes[3] == 0x47
            && imageBytes[4] == 0x0D && imageBytes[5] == 0x0A && imageBytes[6] == 0x1A && imageBytes[7] == 0x0A)
            return "image/png";
        if (imageBytes.Length >= 3 && imageBytes[0] == 0xFF && imageBytes[1] == 0xD8 && imageBytes[2] == 0xFF)
            return "image/jpeg";
        if (imageBytes.Length >= 4
            && imageBytes[0] == (byte)'G' && imageBytes[1] == (byte)'I' && imageBytes[2] == (byte)'F' && imageBytes[3] == (byte)'8')
            return "image/gif";
        if (imageBytes.Length >= 12
            && imageBytes[0] == (byte)'R' && imageBytes[1] == (byte)'I' && imageBytes[2] == (byte)'F' && imageBytes[3] == (byte)'F'
            && imageBytes[8] == (byte)'W' && imageBytes[9] == (byte)'E' && imageBytes[10] == (byte)'B' && imageBytes[11] == (byte)'P')
            return "image/webp";
        string declared = (declaredMediaType ?? "").Split(';')[0].Trim().ToLowerInvariant();
        return declared.StartsWith("image/", StringComparison.Ordinal) ? declared : "image/jpeg";
    }

    private static (int Width, int Height) Dimensions(byte[] bytes, string mediaType) => mediaType switch
    {
        "image/png" => PngDimensions(bytes),
        "image/jpeg" => JpegDimensions(bytes),
        _ => (0, 0),
    };

    private static (int Width, int Height) PngDimensions(byte[] bytes)
    {
        if (bytes.Length < 24)
            return (0, 0);
        return (
            BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16)),
            BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20)));
    }

    private static (int Width, int Height) JpegDimensions(byte[] bytes)
    {
        if (bytes.Length < 4 || bytes[0] != 0xFF || bytes[1] != 0xD8)
            return (0, 0);
        int index = 2;
        while (index + 1 < bytes.Length)
        {
            if (bytes[index] != 0xFF)
            {
                index++;
                continue;
            }
            byte marker = bytes[index + 1];
            if (marker is 0xD9 or 0x01 || marker is >= 0xD0 and <= 0xD7)
            {
                index += 2;
                continue;
            }
            if (index + 3 >= bytes.Length)
                return (0, 0);
            int segmentLength = (bytes[index + 2] << 8) | bytes[index + 3];
            if (segmentLength < 2)
                return (0, 0);
            if (IsStartOfFrame(marker))
            {
                if (index + 8 >= bytes.Length)
                    return (0, 0);
                int height = (bytes[index + 5] << 8) | bytes[index + 6];
                int width = (bytes[index + 7] << 8) | bytes[index + 8];
                return (width, height);
            }
            index += 2 + segmentLength;
        }
        return (0, 0);
    }

    private static bool IsStartOfFrame(byte marker) => marker switch
    {
        0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7
            or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF => true,
        _ => false,
    };

    private static void WriteBe32(Stream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        stream.Write(bytes);
    }
}
