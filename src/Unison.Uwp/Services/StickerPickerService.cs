using System;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Exceptions;
using Unison.Core.Helpers;
using Unison.Uwp.Helpers;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace Unison.Uwp.Services
{
    /// <summary>
    /// <see cref="FileOpenPicker"/> → <see cref="StickerShare"/>. A WebP is sent as it is
    /// (size and animation flag read from its header); a JPG / PNG is decoded, fitted inside
    /// 512 x 512 and encoded to WebP through libwebp.
    /// </summary>
    public sealed class StickerPickerService : IStickerPicker
    {
        private const ulong MaxSourceImageBytes = 25UL * 1024UL * 1024UL;

        /// <summary>WhatsApp rejects stickers far above this; a larger file is not a sticker.</summary>
        private const ulong MaxWebPBytes = 1UL * 1024UL * 1024UL;

        /// <summary>A static sticker should stay under 100 KB; quality steps down until it does.</summary>
        private const int StaticStickerTargetBytes = 100 * 1024;

        private static readonly float[] QualityLadder = { 75f, 55f, 40f };

        public async Task<StickerShare> PickOrCreateAsync()
        {
            var picker = new FileOpenPicker
            {
                ViewMode = PickerViewMode.Thumbnail,
                SuggestedStartLocation = PickerLocationId.PicturesLibrary
            };
            picker.FileTypeFilter.Add(".webp");
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");

            StorageFile file = await picker.PickSingleFileAsync();
            if (file == null)
            {
                return null;
            }

            try
            {
                string extension = (file.FileType ?? string.Empty).ToLowerInvariant();
                return extension == ".webp"
                    ? await ReadWebPAsync(file).ConfigureAwait(true)
                    : await ConvertToWebPAsync(file).ConfigureAwait(true);
            }
            catch (UnisonUserException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[StickerPicker] Create failed: " + ex.Message);
                throw StickerException.CreateFailed("Sticker create failed: " + ex.Message, ex);
            }
        }

        private static async Task<StickerShare> ReadWebPAsync(StorageFile file)
        {
            var properties = await file.GetBasicPropertiesAsync();
            if (properties.Size == 0 || properties.Size > MaxWebPBytes)
            {
                throw StickerException.CreateFailed("WebP size out of range: " + properties.Size);
            }

            IBuffer buffer = await FileIO.ReadBufferAsync(file);
            byte[] bytes = buffer.ToArray();

            int width;
            int height;
            bool animated;
            if (!WebPHeader.TryRead(bytes, out width, out height, out animated))
            {
                throw StickerException.CreateFailed("Not a readable WebP file");
            }

            return new StickerShare(bytes, width, height, animated);
        }

        private static async Task<StickerShare> ConvertToWebPAsync(StorageFile file)
        {
            var properties = await file.GetBasicPropertiesAsync();
            if (properties.Size > MaxSourceImageBytes)
            {
                throw StickerException.CreateFailed("Source image larger than 25 MB");
            }

            int width;
            int height;
            byte[] rgba;
            using (IRandomAccessStream input = await file.OpenReadAsync())
            {
                BitmapDecoder decoder = await BitmapDecoder.CreateAsync(input);
                rgba = await ReadScaledRgbaAsync(decoder);
                SizeAfterFit(decoder, out width, out height);
            }

            byte[] webp = null;
            for (int i = 0; i < QualityLadder.Length; i++)
            {
                float quality = QualityLadder[i];
                byte[] candidate = null;
                WebPEncodeStatus status = await Task.Run(
                    () => WebPEncoder.TryEncodeRgba(rgba, width, height, quality, out candidate));

                if (status == WebPEncodeStatus.Unavailable)
                {
                    throw StickerException.EncoderUnavailable(
                        "WebP encode unavailable: " + WebPEncoder.LastEncodeStatus);
                }

                if (status != WebPEncodeStatus.Ok)
                {
                    throw StickerException.CreateFailed(
                        "WebP encode failed: " + WebPEncoder.LastEncodeStatus);
                }

                webp = candidate;
                if (webp.Length <= StaticStickerTargetBytes)
                {
                    break;
                }
            }

            return new StickerShare(webp, width, height, false);
        }

        /// <summary>The oriented size the sticker will have (long edge at most 512).</summary>
        private static void SizeAfterFit(BitmapDecoder decoder, out int width, out int height)
        {
            StickerShare.FitWithin(
                (int)decoder.OrientedPixelWidth,
                (int)decoder.OrientedPixelHeight,
                out width,
                out height);
            if (width <= 0 || height <= 0)
            {
                throw StickerException.CreateFailed("Image has no pixels");
            }
        }

        /// <summary>
        /// Bgra8 pixels scaled to the sticker size, then swapped to RGBA for libwebp.
        /// The transform scales the stored (unrotated) image; EXIF rotation is applied after,
        /// so the scale target is swapped when the orientation turns the image on its side.
        /// </summary>
        private static async Task<byte[]> ReadScaledRgbaAsync(BitmapDecoder decoder)
        {
            int orientedWidth;
            int orientedHeight;
            SizeAfterFit(decoder, out orientedWidth, out orientedHeight);

            bool sideways = decoder.OrientedPixelWidth != decoder.PixelWidth
                || decoder.OrientedPixelHeight != decoder.PixelHeight;
            var transform = new BitmapTransform
            {
                ScaledWidth = (uint)(sideways ? orientedHeight : orientedWidth),
                ScaledHeight = (uint)(sideways ? orientedWidth : orientedHeight),
                InterpolationMode = BitmapInterpolationMode.Fant
            };

            PixelDataProvider pixels = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Straight,
                transform,
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.DoNotColorManage);

            byte[] bgra = pixels.DetachPixelData();
            SwapBgraToRgba(bgra);
            return bgra;
        }

        private static void SwapBgraToRgba(byte[] pixels)
        {
            for (int i = 0; i + 3 < pixels.Length; i += 4)
            {
                byte blue = pixels[i];
                pixels[i] = pixels[i + 2];
                pixels[i + 2] = blue;
            }
        }
    }
}
