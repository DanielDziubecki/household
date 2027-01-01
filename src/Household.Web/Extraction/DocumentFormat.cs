using System.Text;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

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

    internal const int AskTextLimit = 12_000;

    internal static string? ReadPdfText(byte[] bytes, CancellationToken cancellationToken)
    {
        const int pageLimit = 20;
        var text = new StringBuilder();
        try
        {
            using var document = PdfDocument.Open(bytes, new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true });
            for (var number = 1; number <= Math.Min(pageLimit, document.NumberOfPages) && text.Length < AskTextLimit; number++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var page = ContentOrderTextExtractor.GetText(document.GetPage(number)).Replace("\0", "", StringComparison.Ordinal).Trim();
                    if (!page.Any(char.IsLetterOrDigit))
                    {
                        continue;
                    }
                    if (text.Length > 0)
                    {
                        text.Append('\n');
                    }
                    var length = Math.Min(AskTextLimit - text.Length, page.Length);
                    if (length > 0 && char.IsHighSurrogate(page[length - 1]))
                    {
                        length--;
                    }
                    text.Append(page.AsSpan(0, length));
                }
                catch (Exception exception) when (exception is not (OutOfMemoryException or OperationCanceledException))
                {
                    // A broken page need not prevent reading a later page. Parser errors can contain document text.
                }
            }
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or OperationCanceledException))
        {
            return null;
        }
        return text.Length == 0 ? null : text.ToString();
    }

    private static bool IsReadablePdf(byte[] bytes)
    {
        try
        {
            // No password is supplied, so a file that needs one to open is rejected here.
            using var document = PdfDocument.Open(bytes, new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true });
            for (var number = 1; number <= document.NumberOfPages; number++)
            {
                if (IsLoadablePage(document, number))
                {
                    return true;
                }
            }
            return false;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Parser errors are input data; their text can contain document content.
            return false;
        }
    }

    private static bool IsLoadablePage(PdfDocument document, int number)
    {
        try
        {
            // Lenient parsing replaces a missing page object with a blank page that has an empty dictionary.
            return document.GetPage(number).Dictionary.Data.Count > 0;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // One faulty page does not make the other pages unreadable.
            return false;
        }
    }
}
