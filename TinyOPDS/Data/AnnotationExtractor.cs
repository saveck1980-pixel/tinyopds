/*
 * This file is part of TinyOPDS server project
 * https://github.com/sensboston/tinyopds
 *
 * Copyright (c) 2013-2025 SeNSSoFT
 * SPDX-License-Identifier: MIT
 *
 * Lazy annotation extraction for INPX-imported books.
 * The INPX index contains only bibliographic metadata, so the annotation is read
 * from the FB2/EPUB file inside the book archive on first display and cached in
 * the database afterwards. Only the beginning of an FB2 file is decompressed.
 *
 */

using System;
using System.IO;
using System.IO.Compression;
using System.Linq;

using TinyOPDS.Parsers;

namespace TinyOPDS.Data
{
    public sealed class AnnotationExtractionResult
    {
        public string Annotation = string.Empty;
        // False means the book file/archive is not available (yet): retry on a later request
        public bool Resolved;
    }

    public static class AnnotationExtractor
    {
        public const int PrefixBytes = 262144;

        public static AnnotationExtractionResult Extract(Book book)
        {
            var result = new AnnotationExtractionResult();
            if (book == null) return result;

            try
            {
                string archivePath, entryName;
                if (ArchivePath.TrySplit(book.FilePath, out archivePath, out entryName))
                {
                    archivePath = ArchiveLocator.Resolve(archivePath);
                    if (!File.Exists(archivePath))
                    {
                        result.Resolved = false;
                        return result;
                    }

                    if (book.BookType == BookType.EPUB)
                    {
                        byte[] data = ReadArchiveEntry(archivePath, entryName);
                        result.Resolved = true;
                        if (data == null || data.Length == 0) return result;
                        using (var memory = new MemoryStream(data, false))
                        {
                            Book parsed = new ePubParser().Parse(memory, entryName);
                            result.Annotation = (parsed.Annotation ?? string.Empty).Trim();
                        }
                        return result;
                    }

                    byte[] prefix = ReadArchivePrefix(archivePath, entryName, PrefixBytes);
                    result.Resolved = true;
                    if (prefix == null || prefix.Length == 0) return result;
                    using (var memory = new MemoryStream(prefix, false))
                    {
                        Book parsed = new FB2Parser().Parse(memory, entryName);
                        result.Annotation = (parsed.Annotation ?? string.Empty).Trim();
                    }
                    return result;
                }

                if (!File.Exists(book.FilePath))
                {
                    result.Resolved = false;
                    return result;
                }

                result.Resolved = true;
                if (book.BookType == BookType.EPUB)
                {
                    using (var stream = new FileStream(book.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        Book parsed = new ePubParser().Parse(stream, book.FileName);
                        result.Annotation = (parsed.Annotation ?? string.Empty).Trim();
                    }
                }
                else
                {
                    byte[] prefix;
                    using (var stream = new FileStream(book.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                        prefix = ReadUpTo(stream, PrefixBytes);
                    using (var memory = new MemoryStream(prefix, false))
                    {
                        Book parsed = new FB2Parser().Parse(memory, book.FileName);
                        result.Annotation = (parsed.Annotation ?? string.Empty).Trim();
                    }
                }
            }
            catch (Exception ex)
            {
                // Keep the book unresolved: the archive may be temporarily unavailable
                // and will be retried on a later display
                Log.WriteLine(LogLevel.Warning, "Annotation extraction failed for {0}: {1}", book.FileName, ex.Message);
                result.Resolved = false;
                result.Annotation = string.Empty;
            }
            return result;
        }

        private static byte[] ReadArchivePrefix(string archivePath, string entryName, int maxBytes)
        {
            // Try the external 7z CLI first: PPMd archives are common in INPX collections and
            // Mono's ZipArchive reads the whole central directory very slowly (and cannot
            // decompress PPMd entries anyway)
            if (SevenZipCli.IsAvailable)
            {
                byte[] data = SevenZipCli.TryExtractPrefix(archivePath, entryName, maxBytes);
                if (data != null && data.Length > 0) return data;
            }

            if (archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using (var zip = ZipFile.OpenRead(archivePath))
                    {
                        ZipArchiveEntry entry = FindZipEntry(zip, entryName);
                        if (entry == null) return null;
                        using (Stream stream = entry.Open())
                            return ReadUpTo(stream, maxBytes);
                    }
                }
                catch (InvalidDataException)
                {
                    // PPMd/LZMA/BZip2 entries are not supported by System.IO.Compression
                }
                catch (NotSupportedException)
                {
                }
            }

            using (var archive = ArchiveReader.Open(archivePath))
            {
                ArchiveEntryInfo entry = archive.FindEntry(entryName);
                if (entry == null) return null;
                using (Stream stream = archive.OpenEntry(entry))
                    return ReadUpTo(stream, maxBytes);
            }
        }

        private static byte[] ReadArchiveEntry(string archivePath, string entryName)
        {
            if (SevenZipCli.IsAvailable)
            {
                byte[] data = SevenZipCli.TryExtractEntry(archivePath, entryName);
                if (data != null && data.Length > 0) return data;
            }

            if (archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using (var zip = ZipFile.OpenRead(archivePath))
                    {
                        ZipArchiveEntry entry = FindZipEntry(zip, entryName);
                        if (entry == null) return null;
                        using (Stream stream = entry.Open())
                        using (var memory = new MemoryStream())
                        {
                            stream.CopyTo(memory);
                            return memory.ToArray();
                        }
                    }
                }
                catch (InvalidDataException)
                {
                }
                catch (NotSupportedException)
                {
                }
            }

            using (var archive = ArchiveReader.Open(archivePath))
            {
                ArchiveEntryInfo entry = archive.FindEntry(entryName);
                if (entry == null) return null;
                using (Stream stream = archive.OpenEntry(entry))
                using (var memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    return memory.ToArray();
                }
            }
        }

        private static ZipArchiveEntry FindZipEntry(ZipArchive zip, string entryName)
        {
            if (zip == null || string.IsNullOrEmpty(entryName)) return null;
            ZipArchiveEntry entry = zip.GetEntry(entryName);
            if (entry != null) return entry;
            string normalized = entryName.Replace('\\', '/');
            entry = zip.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName, entryName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(e.FullName, normalized, StringComparison.OrdinalIgnoreCase));
            if (entry != null) return entry;
            string fileName = Path.GetFileName(normalized);
            return zip.Entries.FirstOrDefault(e =>
                string.Equals(e.Name, fileName, StringComparison.OrdinalIgnoreCase));
        }

        private static byte[] ReadUpTo(Stream stream, int maxBytes)
        {
            using (var memory = new MemoryStream())
            {
                var buffer = new byte[32768];
                int total = 0;
                while (total < maxBytes)
                {
                    int read = stream.Read(buffer, 0, Math.Min(buffer.Length, maxBytes - total));
                    if (read <= 0) break;
                    memory.Write(buffer, 0, read);
                    total += read;
                }
                return memory.ToArray();
            }
        }
    }
}
