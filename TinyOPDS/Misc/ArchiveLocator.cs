/*
 * This file is part of TinyOPDS server project
 * https://github.com/sensboston/tinyopds
 *
 * Copyright (c) 2013-2025 SeNSSoFT
 * SPDX-License-Identifier: MIT
 *
 * Resolves archive paths for INPX books when archives are downloaded/copied
 * after the .inpx metadata import (archive may be missing at import time or
 * may live in a subfolder / have a .7z extension instead of .zip).
 *
 */

using System;
using System.Collections.Generic;
using System.IO;
using TinyOPDS.Data;

namespace TinyOPDS
{
    public static class ArchiveLocator
    {
        private static readonly object sync = new object();
        private static Dictionary<string, string> archiveMap;
        private static string mapRoot;
        private static DateTime lastScanUtc = DateTime.MinValue;

        public static string Resolve(string archivePath)
        {
            if (string.IsNullOrEmpty(archivePath)) return archivePath;
            if (File.Exists(archivePath)) return archivePath;

            string root = Library.LibraryPath;
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return archivePath;

            string stem = Path.GetFileNameWithoutExtension(archivePath);
            if (string.IsNullOrEmpty(stem)) return archivePath;

            Dictionary<string, string> map = GetMap(root, false);
            string found;
            if (map != null && map.TryGetValue(stem, out found) && File.Exists(found))
                return found;

            // A new archive may have appeared since the last scan: look again, but not more
            // often than every few seconds when many books from a missing archive are requested
            lock (sync)
            {
                if (DateTime.UtcNow - lastScanUtc < TimeSpan.FromSeconds(3) && mapRoot == root)
                    return archivePath;
            }
            map = GetMap(root, true);
            if (map != null && map.TryGetValue(stem, out found) && File.Exists(found))
                return found;
            return archivePath;
        }

        private static Dictionary<string, string> GetMap(string root, bool force)
        {
            lock (sync)
            {
                if (!force && archiveMap != null && mapRoot == root &&
                    DateTime.UtcNow - lastScanUtc < TimeSpan.FromSeconds(30))
                    return archiveMap;

                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                    {
                        string ext = Path.GetExtension(file);
                        if (!ext.Equals(".zip", StringComparison.OrdinalIgnoreCase) &&
                            !ext.Equals(".7z", StringComparison.OrdinalIgnoreCase)) continue;
                        string stem = Path.GetFileNameWithoutExtension(file);
                        if (!map.ContainsKey(stem)) map[stem] = file;
                    }
                }
                catch (Exception ex)
                {
                    Log.WriteLine(LogLevel.Warning, "ArchiveLocator scan failed: {0}", ex.Message);
                    if (archiveMap != null && mapRoot == root) return archiveMap;
                }
                archiveMap = map;
                mapRoot = root;
                lastScanUtc = DateTime.UtcNow;
                return archiveMap;
            }
        }
    }
}
