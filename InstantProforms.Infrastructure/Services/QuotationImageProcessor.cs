using System.Buffers.Binary;
using FluentValidation;
using InstantProforms.Application.Common.Files;
using Microsoft.AspNetCore.Http;
using SkiaSharp;

namespace InstantProforms.Infrastructure.Services;

public static class QuotationImageProcessor
{
    private static readonly SemaphoreSlim Decoder = new(1, 1);
    private static ValidationException Invalid() =>
        new([new("Attachments", "Use a valid static JPEG, PNG or WebP of at most 10 MiB and 25 megapixels.")]);

    public static void CheckDimensions(int width, int height)
    {
        if (width is < 1 or > 16384 || height is < 1 or > 16384 || (long)width * height > 25_000_000)
            throw Invalid();
    }

    public static async Task<byte[]> NormalizeAsync(IFormFile file, CancellationToken cancellationToken, bool original = false)
    {
        if (file.Length is <= 0 or > 10 * 1024 * 1024 || string.IsNullOrWhiteSpace(file.FileName) ||
            !ImageFileInspector.TryGetFormat(file, out var format) || format is null ||
            !ImageFileInspector.HasExpectedExtension(file.FileName, format) ||
            !string.Equals(file.ContentType, format.ContentType, StringComparison.OrdinalIgnoreCase))
            throw Invalid();

        await Decoder.WaitAsync(cancellationToken);
        try
        {
            await using var stream = file.OpenReadStream();
            var bytes = new byte[checked((int)file.Length)];
            await stream.ReadExactlyAsync(bytes, cancellationToken);
            return Normalize(bytes, format.Extension, cancellationToken, original);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or EndOfStreamException or OverflowException)
        {
            throw Invalid();
        }
        finally { Decoder.Release(); }
    }

    private static byte[] Normalize(byte[] bytes, string extension, CancellationToken ct, bool original)
    {
        var input = bytes.AsSpan();
        var expected = extension switch
        {
            ".jpg" when input.EndsWith(new byte[] { 0xff, 0xd9 }) => SKEncodedImageFormat.Jpeg,
            ".png" when input.EndsWith(new byte[] { 73, 69, 78, 68, 174, 66, 96, 130 }) &&
                input.IndexOf("acTL"u8) < 0 => SKEncodedImageFormat.Png,
            ".webp" when BinaryPrimitives.ReadUInt32LittleEndian(input[4..]) == bytes.Length - 8 &&
                input.IndexOf("ANIM"u8) < 0 => SKEncodedImageFormat.Webp,
            _ => throw Invalid()
        };
        using var codec = SKCodec.Create(new MemoryStream(bytes, writable: false)) ?? throw Invalid();
        if (codec.EncodedFormat != expected) throw Invalid();
        int w = codec.Info.Width, h = codec.Info.Height;
        CheckDimensions(w, h);
        if (codec.FrameCount > 1) throw Invalid();

        // Do not copy encoded segments, color profiles, comments or EXIF into the output.
        using var source = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
        if (codec.GetPixels(source.Info, source.GetPixels()) != SKCodecResult.Success) throw Invalid();
        var origin = (int)codec.EncodedOrigin;
        var swap = origin >= 5;
        if (original && origin == 1) return EncodePlan(source);
        for (int edge = original ? 16384 : 1920; edge >= 720; edge = edge * 3 / 4)
        {
            ct.ThrowIfCancellationRequested();
            var scale = Math.Min(1d, (double)edge / Math.Max(w, h));
            int width = Math.Max(1, (int)Math.Round(w * scale)), height = Math.Max(1, (int)Math.Round(h * scale));
            using var output = new SKBitmap(swap ? height : width, swap ? width : height);
            using var canvas = new SKCanvas(output);
            canvas.Clear(SKColors.White);
            canvas.Translate(output.Width / 2f, output.Height / 2f);
            canvas.RotateDegrees(origin switch { 3 or 4 => 180, 5 or 8 => -90, 6 or 7 => 90, _ => 0 });
            if (origin is 2 or 4 or 5 or 7) canvas.Scale(-1, 1);
            canvas.DrawBitmap(source, new SKRect(-width / 2f, -height / 2f, width / 2f, height / 2f),
                new SKSamplingOptions(SKFilterMode.Linear));
            if (original) return EncodePlan(output);
            using var encoded = output.Encode(SKEncodedImageFormat.Jpeg, 85) ?? throw Invalid();
            if (encoded.Size <= 500_000) return encoded.ToArray();
        }
        throw Invalid();
    }

    private static byte[] EncodePlan(SKBitmap image)
    {
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100) ?? throw Invalid();
        if (encoded.Size > 10 * 1024 * 1024)
            throw new ValidationException([new("Attachments", "The lossless image exceeds 10 MiB.")]);
        return encoded.ToArray();
    }
}
