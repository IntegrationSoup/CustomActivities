using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using ICSharpCode.SharpZipLib;
using ICSharpCode.SharpZipLib.Checksum;
using ICSharpCode.SharpZipLib.Zip;
using PasswordZipFile = ICSharpCode.SharpZipLib.Zip.ZipFile;

namespace ZipActivities.Runner
{
    internal static class ZipArchiveOperations
    {
        // Windows names one file or directory in any letter case. Elsewhere "output" and "OUTPUT" are two.
#if NETFRAMEWORK
        private const bool IgnorePathCase = true;
#else
        private static readonly bool IgnorePathCase = OperatingSystem.IsWindows();
#endif
        private static readonly StringComparison PathComparison = IgnorePathCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        private static readonly StringComparer PathComparer = IgnorePathCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        // Limits for extracting a password ZIP, checked against the archive's directory before anything
        // is written and again against the bytes actually decompressed.
        internal const int MaximumPasswordEntries = 10000;
        internal const long MaximumPasswordEntryBytes = 1024L * 1024 * 1024;
        internal const long MaximumPasswordTotalBytes = 10L * 1024 * 1024 * 1024;

        // An empty password keeps the System.IO.Compression path that every ZIP used before passwords.
        internal static ZipOperationResult CreateFile(string sourceDirectory, string zipFilePath, bool includeBaseDirectory, bool overwriteExistingFile, string password = null)
        {
            string sourceRoot = ResolveSourceDirectory(sourceDirectory);
            string outputPath = ResolveRequiredPath(zipFilePath, "ZIP File Path");

            if (File.Exists(outputPath) && !overwriteExistingFile)
            {
                throw new IOException($"The ZIP file '{outputPath}' already exists. Enable Overwrite Existing File to replace it.");
            }

            string outputDirectory = Path.GetDirectoryName(outputPath) ?? AppDomain.CurrentDomain.BaseDirectory;
            Directory.CreateDirectory(outputDirectory);

            string temporaryPath = Path.Combine(
                outputDirectory,
                "." + Path.GetFileName(outputPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");

            try
            {
                ZipOperationResult result;
                using (FileStream stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    result = string.IsNullOrEmpty(password)
                        ? CreateArchive(stream, sourceRoot, includeBaseDirectory, outputPath, temporaryPath)
                        : CreatePasswordArchive(stream, sourceRoot, includeBaseDirectory, password, outputPath, temporaryPath);
                }

                if (File.Exists(outputPath))
                {
                    if (!overwriteExistingFile)
                    {
                        throw new IOException($"The ZIP file '{outputPath}' was created by another process. Enable Overwrite Existing File to replace it.");
                    }

                    File.Replace(temporaryPath, outputPath, null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(temporaryPath, outputPath);
                }

                result.ZipLength = new FileInfo(outputPath).Length;
                return result;
            }
            finally
            {
                TryDeleteFile(temporaryPath);
            }
        }

        internal static ZipBytesResult CreateBytes(string sourceDirectory, bool includeBaseDirectory, string password = null)
        {
            string sourceRoot = ResolveSourceDirectory(sourceDirectory);
            using (MemoryStream stream = new MemoryStream())
            {
                ZipOperationResult result = string.IsNullOrEmpty(password)
                    ? CreateArchive(stream, sourceRoot, includeBaseDirectory, null, null)
                    : CreatePasswordArchive(stream, sourceRoot, includeBaseDirectory, password, null, null);
                byte[] bytes = stream.ToArray();
                result.ZipLength = bytes.LongLength;
                return new ZipBytesResult(result, bytes);
            }
        }

        internal static ZipOperationResult Extract(string zipFilePath, string destinationDirectory, bool overwriteExistingFiles, string password = null)
        {
            string archivePath = ResolveRequiredPath(zipFilePath, "ZIP File Path");
            if (!File.Exists(archivePath))
            {
                throw new FileNotFoundException($"The ZIP file was not found: '{archivePath}'.", archivePath);
            }

            string destinationRoot = ResolveRequiredPath(destinationDirectory, "Destination Directory");
            string destinationPrefix = EnsureTrailingSeparator(destinationRoot);
            if (!string.IsNullOrEmpty(password))
            {
                return ExtractWithPassword(archivePath, destinationRoot, destinationPrefix, overwriteExistingFiles, password);
            }

            using (FileStream stream = File.OpenRead(archivePath))
            using (ZipArchive archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false))
            {
                List<ExtractionTarget> targets = BuildExtractionPlan(archive, destinationRoot, destinationPrefix, overwriteExistingFiles);
                Directory.CreateDirectory(destinationRoot);

                int fileCount = 0;
                int directoryCount = 0;
                foreach (ExtractionTarget target in targets)
                {
                    if (target.IsDirectory)
                    {
                        Directory.CreateDirectory(target.Path);
                        directoryCount++;
                        continue;
                    }

                    string parentDirectory = Path.GetDirectoryName(target.Path);
                    if (!string.IsNullOrEmpty(parentDirectory))
                    {
                        Directory.CreateDirectory(parentDirectory);
                    }

                    FileMode mode = overwriteExistingFiles ? FileMode.Create : FileMode.CreateNew;
                    using (Stream input = target.Entry.Open())
                    using (FileStream output = new FileStream(target.Path, mode, FileAccess.Write, FileShare.None))
                    {
                        input.CopyTo(output);
                    }

                    TrySetLastWriteTime(target.Path, target.Entry.LastWriteTime);
                    fileCount++;
                }

                return new ZipOperationResult
                {
                    FileCount = fileCount,
                    DirectoryCount = directoryCount,
                    ZipLength = stream.Length
                };
            }
        }

        private static ZipOperationResult CreateArchive(Stream output, string sourceRoot, bool includeBaseDirectory, params string[] excludedPaths)
        {
            HashSet<string> exclusions = new HashSet<string>(PathComparer);
            foreach (string excludedPath in excludedPaths ?? Array.Empty<string>())
            {
                if (!string.IsNullOrWhiteSpace(excludedPath))
                {
                    exclusions.Add(Path.GetFullPath(excludedPath));
                }
            }

            DirectoryInfo sourceInfo = new DirectoryInfo(sourceRoot);
            string baseName = includeBaseDirectory ? sourceInfo.Name : string.Empty;
            if (includeBaseDirectory && string.IsNullOrWhiteSpace(baseName))
            {
                baseName = "archive";
            }

            ZipOperationResult result = new ZipOperationResult();
            using (ZipArchive archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                if (includeBaseDirectory)
                {
                    archive.CreateEntry(ToZipDirectoryName(baseName));
                    result.DirectoryCount++;
                }

                AddDirectoryContents(archive, sourceRoot, sourceRoot, baseName, exclusions, result);
            }

            return result;
        }

        private static void AddDirectoryContents(
            ZipArchive archive,
            string sourceRoot,
            string currentDirectory,
            string baseName,
            HashSet<string> exclusions,
            ZipOperationResult result)
        {
            foreach (string directoryPath in Directory.GetDirectories(currentDirectory))
            {
                if (IsReparsePoint(directoryPath))
                {
                    continue;
                }

                string entryName = BuildEntryName(sourceRoot, directoryPath, baseName);
                archive.CreateEntry(ToZipDirectoryName(entryName));
                result.DirectoryCount++;

                AddDirectoryContents(archive, sourceRoot, directoryPath, baseName, exclusions, result);
            }

            foreach (string filePath in Directory.GetFiles(currentDirectory))
            {
                string fullFilePath = Path.GetFullPath(filePath);
                if (exclusions.Contains(fullFilePath) || IsReparsePoint(filePath))
                {
                    continue;
                }

                string entryName = BuildEntryName(sourceRoot, filePath, baseName);
                ZipArchiveEntry entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                entry.LastWriteTime = File.GetLastWriteTime(filePath);

                using (FileStream input = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (Stream entryStream = entry.Open())
                {
                    input.CopyTo(entryStream);
                }

                result.FileCount++;
            }
        }

        private static List<ExtractionTarget> BuildExtractionPlan(
            ZipArchive archive,
            string destinationRoot,
            string destinationPrefix,
            bool overwriteExistingFiles)
        {
            List<ExtractionTarget> targets = new List<ExtractionTarget>();
            Dictionary<string, bool> plannedPaths = new Dictionary<string, bool>(PathComparer);

            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string entryName = entry.FullName ?? string.Empty;
                if (string.IsNullOrWhiteSpace(entryName))
                {
                    continue;
                }

                bool isDirectory = entryName.EndsWith("/", StringComparison.Ordinal)
                    || entryName.EndsWith("\\", StringComparison.Ordinal);
                string targetPath = PlanTarget(entryName, isDirectory, destinationRoot, destinationPrefix, overwriteExistingFiles, plannedPaths);
                if (targetPath == null)
                {
                    continue;
                }

                targets.Add(new ExtractionTarget(entry, targetPath, isDirectory));
            }

            return targets;
        }

        // Both extraction paths apply the same rules to each entry. Returns null for a repeated directory entry.
        private static string PlanTarget(string entryName, bool isDirectory, string destinationRoot, string destinationPrefix,
            bool overwriteExistingFiles, Dictionary<string, bool> plannedPaths)
        {
            if (entryName.IndexOf(':') >= 0)
            {
                throw new InvalidDataException($"ZIP entry '{entryName}' contains an invalid path.");
            }

            string relativePath = entryName
                .Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar);
            string targetPath = Path.GetFullPath(Path.Combine(destinationRoot, relativePath));
            if (!targetPath.Equals(destinationRoot, PathComparison)
                && !targetPath.StartsWith(destinationPrefix, PathComparison))
            {
                throw new InvalidDataException($"ZIP entry '{entryName}' would be extracted outside the destination directory.");
            }

            if (plannedPaths.TryGetValue(targetPath, out bool existingIsDirectory))
            {
                if (!isDirectory || existingIsDirectory != isDirectory)
                {
                    throw new InvalidDataException($"ZIP entry '{entryName}' duplicates another archive path.");
                }

                return null;
            }

            plannedPaths.Add(targetPath, isDirectory);
            if (!isDirectory && File.Exists(targetPath) && !overwriteExistingFiles)
            {
                throw new IOException($"The destination file '{targetPath}' already exists. Enable Overwrite Existing Files to replace it.");
            }

            return targetPath;
        }

        // WinZip AES-256 for every file entry. Names and folder structure stay readable: the ZIP format
        // does not encrypt its directory.
        private static ZipOperationResult CreatePasswordArchive(Stream output, string sourceRoot, bool includeBaseDirectory, string password, params string[] excludedPaths)
        {
            HashSet<string> exclusions = new HashSet<string>(PathComparer);
            foreach (string excludedPath in excludedPaths ?? Array.Empty<string>())
            {
                if (!string.IsNullOrWhiteSpace(excludedPath))
                {
                    exclusions.Add(Path.GetFullPath(excludedPath));
                }
            }

            string baseName = includeBaseDirectory ? new DirectoryInfo(sourceRoot).Name : string.Empty;
            if (includeBaseDirectory && string.IsNullOrWhiteSpace(baseName))
            {
                baseName = "archive";
            }

            ZipOperationResult result = new ZipOperationResult();
            using (ZipOutputStream archive = new ZipOutputStream(output) { IsStreamOwner = false, Password = password })
            {
                archive.SetLevel(6);
                if (includeBaseDirectory)
                {
                    PutPasswordDirectory(archive, ToZipDirectoryName(baseName), password);
                    result.DirectoryCount++;
                }

                AddPasswordDirectoryContents(archive, sourceRoot, sourceRoot, baseName, exclusions, result, password);
                archive.Finish();
            }

            return result;
        }

        private static void AddPasswordDirectoryContents(ZipOutputStream archive, string sourceRoot, string currentDirectory, string baseName,
            HashSet<string> exclusions, ZipOperationResult result, string password)
        {
            foreach (string directoryPath in Directory.GetDirectories(currentDirectory))
            {
                if (IsReparsePoint(directoryPath))
                {
                    continue;
                }

                PutPasswordDirectory(archive, ToZipDirectoryName(BuildEntryName(sourceRoot, directoryPath, baseName)), password);
                result.DirectoryCount++;
                AddPasswordDirectoryContents(archive, sourceRoot, directoryPath, baseName, exclusions, result, password);
            }

            foreach (string filePath in Directory.GetFiles(currentDirectory))
            {
                if (exclusions.Contains(Path.GetFullPath(filePath)) || IsReparsePoint(filePath))
                {
                    continue;
                }

                using (FileStream input = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    ZipEntry entry = new ZipEntry(BuildEntryName(sourceRoot, filePath, baseName))
                    {
                        AESKeySize = 256,
                        DateTime = File.GetLastWriteTime(filePath),
                        Size = input.Length
                    };
                    archive.PutNextEntry(entry);
                    input.CopyTo(archive);
                    archive.CloseEntry();
                }

                result.FileCount++;
            }
        }

        // A folder entry holds no data and its name is never encrypted, so it is written without encryption.
        // With the password set, the library would give it a ZipCrypto header, a cheap test for guessing the password.
        private static void PutPasswordDirectory(ZipOutputStream archive, string name, string password)
        {
            archive.Password = null;
            try
            {
                archive.PutNextEntry(new ZipEntry(name));
                archive.CloseEntry();
            }
            finally
            {
                archive.Password = password;
            }
        }

        // Accepts WinZip AES and the older ZipCrypto. A password also opens a ZIP that has none.
        private static ZipOperationResult ExtractWithPassword(string archivePath, string destinationRoot, string destinationPrefix, bool overwriteExistingFiles, string password)
        {
            try
            {
                using (FileStream stream = File.OpenRead(archivePath))
                using (PasswordZipFile archive = new PasswordZipFile(stream) { Password = password, IsStreamOwner = false })
                {
                    if (archive.Count > MaximumPasswordEntries)
                    {
                        throw new InvalidDataException("The ZIP holds more than 10,000 entries.");
                    }

                    List<KeyValuePair<ZipEntry, string>> targets = new List<KeyValuePair<ZipEntry, string>>();
                    Dictionary<string, bool> plannedPaths = new Dictionary<string, bool>(PathComparer);
                    long declaredBytes = 0;
                    foreach (ZipEntry entry in archive)
                    {
                        string entryName = entry.Name ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(entryName))
                        {
                            continue;
                        }

                        if (entry.Size < 0 || entry.Size > MaximumPasswordEntryBytes || entry.Size > MaximumPasswordTotalBytes - declaredBytes)
                        {
                            throw new InvalidDataException("The ZIP exceeds a password extraction size limit.");
                        }

                        declaredBytes += entry.Size;
                        bool isDirectory = entry.IsDirectory || entryName.EndsWith("/", StringComparison.Ordinal) || entryName.EndsWith("\\", StringComparison.Ordinal);
                        string targetPath = PlanTarget(entryName, isDirectory, destinationRoot, destinationPrefix, overwriteExistingFiles, plannedPaths);
                        if (targetPath != null)
                        {
                            targets.Add(new KeyValuePair<ZipEntry, string>(entry, targetPath));
                        }
                    }

                    Directory.CreateDirectory(destinationRoot);
                    ZipOperationResult result = new ZipOperationResult { ZipLength = stream.Length };
                    long extractedBytes = 0;
                    foreach (KeyValuePair<ZipEntry, string> target in targets)
                    {
                        if (plannedPaths[target.Value])
                        {
                            Directory.CreateDirectory(target.Value);
                            result.DirectoryCount++;
                            continue;
                        }

                        string parentDirectory = Path.GetDirectoryName(target.Value);
                        Directory.CreateDirectory(parentDirectory);
                        string temporaryPath = Path.Combine(parentDirectory, ".zip-extract-" + Guid.NewGuid().ToString("N") + ".tmp");
                        try
                        {
                            // Decrypt and check the whole entry before it replaces an existing file.
                            bool replacing = File.Exists(target.Value);
                            using (Stream input = archive.GetInputStream(target.Key))
                            using (FileStream output = CreateTemporaryFile(temporaryPath, replacing))
                            {
                                CopyPasswordEntry(input, output, target.Key, ref extractedBytes);
                            }

                            if (target.Key.AESKeySize > 0)
                            {
                                VerifyAesAuthentication(stream, FirstEntryOffset(archive) + target.Key.Offset, target.Key, password);
                            }

                            if (File.Exists(target.Value))
                            {
                                if (!overwriteExistingFiles)
                                {
                                    throw new IOException($"The destination file '{target.Value}' already exists. Enable Overwrite Existing Files to replace it.");
                                }

                                KeepPermissions(target.Value, temporaryPath);
                                File.Replace(temporaryPath, target.Value, null, ignoreMetadataErrors: true);
                            }
                            else
                            {
                                File.Move(temporaryPath, target.Value);
                            }

                            TrySetLastWriteTime(target.Value, new DateTimeOffset(target.Key.DateTime));
                            result.FileCount++;
                        }
                        finally
                        {
                            TryDeleteFile(temporaryPath);
                        }
                    }

                    return result;
                }
            }
            catch (SharpZipBaseException)
            {
                // The library's text is never passed on, and nothing names the password.
                throw new InvalidDataException("The ZIP could not be opened with this password, or it is damaged.");
            }
        }

        // A file that replaces an existing one is private until it takes over that file's permissions.
        private static FileStream CreateTemporaryFile(string path, bool replacing)
        {
#if NET
            if (replacing && !OperatingSystem.IsWindows())
            {
                return new FileStream(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite });
            }
#endif
            return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }

        private static void KeepPermissions(string existingPath, string replacementPath)
        {
#if NET
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(replacementPath, File.GetUnixFileMode(existingPath));
            }
#endif
        }

        // The library can reach the end of an AES entry's data without reading its authentication code (when the
        // encrypted data ends on its 4,096-byte buffer), so the code is checked here, from the archive's own bytes.
        // Entry offsets count from the start of the ZIP, which can sit after other bytes (a self-extracting stub, or
        // anything prepended). The reader adds that distance when it decrypts; the check must read the same bytes.
        private static readonly System.Reflection.FieldInfo FirstEntryOffsetField =
            typeof(PasswordZipFile).GetField("offsetOfFirstEntry", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        private static long FirstEntryOffset(PasswordZipFile archive)
        {
            if (FirstEntryOffsetField == null || FirstEntryOffsetField.FieldType != typeof(long))
            {
                throw new InvalidDataException("A ZIP entry failed its integrity check.");
            }

            return (long)FirstEntryOffsetField.GetValue(archive);
        }

        private static void VerifyAesAuthentication(Stream archiveStream, long localHeaderPosition, ZipEntry entry, string password)
        {
            int keyBytes = entry.AESKeySize / 8;
            int saltBytes = keyBytes / 2;
            const int verifierBytes = 2, codeBytes = 10;
            long cipherBytes = entry.CompressedSize - saltBytes - verifierBytes - codeBytes;
            if (cipherBytes < 0)
            {
                throw new InvalidDataException("A ZIP entry failed its integrity check.");
            }

            byte[] header = new byte[30];
            archiveStream.Seek(localHeaderPosition, SeekOrigin.Begin);
            ReadExactly(archiveStream, header, header.Length);
            if (BitConverter.ToUInt32(header, 0) != 0x04034b50)
            {
                throw new InvalidDataException("A ZIP entry failed its integrity check.");
            }

            archiveStream.Seek(BitConverter.ToUInt16(header, 26) + BitConverter.ToUInt16(header, 28), SeekOrigin.Current);
            byte[] salt = new byte[saltBytes];
            ReadExactly(archiveStream, salt, salt.Length);
            archiveStream.Seek(verifierBytes, SeekOrigin.Current);
            byte[] authenticationKey;
            using (var derive = new System.Security.Cryptography.Rfc2898DeriveBytes(System.Text.Encoding.UTF8.GetBytes(password), salt, 1000, System.Security.Cryptography.HashAlgorithmName.SHA1))
            {
                byte[] keys = derive.GetBytes(keyBytes * 2 + verifierBytes);
                authenticationKey = new byte[keyBytes];
                Buffer.BlockCopy(keys, keyBytes, authenticationKey, 0, keyBytes);
            }

            byte[] expected;
            using (var hmac = new System.Security.Cryptography.HMACSHA1(authenticationKey))
            {
                byte[] buffer = new byte[81920];
                for (long remaining = cipherBytes; remaining > 0;)
                {
                    int read = archiveStream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                    if (read <= 0) throw new InvalidDataException("A ZIP entry failed its integrity check.");
                    hmac.TransformBlock(buffer, 0, read, null, 0);
                    remaining -= read;
                }

                hmac.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                expected = hmac.Hash;
            }

            byte[] stored = new byte[codeBytes];
            ReadExactly(archiveStream, stored, stored.Length);
            int difference = 0;
            for (int index = 0; index < codeBytes; index++) difference |= expected[index] ^ stored[index];
            if (difference != 0)
            {
                throw new InvalidDataException("A ZIP entry failed its integrity check.");
            }
        }

        private static void ReadExactly(Stream stream, byte[] buffer, int count)
        {
            for (int offset = 0; offset < count;)
            {
                int read = stream.Read(buffer, offset, count - offset);
                if (read <= 0) throw new InvalidDataException("A ZIP entry failed its integrity check.");
                offset += read;
            }
        }

        private static void CopyPasswordEntry(Stream input, Stream output, ZipEntry entry, ref long totalBytes)
        {
            byte[] buffer = new byte[81920];
            Crc32 crc = new Crc32();
            long entryBytes = 0;
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
            {
                if (read > MaximumPasswordEntryBytes - entryBytes || read > MaximumPasswordTotalBytes - totalBytes)
                {
                    throw new InvalidDataException("The ZIP exceeds a password extraction size limit.");
                }

                entryBytes += read;
                totalBytes += read;
                crc.Update(new ArraySegment<byte>(buffer, 0, read));
                output.Write(buffer, 0, read);
            }

            // AES entries are checked by their authentication code as the stream ends; the others by CRC.
            if (entryBytes != entry.Size || (entry.AESKeySize == 0 && entry.Crc != crc.Value))
            {
                throw new InvalidDataException("A ZIP entry failed its integrity check.");
            }
        }

        private static string ResolveSourceDirectory(string sourceDirectory)
        {
            string sourceRoot = ResolveRequiredPath(sourceDirectory, "Source Directory");
            if (!Directory.Exists(sourceRoot))
            {
                throw new DirectoryNotFoundException($"The source directory was not found: '{sourceRoot}'.");
            }

            return sourceRoot;
        }

        private static string ResolveRequiredPath(string path, string parameterName)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new InvalidOperationException($"{parameterName} is required.");
            }

            return Path.GetFullPath(path.Trim());
        }

        private static string BuildEntryName(string sourceRoot, string path, string baseName)
        {
            string relativePath = Path.GetFullPath(path).Substring(EnsureTrailingSeparator(sourceRoot).Length);
            string entryName = string.IsNullOrEmpty(baseName)
                ? relativePath
                : Path.Combine(baseName, relativePath);

            return entryName.Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');
        }

        private static string ToZipDirectoryName(string entryName)
        {
            return entryName.TrimEnd('/', '\\').Replace('\\', '/') + "/";
        }

        private static string EnsureTrailingSeparator(string path)
        {
            string fullPath = Path.GetFullPath(path);
            return fullPath.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? fullPath
                : fullPath + Path.DirectorySeparatorChar;
        }

        private static bool IsReparsePoint(string path)
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint;
        }

        private static void TrySetLastWriteTime(string path, DateTimeOffset timestamp)
        {
            try
            {
                File.SetLastWriteTime(path, timestamp.LocalDateTime);
            }
            catch
            {
                // Timestamp preservation is best-effort only.
            }
        }

        private static void TryDeleteFile(string path)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                try
                {
                    File.Delete(path);
                }
                catch
                {
                    // Best-effort cleanup only.
                }
            }
        }

        private sealed class ExtractionTarget
        {
            internal ExtractionTarget(ZipArchiveEntry entry, string path, bool isDirectory)
            {
                Entry = entry;
                Path = path;
                IsDirectory = isDirectory;
            }

            internal ZipArchiveEntry Entry { get; }
            internal string Path { get; }
            internal bool IsDirectory { get; }
        }
    }

    internal sealed class ZipOperationResult
    {
        internal int FileCount { get; set; }
        internal int DirectoryCount { get; set; }
        internal long ZipLength { get; set; }
    }

    internal sealed class ZipBytesResult
    {
        internal ZipBytesResult(ZipOperationResult result, byte[] bytes)
        {
            Result = result;
            Bytes = bytes;
        }

        internal ZipOperationResult Result { get; }
        internal byte[] Bytes { get; }
    }
}
