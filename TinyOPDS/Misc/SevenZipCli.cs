/*
 * This file is part of TinyOPDS server project
 * https://github.com/sensboston/tinyopds
 *
 * Copyright (c) 2013-2025 SeNSSoFT
 * SPDX-License-Identifier: MIT
 *
 * Fast external 7-Zip extraction for large archives (7z and ZIP with PPMd).
 * The SharpCompress implementation stays as a fallback when no 7z executable
 * is configured/found. Linux Docker images install p7zip-full; on Windows put
 * 7za.exe/7zz.exe next to TinyOPDS.exe or set TINYOPDS_SEVENZIPPATH.
 *
 */

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace TinyOPDS
{
    public static class SevenZipCli
    {
        private static readonly object initLock = new object();
        private static bool initialized;
        private static string binaryPath;
        private static SemaphoreSlim slot;

        private static readonly long MaxEntryBytes = 512L * 1024 * 1024;

        public static bool IsAvailable
        {
            get
            {
                EnsureInitialized();
                return binaryPath != null;
            }
        }

        public static string BinaryPath
        {
            get
            {
                EnsureInitialized();
                return binaryPath;
            }
        }

        private static void EnsureInitialized()
        {
            if (initialized) return;
            lock (initLock)
            {
                if (initialized) return;
                binaryPath = FindBinary();
                int maxConcurrent = 4;
                int parsedConcurrency;
                if (int.TryParse(Environment.GetEnvironmentVariable("TINYOPDS_7ZIP_CONCURRENCY"), out parsedConcurrency) && parsedConcurrency > 0)
                    maxConcurrent = parsedConcurrency;
                slot = new SemaphoreSlim(maxConcurrent, maxConcurrent);
                initialized = true;
                if (binaryPath != null)
                    Log.WriteLine(LogLevel.Info, "7-Zip CLI: {0}", binaryPath);
            }
        }

        private static string FindBinary()
        {
            var candidates = new List<string>();
            string env = Environment.GetEnvironmentVariable("TINYOPDS_SEVENZIPPATH");
            if (string.IsNullOrEmpty(env)) env = Environment.GetEnvironmentVariable("SEVEN_ZIP_PATH");
            if (!string.IsNullOrEmpty(env)) candidates.Add(env.Trim().Trim('"'));

            string appDir = AppDomain.CurrentDomain.BaseDirectory;
            if (Utils.IsWindows)
            {
                candidates.Add(Path.Combine(appDir, "7za.exe"));
                candidates.Add(Path.Combine(appDir, "7zz.exe"));
                candidates.Add(Path.Combine(appDir, "7z.exe"));

                string programFiles = Environment.GetEnvironmentVariable("ProgramFiles") ?? @"C:\Program Files";
                string programFilesX86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? @"C:\Program Files (x86)";
                candidates.Add(Path.Combine(programFiles, "7-Zip", "7z.exe"));
                candidates.Add(Path.Combine(programFilesX86, "7-Zip", "7z.exe"));

                string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
                foreach (string dir in pathEnv.Split(new[] { Path.PathSeparator }, StringSplitOptions.RemoveEmptyEntries))
                {
                    foreach (string name in new[] { "7z.exe", "7za.exe", "7zz.exe" })
                    {
                        try { candidates.Add(Path.Combine(dir.Trim(), name)); } catch { }
                    }
                }
            }
            else
            {
                candidates.Add(Path.Combine(appDir, "7zz"));
                candidates.Add(Path.Combine(appDir, "7za"));
                candidates.Add("/usr/bin/7zz");
                candidates.Add("/usr/bin/7z");
                candidates.Add("/usr/bin/7za");
                candidates.Add("/bin/7z");
                candidates.Add("/bin/7za");

                string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
                foreach (string dir in pathEnv.Split(new[] { Path.PathSeparator }, StringSplitOptions.RemoveEmptyEntries))
                {
                    foreach (string name in new[] { "7zz", "7z", "7za" })
                    {
                        try { candidates.Add(Path.Combine(dir.Trim(), name)); } catch { }
                    }
                }
            }

            foreach (string candidate in candidates)
            {
                try
                {
                    if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate))
                        return candidate;
                }
                catch { }
            }
            return null;
        }

        /// <summary>
        /// Extract up to maxBytes from the beginning of an entry ("7z x -so" stdout is streamed).
        /// The process is stopped once enough bytes are read, so only the FB2 description prefix is
        /// decompressed for lazy annotations. Returns null when the CLI is unavailable.
        /// </summary>
        public static byte[] TryExtractPrefix(string archivePath, string entryName, int maxBytes = 262144)
        {
            EnsureInitialized();
            if (binaryPath == null) return null;

            int timeoutMs = 60000;
            slot.Wait();
            Process process = null;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = binaryPath,
                    Arguments = "x -so -y \"" + archivePath.Replace("\"", "") + "\" \"" + entryName.Replace("\"", "") + "\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                process = Process.Start(psi);
                if (process == null) return null;

                var stderrTask = process.StandardError.ReadToEndAsync();
                var output = new MemoryStream();
                var buffer = new byte[32768];
                var sw = Stopwatch.StartNew();
                Stream stdout = process.StandardOutput.BaseStream;
                int total = 0;
                while (total < maxBytes)
                {
                    int toRead = Math.Min(buffer.Length, maxBytes - total);
                    int read = stdout.Read(buffer, 0, toRead);
                    if (read <= 0) break;
                    output.Write(buffer, 0, read);
                    total += read;
                    if (sw.ElapsedMilliseconds > timeoutMs) break;
                }
                if (total >= maxBytes)
                {
                    try { process.Kill(); } catch { }
                    try { process.WaitForExit(2000); } catch { }
                }
                else
                {
                    if (!process.WaitForExit(5000))
                    {
                        try { process.Kill(); } catch { }
                        throw new TimeoutException("7z prefix extraction timeout");
                    }
                    if (process.ExitCode != 0 && total == 0)
                    {
                        string err = null;
                        try { if (stderrTask.Wait(2000)) err = stderrTask.Result; } catch { }
                        Log.WriteLine(LogLevel.Warning, "7z prefix extraction failed for {0}@{1}: exit {2} {3}",
                            archivePath, entryName, process.ExitCode, (err ?? "").Trim());
                        return null;
                    }
                }
                return output.ToArray();
            }
            finally
            {
                if (process != null)
                {
                    try { if (!process.HasExited) process.Kill(); } catch { }
                    try { process.Dispose(); } catch { }
                }
                slot.Release();
            }
        }

        /// <summary>
        /// Extract one entry to a byte[] using "7z x -so". Returns null when the CLI is unavailable.
        /// </summary>
        public static byte[] TryExtractEntry(string archivePath, string entryName, long expectedSize = 0)
        {
            EnsureInitialized();
            if (binaryPath == null) return null;

            long maxBytes = MaxEntryBytes;
            int timeoutMs = (int)Math.Min(180000, 30000 + expectedSize / 20000);
            if (timeoutMs < 30000) timeoutMs = 30000;

            slot.Wait();
            Process process = null;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = binaryPath,
                    Arguments = "x -so -y \"" + archivePath.Replace("\"", "") + "\" \"" + entryName.Replace("\"", "") + "\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                process = Process.Start(psi);
                if (process == null) return null;

                var stderrTask = process.StandardError.ReadToEndAsync();
                var output = new MemoryStream();
                var buffer = new byte[81920];
                var sw = Stopwatch.StartNew();
                Stream stdout = process.StandardOutput.BaseStream;
                long total = 0;
                int read;
                while ((read = stdout.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > maxBytes) throw new InvalidDataException("7z entry too large");
                    if (sw.ElapsedMilliseconds > timeoutMs)
                    {
                        try { process.Kill(); } catch { }
                        throw new TimeoutException("7z extraction timeout");
                    }
                    output.Write(buffer, 0, read);
                }
                if (!process.WaitForExit(5000))
                {
                    try { process.Kill(); } catch { }
                    throw new TimeoutException("7z process timeout");
                }
                string err = null;
                try { if (stderrTask.Wait(2000)) err = stderrTask.Result; } catch { }
                if (process.ExitCode != 0)
                    throw new InvalidDataException("7z exit code " + process.ExitCode + ": " + (err ?? "").Trim());
                return output.ToArray();
            }
            catch
            {
                throw;
            }
            finally
            {
                if (process != null)
                {
                    try { process.Dispose(); } catch { }
                }
                slot.Release();
            }
        }
    }
}
