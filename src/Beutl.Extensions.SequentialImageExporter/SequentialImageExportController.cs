using System.Collections.Frozen;
using System.Runtime.InteropServices;
using Beutl.Extensibility;
using Beutl.Graphics;
using Beutl.Media;
using Beutl.Media.Encoding;
using Beutl.Media.Pixel;
using SkiaSharp;

namespace Beutl.Extensions.SequentialImageExporter;

public class SequentialImageExportController : EncodingController
{
    private static readonly FrozenDictionary<string, EncodedImageFormat> ExtensionToFormat = ImmutableCollectionsMarshal
        .AsImmutableArray<KeyValuePair<string, EncodedImageFormat>>(
        [
            new(".bmp", EncodedImageFormat.Bmp),
            new(".ico", EncodedImageFormat.Ico),
            new(".jpg", EncodedImageFormat.Jpeg),
            new(".jpeg", EncodedImageFormat.Jpeg),
            new(".png", EncodedImageFormat.Png),
            new(".wbmp", EncodedImageFormat.Wbmp),
            new(".webp", EncodedImageFormat.Webp),
            new(".pkm", EncodedImageFormat.Pkm),
            new(".ktx", EncodedImageFormat.Ktx),
            new(".astc", EncodedImageFormat.Astc),
            new(".dng", EncodedImageFormat.Dng),
            new(".heif", EncodedImageFormat.Heif)
        ]).ToFrozenDictionary();

    private readonly List<string> outputFiles = [];

    public SequentialImageExportController(string outputFile) : base(outputFile)
    {
        VideoSettings = new SequentialImageExportSettings();
        AudioSettings = new SequentialImageExportAudioSettings();
    }

    // The frames Encode wrote, in order, which Beutl moves to the folder the user chose. The file the user named only
    // gives their names, so it is not written.
    public override IReadOnlyList<string> OutputFiles => outputFiles;

    public override async ValueTask Encode(
        IFrameProvider frameProvider, ISampleProvider sampleProvider,
        CancellationToken cancellationToken)
    {
        outputFiles.Clear();
        var directory = Path.GetDirectoryName(OutputFile);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            throw new DirectoryNotFoundException($"The directory '{directory}' does not exist.");
        var fileNameWithoutExtension = Path.GetFileNameWithoutExtension(OutputFile);
        var extension = Path.GetExtension(OutputFile);
        if (string.IsNullOrEmpty(fileNameWithoutExtension) || string.IsNullOrEmpty(extension))
            throw new ArgumentException("Output file must have a valid name and extension.");

        var digits = (int)Math.Log10(frameProvider.FrameCount) + 1;

        for (long i = 0; i < frameProvider.FrameCount; i++)
        {
            if (cancellationToken.IsCancellationRequested) break;

            var fileName = $"{fileNameWithoutExtension}_{i.ToString().PadLeft(digits, '0')}{extension}";
            var filePath = Path.Combine(directory, fileName);

            using var frame = await frameProvider.ReadNextFrame().ConfigureAwait(false)
                ?? throw new InvalidOperationException("The frame provider ended before its frame count.");
            await Task.Run(() => Save(frame, filePath, extension), cancellationToken);
            outputFiles.Add(filePath);
        }
    }

    private void Save(Bitmap bitmap, string filePath, string extension)
    {
        using var converted = bitmap.Convert(BitmapColorType.Bgra8888, BitmapAlphaType.Premul, BitmapColorSpace.Srgb);
        using var skPixmap = new SKPixmap(
            new(converted.Width, converted.Height, SKColorType.Bgra8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb()),
            converted.Data);
        using var resized = Resize(skPixmap, VideoSettings.DestinationSize.Value);
        using var resizedPixmap = resized?.PeekPixels();
        var pixmap = resizedPixmap ?? skPixmap;

        var data = extension switch
        {
            ".png" => pixmap.Encode(new SKPngEncoderOptions(
                VideoSettings.PngFilterFlags.Value.ToSkiaFlags(),
                VideoSettings.PngzLibLevel.Value)),
            ".jpg" or ".jpeg" => pixmap.Encode(new SKJpegEncoderOptions(
                (int)VideoSettings.Quality.Value,
                VideoSettings.JpegDownsample.Value,
                VideoSettings.JpegAlphaOption.Value)),
            ".webp" => pixmap.Encode(new SKWebpEncoderOptions(
                VideoSettings.WebpCompression.Value,
                VideoSettings.Quality.Value)),
            _ => pixmap.Encode(
                (SKEncodedImageFormat)ExtensionToFormat[extension],
                (int)VideoSettings.Quality.Value)
        };

        if (data == null)
        {
            throw new InvalidOperationException("Failed to encode image.");
        }

        using var stream = File.OpenWrite(filePath);
        data.SaveTo(stream);
    }

    // The frame inside the size that was chosen, with nothing around it where the aspect ratios differ. Null when the
    // frame is written as it is: it has that size already, or the settings were saved without one.
    private static SKBitmap? Resize(SKPixmap frame, PixelSize size)
    {
        if (size.Width <= 0 || size.Height <= 0 || (size.Width == frame.Width && size.Height == frame.Height))
            return null;

        float scale = Math.Min((float)size.Width / frame.Width, (float)size.Height / frame.Height);
        float width = frame.Width * scale;
        float height = frame.Height * scale;
        var sampling = scale < 1
            ? new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)
            : new SKSamplingOptions(SKCubicResampler.Mitchell);

        var result = new SKBitmap(frame.Info.WithSize(size.Width, size.Height));
        using var image = SKImage.FromPixels(frame);
        using var canvas = new SKCanvas(result);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawImage(image, SKRect.Create((size.Width - width) / 2, (size.Height - height) / 2, width, height), sampling);
        return result;
    }

    public override SequentialImageExportSettings VideoSettings { get; }

    public override AudioEncoderSettings AudioSettings { get; }

    public override bool IsAudioEnabled => false;
}
