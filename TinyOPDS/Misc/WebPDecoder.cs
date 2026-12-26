/*
 * This file is part of TinyOPDS server project
 * https://github.com/sensboston/tinyopds
 *
 * Copyright (c) 2013-2025 SeNSSoFT
 * SPDX-License-Identifier: MIT
 *
 * WebP decoding via libwebp (native). Windows builds bundle libwebpdecoder-3.dll,
 * Linux and macOS use the system library (Docker installs libwebp7).
 *
 */

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace TinyOPDS
{
    public static class WebPDecoder
    {
        private const string WindowsLibrary = "libwebpdecoder-3.dll";
        private const string LinuxLibrary = "libwebp.so.7";
        private const string MacLibrary = "libwebp.7.dylib";

        // The Android/iOS? no: only Windows is bundled, Unix uses system libraries
        [DllImport(WindowsLibrary, EntryPoint = "WebPGetInfo", CallingConvention = CallingConvention.Cdecl)]
        private static extern int WebPGetInfo_Windows(byte[] data, UIntPtr dataSize, out int width, out int height);

        [DllImport(WindowsLibrary, EntryPoint = "WebPDecodeRGBA", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr WebPDecodeRGBA_Windows(byte[] data, UIntPtr dataSize, out int width, out int height);

        [DllImport(WindowsLibrary, EntryPoint = "WebPFree", CallingConvention = CallingConvention.Cdecl)]
        private static extern void WebPFree_Windows(IntPtr pointer);

        [DllImport(LinuxLibrary, EntryPoint = "WebPGetInfo", CallingConvention = CallingConvention.Cdecl)]
        private static extern int WebPGetInfo_Linux(byte[] data, UIntPtr dataSize, out int width, out int height);

        [DllImport(LinuxLibrary, EntryPoint = "WebPDecodeRGBA", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr WebPDecodeRGBA_Linux(byte[] data, UIntPtr dataSize, out int width, out int height);

        [DllImport(LinuxLibrary, EntryPoint = "WebPFree", CallingConvention = CallingConvention.Cdecl)]
        private static extern void WebPFree_Linux(IntPtr pointer);

        [DllImport(MacLibrary, EntryPoint = "WebPGetInfo", CallingConvention = CallingConvention.Cdecl)]
        private static extern int WebPGetInfo_Mac(byte[] data, UIntPtr dataSize, out int width, out int height);

        [DllImport(MacLibrary, EntryPoint = "WebPDecodeRGBA", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr WebPDecodeRGBA_Mac(byte[] data, UIntPtr dataSize, out int width, out int height);

        [DllImport(MacLibrary, EntryPoint = "WebPFree", CallingConvention = CallingConvention.Cdecl)]
        private static extern void WebPFree_Mac(IntPtr pointer);

        /// <summary>
        /// Decode a WebP image into a detached 32-bit ARGB bitmap, or null when the
        /// native WebP library is unavailable or the data is invalid.
        /// </summary>
        public static Bitmap Decode(byte[] data)
        {
            if (data == null || data.Length < 12) return null;

            try
            {
                int width, height;
                if (!GetInfo(data, out width, out height) || width <= 0 || height <= 0)
                    return null;

                // Refuse absurdly large images from broken/malicious files
                if (width > 16384 || height > 16384 || (long)width * height > 64000000L)
                {
                    Log.WriteLine(LogLevel.Warning, "WebP image too large: {0}x{1}", width, height);
                    return null;
                }

                IntPtr pointer = DecodeRgba(data, out width, out height);
                if (pointer == IntPtr.Zero) return null;

                try
                {
                    int length = checked(width * height * 4);
                    byte[] rgba = new byte[length];
                    Marshal.Copy(pointer, rgba, 0, length);
                    return ToBitmap(rgba, width, height);
                }
                finally
                {
                    Free(pointer);
                }
            }
            catch (DllNotFoundException ex)
            {
                Log.WriteLine(LogLevel.Warning, "WebP library is not available: {0}", ex.Message);
                return null;
            }
            catch (EntryPointNotFoundException ex)
            {
                Log.WriteLine(LogLevel.Warning, "WebP library has no decoder entry point: {0}", ex.Message);
                return null;
            }
            catch (Exception ex)
            {
                Log.WriteLine(LogLevel.Error, "WebP decode error: {0}", ex.Message);
                return null;
            }
        }

        private static bool GetInfo(byte[] data, out int width, out int height)
        {
            UIntPtr size = new UIntPtr((uint)data.Length);
            if (Utils.IsWindows)
                return WebPGetInfo_Windows(data, size, out width, out height) != 0;
            if (Utils.IsMacOS)
                return WebPGetInfo_Mac(data, size, out width, out height) != 0;
            return WebPGetInfo_Linux(data, size, out width, out height) != 0;
        }

        private static IntPtr DecodeRgba(byte[] data, out int width, out int height)
        {
            UIntPtr size = new UIntPtr((uint)data.Length);
            if (Utils.IsWindows)
                return WebPDecodeRGBA_Windows(data, size, out width, out height);
            if (Utils.IsMacOS)
                return WebPDecodeRGBA_Mac(data, size, out width, out height);
            return WebPDecodeRGBA_Linux(data, size, out width, out height);
        }

        private static void Free(IntPtr pointer)
        {
            if (Utils.IsWindows)
                WebPFree_Windows(pointer);
            else if (Utils.IsMacOS)
                WebPFree_Mac(pointer);
            else
                WebPFree_Linux(pointer);
        }

        private static Bitmap ToBitmap(byte[] rgba, int width, int height)
        {
            // libwebp returns R,G,B,A; GDI+ Format32bppArgb stores B,G,R,A in little-endian memory.
            // Transparent covers are composited on white, as they would be on a page.
            var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            BitmapData bitmapData = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int rowBytes = width * 4;
                byte[] row = new byte[rowBytes];
                for (int y = 0; y < height; y++)
                {
                    int src = y * rowBytes;
                    for (int x = 0; x < width; x++, src += 4)
                    {
                        int r = rgba[src];
                        int g = rgba[src + 1];
                        int b = rgba[src + 2];
                        int a = rgba[src + 3];
                        if (a != 255)
                        {
                            r = (r * a + 255 * (255 - a)) / 255;
                            g = (g * a + 255 * (255 - a)) / 255;
                            b = (b * a + 255 * (255 - a)) / 255;
                        }
                        int dst = x * 4;
                        row[dst] = (byte)b;
                        row[dst + 1] = (byte)g;
                        row[dst + 2] = (byte)r;
                        row[dst + 3] = 255;
                    }
                    Marshal.Copy(row, 0, IntPtr.Add(bitmapData.Scan0, y * bitmapData.Stride), rowBytes);
                }
            }
            finally
            {
                bitmap.UnlockBits(bitmapData);
            }
            return bitmap;
        }
    }
}
