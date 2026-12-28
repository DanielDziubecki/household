using SkiaSharp;
using UglyToad.PdfPig;

namespace Household.Web.Extraction;

internal static class DocumentFormat
{
    public const int MaxMiB = 10;
    public const int MaxBytes = MaxMiB * 1024 * 1024;
    public const int MaxMegapixels = 20;

    public static string? ReadMediaType(byte[] bytes, out bool tooManyPixels)
    {
        tooManyPixels = false;
        if (bytes.AsSpan().StartsWith("%PDF-"u8))
        {
            return IsReadablePdf(bytes) ? "application/pdf" : null;
        }

        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec is null)
        {
            return null;
        }

        var mediaType = codec.EncodedFormat switch
        {
            SKEncodedImageFormat.Png => "image/png",
            SKEncodedImageFormat.Jpeg => "image/jpeg",
            SKEncodedImageFormat.Webp => "image/webp",
            _ => null,
        };
        if (mediaType is null)
        {
            return null;
        }

        var info = codec.Info;
        if ((long)info.Width * info.Height > MaxMegapixels * 1_000_000)
        {
            tooManyPixels = true;
            return null;
        }

        using var decoded = new SKBitmap(info);
        return codec.GetPixels(info, decoded.GetPixels()) == SKCodecResult.Success ? mediaType : null;
    }

    private static bool IsReadablePdf(byte[] bytes)
    {
        try
        {
            using var document = PdfDocument.Open(bytes, ParsingOptions.LenientParsingOff);
            return !document.IsEncrypted && document.NumberOfPages > 0;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Parser errors are input data; their text can contain document content.
            return false;
        }
    }
}
