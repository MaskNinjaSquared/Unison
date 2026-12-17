using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Unison.Uwp.Helpers
{
    /// <summary>Outcome of one <see cref="WebPEncoder"/> call.</summary>
    internal enum WebPEncodeStatus
    {
        Ok,

        /// <summary>
        /// libwebp.dll is not in the package, or it is a decode-only build with no
        /// <c>WebPEncodeRGBA</c> export. Callers should offer WebP-only picks.
        /// </summary>
        Unavailable,

        /// <summary>The library is there but refused the input.</summary>
        Failed
    }

    /// <summary>
    /// Lossy WebP encode via libwebp (same <c>libwebp.dll</c> as <see cref="WebPDecoder"/>).
    /// Input is straight-alpha RGBA, 4 bytes per pixel, rows tightly packed.
    /// </summary>
    /// <remarks>
    /// libwebp: <c>size_t WebPEncodeRGBA(const uint8_t* rgba, int width, int height, int stride,
    /// float quality_factor, uint8_t** output)</c> — returns the byte count (0 on failure) and
    /// hands back a buffer that must be released with <c>WebPFree</c>. The return type is
    /// <c>size_t</c>, so it is declared <see cref="UIntPtr"/>, not <c>int</c>. If a bundled build
    /// exports the symbol under another name (for instance a stripped / renamed decoder-only
    /// library) the call surfaces as <see cref="WebPEncodeStatus.Unavailable"/>.
    /// </remarks>
    internal static class WebPEncoder
    {
        private const int BytesPerPixel = 4;

        [DllImport("libwebp.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern UIntPtr WebPEncodeRGBA(
            IntPtr rgba,
            int width,
            int height,
            int stride,
            float qualityFactor,
            out IntPtr output);

        [DllImport("libwebp.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void WebPFree(IntPtr ptr);

        private static readonly object StatusLock = new object();
        private static string _lastEncodeStatus = "notProbed";

        /// <summary>Last attempt: <c>ok</c>, <c>DllNotFound</c>, <c>EntryPointNotFound</c>, <c>fail</c>, <c>badInput</c>.</summary>
        public static string LastEncodeStatus
        {
            get
            {
                lock (StatusLock)
                {
                    return _lastEncodeStatus;
                }
            }
        }

        public static WebPEncodeStatus TryEncodeRgba(
            byte[] rgba,
            int width,
            int height,
            float quality,
            out byte[] webp)
        {
            webp = null;
            if (rgba == null || width <= 0 || height <= 0 || rgba.Length < width * height * BytesPerPixel)
            {
                SetStatus("badInput");
                return WebPEncodeStatus.Failed;
            }

            GCHandle pin = GCHandle.Alloc(rgba, GCHandleType.Pinned);
            IntPtr output = IntPtr.Zero;
            try
            {
                UIntPtr size = WebPEncodeRGBA(
                    pin.AddrOfPinnedObject(),
                    width,
                    height,
                    width * BytesPerPixel,
                    quality,
                    out output);

                ulong length = size.ToUInt64();
                if (length == 0 || output == IntPtr.Zero || length > int.MaxValue)
                {
                    SetStatus("fail");
                    return WebPEncodeStatus.Failed;
                }

                byte[] copy = new byte[(int)length];
                Marshal.Copy(output, copy, 0, copy.Length);
                webp = copy;
                SetStatus("ok");
                return WebPEncodeStatus.Ok;
            }
            catch (DllNotFoundException ex)
            {
                SetStatus("DllNotFound");
                Debug.WriteLine("[WebPEncoder] libwebp.dll not found: " + ex.Message);
                return WebPEncodeStatus.Unavailable;
            }
            catch (EntryPointNotFoundException ex)
            {
                SetStatus("EntryPointNotFound");
                Debug.WriteLine("[WebPEncoder] WebPEncodeRGBA export missing: " + ex.Message);
                return WebPEncodeStatus.Unavailable;
            }
            finally
            {
                if (output != IntPtr.Zero)
                {
                    WebPFree(output);
                }

                pin.Free();
            }
        }

        private static void SetStatus(string status)
        {
            lock (StatusLock)
            {
                _lastEncodeStatus = status;
            }
        }
    }
}
