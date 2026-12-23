using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using DesktopOps.Core.Design.MaterialColor;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Microsoft.Win32;

namespace DesktopOps.Infrastructure.Desktop;

/// <summary>读取 Windows 当前桌面壁纸（注册表 + 主题转码缓存），用系统 WIC 解码并降采样。</summary>
public sealed class DesktopWallpaperSampler : IWallpaperSampler
{
    private const int SampleWidth = 64;
    private const int MaxSampleHeight = 64;

    /// <inheritdoc />
    public bool TryGetStamp(out long stamp)
    {
        stamp = 0;
        var path = ResolveWallpaperPath();
        if (path is null)
        {
            return false;
        }

        var info = new FileInfo(path);
        if (!info.Exists || info.Length == 0)
        {
            return false;
        }

        stamp = ComputeStamp(info);
        return true;
    }

    private static long ComputeStamp(FileInfo info)
        => info.LastWriteTimeUtc.Ticks ^ (info.Length << 17);

    /// <inheritdoc />
    public async Task<WallpaperSample?> SampleAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = ResolveWallpaperPath();
        if (path is null)
        {
            return null;
        }

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0)
            {
                return null;
            }

            var pixels = await DecodeAsync(path, cancellationToken).ConfigureAwait(false);
            if (pixels.Count == 0)
            {
                return null;
            }

            var stamp = ComputeStamp(info);
            return new WallpaperSample(path, stamp, pixels);
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or FileNotFoundException
                or COMException
                or ArgumentException)
        {
            return null;
        }
    }

    private static string? ResolveWallpaperPath()
    {
        try
        {
            using var desktopKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            if (desktopKey?.GetValue("WallPaper") is string configured
                && !string.IsNullOrWhiteSpace(configured)
                && File.Exists(configured))
            {
                return configured;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // 读取注册表失败时继续尝试主题转码缓存。
        }

        var themeDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Windows", "Themes");
        var transcoded = Path.Combine(themeDir, "TranscodedWallpaper");
        return File.Exists(transcoded) ? transcoded : null;
    }

    private static async Task<IReadOnlyList<uint>> DecodeAsync(string path, CancellationToken cancellationToken)
    {
        var file = await StorageFile.GetFileFromPathAsync(path).AsTask(cancellationToken).ConfigureAwait(false);
        using var stream = await file.OpenAsync(FileAccessMode.Read).AsTask(cancellationToken).ConfigureAwait(false);
        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(cancellationToken).ConfigureAwait(false);

        var scale = Math.Min(1.0, (double)SampleWidth / Math.Max(1u, decoder.PixelWidth));
        var width = Math.Max(1u, (uint)Math.Round(decoder.PixelWidth * scale));
        var height = Math.Max(1u, (uint)Math.Round(decoder.PixelHeight * scale));
        if (height > MaxSampleHeight)
        {
            var shrink = (double)MaxSampleHeight / height;
            width = Math.Max(1u, (uint)Math.Round(width * shrink));
            height = MaxSampleHeight;
        }

        var transform = new BitmapTransform
        {
            ScaledWidth = width,
            ScaledHeight = height,
            InterpolationMode = BitmapInterpolationMode.Fant
        };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Ignore,
            transform,
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.DoNotColorManage).AsTask(cancellationToken).ConfigureAwait(false);

        var bytes = new byte[width * height * 4];
        var buffer = bytes.AsBuffer();
        bitmap.CopyToBuffer(buffer);

        var pixels = new uint[width * height];
        for (var i = 0; i < pixels.Length; i++)
        {
            var offset = i * 4;
            var b = bytes[offset];
            var g = bytes[offset + 1];
            var r = bytes[offset + 2];
            pixels[i] = 0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | b;
        }

        return pixels;
    }
}
