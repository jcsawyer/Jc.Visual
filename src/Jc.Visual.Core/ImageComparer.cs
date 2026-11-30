using SkiaSharp;

namespace Jc.Visual.Core;

public sealed record ImageComparison(bool Matched, long ChangedPixels, double Ratio, PixelBounds? Bounds, byte[] Diff);
public static class ImageComparer
{
    public const int MaxArtifactBytes = 64 * 1024 * 1024;
    public const int MaxPixels = 16_000_000;

    public static SKBitmap Decode(byte[] png)
    {
        if (png.Length is < 8 or > MaxArtifactBytes || !png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            throw new InvalidDataException("Expected a PNG of at most 64 MiB.");
        using var data = SKData.CreateCopy(png);
        using var codec = SKCodec.Create(data) ?? throw new InvalidDataException("Cannot decode PNG.");
        if (codec.Info.Width <= 0 || codec.Info.Height <= 0 || (long)codec.Info.Width * codec.Info.Height > MaxPixels)
            throw new InvalidDataException("PNG exceeds the 16-million-pixel limit.");
        var bitmap = new SKBitmap(new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success)
        {
            bitmap.Dispose();
            throw new InvalidDataException("PNG pixel data is incomplete or invalid.");
        }
        return bitmap;
    }

    public static ImageComparison Compare(byte[] baselinePng, byte[] candidatePng, ComparisonPolicy policy)
    {
        policy.Validate();
        using var baseline = Decode(baselinePng);
        using var candidate = Decode(candidatePng);
        int width = Math.Max(baseline.Width, candidate.Width), height = Math.Max(baseline.Height, candidate.Height);
        if ((long)width * height > MaxPixels) throw new InvalidDataException("Combined image dimensions exceed the pixel limit.");
        using var diff = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        long changed = 0;
        int minX = width, minY = height, maxX = -1, maxY = -1;
        var bp = baseline.Pixels; var cp = candidate.Pixels; var dp = new SKColor[width * height];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            bool outside = x >= baseline.Width || y >= baseline.Height || x >= candidate.Width || y >= candidate.Height;
            var b = x < baseline.Width && y < baseline.Height ? bp[y * baseline.Width + x] : SKColors.Transparent;
            var c = x < candidate.Width && y < candidate.Height ? cp[y * candidate.Width + x] : SKColors.Transparent;
            bool different = outside || Math.Abs(b.Red - c.Red) > policy.ChannelTolerance ||
                Math.Abs(b.Green - c.Green) > policy.ChannelTolerance || Math.Abs(b.Blue - c.Blue) > policy.ChannelTolerance ||
                Math.Abs(b.Alpha - c.Alpha) > policy.ChannelTolerance;
            if (different)
            {
                changed++; minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
            }
            dp[y * width + x] = different ? new SKColor(231, 57, 99) : new SKColor(c.Red, c.Green, c.Blue, 45);
        }
        diff.Pixels = dp;
        double ratio = changed / (double)((long)width * height);
        using var encoded = diff.Encode(SKEncodedImageFormat.Png, 100);
        return new(baseline.Width == candidate.Width && baseline.Height == candidate.Height && ratio <= policy.MaxChangedPixelRatio,
            changed, ratio, changed == 0 ? null : new(minX, minY, maxX - minX + 1, maxY - minY + 1), encoded.ToArray());
    }
}
