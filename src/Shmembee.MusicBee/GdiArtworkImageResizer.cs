using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using Shmembee.Core.AudioSync;

namespace MusicBeePlugin
{
    /// <summary>
    /// High-quality GDI+ JPEG artwork downscaler for MusicBee device sync compatibility
    /// (default 600px max dimension, preserving aspect ratio and never upscaling).
    /// </summary>
    internal sealed class GdiArtworkImageResizer : IArtworkImageResizer
    {
        private static readonly ImageCodecInfo? JpegCodec = ImageCodecInfo
            .GetImageEncoders()
            .FirstOrDefault(codec => codec.FormatID == ImageFormat.Jpeg.Guid);

        private readonly long jpegQuality;

        public GdiArtworkImageResizer(long jpegQuality = 90L)
        {
            this.jpegQuality = Math.Max(40L, Math.Min(100L, jpegQuality));
        }

        public byte[]? ResizeToJpeg(byte[] sourceImageBytes, int maxDimensionPx)
        {
            if (sourceImageBytes == null
                || sourceImageBytes.Length == 0
                || maxDimensionPx <= 0)
            {
                return null;
            }

            try
            {
                using (var input = new MemoryStream(sourceImageBytes, writable: false))
                using (Image source = LoadImageSafely(input))
                {
                    ApplyExifOrientation(source);
                    int srcWidth = source.Width;
                    int srcHeight = source.Height;
                    if (srcWidth <= 0 || srcHeight <= 0)
                    {
                        return null;
                    }

                    int targetWidth = srcWidth;
                    int targetHeight = srcHeight;
                    if (srcWidth > maxDimensionPx || srcHeight > maxDimensionPx)
                    {
                        double scale = Math.Min(
                            (double)maxDimensionPx / srcWidth,
                            (double)maxDimensionPx / srcHeight);
                        targetWidth = Math.Max(1, (int)Math.Round(srcWidth * scale, MidpointRounding.AwayFromZero));
                        targetHeight = Math.Max(1, (int)Math.Round(srcHeight * scale, MidpointRounding.AwayFromZero));
                    }

                    using (var target = new Bitmap(targetWidth, targetHeight, PixelFormat.Format24bppRgb))
                    {
                        target.SetResolution(96F, 96F);
                        using (Graphics graphics = Graphics.FromImage(target))
                        {
                            graphics.Clear(Color.Black);
                            graphics.CompositingMode = CompositingMode.SourceOver;
                            graphics.CompositingQuality = CompositingQuality.HighQuality;
                            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            graphics.SmoothingMode = SmoothingMode.HighQuality;
                            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

                            using (var attributes = new ImageAttributes())
                            {
                                attributes.SetWrapMode(WrapMode.TileFlipXY);
                                graphics.DrawImage(
                                    source,
                                    new Rectangle(0, 0, targetWidth, targetHeight),
                                    0,
                                    0,
                                    srcWidth,
                                    srcHeight,
                                    GraphicsUnit.Pixel,
                                    attributes);
                            }
                        }

                        using (var output = new MemoryStream())
                        {
                            if (JpegCodec != null)
                            {
                                using (var encoderParams = new EncoderParameters(1))
                                {
                                    encoderParams.Param[0] = new EncoderParameter(Encoder.Quality, jpegQuality);
                                    target.Save(output, JpegCodec, encoderParams);
                                }
                            }
                            else
                            {
                                target.Save(output, ImageFormat.Jpeg);
                            }

                            return output.ToArray();
                        }
                    }
                }
            }
            catch (ArgumentException)
            {
                return null;
            }
            catch (OutOfMemoryException)
            {
                return null;
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                return null;
            }
        }

        private static Image LoadImageSafely(MemoryStream input)
        {
            try
            {
                return Image.FromStream(input, useEmbeddedColorManagement: true, validateImageData: false);
            }
            catch (ArgumentException)
            {
                input.Position = 0;
                return Image.FromStream(input, useEmbeddedColorManagement: false, validateImageData: false);
            }
            catch (OutOfMemoryException)
            {
                input.Position = 0;
                return Image.FromStream(input, useEmbeddedColorManagement: false, validateImageData: false);
            }
        }

        private static void ApplyExifOrientation(Image image)
        {
            const int exifOrientationId = 0x0112;
            try
            {
                if (!image.PropertyIdList.Contains(exifOrientationId))
                {
                    return;
                }

                PropertyItem? prop = image.GetPropertyItem(exifOrientationId);
                if (prop?.Value == null || prop.Value.Length < 2)
                {
                    return;
                }

                ushort orientation = BitConverter.ToUInt16(prop.Value, 0);
                RotateFlipType flip = orientation switch
                {
                    2 => RotateFlipType.RotateNoneFlipX,
                    3 => RotateFlipType.Rotate180FlipNone,
                    4 => RotateFlipType.Rotate180FlipX,
                    5 => RotateFlipType.Rotate90FlipX,
                    6 => RotateFlipType.Rotate90FlipNone,
                    7 => RotateFlipType.Rotate270FlipX,
                    8 => RotateFlipType.Rotate270FlipNone,
                    _ => RotateFlipType.RotateNoneFlipNone
                };
                if (flip != RotateFlipType.RotateNoneFlipNone)
                {
                    image.RotateFlip(flip);
                }
            }
            catch (ArgumentException)
            {
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
            }
        }
    }
}
