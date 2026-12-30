/*
 * This file is part of TinyOPDS server project
 * https://github.com/sensboston/tinyopds
 *
 * Copyright (c) 2013-2025 SeNSSoFT
 * SPDX-License-Identifier: MIT
 *
 * Fast metadata-only INPX collection importer.
 *
 * Only the .inp index files are read, the book archives are never opened.
 * Supports legacy 14/15-field INPX files and the newer 18-field format with
 * numbered structure.info (as used by Flibusta.FB2 builds).
 * Already imported unchanged .inp files are skipped on the next scan.
 *
 */

using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TinyOPDS.Data
{
    public class InpxImportResult
    {
        public int ImportedBooks;
        public int SkippedDeleted;
        public int SkippedMalformed;
        public int SkippedUnsupportedExt;
        public int MissingArchiveRecords;
        public int ProcessedInpFiles;
        public int SkippedInpFiles;
        public int RemovedBooks;
        public int MissingArchives;
        public int RemovedOrphanAuthors;
        public int RemovedOrphanSequences;
        public int RemovedOrphanTranslators;
        public long ParsedLines;
        public TimeSpan Elapsed;
    }

    public static class InpxImporter
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly DateTime InitialImportAddedDate = new DateTime(2000, 1, 1);

        private const string DefaultFieldMap = "authors:0,genres:1,title:2,series:3,seriesNo:4,fileName:5,size:6,libId:7,deleted:8,ext:9,date:10,lang:11,libRate:12,keywords:13";

        private class FieldMap
        {
            public int Authors = -1, Genres = -1, Title = -1, Series = -1, SeriesNo = -1;
            public int FileName = -1, Size = -1, LibId = -1, Deleted = -1, Ext = -1;
            public int Date = -1, Lang = -1, LibRate = -1, Keywords = -1;
            public int Pages = -1, Images = -1, Year = -1, Publisher = -1, Isbn = -1;
            public int Folder = -1;

            public static FieldMap Legacy()
            {
                var m = new FieldMap();
                m.Authors = 0; m.Genres = 1; m.Title = 2; m.Series = 3; m.SeriesNo = 4;
                m.FileName = 5; m.Size = 6; m.LibId = 7; m.Deleted = 8; m.Ext = 9;
                m.Date = 10; m.Lang = 11; m.LibRate = 12; m.Keywords = 13;
                return m;
            }

            public string Get(string[] parts, int index)
            {
                if (index < 0 || index >= parts.Length) return string.Empty;
                return parts[index];
            }
        }

        public static InpxImportResult Import(string inpxPath, string libraryPath, string databasePath, Action<string> progress = null)
        {
            var sw = Stopwatch.StartNew();
            var result = new InpxImportResult();

            if (string.IsNullOrEmpty(inpxPath) || !File.Exists(inpxPath))
                throw new FileNotFoundException("INPX file not found", inpxPath ?? "");
            if (string.IsNullOrEmpty(libraryPath) || !Directory.Exists(libraryPath))
                throw new DirectoryNotFoundException("Library folder not found: " + libraryPath);

            libraryPath = Path.GetFullPath(libraryPath);
            progress?.Invoke("INPX: scanning library folders for archives...");
            var archives = BuildArchiveMap(libraryPath);
            progress?.Invoke(string.Format("INPX: found {0} archive(s) in library folder", archives.Count));

            using (var zip = ZipFile.OpenRead(inpxPath))
            using (var conn = SqliteConnectionFactory.CreateConnection("Data Source=" + databasePath + ";Version=3;"))
            {
                progress?.Invoke("INPX: inpx opened, opening database...");
                conn.Open();
                progress?.Invoke("INPX: database connection open");
                foreach (string pragmaSql in new[] { "PRAGMA busy_timeout=120000", "PRAGMA temp_store=MEMORY", "PRAGMA cache_size=-64000", "PRAGMA synchronous=NORMAL" })
                {
                    using (var pragma = conn.CreateCommand())
                    {
                        pragma.CommandText = pragmaSql;
                        pragma.ExecuteNonQuery();
                    }
                }
                progress?.Invoke("INPX: database connection ready");

                // Field mapping from structure.info (if present)
                FieldMap fieldMap = FieldMap.Legacy();
                var structureEntry = zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, "structure.info", StringComparison.OrdinalIgnoreCase));
                if (structureEntry != null)
                {
                    try
                    {
                        string structureText = DecodeText(ReadEntryBytes(structureEntry), "structure.info");
                        var parsed = ParseStructureInfo(structureText);
                        if (parsed.Title >= 0 && parsed.FileName >= 0)
                            fieldMap = parsed;
                        progress?.Invoke("INPX: structure.info parsed (" + structureText.Trim().Replace("\r", "").Replace("\n", " | ").Substring(0, Math.Min(120, structureText.Trim().Replace("\r", "").Replace("\n", " | ").Length)) + ")");
                    }
                    catch (Exception ex)
                    {
                        Log.WriteLine(LogLevel.Warning, "INPX: structure.info parse error: {0}", ex.Message);
                    }
                }

                var inpEntries = zip.Entries
                    .Where(e => !string.IsNullOrEmpty(e.Name) && e.Name.EndsWith(".inp", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var existingFingerprints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT Path, Fingerprint FROM InpxFiles";
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            if (!reader.IsDBNull(0))
                                existingFingerprints[reader.GetString(0)] = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                        }
                    }
                }

                var currentInpPaths = new HashSet<string>(inpEntries.Select(e => e.FullName), StringComparer.OrdinalIgnoreCase);
                var changed = new List<ZipArchiveEntry>();
                long changedBytes = 0;
                foreach (var entry in inpEntries)
                {
                    string fp = Fingerprint(entry);
                    string old;
                    if (!existingFingerprints.TryGetValue(entry.FullName, out old) || !string.Equals(old, fp, StringComparison.Ordinal))
                    {
                        changed.Add(entry);
                        changedBytes += entry.Length;
                    }
                    else
                    {
                        result.SkippedInpFiles++;
                    }
                }

                var removedInps = existingFingerprints.Keys.Where(p => !currentInpPaths.Contains(p)).ToList();
                bool firstImport = existingFingerprints.Count == 0 && !FileHasBooks(conn);
                bool bulkMode = changed.Count > 0 && (firstImport || changedBytes >= 2 * 1024 * 1024);

                progress?.Invoke(string.Format("INPX: {0} .inp file(s), changed {1}, unchanged {2}, removed {3}, bulk={4}, bytes={5}",
                    inpEntries.Count, changed.Count, result.SkippedInpFiles, removedInps.Count, bulkMode, changedBytes));

                if (changed.Count == 0 && removedInps.Count == 0)
                {
                    CleanupOrphansWithTriggers(conn, result, progress);
                    result.Elapsed = sw.Elapsed;
                    progress?.Invoke("INPX: catalog is up to date, nothing to import");
                    return result;
                }

                List<KeyValuePair<string, string>> savedIndexes = null;
                List<KeyValuePair<string, string>> savedTriggers = null;
                bool bulkSetupDone = false;
                bool bulkIndexesRestored = false;
                bool bulkTriggersRestored = false;
                var affectedInpPaths = removedInps.Concat(changed.Select(e => e.FullName))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var changedInpPaths = changed.Select(e => e.FullName)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                DateTime addedDateForNewBooks = firstImport ? InitialImportAddedDate : DateTime.Now;

                try
                {
                    // Keep annotations and AddedDate of books from changed .inp files across the reimport
                    SnapshotBookMetadata(conn, changedInpPaths);

                    if (bulkMode)
                    {
                        // Drop triggers first so deleting old rows doesn't run FTS triggers per row;
                        // indexes stay in place during the bulk delete to make child deletes fast
                        savedTriggers = SaveAndDrop(conn, "trigger",
                            "Books", "Authors", "Sequences");
                        bulkSetupDone = true;
                    }

                    DeleteBooksForInpFiles(conn, affectedInpPaths, removedInps, result);
                    progress?.Invoke(string.Format("INPX: removed {0} old book(s)", result.RemovedBooks));

                    if (bulkMode)
                    {
                        savedIndexes = SaveAndDrop(conn, "index",
                            "Books", "BookAuthors", "BookGenres", "BookSequences", "Authors", "Sequences", "Genres");
                        progress?.Invoke(string.Format("INPX: bulk mode - dropped {0} indexes and {1} triggers", savedIndexes.Count, savedTriggers.Count));
                    }

                // Load existing caches
                    var validGenres = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = "SELECT Tag FROM Genres";
                        using (var r = cmd.ExecuteReader())
                            while (r.Read()) if (!r.IsDBNull(0)) validGenres.Add(r.GetString(0));
                    }

                    var authorCache = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = "SELECT ID, Name FROM Authors";
                        using (var r = cmd.ExecuteReader())
                            while (r.Read()) if (!r.IsDBNull(1)) authorCache[r.GetString(1)] = Convert.ToInt64(r.GetValue(0));
                    }

                    var seriesCache = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = "SELECT ID, SearchName FROM Sequences WHERE SearchName IS NOT NULL";
                        using (var r = cmd.ExecuteReader())
                            while (r.Read()) if (!r.IsDBNull(1)) { var k = r.GetString(1); if (!seriesCache.ContainsKey(k)) seriesCache[k] = Convert.ToInt64(r.GetValue(0)); }
                    }

                    foreach (var inpEntry in changed)
                    {
                        result.ProcessedInpFiles++;
                        progress?.Invoke(string.Format("INPX: importing {0} ({1} bytes)", inpEntry.FullName, inpEntry.Length));
                        ImportInpEntry(conn, inpEntry, fieldMap, archives, libraryPath, validGenres, authorCache, seriesCache, addedDateForNewBooks, result);
                        // Save fingerprint together with its last chunk (outside book transaction; one small write)
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.CommandText = "INSERT OR REPLACE INTO InpxFiles(Path, Fingerprint, UpdatedAt) VALUES(@Path, @Fingerprint, @UpdatedAt)";
                            var p1 = cmd.CreateParameter(); p1.ParameterName = "@Path"; p1.Value = inpEntry.FullName; cmd.Parameters.Add(p1);
                            var p2 = cmd.CreateParameter(); p2.ParameterName = "@Fingerprint"; p2.Value = Fingerprint(inpEntry); cmd.Parameters.Add(p2);
                            var p3 = cmd.CreateParameter(); p3.ParameterName = "@UpdatedAt"; p3.Value = DateTime.Now.Ticks; cmd.Parameters.Add(p3);
                            cmd.ExecuteNonQuery();
                        }
                        progress?.Invoke(string.Format("INPX: {0} done, imported {1} books total", inpEntry.FullName, result.ImportedBooks));
                    }
                    if (bulkMode)
                    {
                        // Restore indexes while triggers are still dropped: orphan cleanup and FTS
                        // rebuild can then work without per-row trigger overhead.
                        RestoreBulkObjects(conn, savedIndexes, null);
                        bulkIndexesRestored = true;
                        RestoreBookMetadata(conn, changedInpPaths);
                        RemoveOrphanMetadata(conn, result);
                        RebuildFts(conn);
                        RestoreBulkObjects(conn, null, savedTriggers);
                        bulkTriggersRestored = true;
                        progress?.Invoke(string.Format(
                            "INPX: indexes/triggers restored, FTS rebuilt, orphans removed ({0} authors, {1} series, {2} translators), running ANALYZE...",
                            result.RemovedOrphanAuthors, result.RemovedOrphanSequences, result.RemovedOrphanTranslators));
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.CommandText = "ANALYZE";
                            cmd.ExecuteNonQuery();
                        }
                    }
                    else
                    {
                        RestoreBookMetadata(conn, changedInpPaths);
                        CleanupOrphansWithTriggers(conn, result, progress);
                    }
                }
                catch
                {
                    if (bulkSetupDone)
                    {
                        if (!bulkIndexesRestored)
                        {
                            try { RestoreBulkObjects(conn, savedIndexes, null); } catch { }
                        }
                        if (!bulkTriggersRestored)
                        {
                            try { RestoreBulkObjects(conn, null, savedTriggers); } catch { }
                        }
                    }
                    throw;
                }
            }

            result.Elapsed = sw.Elapsed;
            return result;
        }

        private static bool FileHasBooks(IDbConnection conn)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT COUNT(*) FROM Books";
                object v = cmd.ExecuteScalar();
                return Convert.ToInt64(v ?? 0) > 0;
            }
        }

        private static string Fingerprint(ZipArchiveEntry entry)
        {
            // Version prefix: bumped when the importer's interpretation of .inp data changes,
            // so an existing database is re-imported once after an upgrade
            return string.Format(CultureInfo.InvariantCulture, "utf8-v4:{0}:{1}:{2}",
                entry.Length, entry.CompressedLength, entry.LastWriteTime.UtcTicks);
        }

        private static byte[] ReadEntryBytes(ZipArchiveEntry entry)
        {
            using (var stream = entry.Open())
            using (var ms = new MemoryStream())
            {
                stream.CopyTo(ms);
                return ms.ToArray();
            }
        }

        private static string DecodeText(byte[] data, string what)
        {
            if (data == null || data.Length == 0) return string.Empty;
            int offset = 0;
            if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF) offset = 3;

            // Legacy INPX dumps are often CP1251, newer Flibusta.FB2 dumps are UTF-8.
            // Decode all bytes: validating only a fixed-size prefix could cut a multibyte
            // UTF-8 character at the boundary and wrongly fall back to CP1251 for the whole file.
            try
            {
                return StrictUtf8.GetString(data, offset, data.Length - offset);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.GetEncoding(1251).GetString(data, offset, data.Length - offset);
            }
        }

        private static FieldMap ParseStructureInfo(string text)
        {
            var map = new FieldMap();
            bool any = false;
            if (string.IsNullOrEmpty(text)) return map;
            if (text[0] == '\uFEFF') text = text.Substring(1);

            foreach (string rawLine in text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None))
            {
                string line = rawLine;
                int comment = line.IndexOf("//", StringComparison.Ordinal);
                if (comment >= 0) line = line.Substring(0, comment);
                line = line.Trim();
                if (line.Length == 0) continue;

                // Numbered multi-line format: "0  AUTHOR;" (Flibusta v2)
                Match numbered = Regex.Match(line, @"^(\d+)\s+([A-Za-z0-9_]+)\s*;?\s*$");
                if (numbered.Success)
                {
                    int idx;
                    if (int.TryParse(numbered.Groups[1].Value, out idx))
                    {
                        AssignField(map, numbered.Groups[2].Value, idx);
                        any = true;
                    }
                    continue;
                }

                // Single-line format: "AUTHOR;GENRE;TITLE;..." (other INPX producers)
                if (line.Contains(";"))
                {
                    string[] fields = line.Split(';');
                    for (int i = 0; i < fields.Length; i++)
                    {
                        string name = fields[i].Trim();
                        if (name.Length == 0) continue;
                        if (AssignField(map, name, i)) any = true;
                    }
                }
            }

            if (!any) return FieldMap.Legacy();
            return map;
        }

        private static bool AssignField(FieldMap map, string name, int index)
        {
            switch (name.Trim().ToUpperInvariant())
            {
                case "AUTHOR": map.Authors = index; return true;
                case "GENRE": map.Genres = index; return true;
                case "TITLE": map.Title = index; return true;
                case "SERIES": map.Series = index; return true;
                case "SERNO": map.SeriesNo = index; return true;
                case "FILE": map.FileName = index; return true;
                case "SIZE": map.Size = index; return true;
                case "LIBID": map.LibId = index; return true;
                case "DEL": map.Deleted = index; return true;
                case "EXT": map.Ext = index; return true;
                case "DATE": map.Date = index; return true;
                case "LANG": map.Lang = index; return true;
                case "LIBRATE":
                case "STARS":
                case "RATE": map.LibRate = index; return true;
                case "KEYWORD":
                case "KEYWORDS": map.Keywords = index; return true;
                case "PAGES": map.Pages = index; return true;
                case "IMAGES": map.Images = index; return true;
                case "YEAR": map.Year = index; return true;
                case "PUBLISHER": map.Publisher = index; return true;
                case "ISBN": map.Isbn = index; return true;
                case "FOLDER": map.Folder = index; return true;
            }
            return false;
        }

        private static Dictionary<string, string> BuildArchiveMap(string libraryPath)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.EnumerateFiles(libraryPath, "*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(file);
                if (!ext.Equals(".zip", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".7z", StringComparison.OrdinalIgnoreCase)) continue;
                string stem = Path.GetFileNameWithoutExtension(file);
                if (!map.ContainsKey(stem))
                    map[stem] = MakeRelativePath(libraryPath, file);
            }
            return map;
        }

        private static string MakeRelativePath(string root, string fullPath)
        {
            string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fileFull = Path.GetFullPath(fullPath);
            if (fileFull.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                fileFull = fileFull.Substring(rootFull.Length + 1);
            // Store archive@entry names with '/' independent of the current OS
            return fileFull.Replace('\\', '/');
        }

        private static void SnapshotBookMetadata(IDbConnection conn, List<string> changedInpPaths)
        {
            if (changedInpPaths == null || changedInpPaths.Count == 0) return;
            string inList = string.Join(",", changedInpPaths.Select(SqlStr));
            using (var tx = conn.BeginTransaction())
            {
                ExecSql(conn, tx,
                    "CREATE TEMP TABLE IF NOT EXISTS ReimportBooksCache (" +
                    "FileName TEXT PRIMARY KEY, Annotation TEXT, AnnotationResolved INTEGER NOT NULL, AddedDate INTEGER NOT NULL)");
                ExecSql(conn, tx, "DELETE FROM ReimportBooksCache");
                ExecSql(conn, tx,
                    "INSERT OR REPLACE INTO ReimportBooksCache(FileName, Annotation, AnnotationResolved, AddedDate) " +
                    "SELECT FileName, Annotation, COALESCE(AnnotationResolved, 1), AddedDate FROM Books " +
                    "WHERE InpFile IN (" + inList + ")");
                ExecSql(conn, tx,
                    "CREATE TEMP TABLE IF NOT EXISTS ReimportDownloadsCache (" +
                    "BookID TEXT NOT NULL, DownloadDate INTEGER NOT NULL, DownloadType TEXT NOT NULL, Format TEXT, ClientInfo TEXT)");
                ExecSql(conn, tx, "DELETE FROM ReimportDownloadsCache");
                ExecSql(conn, tx,
                    "INSERT INTO ReimportDownloadsCache(BookID, DownloadDate, DownloadType, Format, ClientInfo) " +
                    "SELECT d.BookID, d.DownloadDate, d.DownloadType, d.Format, d.ClientInfo FROM Downloads d " +
                    "INNER JOIN Books b ON b.ID = d.BookID WHERE b.InpFile IN (" + inList + ")");
                tx.Commit();
            }
        }

        private static void RestoreBookMetadata(IDbConnection conn, List<string> changedInpPaths)
        {
            if (changedInpPaths == null || changedInpPaths.Count == 0) return;
            string inList = string.Join(",", changedInpPaths.Select(SqlStr));
            using (var tx = conn.BeginTransaction())
            {
                ExecSql(conn, tx,
                    "UPDATE Books SET " +
                    "Annotation = (SELECT c.Annotation FROM ReimportBooksCache c WHERE c.FileName = Books.FileName), " +
                    "AnnotationResolved = (SELECT c.AnnotationResolved FROM ReimportBooksCache c WHERE c.FileName = Books.FileName), " +
                    "AddedDate = (SELECT c.AddedDate FROM ReimportBooksCache c WHERE c.FileName = Books.FileName) " +
                    "WHERE InpFile IN (" + inList + ") AND FileName IN (SELECT FileName FROM ReimportBooksCache)");
                ExecSql(conn, tx,
                    "INSERT INTO Downloads(BookID, DownloadDate, DownloadType, Format, ClientInfo) " +
                    "SELECT c.BookID, c.DownloadDate, c.DownloadType, c.Format, c.ClientInfo FROM ReimportDownloadsCache c " +
                    "WHERE EXISTS (SELECT 1 FROM Books b WHERE b.ID = c.BookID)");
                ExecSql(conn, tx, "DROP TABLE IF EXISTS temp.ReimportBooksCache");
                ExecSql(conn, tx, "DROP TABLE IF EXISTS temp.ReimportDownloadsCache");
                tx.Commit();
            }
        }

        private static bool HasOrphans(IDbConnection conn)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText =
                    "SELECT (" +
                    "SELECT COUNT(*) FROM Authors a WHERE NOT EXISTS (SELECT 1 FROM BookAuthors ba WHERE ba.AuthorID = a.ID)" +
                    ") + (" +
                    "SELECT COUNT(*) FROM Sequences s WHERE NOT EXISTS (SELECT 1 FROM BookSequences bs WHERE bs.SequenceID = s.ID)" +
                    ") + (" +
                    "SELECT COUNT(*) FROM Translators t WHERE NOT EXISTS (SELECT 1 FROM BookTranslators bt WHERE bt.TranslatorID = t.ID)" +
                    ")";
                return Convert.ToInt64(cmd.ExecuteScalar() ?? 0) > 0;
            }
        }

        private static void RemoveOrphanMetadata(IDbConnection conn, InpxImportResult result)
        {
            using (var tx = conn.BeginTransaction())
            {
                result.RemovedOrphanAuthors += ExecSql(conn, tx,
                    "DELETE FROM Authors WHERE NOT EXISTS (SELECT 1 FROM BookAuthors ba WHERE ba.AuthorID = Authors.ID)");
                result.RemovedOrphanSequences += ExecSql(conn, tx,
                    "DELETE FROM Sequences WHERE NOT EXISTS (SELECT 1 FROM BookSequences bs WHERE bs.SequenceID = Sequences.ID)");
                result.RemovedOrphanTranslators += ExecSql(conn, tx,
                    "DELETE FROM Translators WHERE NOT EXISTS (SELECT 1 FROM BookTranslators bt WHERE bt.TranslatorID = Translators.ID)");
                tx.Commit();
            }
        }

        private static void CleanupOrphansWithTriggers(IDbConnection conn, InpxImportResult result, Action<string> progress)
        {
            if (!HasOrphans(conn)) return;
            var savedTriggers = SaveAndDrop(conn, "trigger", "Authors", "Sequences");
            try
            {
                RemoveOrphanMetadata(conn, result);
                RebuildFts(conn);
                progress?.Invoke(string.Format(
                    "INPX: removed orphans ({0} authors, {1} series, {2} translators) and rebuilt FTS",
                    result.RemovedOrphanAuthors, result.RemovedOrphanSequences, result.RemovedOrphanTranslators));
            }
            finally
            {
                RestoreBulkObjects(conn, null, savedTriggers);
            }
        }

        private static void DeleteBooksForInpFiles(IDbConnection conn, List<string> affectedPaths,
            List<string> removedInps, InpxImportResult result)
        {
            if (affectedPaths == null || affectedPaths.Count == 0) return;
            using (var tx = conn.BeginTransaction())
            {
                string inList = string.Join(",", affectedPaths.Select(SqlStr));
                string where = "InpFile IN (" + inList + ")";
                ExecSql(conn, tx, "DELETE FROM BookAuthors WHERE BookID IN (SELECT ID FROM Books WHERE " + where + ")");
                ExecSql(conn, tx, "DELETE FROM BookGenres WHERE BookID IN (SELECT ID FROM Books WHERE " + where + ")");
                ExecSql(conn, tx, "DELETE FROM BookSequences WHERE BookID IN (SELECT ID FROM Books WHERE " + where + ")");
                ExecSql(conn, tx, "DELETE FROM BookTranslators WHERE BookID IN (SELECT ID FROM Books WHERE " + where + ")");
                ExecSql(conn, tx, "DELETE FROM Downloads WHERE BookID IN (SELECT ID FROM Books WHERE " + where + ")");
                int deleted = ExecSql(conn, tx, "DELETE FROM Books WHERE " + where);
                result.RemovedBooks += deleted;
                if (removedInps != null && removedInps.Count > 0)
                {
                    ExecSql(conn, tx, "DELETE FROM InpxFiles WHERE Path IN (" +
                        string.Join(",", removedInps.Select(SqlStr)) + ")");
                }
                tx.Commit();
            }
        }

        private class InpxBookRow
        {
            public string Id;
            public string FileName;
            public string Title;
            public string Language;
            public DateTime BookDate;
            public long Size;
            public string InpFile;
            public List<string> Authors = new List<string>();
            public List<string> Genres = new List<string>();
            public List<KeyValuePair<string, uint>> Series = new List<KeyValuePair<string, uint>>();
        }

        private class AuthorInfo
        {
            public string Name, FirstName, MiddleName, LastName, SearchName, LastNameSoundex, NameTranslit;
        }

        private static void ImportInpEntry(IDbConnection conn, ZipArchiveEntry inpEntry, FieldMap fieldMap,
            Dictionary<string, string> archives, string libraryPath, HashSet<string> validGenres,
            Dictionary<string, long> authorCache, Dictionary<string, long> seriesCache,
            DateTime addedDate, InpxImportResult result)
        {
            string inpName = inpEntry.FullName;
            string stem = Path.GetFileNameWithoutExtension(inpName);
            string archiveRelative;
            bool archiveExists = archives.TryGetValue(stem, out archiveRelative);
            if (!archiveExists)
            {
                archiveRelative = stem + ".zip";
                result.MissingArchives++;
            }

            byte[] data = ReadEntryBytes(inpEntry);
            string text = DecodeText(data, inpName);

            const int chunkSize = 3000;
            var chunk = new List<InpxBookRow>(chunkSize);

            using (var reader = new StringReader(text))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    result.ParsedLines++;
                    if (line.Length == 0) continue;
                    if (line.Length > 256 * 1024) { result.SkippedMalformed++; continue; }

                    string[] parts = line.Split('\x04');
                    if (parts.Length < 6) { result.SkippedMalformed++; continue; }

                    string title = fieldMap.Get(parts, fieldMap.Title).Trim();
                    string fileField = fieldMap.Get(parts, fieldMap.FileName).Trim();
                    if (title.Length == 0 || fileField.Length == 0) { result.SkippedMalformed++; continue; }

                    string ext = fieldMap.Get(parts, fieldMap.Ext).Trim().ToLowerInvariant();
                    if (ext.Length == 0) ext = "fb2";
                    if (ext != "fb2" && ext != "epub") { result.SkippedUnsupportedExt++; continue; }

                    string deleted = fieldMap.Get(parts, fieldMap.Deleted).Trim();
                    if (deleted.Length > 0 && deleted != "0") { result.SkippedDeleted++; continue; }

                    string entryName = fileField.EndsWith("." + ext, StringComparison.OrdinalIgnoreCase)
                        ? fileField : fileField + "." + ext;
                    string fileName = archiveRelative + "@" + entryName;

                    string libId = fieldMap.Get(parts, fieldMap.LibId).Trim();
                    string rawId = libId.Length > 0 ? libId : fileField;
                    string id;
                    long numericId;
                    if (long.TryParse(rawId, NumberStyles.Integer, CultureInfo.InvariantCulture, out numericId) && numericId > 100000)
                        id = rawId;
                    else
                        id = Utils.CreateGuid(Utils.IsoOidNamespace, fileName).ToString();

                    var row = new InpxBookRow
                    {
                        Id = id,
                        FileName = fileName,
                        Title = title,
                        Language = fieldMap.Get(parts, fieldMap.Lang).Trim(),
                        BookDate = ParseBookDate(fieldMap.Get(parts, fieldMap.Date), fieldMap.Get(parts, fieldMap.Year), fieldMap.Get(parts, fieldMap.Publisher)),
                        Size = ParseLong(fieldMap.Get(parts, fieldMap.Size)),
                        InpFile = inpName
                    };
                    if (!archiveExists) result.MissingArchiveRecords++;

                    foreach (string authorToken in SplitValues(fieldMap.Get(parts, fieldMap.Authors)))
                    {
                        string authorName = ParseInpxAuthor(authorToken);
                        if (authorName.Length > 0) row.Authors.Add(authorName);
                    }

                    foreach (string genre in SplitValues(fieldMap.Get(parts, fieldMap.Genres)))
                    {
                        string tag = Utils.NormalizeGenreTag(genre);
                        if (tag.Length > 0) row.Genres.Add(tag);
                    }

                    // A colon in the SERIES field is part of the series name (Flibusta often uses
                    // a hierarchical name like "Коты-Воители: Воители"). Multiple series links in
                    // FLibrary INPX are separate rows for the same physical file; only split when
                    // SERNO also contains a colon-separated list (legacy multi-series encoding).
                    string seriesField = fieldMap.Get(parts, fieldMap.Series).Trim();
                    string seriesNoField = fieldMap.Get(parts, fieldMap.SeriesNo).Trim();
                    if (seriesField.Length > 0)
                    {
                        string[] seriesNames;
                        string[] seriesNumbers;
                        if (seriesNoField.IndexOf(':') >= 0)
                        {
                            seriesNames = seriesField.Split(':');
                            seriesNumbers = seriesNoField.Split(':');
                        }
                        else
                        {
                            seriesNames = new[] { seriesField };
                            seriesNumbers = new[] { seriesNoField };
                        }
                        for (int si = 0; si < seriesNames.Length; si++)
                        {
                            string seriesName = seriesNames[si].Trim().NormalizeSequenceName();
                            if (seriesName.Length == 0) continue;
                            uint number = 0;
                            if (si < seriesNumbers.Length)
                                uint.TryParse(seriesNumbers[si].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number);
                            row.Series.Add(new KeyValuePair<string, uint>(seriesName, number));
                        }
                    }

                    chunk.Add(row);
                    if (chunk.Count >= chunkSize)
                    {
                        FlushInpxChunk(conn, chunk, authorCache, seriesCache, validGenres, addedDate, result);
                        chunk.Clear();
                    }
                }
            }
            if (chunk.Count > 0)
            {
                FlushInpxChunk(conn, chunk, authorCache, seriesCache, validGenres, addedDate, result);
                chunk.Clear();
            }
        }

        private static void FlushInpxChunk(IDbConnection conn, List<InpxBookRow> chunk,
            Dictionary<string, long> authorCache, Dictionary<string, long> seriesCache,
            HashSet<string> validGenres, DateTime addedDate, InpxImportResult result)
        {
            // Collect new authors and series for this chunk
            var newAuthors = new Dictionary<string, AuthorInfo>(StringComparer.OrdinalIgnoreCase);
            var newSeries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // key -> display name
            var newGenres = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var book in chunk)
            {
                foreach (string genre in book.Genres)
                {
                    if (!validGenres.Contains(genre)) newGenres.Add(genre);
                }
                foreach (string author in book.Authors)
                {
                    if (!authorCache.ContainsKey(author) && !newAuthors.ContainsKey(author))
                        newAuthors[author] = BuildAuthorInfo(author);
                }
                foreach (var seq in book.Series)
                {
                    string key = seq.Key.SequenceKey();
                    if (!seriesCache.ContainsKey(key) && !newSeries.ContainsKey(key))
                        newSeries[key] = seq.Key;
                }
            }

            using (var tx = conn.BeginTransaction())
            {
                if (newAuthors.Count > 0)
                {
                    var sb = new StringBuilder("INSERT OR IGNORE INTO Authors(Name,FirstName,MiddleName,LastName,SearchName,LastNameSoundex,NameTranslit) VALUES ");
                    bool first = true;
                    foreach (var a in newAuthors.Values)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        sb.Append('(').Append(SqlStr(a.Name)).Append(',')
                          .Append(SqlStrN(a.FirstName)).Append(',')
                          .Append(SqlStrN(a.MiddleName)).Append(',')
                          .Append(SqlStrN(a.LastName)).Append(',')
                          .Append(SqlStr(a.SearchName)).Append(',')
                          .Append(SqlStr(a.LastNameSoundex)).Append(',')
                          .Append(SqlStr(a.NameTranslit)).Append(')');
                    }
                    ExecSql(conn, tx, sb.ToString());

                    // Read back IDs of the newly added authors (IN list of literals)
                    var sb2 = new StringBuilder("SELECT ID, Name FROM Authors WHERE Name IN (");
                    first = true;
                    foreach (var name in newAuthors.Keys)
                    {
                        if (!first) sb2.Append(',');
                        first = false;
                        sb2.Append(SqlStr(name));
                    }
                    sb2.Append(')');
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = sb2.ToString();
                        using (var r = cmd.ExecuteReader())
                            while (r.Read())
                                if (!r.IsDBNull(1)) authorCache[r.GetString(1)] = Convert.ToInt64(r.GetValue(0));
                    }
                    // Any author missed because of a name collision in another casing is looked up by name later
                    foreach (var name in newAuthors.Keys)
                        if (!authorCache.ContainsKey(name)) authorCache[name] = 0;
                }

                if (newSeries.Count > 0)
                {
                    var sb = new StringBuilder("INSERT OR IGNORE INTO Sequences(Name,SearchName) VALUES ");
                    bool first = true;
                    foreach (var kv in newSeries)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        sb.Append('(').Append(SqlStr(kv.Value)).Append(',').Append(SqlStr(kv.Key)).Append(')');
                    }
                    ExecSql(conn, tx, sb.ToString());

                    var sb2 = new StringBuilder("SELECT ID, SearchName FROM Sequences WHERE SearchName IN (");
                    first = true;
                    foreach (var key in newSeries.Keys)
                    {
                        if (!first) sb2.Append(',');
                        first = false;
                        sb2.Append(SqlStr(key));
                    }
                    sb2.Append(')');
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = sb2.ToString();
                        using (var r = cmd.ExecuteReader())
                            while (r.Read())
                                if (!r.IsDBNull(1)) seriesCache[r.GetString(1)] = Convert.ToInt64(r.GetValue(0));
                    }
                    foreach (var key in newSeries.Keys)
                        if (!seriesCache.ContainsKey(key)) seriesCache[key] = 0;
                }

                if (newGenres.Count > 0)
                {
                    var sb = new StringBuilder("INSERT OR IGNORE INTO Genres(Tag,ParentName,Name,Translation) VALUES ");
                    bool first = true;
                    foreach (string tag in newGenres)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        sb.Append('(').Append(SqlStr(tag)).Append(",'Other',").Append(SqlStr(tag)).Append(',').Append(SqlStr(tag)).Append(')');
                    }
                    ExecSql(conn, tx, sb.ToString());
                    foreach (string tag in newGenres) validGenres.Add(tag);
                }

                // Insert books in one multi-row statement
                var sbBooks = new StringBuilder(
                    "INSERT OR IGNORE INTO Books (ID,Version,FileName,Title,Language,BookDate,DocumentDate,Annotation,DocumentSize,AddedDate,DocumentIDTrusted,DuplicateKey,ReplacedByID,ContentHash,InpFile,AnnotationResolved) VALUES ");
                bool firstBook = true;
                foreach (var book in chunk)
                {
                    if (!firstBook) sbBooks.Append(',');
                    firstBook = false;
                    long bkDate = book.BookDate.ToBinary();
                    sbBooks.Append('(')
                        .Append(SqlStr(book.Id)).Append(",1,")
                        .Append(SqlStr(book.FileName)).Append(',')
                        .Append(SqlStr(book.Title)).Append(',')
                        .Append(SqlStr(book.Language)).Append(',')
                        .Append(bkDate).Append(',').Append(bkDate).Append(",''")
                        .Append(',').Append(book.Size).Append(',')
                        .Append(addedDate.ToBinary()).Append(",0,NULL,NULL,NULL,")
                        .Append(SqlStr(book.InpFile)).Append(",0)");
                }
                int inserted = ExecSql(conn, tx, sbBooks.ToString());
                result.ImportedBooks += inserted;

                // BookAuthors / BookGenres / BookSequences in batches
                var sbAuthors = new StringBuilder("INSERT OR IGNORE INTO BookAuthors(BookID,AuthorID) VALUES ");
                var sbGenres = new StringBuilder("INSERT OR IGNORE INTO BookGenres(BookID,GenreTag) VALUES ");
                var sbSeries = new StringBuilder("INSERT OR IGNORE INTO BookSequences(BookID,SequenceID,NumberInSequence) VALUES ");
                bool firstA = true, firstG = true, firstS = true;
                foreach (var book in chunk)
                {
                    foreach (string author in book.Authors)
                    {
                        long authorId;
                        if (!authorCache.TryGetValue(author, out authorId) || authorId <= 0) continue;
                        if (!firstA) sbAuthors.Append(',');
                        firstA = false;
                        sbAuthors.Append('(').Append(SqlStr(book.Id)).Append(',').Append(authorId).Append(')');
                    }
                    foreach (string genre in book.Genres)
                    {
                        if (!firstG) sbGenres.Append(',');
                        firstG = false;
                        sbGenres.Append('(').Append(SqlStr(book.Id)).Append(',').Append(SqlStr(genre)).Append(')');
                    }
                    foreach (var seq in book.Series)
                    {
                        long seriesId;
                        string key = seq.Key.SequenceKey();
                        if (!seriesCache.TryGetValue(key, out seriesId) || seriesId <= 0) continue;
                        if (!firstS) sbSeries.Append(',');
                        firstS = false;
                        sbSeries.Append('(').Append(SqlStr(book.Id)).Append(',').Append(seriesId).Append(',').Append(seq.Value).Append(')');
                    }
                }
                if (!firstA) ExecSql(conn, tx, sbAuthors.ToString());
                if (!firstG) ExecSql(conn, tx, sbGenres.ToString());
                if (!firstS) ExecSql(conn, tx, sbSeries.ToString());

                tx.Commit();
            }
        }

        private static AuthorInfo BuildAuthorInfo(string authorName)
        {
            string firstName, middleName, lastName;
            SplitPersonName(authorName, out firstName, out middleName, out lastName);
            return new AuthorInfo
            {
                Name = authorName,
                FirstName = string.IsNullOrEmpty(firstName) ? null : firstName,
                MiddleName = string.IsNullOrEmpty(middleName) ? null : middleName,
                LastName = string.IsNullOrEmpty(lastName) ? null : lastName,
                SearchName = NormalizeForSearch(authorName),
                LastNameSoundex = string.IsNullOrEmpty(lastName) ? "" : StringUtils.Soundex(lastName),
                NameTranslit = GenerateTransliteration(authorName)
            };
        }

        private static long ParseLong(string s)
        {
            long v;
            long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v);
            return v;
        }

        private static int ExecSql(IDbConnection conn, IDbTransaction tx, string sql)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                return cmd.ExecuteNonQuery();
            }
        }

        private static string SqlStr(string value)
        {
            if (value == null) return "''";
            return "'" + value.Replace("\0", "").Replace("'", "''") + "'";
        }

        private static string SqlStrN(string value)
        {
            return string.IsNullOrEmpty(value) ? "NULL" : SqlStr(value);
        }

        private static IEnumerable<string> SplitValues(string value)
        {
            if (string.IsNullOrEmpty(value)) yield break;
            foreach (string part in value.Split(':'))
            {
                string v = part.Trim();
                if (v.Length > 0) yield return v;
            }
        }

        private static string ParseInpxAuthor(string token)
        {
            if (string.IsNullOrEmpty(token)) return string.Empty;
            if (token.IndexOf(',') >= 0)
            {
                var parts = token.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0);
                return Regex.Replace(string.Join(" ", parts), @"\s+", " ").Trim();
            }
            return Regex.Replace(token, @"\s+", " ").Trim();
        }

        private static void SplitPersonName(string fullName, out string firstName, out string middleName, out string lastName)
        {
            firstName = null; middleName = null; lastName = null;
            var parts = fullName.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 1) { lastName = parts[0]; return; }
            if (parts.Length == 2) { lastName = parts[0]; firstName = parts[1]; return; }
            lastName = parts[0]; firstName = parts[1]; middleName = string.Join(" ", parts.Skip(2));
        }

        private static string NormalizeForSearch(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            return Regex.Replace(name, @"[^\w\s]", "").ToLowerInvariant().Trim();
        }

        private static string GenerateTransliteration(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            bool hasCyrillic = name.Any(c => c >= '\u0400' && c <= '\u04FF');
            if (!hasCyrillic) return name.ToLowerInvariant();
            string gost = Transliteration.Front(name, TransliterationType.GOST);
            string iso = Transliteration.Front(name, TransliterationType.ISO);
            return (gost + "|" + iso).ToLowerInvariant();
        }

        private static DateTime ParseBookDate(string dateField, string yearField, string publisherField)
        {
            int year;
            if (!string.IsNullOrEmpty(yearField) &&
                int.TryParse(yearField.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out year) &&
                year >= 1800 && year <= DateTime.Now.Year + 1)
                return new DateTime(year, 1, 1);

            if (!string.IsNullOrEmpty(publisherField))
            {
                Match m = Regex.Match(publisherField, @"(?:^|;)\s*(\d{4})\s*$");
                if (m.Success && int.TryParse(m.Groups[1].Value, out year) && year >= 1800 && year <= DateTime.Now.Year + 1)
                    return new DateTime(year, 1, 1);
            }

            DateTime dt;
            if (!string.IsNullOrEmpty(dateField))
            {
                if (DateTime.TryParseExact(dateField.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                    return dt;
                if (DateTime.TryParseExact(dateField.Trim(), "yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                    return dt;
            }
            return new DateTime(DateTime.Now.Year, 1, 1);
        }

        private static List<KeyValuePair<string, string>> SaveAndDrop(IDbConnection conn, string type, params string[] tables)
        {
            var saved = new List<KeyValuePair<string, string>>();
            string tableList = string.Join(",", tables.Select(t => "'" + t + "'"));
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT name, sql FROM sqlite_master WHERE type='" + type + "' AND sql IS NOT NULL AND tbl_name IN (" + tableList + ")";
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        string name = reader.GetString(0);
                        if (name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase)) continue;
                        saved.Add(new KeyValuePair<string, string>(name, reader.GetString(1)));
                    }
                }
            }
            using (var cmd = conn.CreateCommand())
            {
                foreach (var item in saved)
                {
                    cmd.CommandText = "DROP " + type.ToUpperInvariant() + " IF EXISTS \"" + item.Key.Replace("\"", "\"\"") + "\"";
                    cmd.ExecuteNonQuery();
                }
            }
            return saved;
        }

        private static void RestoreBulkObjects(IDbConnection conn, List<KeyValuePair<string, string>> indexes,
            List<KeyValuePair<string, string>> triggers)
        {
            using (var cmd = conn.CreateCommand())
            {
                if (indexes != null)
                {
                    foreach (var item in indexes)
                    {
                        cmd.CommandText = item.Value;
                        cmd.ExecuteNonQuery();
                    }
                }
                if (triggers != null)
                {
                    foreach (var item in triggers)
                    {
                        cmd.CommandText = item.Value;
                        cmd.ExecuteNonQuery();
                    }
                }
            }
        }

        private static void RebuildFts(IDbConnection conn)
        {
            using (var tx = conn.BeginTransaction())
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText =
                        "DELETE FROM BooksFTS; DELETE FROM AuthorsFTS; DELETE FROM SequencesFTS;" +
                        "INSERT INTO BooksFTS(BookID, Title) SELECT ID, replace(replace(Title, 'ё', 'е'), 'Ё', 'Е') FROM Books;" +
                        "INSERT INTO AuthorsFTS(AuthorID, FullName, ReversedName, LastName) SELECT ID, " +
                        "CASE WHEN FirstName IS NOT NULL AND LastName IS NOT NULL THEN replace(replace(FirstName || ' ' || LastName, 'ё', 'е'), 'Ё', 'Е') ELSE replace(replace(Name, 'ё', 'е'), 'Ё', 'Е') END, " +
                        "CASE WHEN FirstName IS NOT NULL AND LastName IS NOT NULL THEN replace(replace(LastName || ' ' || FirstName, 'ё', 'е'), 'Ё', 'Е') ELSE replace(replace(Name, 'ё', 'е'), 'Ё', 'Е') END, " +
                        "replace(replace(COALESCE(LastName, Name), 'ё', 'е'), 'Ё', 'Е') FROM Authors;" +
                        "INSERT INTO SequencesFTS(SequenceID, Name) SELECT ID, replace(replace(Name, 'ё', 'е'), 'Ё', 'Е') FROM Sequences;";
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
        }
    }
}
