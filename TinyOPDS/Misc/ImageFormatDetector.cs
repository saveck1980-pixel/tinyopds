/*
 * This file is part of TinyOPDS server project
 * https://github.com/sensboston/tinyopds
 *
 * Copyright (c) 2013-2025 SeNSSoFT
 * SPDX-License-Identifier: MIT
 *
 * Detects image formats by their signature (FB2 files often carry a wrong
 * content-type attribute, e.g. WebP labelled as image/jpeg) and decodes them.
 *
 */

using System;
using System.Drawing;
using System.IO;

namespace TinyOPDS
{
    public enum DetectedImageFormat
    {
        Unknown,
        Jpeg,
        Png,
        Gif,
        Bmp,
        Tiff,
        Webp
    }

    public static class ImageFormatDetector
    {
        public static DetectedImageFormat Detect(byte[] data)
        {
            if (data == null || data.Length < 4) return DetectedImageFormat.Unknown;

            if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
                return DetectedImageFormat.Jpeg;

            if (data.Length >= 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47 &&
                data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A)
                return DetectedImageFormat.Png;

            if (data.Length >= 6 && data[0] == 'G' && data[1] == 'I' && data[2] == 'F' &&
                data[3] == '8' && (data[4] == '7' || data[4] == '9') && data[5] == 'a')
                return DetectedImageFormat.Gif;

            if (data.Length >= 2 && data[0] == 'B' && data[1] == 'M')
                return DetectedImageFormat.Bmp;

            if (data.Length >= 4 &&
                ((data[0] == 'I' && data[1] == 'I' && data[2] == 0x2A && data[3] == 0x00) ||
                 (data[0] == 'M' && data[1] == 'M' && data[2] == 0x00 && data[3] == 0x2A)))
                return DetectedImageFormat.Tiff;

            if (data.Length >= 12 && data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F' &&
                data[8] == 'W' && data[9] == 'E' && data[10] == 'B' && data[11] == 'P')
                return DetectedImageFormat.Webp;

            return DetectedImageFormat.Unknown;
        }

        public static string GetMimeType(DetectedImageFormat format)
        {
            switch (format)
            {
                case DetectedImageFormat.Jpeg: return "image/jpeg";
                case DetectedImageFormat.Png: return "image/png";
                case DetectedImageFormat.Gif: return "image/gif";
                case DetectedImageFormat.Bmp: return "image/bmp";
                case DetectedImageFormat.Tiff: return "image/tiff";
                case DetectedImageFormat.Webp: return "image/webp";
                default: return "image/jpeg";
            }
        }

        public static string GetExtension(DetectedImageFormat format)
        {
            switch (format)
            {
                case DetectedImageFormat.Jpeg: return "jpg";
                case DetectedImageFormat.Png: return "png";
                case DetectedImageFormat.Gif: return "gif";
                case DetectedImageFormat.Bmp: return "bmp";
                case DetectedImageFormat.Tiff: return "tif";
                case DetectedImageFormat.Webp: return "webp";
                default: return "jpg";
            }
        }

        public static string GetMimeType(byte[] data)
        {
            return GetMimeType(Detect(data));
        }

        public static string GetExtension(byte[] data)
        {
            return GetExtension(Detect(data));
        }

        /// <summary>
        /// Decode an image from bytes. WebP goes through libwebp (GDI+ cannot read it),
        /// other formats are decoded by GDI+ and copied to a detached bitmap.
        /// Returns null on unsupported/corrupt data.
        /// </summary>
        public static Image Decode(byte[] data, string fileName = null)
        {
            if (data == null || data.Length == 0) return null;

            try
            {
                if (Detect(data) == DetectedImageFormat.Webp)
                {
                    Bitmap webp = WebPDecoder.Decode(data);
                    if (webp == null)
                        Log.WriteLine(LogLevel.Warning, "Could not decode WebP image in {0}", fileName ?? "book");
                    return webp;
                }

                using (var stream = new MemoryStream(data))
                using (var image = Image.FromStream(stream))
                {
                    return new Bitmap(image);
                }
            }
            catch (Exception ex)
            {
                Log.WriteLine(LogLevel.Warning, "Could not decode image in {0}: {1}", fileName ?? "book", ex.Message);
                return null;
            }
        }
    }
}
