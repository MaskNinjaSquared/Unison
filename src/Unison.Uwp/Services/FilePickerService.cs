using System;
using System.Collections.Generic;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Helpers;
using Unison.Core.Models;
using Unison.WhatsAppClient.Helpers;
using Windows.ApplicationModel.Core;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.UI.Core;
using Windows.UI.Xaml;

namespace Unison.Uwp.Services
{
    public sealed class FilePickerService : IFilePicker
    {
        private const ulong MaxImageBytes = 25UL * 1024UL * 1024UL;
        private const ulong MaxAudioBytes = 20UL * 1024UL * 1024UL;
        private const ulong MaxDocumentBytes = 100UL * 1024UL * 1024UL;

        public async Task<string> PickOpenImagePathAsync()
        {
            try
            {
                var picker = new FileOpenPicker();
                picker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
                picker.FileTypeFilter.Add(".jpg");
                picker.FileTypeFilter.Add(".jpeg");
                picker.FileTypeFilter.Add(".png");
                picker.FileTypeFilter.Add(".gif");
                picker.FileTypeFilter.Add(".webp");

                StorageFile file = await picker.PickSingleFileAsync();
                return file?.Path;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[FilePickerService] Open: " + ex.Message);
                return null;
            }
        }

        public async Task<string> PickSaveTextFileAsync(string suggestedFileName, string content)
        {
            try
            {
                var picker = new FileSavePicker();
                picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
                picker.FileTypeChoices.Add("Text File", new System.Collections.Generic.List<string> { ".txt" });
                picker.SuggestedFileName = string.IsNullOrWhiteSpace(suggestedFileName)
                    ? "unison.txt"
                    : suggestedFileName;

                StorageFile file = await picker.PickSaveFileAsync();
                if (file == null)
                    return null;

                await FileIO.WriteTextAsync(file, content ?? string.Empty);
                return file.Path;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[FilePickerService] Save: " + ex.Message);
                return null;
            }
        }

        private static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png" };

        private static readonly string[] AudioExtensions = { ".m4a", ".mp3", ".aac", ".wav", ".amr", ".ogg" };

        private static readonly string[] StatusVideoExtensions = { ".mp4", ".mov", ".3gp" };

        /// <summary>Longest side of the JPEG poster sent as the video's jpegThumbnail.</summary>
        private const uint VideoThumbnailMaxDimension = 160;

        private static readonly string[] ImageAndAudioExtensions =
        {
            ".jpg", ".jpeg", ".png", ".m4a", ".mp3", ".aac", ".wav", ".amr", ".ogg"
        };

        public Task<PickedChatMedia> PickChatAttachmentAsync() =>
            PickChatMediaAsync(
                ImageAndAudioExtensions,
                PickerLocationId.PicturesLibrary,
                PickerViewMode.Thumbnail,
                "PickChatAttachment");

        public Task<PickedChatMedia> PickChatImageAsync() =>
            PickChatMediaAsync(
                ImageExtensions,
                PickerLocationId.PicturesLibrary,
                PickerViewMode.Thumbnail,
                "PickChatImage");

        public async Task<IReadOnlyList<PickedChatMedia>> PickChatImagesAsync()
        {
            try
            {
                var picker = new FileOpenPicker();
                picker.ViewMode = PickerViewMode.Thumbnail;
                picker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
                foreach (string extension in ImageExtensions)
                {
                    picker.FileTypeFilter.Add(extension);
                }

                var files = await picker.PickMultipleFilesAsync();
                if (files == null || files.Count == 0)
                {
                    return null;
                }

                var picked = new List<PickedChatMedia>(files.Count);
                foreach (StorageFile file in files)
                {
                    picked.Add(await ReadPickedChatMediaAsync(file));
                }

                return picked;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[FilePickerService] PickChatImages: " + ex.Message);
                throw;
            }
        }

        public async Task<PickedChatMedia> PickStatusVideoAsync()
        {
            try
            {
                var picker = new FileOpenPicker();
                picker.ViewMode = PickerViewMode.Thumbnail;
                picker.SuggestedStartLocation = PickerLocationId.VideosLibrary;
                foreach (string extension in StatusVideoExtensions)
                {
                    picker.FileTypeFilter.Add(extension);
                }

                StorageFile file = await picker.PickSingleFileAsync();
                if (file == null)
                {
                    return null;
                }

                return await ReadPickedStatusVideoAsync(file);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[FilePickerService] PickStatusVideo: " + ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Metadata first; the bytes and the poster are read only when the clip fits
        /// <see cref="StatusVideoLimits"/>, so an oversized file is never buffered.
        /// </summary>
        private static async Task<PickedChatMedia> ReadPickedStatusVideoAsync(StorageFile file)
        {
            BasicProperties basic = await file.GetBasicPropertiesAsync();
            VideoProperties video = await file.Properties.GetVideoPropertiesAsync();
            int seconds = (int)Math.Round(video.Duration.TotalSeconds);
            bool rotated = video.Orientation == VideoOrientation.Rotate90 ||
                           video.Orientation == VideoOrientation.Rotate270;
            var picked = new PickedChatMedia
            {
                MimeType = GetVideoMimeType(file.FileType),
                FileName = file.Name,
                IsVideo = true,
                SizeBytes = (long)basic.Size,
                DurationSeconds = seconds,
                Width = (int)(rotated ? video.Height : video.Width),
                Height = (int)(rotated ? video.Width : video.Height)
            };

            if (StatusVideoLimits.Check(picked.SizeBytes, seconds) != StatusVideoCheck.Ok)
            {
                return picked;
            }

            picked.Bytes = await ReadStorageFileBytesAsync(file);
            picked.Thumbnail = await TryReadVideoThumbnailAsync(file);
            return picked;
        }

        /// <summary>
        /// Small JPEG poster from the shell thumbnail. <see cref="ThumbnailMode.SingleItem"/> keeps
        /// the clip's aspect ratio; <c>VideosView</c> would force a wide frame on portrait video.
        /// </summary>
        private static async Task<byte[]> TryReadVideoThumbnailAsync(StorageFile file)
        {
            try
            {
                using (StorageItemThumbnail thumbnail = await file.GetThumbnailAsync(
                    ThumbnailMode.SingleItem,
                    VideoThumbnailMaxDimension,
                    ThumbnailOptions.ResizeThumbnail))
                {
                    if (thumbnail == null || thumbnail.Size == 0)
                    {
                        return null;
                    }

                    var decoder = await BitmapDecoder.CreateAsync(thumbnail);
                    double scale = Math.Min(
                        1.0,
                        VideoThumbnailMaxDimension / (double)Math.Max(decoder.PixelWidth, decoder.PixelHeight));
                    uint width = Math.Max(1, (uint)Math.Round(decoder.PixelWidth * scale));
                    uint height = Math.Max(1, (uint)Math.Round(decoder.PixelHeight * scale));
                    PixelDataProvider pixels = await decoder.GetPixelDataAsync(
                        BitmapPixelFormat.Bgra8,
                        BitmapAlphaMode.Ignore,
                        new BitmapTransform
                        {
                            ScaledWidth = width,
                            ScaledHeight = height,
                            InterpolationMode = BitmapInterpolationMode.Fant
                        },
                        ExifOrientationMode.IgnoreExifOrientation,
                        ColorManagementMode.DoNotColorManage);

                    using (var output = new InMemoryRandomAccessStream())
                    {
                        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output);
                        encoder.SetPixelData(
                            BitmapPixelFormat.Bgra8,
                            BitmapAlphaMode.Ignore,
                            width,
                            height,
                            96,
                            96,
                            pixels.DetachPixelData());
                        await encoder.FlushAsync();

                        byte[] bytes = new byte[(int)output.Size];
                        using (var reader = new DataReader(output.GetInputStreamAt(0)))
                        {
                            await reader.LoadAsync((uint)output.Size);
                            reader.ReadBytes(bytes);
                        }

                        return bytes;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[FilePickerService] Video thumbnail: " + ex.Message);
                return null;
            }
        }

        private static string GetVideoMimeType(string extension)
        {
            switch ((extension ?? string.Empty).ToLowerInvariant())
            {
                case ".mov": return "video/quicktime";
                case ".3gp": return "video/3gpp";
                case ".mp4":
                default: return "video/mp4";
            }
        }

        public Task<PickedChatMedia> PickChatAudioAsync() =>
            PickChatMediaAsync(
                AudioExtensions,
                PickerLocationId.MusicLibrary,
                PickerViewMode.List,
                "PickChatAudio");

        public async Task<PickedChatMedia> PickChatDocumentAsync()
        {
            try
            {
                var picker = new FileOpenPicker();
                picker.ViewMode = PickerViewMode.List;
                picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
                foreach (string extension in OutgoingDocumentKinds.FileExtensions)
                {
                    picker.FileTypeFilter.Add(extension);
                }

                StorageFile file = await picker.PickSingleFileAsync();
                if (file == null)
                {
                    return null;
                }

                return await ReadPickedChatDocumentAsync(file);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[FilePickerService] PickChatDocument: " + ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Shows a picker restricted to the given extensions and reads whatever comes back.
        /// </summary>
        /// <remarks>
        /// The filter is the whole point of having three of these. A picker offering pictures and
        /// audio at once has to be followed by a guess at which one the user meant - and worse, it
        /// starts in the pictures library whether or not that is where they were going.
        /// </remarks>
        private static async Task<PickedChatMedia> PickChatMediaAsync(
            string[] extensions,
            PickerLocationId startLocation,
            PickerViewMode viewMode,
            string logTag)
        {
            try
            {
                var picker = new FileOpenPicker();
                picker.ViewMode = viewMode;
                picker.SuggestedStartLocation = startLocation;
                foreach (string extension in extensions)
                {
                    picker.FileTypeFilter.Add(extension);
                }

                StorageFile file = await picker.PickSingleFileAsync();
                if (file == null)
                {
                    return null;
                }

                return await ReadPickedChatMediaAsync(file);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[FilePickerService] " + logTag + ": " + ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Turns a chosen file into bytes ready to send: audio verbatim, pictures re-encoded.
        /// </summary>
        private static async Task<PickedChatMedia> ReadPickedChatMediaAsync(StorageFile file)
        {
            string extension = (file.FileType ?? string.Empty).ToLowerInvariant();
            if (IsAudioExtension(extension))
            {
                var properties = await file.GetBasicPropertiesAsync();
                if (properties.Size > MaxAudioBytes)
                {
                    throw new InvalidOperationException("O áudio selecionado é maior que 20 MB.");
                }

                byte[] bytes = await ReadStorageFileBytesAsync(file);
                return new PickedChatMedia
                {
                    Bytes = bytes,
                    MimeType = GetAudioMimeType(extension),
                    FileName = file.Name,
                    IsAudio = true,
                    IsImage = false
                };
            }

            var imageProps = await file.GetBasicPropertiesAsync();
            if (imageProps.Size > MaxImageBytes)
            {
                throw new InvalidOperationException("The selected image is larger than 25 MB.");
            }

            byte[] optimized = await ReadOptimizedImageAsync(file, 1600);
            return new PickedChatMedia
            {
                Bytes = optimized,
                MimeType = "image/jpeg",
                FileName = file.Name,
                IsAudio = false,
                IsImage = true
            };
        }

        private static async Task<PickedChatMedia> ReadPickedChatDocumentAsync(StorageFile file)
        {
            string extension = (file.FileType ?? string.Empty).ToLowerInvariant();
            string mime = OutgoingDocumentKinds.MimeForExtension(extension);
            if (mime == null || !OutgoingDocumentKinds.IsAllowedMime(mime))
            {
                throw new InvalidOperationException("Unsupported document type.");
            }

            var properties = await file.GetBasicPropertiesAsync();
            if (properties.Size > MaxDocumentBytes)
            {
                throw new InvalidOperationException("The selected document is larger than 100 MB.");
            }

            byte[] bytes = await ReadStorageFileBytesAsync(file);
            return new PickedChatMedia
            {
                Bytes = bytes,
                MimeType = mime,
                FileName = file.Name,
                IsDocument = true,
                IsAudio = false,
                IsImage = false
            };
        }

        private static bool IsAudioExtension(string extension)
        {
            switch ((extension ?? string.Empty).ToLowerInvariant())
            {
                case ".m4a":
                case ".mp3":
                case ".aac":
                case ".wav":
                case ".amr":
                case ".ogg":
                    return true;
                default:
                    return false;
            }
        }

        private static string GetAudioMimeType(string extension)
        {
            switch ((extension ?? string.Empty).ToLowerInvariant())
            {
                case ".mp3": return "audio/mpeg";
                case ".aac": return "audio/aac";
                case ".wav": return "audio/wav";
                case ".amr": return "audio/amr";
                case ".ogg": return "audio/ogg";
                case ".m4a":
                default: return "audio/mp4";
            }
        }

        private static async Task<byte[]> ReadStorageFileBytesAsync(StorageFile file)
        {
            var buffer = await FileIO.ReadBufferAsync(file);
            return buffer.ToArray();
        }

        private static async Task<byte[]> ReadOptimizedImageAsync(StorageFile file, uint maxDimension)
        {
            using (IRandomAccessStream input = await file.OpenAsync(FileAccessMode.Read))
            {
                var decoder = await BitmapDecoder.CreateAsync(input);
                uint width = decoder.PixelWidth;
                uint height = decoder.PixelHeight;
                double scale = Math.Min(1.0, maxDimension / (double)Math.Max(width, height));
                uint scaledWidth = Math.Max(1, (uint)Math.Round(width * scale));
                uint scaledHeight = Math.Max(1, (uint)Math.Round(height * scale));

                using (var output = new InMemoryRandomAccessStream())
                {
                    var encoder = await BitmapEncoder.CreateForTranscodingAsync(output, decoder);
                    encoder.BitmapTransform.ScaledWidth = scaledWidth;
                    encoder.BitmapTransform.ScaledHeight = scaledHeight;
                    encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
                    await encoder.FlushAsync();

                    if (output.Size > int.MaxValue)
                    {
                        throw new InvalidOperationException("The optimized image is too large.");
                    }

                    byte[] bytes = new byte[(int)output.Size];
                    output.Seek(0);
                    using (var reader = new DataReader(output.GetInputStreamAt(0)))
                    {
                        await reader.LoadAsync((uint)output.Size);
                        reader.ReadBytes(bytes);
                    }

                    return bytes;
                }
            }
        }

        public Task<string> PickSaveLocalImageAsync(string sourceUriOrPath, string suggestedFileName)
        {
            // FileSavePicker must run on the UI thread; callers often ContinueAwait(false) after media I/O.
            return RunOnUiThreadAsync(() => PickSaveLocalImageCoreAsync(sourceUriOrPath, suggestedFileName));
        }

        private async Task<string> PickSaveLocalImageCoreAsync(string sourceUriOrPath, string suggestedFileName)
        {
            try
            {
                StorageFile source = await ShareService.ResolveLocalFileAsync(sourceUriOrPath);
                if (source == null)
                {
                    throw new InvalidOperationException("Arquivo local da imagem não encontrado.");
                }

                var picker = new FileSavePicker();
                picker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
                picker.FileTypeChoices.Add("JPEG", new System.Collections.Generic.List<string> { ".jpg", ".jpeg" });
                picker.FileTypeChoices.Add("PNG", new System.Collections.Generic.List<string> { ".png" });
                picker.SuggestedFileName = string.IsNullOrWhiteSpace(suggestedFileName)
                    ? "Unison_image.jpg"
                    : suggestedFileName;

                StorageFile dest = await picker.PickSaveFileAsync();
                if (dest == null)
                {
                    return null;
                }

                await source.CopyAndReplaceAsync(dest);
                return dest.Path;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[FilePickerService] SaveImage: " + ex.Message);
                throw;
            }
        }

        public Task<string> PickSaveLocalFileAsync(
            string sourceUriOrPath,
            string suggestedFileName,
            string mimeType = null)
        {
            return RunOnUiThreadAsync(() => PickSaveLocalFileCoreAsync(sourceUriOrPath, suggestedFileName, mimeType));
        }

        private async Task<string> PickSaveLocalFileCoreAsync(
            string sourceUriOrPath,
            string suggestedFileName,
            string mimeType)
        {
            try
            {
                StorageFile source = await ShareService.ResolveLocalFileAsync(sourceUriOrPath);
                if (source == null)
                {
                    throw new InvalidOperationException("Arquivo local não encontrado.");
                }

                string suggested = string.IsNullOrWhiteSpace(suggestedFileName)
                    ? source.Name
                    : suggestedFileName.Trim();
                string extension = GetSaveExtension(suggested, source.FileType, mimeType);

                var picker = new FileSavePicker();
                picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
                picker.FileTypeChoices.Add(
                    string.IsNullOrWhiteSpace(extension) ? "File" : extension.TrimStart('.').ToUpperInvariant(),
                    new System.Collections.Generic.List<string> { extension });
                picker.SuggestedFileName = StripExtension(suggested);

                StorageFile dest = await picker.PickSaveFileAsync();
                if (dest == null)
                {
                    return null;
                }

                await source.CopyAndReplaceAsync(dest);
                return dest.Path;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[FilePickerService] SaveFile: " + ex.Message);
                throw;
            }
        }

        /// <summary>
        /// FileSavePicker / FileOpenPicker require the UI thread. Core VMs often hop off it with
        /// ConfigureAwait(false) after EnsureMedia — without this hop the picker never appears.
        /// </summary>
        private static Task<T> RunOnUiThreadAsync<T>(Func<Task<T>> action)
        {
            if (action == null)
            {
                throw new ArgumentNullException(nameof(action));
            }

            CoreDispatcher dispatcher = Window.Current?.Dispatcher
                ?? CoreWindow.GetForCurrentThread()?.Dispatcher;

            if (dispatcher == null)
            {
                try
                {
                    dispatcher = CoreApplication.MainView?.CoreWindow?.Dispatcher;
                }
                catch
                {
                    dispatcher = null;
                }
            }

            if (dispatcher == null || dispatcher.HasThreadAccess)
            {
                return action();
            }

            var tcs = new TaskCompletionSource<T>();
            _ = dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                async void Run()
                {
                    try
                    {
                        T result = await action().ConfigureAwait(true);
                        tcs.TrySetResult(result);
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                    }
                }

                Run();
            });
            return tcs.Task;
        }

        private static string GetSaveExtension(string suggestedFileName, string sourceFileType, string mimeType)
        {
            if (!string.IsNullOrWhiteSpace(suggestedFileName))
            {
                int dot = suggestedFileName.LastIndexOf('.');
                if (dot > 0 && dot < suggestedFileName.Length - 1)
                {
                    return suggestedFileName.Substring(dot).ToLowerInvariant();
                }
            }

            if (!string.IsNullOrWhiteSpace(sourceFileType) && sourceFileType.StartsWith(".", StringComparison.Ordinal))
            {
                return sourceFileType.ToLowerInvariant();
            }

            string mime = (mimeType ?? string.Empty).ToLowerInvariant();
            if (mime.Contains("pdf")) return ".pdf";
            if (mime.Contains("msword") || mime.Contains("wordprocessingml")) return ".docx";
            if (mime.Contains("spreadsheetml") || mime.Contains("ms-excel")) return ".xlsx";
            if (mime.Contains("presentationml") || mime.Contains("ms-powerpoint")) return ".pptx";
            if (mime.Contains("zip")) return ".zip";
            if (mime.Contains("text/plain")) return ".txt";
            return ".bin";
        }

        private static string StripExtension(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return "Unison_file";
            }

            int dot = fileName.LastIndexOf('.');
            if (dot > 0)
            {
                return fileName.Substring(0, dot);
            }

            return fileName;
        }
    }
}
