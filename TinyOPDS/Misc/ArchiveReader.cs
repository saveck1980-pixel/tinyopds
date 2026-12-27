/*
 * This file is part of TinyOPDS server project
 * https://github.com/sensboston/tinyopds
 *
 * Copyright (c) 2013-2025 SeNSSoFT
 * SPDX-License-Identifier: MIT
 *
 * Reader for books stored in ZIP and 7z archives.
 * ZIP uses System.IO.Compression when possible and falls back to SharpCompress for
 * compression methods it does not support (PPMd, BZip2, LZMA, Deflate64).
 * 7z (including PPMd) uses SharpCompress.
 *
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;

namespace TinyOPDS
{
    /// <summary>
    /// One file in a ZIP/7z archive
    /// </summary>
    public sealed class ArchiveEntryInfo
    {
        public string Key { get; private set; }
        public string Name { get; private set; }
        public long Size { get; private set; }
        public bool IsDirectory { get; private set; }
        public int Index { get; private set; }
        internal object NativeEntry { get; private set; }

        internal ArchiveEntryInfo(string key, long size, bool isDirectory, int index, object nativeEntry)
        {
            Key = key ?? string.Empty;
            int slash = Math.Max(Key.LastIndexOf('/'), Key.LastIndexOf('\\'));
            Name = slash >= 0 ? Key.Substring(slash + 1) : Key;
            Size = size;
            IsDirectory = isDirectory;
            Index = index;
            NativeEntry = nativeEntry;
        }
    }

    /// <summary>
    /// Helper for the "archive@entry" paths used in Book.FileName
    /// </summary>
    public static class ArchivePath
    {
        public static bool TrySplit(string path, out string archivePath, out string entryName)
        {
            archivePath = null;
            entryName = null;
            if (string.IsNullOrEmpty(path)) return false;

            string lower = path.ToLowerInvariant();
            int zipAt = lower.LastIndexOf(".zip@", StringComparison.Ordinal);
            int sevenZipAt = lower.LastIndexOf(".7z@", StringComparison.Ordinal);

            if (zipAt >= 0 && zipAt >= sevenZipAt)
            {
                archivePath = path.Substring(0, zipAt + 4);
                entryName = path.Substring(zipAt + 5);
            }
            else if (sevenZipAt >= 0)
            {
                archivePath = path.Substring(0, sevenZipAt + 3);
                entryName = path.Substring(sevenZipAt + 4);
            }
            else
            {
                return false;
            }

            return entryName.Length > 0;
        }
    }

    /// <summary>
    /// Sequential/random access to entries of a ZIP or 7z archive
    /// </summary>
    public sealed class ArchiveReader : IDisposable
    {
        private readonly string fileName;
        private readonly bool isSevenZip;
        private ZipArchive zipArchive;
        private IDisposable fallbackArchive;
        private List<object> fallbackEntries;
        private readonly List<ArchiveEntryInfo> entries = new List<ArchiveEntryInfo>();

        public IList<ArchiveEntryInfo> Entries { get { return entries; } }
        public bool IsSevenZip { get { return isSevenZip; } }

        private ArchiveReader(string fileName)
        {
            this.fileName = fileName;
            isSevenZip = IsSevenZipFile(fileName);
            if (isSevenZip)
                OpenSevenZip();
            else
                OpenZip();
        }

        public static ArchiveReader Open(string fileName)
        {
            return new ArchiveReader(fileName);
        }

        private static bool IsSevenZipFile(string path)
        {
            string ext = Path.GetExtension(path);
            if (string.Equals(ext, ".7z", StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.Equals(ext, ".zip", StringComparison.OrdinalIgnoreCase)) return false;
            // A .zip extension with 7z content is not expected, but keep detection cheap
            return false;
        }

        private void OpenZip()
        {
            zipArchive = ZipFile.OpenRead(fileName);
            int index = 0;
            foreach (ZipArchiveEntry entry in zipArchive.Entries)
            {
                entries.Add(new ArchiveEntryInfo(entry.FullName, entry.Length,
                    string.IsNullOrEmpty(entry.Name), index++, entry));
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void OpenSevenZip()
        {
            var archive = SharpCompress.Archives.SevenZip.SevenZipArchive.Open(fileName);
            fallbackArchive = archive;
            int index = 0;
            foreach (var entry in archive.Entries)
            {
                entries.Add(new ArchiveEntryInfo(entry.Key, entry.Size, entry.IsDirectory, index++, entry));
            }
        }

        /// <summary>
        /// Find an entry by its full key/name (exact match first, then path-insensitive)
        /// </summary>
        public ArchiveEntryInfo FindEntry(string entryName)
        {
            if (string.IsNullOrEmpty(entryName)) return null;

            var entry = entries.FirstOrDefault(e => !e.IsDirectory && string.Equals(e.Key, entryName, StringComparison.Ordinal))
                     ?? entries.FirstOrDefault(e => !e.IsDirectory && string.Equals(e.Key, entryName, StringComparison.OrdinalIgnoreCase))
                     ?? entries.FirstOrDefault(e => !e.IsDirectory && string.Equals(e.Name, entryName, StringComparison.OrdinalIgnoreCase))
                     ?? entries.FirstOrDefault(e => !e.IsDirectory && e.Key.EndsWith("/" + entryName, StringComparison.OrdinalIgnoreCase))
                     ?? entries.FirstOrDefault(e => !e.IsDirectory && e.Key.EndsWith("\\" + entryName, StringComparison.OrdinalIgnoreCase));
            return entry;
        }

        /// <summary>
        /// Open a stream with the contents of the entry
        /// </summary>
        public Stream OpenEntry(ArchiveEntryInfo entry)
        {
            if (entry == null) throw new ArgumentNullException("entry");
            if (entry.IsDirectory) return Stream.Null;

            if (isSevenZip)
            {
                if (SevenZipCli.IsAvailable)
                {
                    try
                    {
                        byte[] data = SevenZipCli.TryExtractEntry(fileName, entry.Key, entry.Size);
                        if (data != null) return new MemoryStream(data, false);
                    }
                    catch (Exception ex)
                    {
                        Log.WriteLine(LogLevel.Warning, "7-Zip CLI extract failed for {0}@{1}: {2}; using SharpCompress", fileName, entry.Key, ex.Message);
                    }
                }
                return OpenSevenZipEntry(entry);
            }

            if (SevenZipCli.IsAvailable && fallbackArchive == null)
            {
                // Plain ZIP is much faster in System.IO.Compression; only PPMd/BZip2/LZMA
                // entries go to the external 7z CLI (or SharpCompress fallback).
                try
                {
                    return ((ZipArchiveEntry)entry.NativeEntry).Open();
                }
                catch (InvalidDataException)
                {
                    return OpenViaSevenZipCliOrFallback(entry);
                }
                catch (NotSupportedException)
                {
                    return OpenViaSevenZipCliOrFallback(entry);
                }
            }

            if (fallbackArchive != null)
                return OpenZipFallback(entry);

            var zipEntry = (ZipArchiveEntry)entry.NativeEntry;
            try
            {
                return zipEntry.Open();
            }
            catch (InvalidDataException)
            {
                return OpenZipFallback(entry);
            }
            catch (NotSupportedException)
            {
                return OpenZipFallback(entry);
            }
        }

        private Stream OpenViaSevenZipCliOrFallback(ArchiveEntryInfo entry)
        {
            if (SevenZipCli.IsAvailable)
            {
                try
                {
                    byte[] data = SevenZipCli.TryExtractEntry(fileName, entry.Key, entry.Size);
                    if (data != null) return new MemoryStream(data, false);
                }
                catch (Exception ex)
                {
                    Log.WriteLine(LogLevel.Warning, "7-Zip CLI extract failed for {0}@{1}: {2}; using SharpCompress", fileName, entry.Key, ex.Message);
                }
            }
            return OpenZipFallback(entry);
        }

        // Kept in separate non-inlined methods so SharpCompress is loaded only when needed
        [MethodImpl(MethodImplOptions.NoInlining)]
        private Stream OpenSevenZipEntry(ArchiveEntryInfo entry)
        {
            var sevenZipEntry = (SharpCompress.Archives.SevenZip.SevenZipArchiveEntry)entry.NativeEntry;
            return sevenZipEntry.OpenEntryStream();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private Stream OpenZipFallback(ArchiveEntryInfo entry)
        {
            if (fallbackArchive == null)
            {
                var archive = SharpCompress.Archives.Zip.ZipArchive.Open(fileName);
                fallbackArchive = archive;
                fallbackEntries = archive.Entries.Cast<object>().ToList();
            }

            // Both libraries enumerate the central directory in the same order,
            // so match by index (immune to file name encoding differences), then verify
            SharpCompress.Archives.Zip.ZipArchiveEntry fallbackEntry = null;
            if (entry.Index >= 0 && entry.Index < fallbackEntries.Count)
            {
                var candidate = (SharpCompress.Archives.Zip.ZipArchiveEntry)fallbackEntries[entry.Index];
                if (candidate.Size == entry.Size) fallbackEntry = candidate;
            }
            if (fallbackEntry == null)
            {
                fallbackEntry = fallbackEntries.Cast<SharpCompress.Archives.Zip.ZipArchiveEntry>()
                    .FirstOrDefault(e => e.Key == entry.Key && e.Size == entry.Size);
            }
            if (fallbackEntry == null)
            {
                fallbackEntry = fallbackEntries.Cast<SharpCompress.Archives.Zip.ZipArchiveEntry>()
                    .FirstOrDefault(e => string.Equals(e.Key, entry.Key, StringComparison.OrdinalIgnoreCase));
            }
            if (fallbackEntry == null)
                throw new InvalidDataException("Entry not found by fallback ZIP reader: " + entry.Key);

            return fallbackEntry.OpenEntryStream();
        }

        public void Dispose()
        {
            if (zipArchive != null)
            {
                zipArchive.Dispose();
                zipArchive = null;
            }
            if (fallbackArchive != null)
            {
                fallbackArchive.Dispose();
                fallbackArchive = null;
                fallbackEntries = null;
            }
        }
    }
}
