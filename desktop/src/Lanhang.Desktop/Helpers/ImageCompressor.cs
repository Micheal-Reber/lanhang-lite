using System;
using System.IO;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Lanhang.Desktop.Helpers;

/// <summary>
/// 上传前的图片压缩。对应 Android 的 MomentImageUploader.compress：
/// 长边压到 2048、必要时降质量，避免把 4000px 原图直接传上去。
///
/// 用 Windows.Graphics.Imaging（WinRT）而不是 System.Drawing：
/// WinRT 编码器会自动应用 EXIF 方向，System.Drawing 要自己读 Orientation。
///
/// 🔴 JPEG 质量不是 `encoder.QualityLevel`（C# 投影里没有这个属性），
/// 要写进 `BitmapProperties[BitmapEncoder.JpegQualityLevel]`，值域 0..1 的 Single。
/// </summary>
public static class ImageCompressor
{
    public const uint MaxDimension = 2048;

    /// <summary>把图片压成 JPEG 写到 targetPath，返回文件字节数</summary>
    public static async Task<long> CompressToJpegAsync(StorageFile source, string targetPath,
        uint maxDimension = MaxDimension, float quality = 0.85f)
    {
        using IRandomAccessStream input = await source.OpenAsync(FileAccessMode.Read);
        var decoder = await BitmapDecoder.CreateAsync(input);

        // 长边缩到 maxDimension 以内（小图不放大）
        var scale = Math.Min(1.0, (double)maxDimension / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var width = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * scale));
        var height = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * scale));

        var transform = new BitmapTransform
        {
            ScaledWidth = width,
            ScaledHeight = height,
            InterpolationMode = BitmapInterpolationMode.Fant,
        };

        var pixels = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Ignore,
            transform,
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.ColorManageToSRgb);

        var directory = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        // 先建空文件：FileRandomAccessStream.OpenAsync 不接受不存在的路径
        await using (File.Create(targetPath)) { }

        using (var output = await FileRandomAccessStream.OpenAsync(targetPath, FileAccessMode.ReadWrite))
        {
            output.Size = 0;

            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, width, height, 96, 96,
                pixels.DetachPixelData());

            // JPEG 质量键在 WinRT 里叫 "ImageQuality"（0..1 的 Single）。
            // C# 投影没暴露 BitmapEncoder.JpegQualityLevel 常量，只能写字面量；
            // 设置失败不影响出图，只影响体积，所以吞掉异常。
            try
            {
                var properties = new BitmapPropertySet
                {
                    ["ImageQuality"] = new BitmapTypedValue(
                        Math.Clamp(quality, 0.3f, 0.95f), PropertyType.Single),
                };
                await encoder.BitmapProperties.SetPropertiesAsync(properties);
            }
            catch
            {
                // 用默认质量
            }

            await encoder.FlushAsync();
        }

        return new FileInfo(targetPath).Length;
    }
}
