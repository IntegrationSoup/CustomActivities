using System.Linq;
using System.IO.Compression;
using ZipActivities.Runner;

namespace ZipActivities.Runner.Tests;

public sealed class ZipArchiveOperationsTests : IDisposable
{
    private readonly string testRoot = Path.Combine(Path.GetTempPath(), "ZipActivities.Runner.Tests", Guid.NewGuid().ToString("N"));

    public ZipArchiveOperationsTests()
    {
        Directory.CreateDirectory(testRoot);
    }

    [Fact]
    public void CreateFileAndExtractPreserveFilesSubdirectoriesAndEmptyDirectories()
    {
        string source = CreateSourceTree();
        string zipPath = Path.Combine(testRoot, "archive.zip");
        string destination = Path.Combine(testRoot, "extracted");

        ZipOperationResult created = ZipArchiveOperations.CreateFile(source, zipPath, includeBaseDirectory: false, overwriteExistingFile: false);
        ZipOperationResult extracted = ZipArchiveOperations.Extract(zipPath, destination, overwriteExistingFiles: false);

        Assert.Equal(2, created.FileCount);
        Assert.Equal(2, created.DirectoryCount);
        Assert.Equal(2, extracted.FileCount);
        Assert.True(Directory.Exists(Path.Combine(destination, "empty")));
        Assert.Equal("alpha", File.ReadAllText(Path.Combine(destination, "a.txt")));
        Assert.Equal(new byte[] { 0, 1, 2, 255 }, File.ReadAllBytes(Path.Combine(destination, "nested", "b.bin")));
    }

    [Fact]
    public void CreateBytesCanIncludeTheBaseDirectory()
    {
        string source = CreateSourceTree();

        ZipBytesResult result = ZipArchiveOperations.CreateBytes(source, includeBaseDirectory: true);

        using MemoryStream stream = new MemoryStream(result.Bytes);
        using ZipArchive archive = new ZipArchive(stream, ZipArchiveMode.Read);
        string prefix = new DirectoryInfo(source).Name + "/";
        Assert.Contains(archive.Entries, entry => entry.FullName == prefix + "a.txt");
        Assert.Contains(archive.Entries, entry => entry.FullName == prefix + "empty/");
    }

    [Fact]
    public void CreateFileExcludesItsOwnDestinationWhenDestinationIsInsideSource()
    {
        string source = CreateSourceTree();
        string zipPath = Path.Combine(source, "archive.zip");

        ZipArchiveOperations.CreateFile(source, zipPath, includeBaseDirectory: false, overwriteExistingFile: false);
        ZipArchiveOperations.CreateFile(source, zipPath, includeBaseDirectory: false, overwriteExistingFile: true);

        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        Assert.DoesNotContain(archive.Entries, entry => entry.FullName.EndsWith("archive.zip", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(archive.Entries, entry => entry.FullName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ExtractRejectsEntriesOutsideTheDestinationDirectory()
    {
        string zipPath = Path.Combine(testRoot, "unsafe.zip");
        using (ZipArchive archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            ZipArchiveEntry entry = archive.CreateEntry("../outside.txt");
            using StreamWriter writer = new StreamWriter(entry.Open());
            writer.Write("unsafe");
        }

        string destination = Path.Combine(testRoot, "destination");

        Assert.Throws<InvalidDataException>(() => ZipArchiveOperations.Extract(zipPath, destination, overwriteExistingFiles: true));
        Assert.False(File.Exists(Path.Combine(testRoot, "outside.txt")));
    }

    // Where "destination" and "DESTINATION" are two directories, the second is outside the first.
    [Fact]
    public void ExtractRejectsAnEntryInADirectoryThatDiffersOnlyInLetterCase()
    {
        string zipPath = Path.Combine(testRoot, "unsafe-case.zip");
        using (ZipArchive archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            ZipArchiveEntry entry = archive.CreateEntry("../DESTINATION/outside.txt");
            using StreamWriter writer = new StreamWriter(entry.Open());
            writer.Write("unsafe");
        }

        string destination = Path.Combine(testRoot, "destination");

        if (OperatingSystem.IsWindows())
        {
            // Windows names one directory both ways, so the entry stays inside the destination.
            ZipArchiveOperations.Extract(zipPath, destination, overwriteExistingFiles: true);
            Assert.Equal("unsafe", File.ReadAllText(Path.Combine(destination, "outside.txt")));
            return;
        }

        Assert.Throws<InvalidDataException>(() => ZipArchiveOperations.Extract(zipPath, destination, overwriteExistingFiles: true));
        Assert.False(Directory.Exists(Path.Combine(testRoot, "DESTINATION")));
    }

    [Fact]
    public void ExtractTreatsNamesThatDifferOnlyInLetterCaseAsTheFileSystemDoes()
    {
        string zipPath = Path.Combine(testRoot, "case.zip");
        using (ZipArchive archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            foreach (string name in new[] { "note.txt", "NOTE.txt" })
            {
                using StreamWriter writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(name);
            }
        }

        string destination = Path.Combine(testRoot, "destination");

        if (OperatingSystem.IsWindows())
        {
            // One file under two spellings cannot hold both entries.
            Assert.Throws<InvalidDataException>(() => ZipArchiveOperations.Extract(zipPath, destination, overwriteExistingFiles: true));
            return;
        }

        ZipOperationResult extracted = ZipArchiveOperations.Extract(zipPath, destination, overwriteExistingFiles: false);
        Assert.Equal(2, extracted.FileCount);
        Assert.Equal("note.txt", File.ReadAllText(Path.Combine(destination, "note.txt")));
        Assert.Equal("NOTE.txt", File.ReadAllText(Path.Combine(destination, "NOTE.txt")));
    }

    [Fact]
    public void CreateFileKeepsASourceFileWhoseNameDiffersFromTheArchiveOnlyInLetterCase()
    {
        // Windows cannot hold both files in one directory, and the test before this one covers the archive itself.
        if (OperatingSystem.IsWindows()) return;

        string source = CreateSourceTree();
        File.WriteAllText(Path.Combine(source, "ARCHIVE.zip"), "not the archive");
        string zipPath = Path.Combine(source, "archive.zip");

        ZipArchiveOperations.CreateFile(source, zipPath, includeBaseDirectory: false, overwriteExistingFile: false);

        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        Assert.Contains(archive.Entries, entry => entry.FullName == "ARCHIVE.zip");
        Assert.DoesNotContain(archive.Entries, entry => entry.FullName == "archive.zip");
    }

    [Fact]
    public void ExtractRequiresOverwriteBeforeReplacingAnExistingFile()
    {
        string source = CreateSourceTree();
        string zipPath = Path.Combine(testRoot, "archive.zip");
        string destination = Path.Combine(testRoot, "destination");
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(destination, "a.txt"), "existing");
        ZipArchiveOperations.CreateFile(source, zipPath, includeBaseDirectory: false, overwriteExistingFile: false);

        Assert.Throws<IOException>(() => ZipArchiveOperations.Extract(zipPath, destination, overwriteExistingFiles: false));

        ZipArchiveOperations.Extract(zipPath, destination, overwriteExistingFiles: true);
        Assert.Equal("alpha", File.ReadAllText(Path.Combine(destination, "a.txt")));
    }

    [Fact]
    public void PasswordArchiveUsesAes256AndPreservesBinaryAndEmptyFiles()
    {
        string source = CreateSourceTree();
        File.WriteAllBytes(Path.Combine(source, "empty.bin"), Array.Empty<byte>());
        string path = Path.Combine(testRoot, "encrypted.zip");
        const string password = "  synthetic-pässword  ";
        ZipArchiveOperations.CreateFile(source, path, false, false, password);
        using (var archive = new ICSharpCode.SharpZipLib.Zip.ZipFile(File.OpenRead(path)))
        {
            foreach (ICSharpCode.SharpZipLib.Zip.ZipEntry entry in archive)
                if (entry.IsFile) Assert.Equal(256, entry.AESKeySize);
        }
        string destination = Path.Combine(testRoot, "decrypted");
        ZipOperationResult result = ZipArchiveOperations.Extract(path, destination, false, password);
        Assert.Equal(3, result.FileCount);
        Assert.Equal(new byte[] { 0, 1, 2, 255 }, File.ReadAllBytes(Path.Combine(destination, "nested", "b.bin")));
        Assert.Empty(File.ReadAllBytes(Path.Combine(destination, "empty.bin")));
        Assert.True(Directory.Exists(Path.Combine(destination, "empty")));
    }

    [Fact]
    public void PasswordMessageCanIncludeBaseDirectory()
    {
        string source = CreateSourceTree();
        ZipBytesResult result = ZipArchiveOperations.CreateBytes(source, true, "synthetic-password");
        string path = Path.Combine(testRoot, "encrypted-message.zip");
        File.WriteAllBytes(path, result.Bytes);
        string destination = Path.Combine(testRoot, "decrypted-message");
        ZipArchiveOperations.Extract(path, destination, false, "synthetic-password");
        Assert.Equal("alpha", File.ReadAllText(Path.Combine(destination, "source", "a.txt")));
    }

    [Fact]
    public void WrongPasswordDoesNotReplaceExistingFileOrLeakSecret()
    {
        string source = CreateSourceTree();
        string path = Path.Combine(testRoot, "encrypted.zip");
        ZipArchiveOperations.CreateFile(source, path, false, false, "synthetic-correct-password");
        string destination = Path.Combine(testRoot, "destination");
        Directory.CreateDirectory(Path.Combine(destination, "nested"));
        byte[] original = new byte[] { 9, 8, 7 };
        File.WriteAllBytes(Path.Combine(destination, "nested", "b.bin"), original);
        var error = Assert.Throws<InvalidDataException>(() => ZipArchiveOperations.Extract(path, destination, true, "synthetic-wrong-password"));
        Assert.DoesNotContain("synthetic-wrong-password", error.ToString());
        Assert.DoesNotContain("synthetic-correct-password", error.ToString());
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(destination, "nested", "b.bin")));
        Assert.Empty(Directory.GetFiles(destination, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void EmptyEncryptedFileStillRequiresTheCorrectPassword()
    {
        string source = Path.Combine(testRoot, "source");
        Directory.CreateDirectory(source);
        File.WriteAllBytes(Path.Combine(source, "empty.bin"), Array.Empty<byte>());
        string path = Path.Combine(testRoot, "empty-encrypted.zip");
        ZipArchiveOperations.CreateFile(source, path, false, false, "synthetic-password");
        Assert.Throws<InvalidDataException>(() => ZipArchiveOperations.Extract(path, Path.Combine(testRoot, "wrong"), false, "synthetic-wrong-password"));
        ZipArchiveOperations.Extract(path, Path.Combine(testRoot, "correct"), false, "synthetic-password");
        Assert.Empty(File.ReadAllBytes(Path.Combine(testRoot, "correct", "empty.bin")));
    }

    [Fact]
    public void EmptyPasswordKeepsStandardZipFormat()
    {
        ZipBytesResult result = ZipArchiveOperations.CreateBytes(CreateSourceTree(), false, string.Empty);
        using var stream = new MemoryStream(result.Bytes);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        using Stream file = archive.GetEntry("nested/b.bin").Open();
        using var output = new MemoryStream();
        file.CopyTo(output);
        Assert.Equal(new byte[] { 0, 1, 2, 255 }, output.ToArray());
    }

    [Fact]
    public void CorruptAesAuthenticationDoesNotReplaceExistingFile()
    {
        string source = Path.Combine(testRoot, "source");
        Directory.CreateDirectory(source);
        File.WriteAllBytes(Path.Combine(source, "binary.bin"), new byte[] { 0, 255, 17 });
        string path = Path.Combine(testRoot, "corrupt-encrypted.zip");
        ZipArchiveOperations.CreateFile(source, path, false, false, "synthetic-password");
        byte[] bytes = File.ReadAllBytes(path);
        int central = FindCentralDirectory(bytes);
        int local = (int)BitConverter.ToUInt32(bytes, central + 42);
        int data = local + 30 + BitConverter.ToUInt16(bytes, local + 26) + BitConverter.ToUInt16(bytes, local + 28);
        int compressedLength = (int)BitConverter.ToUInt32(bytes, central + 20);
        bytes[data + compressedLength - 1] ^= 0x01;
        File.WriteAllBytes(path, bytes);
        string destination = Path.Combine(testRoot, "destination");
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(destination, "binary.bin"), "original");
        Assert.Throws<InvalidDataException>(() => ZipArchiveOperations.Extract(path, destination, true, "synthetic-password"));
        Assert.Equal("original", File.ReadAllText(Path.Combine(destination, "binary.bin")));
        Assert.Empty(Directory.GetFiles(destination, "*.tmp"));
    }

    [Fact]
    public void PasswordExtractionRejectsOversizedDeclaredEntryBeforeCreatingDestination()
    {
        string path = Path.Combine(testRoot, "oversized.zip");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create)) archive.CreateEntry("oversized.bin");
        byte[] bytes = File.ReadAllBytes(path);
        int central = FindCentralDirectory(bytes);
        BitConverter.GetBytes((uint)(ZipArchiveOperations.MaximumPasswordEntryBytes + 1)).CopyTo(bytes, central + 24);
        File.WriteAllBytes(path, bytes);
        string destination = Path.Combine(testRoot, "destination");
        var error = Assert.Throws<InvalidDataException>(() => ZipArchiveOperations.Extract(path, destination, false, "synthetic-password"));
        Assert.Contains("size limit", error.Message);
        Assert.False(Directory.Exists(destination));
    }

    [Fact]
    public void PasswordExtractionAcceptsLegacyZipCrypto()
    {
        string path = Path.Combine(testRoot, "legacy-encrypted.zip");
        using (var output = new ICSharpCode.SharpZipLib.Zip.ZipOutputStream(File.Create(path)) { Password = "synthetic-password" })
        {
            output.PutNextEntry(new ICSharpCode.SharpZipLib.Zip.ZipEntry("binary.bin"));
            output.Write(new byte[] { 0, 255, 17 }, 0, 3);
            output.CloseEntry();
        }
        string destination = Path.Combine(testRoot, "legacy-extracted");
        ZipArchiveOperations.Extract(path, destination, false, "synthetic-password");
        Assert.Equal(new byte[] { 0, 255, 17 }, File.ReadAllBytes(Path.Combine(destination, "binary.bin")));
    }

    [Fact]
    public void PasswordExtractionRejectsTraversalBeforeWritingFiles()
    {
        string path = Path.Combine(testRoot, "unsafe-encrypted.zip");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create)) archive.CreateEntry("../outside.txt");
        string destination = Path.Combine(testRoot, "destination");
        Assert.Throws<InvalidDataException>(() => ZipArchiveOperations.Extract(path, destination, false, "synthetic-password"));
        Assert.False(Directory.Exists(destination));
    }

    [Fact]
    public void AesAuthenticationIsCheckedWhenTheEncryptedDataEndsOnABufferBoundary()
    {
        // A level-0 Deflate entry of 4,091 bytes is one stored block of exactly 4,096 bytes, where the
        // library's stream can end without reading the authentication code.
        string path = Path.Combine(testRoot, "boundary.zip");
        byte[] content = new byte[4091];
        new Random(4091).NextBytes(content);
        using (var output = new ICSharpCode.SharpZipLib.Zip.ZipOutputStream(File.Create(path)) { Password = "synthetic-password" })
        {
            output.SetLevel(0);
            output.PutNextEntry(new ICSharpCode.SharpZipLib.Zip.ZipEntry("boundary.bin") { AESKeySize = 256, Size = content.Length });
            output.Write(content, 0, content.Length);
            output.CloseEntry();
        }
        byte[] bytes = File.ReadAllBytes(path);
        int central = FindCentralDirectory(bytes);
        int local = (int)BitConverter.ToUInt32(bytes, central + 42);
        int data = local + 30 + BitConverter.ToUInt16(bytes, local + 26) + BitConverter.ToUInt16(bytes, local + 28);
        int compressedLength = (int)BitConverter.ToUInt32(bytes, central + 20);
        Assert.Equal(16 + 2 + 4096 + 10, compressedLength);
        ZipArchiveOperations.Extract(path, Path.Combine(testRoot, "intact"), false, "synthetic-password");
        Assert.Equal(content, File.ReadAllBytes(Path.Combine(testRoot, "intact", "boundary.bin")));

        bytes[data + compressedLength - 1] ^= 0x01;
        File.WriteAllBytes(path, bytes);
        string destination = Path.Combine(testRoot, "destination");
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(destination, "boundary.bin"), "original");
        Assert.Throws<InvalidDataException>(() => ZipArchiveOperations.Extract(path, destination, true, "synthetic-password"));
        Assert.Equal("original", File.ReadAllText(Path.Combine(destination, "boundary.bin")));
        Assert.Empty(Directory.GetFiles(destination, "*.tmp"));
    }

    [Fact]
    public void AesAuthenticationReadsTheEntryTheReaderDecryptsWhenTheZipIsPrefixed()
    {
        string path = Path.Combine(testRoot, "boundary.zip");
        byte[] content = new byte[4091];
        new Random(4091).NextBytes(content);
        using (var output = new ICSharpCode.SharpZipLib.Zip.ZipOutputStream(File.Create(path)) { Password = "synthetic-password" })
        {
            output.SetLevel(0);
            output.PutNextEntry(new ICSharpCode.SharpZipLib.Zip.ZipEntry("boundary.bin") { AESKeySize = 256, Size = content.Length });
            output.Write(content, 0, content.Length);
            output.CloseEntry();
        }
        byte[] zip = File.ReadAllBytes(path);
        int central = FindCentralDirectory(zip);
        int data = 30 + BitConverter.ToUInt16(zip, 26) + BitConverter.ToUInt16(zip, 28);
        int compressedLength = (int)BitConverter.ToUInt32(zip, central + 20);

        // A valid ZIP after unrelated bytes, such as a self-extracting stub, still extracts.
        string prefixed = Path.Combine(testRoot, "prefixed.zip");
        File.WriteAllBytes(prefixed, new byte[100].Concat(zip).ToArray());
        ZipArchiveOperations.Extract(prefixed, Path.Combine(testRoot, "prefixed-out"), false, "synthetic-password");
        Assert.Equal(content, File.ReadAllBytes(Path.Combine(testRoot, "prefixed-out", "boundary.bin")));

        // An intact copy of the entry in front, and the real entry's encrypted data changed.
        byte[] tampered = (byte[])zip.Clone();
        tampered[data + 16 + 2 + 100] ^= 0x01;
        string disguised = Path.Combine(testRoot, "disguised.zip");
        File.WriteAllBytes(disguised, zip.Take(data + compressedLength).Concat(tampered).ToArray());
        string destination = Path.Combine(testRoot, "destination");
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(destination, "boundary.bin"), "original");
        Assert.Throws<InvalidDataException>(() => ZipArchiveOperations.Extract(disguised, destination, true, "synthetic-password"));
        Assert.Equal("original", File.ReadAllText(Path.Combine(destination, "boundary.bin")));
    }

    [Fact]
    public void PasswordArchiveNeverUsesZipCryptoForDirectories()
    {
        string path = Path.Combine(testRoot, "folders.zip");
        ZipArchiveOperations.CreateFile(CreateSourceTree(), path, true, false, "synthetic-password");
        int directories = 0;
        using (var archive = new ICSharpCode.SharpZipLib.Zip.ZipFile(File.OpenRead(path)))
        {
            foreach (ICSharpCode.SharpZipLib.Zip.ZipEntry entry in archive)
            {
                if (entry.IsDirectory) { directories++; Assert.False(entry.IsCrypted, entry.Name + " is encrypted"); }
                else Assert.Equal(256, entry.AESKeySize);
            }
        }
        Assert.Equal(3, directories);
        ZipArchiveOperations.Extract(path, Path.Combine(testRoot, "out"), false, "synthetic-password");
        Assert.True(Directory.Exists(Path.Combine(testRoot, "out", "source", "empty")));
    }

    [Fact]
    public void PasswordExtractionKeepsAnExistingFilesPermissions()
    {
        if (OperatingSystem.IsWindows()) return;
        string path = Path.Combine(testRoot, "private.zip");
        ZipArchiveOperations.CreateFile(CreateSourceTree(), path, false, false, "synthetic-password");
        string destination = Path.Combine(testRoot, "destination");
        Directory.CreateDirectory(destination);
        string existing = Path.Combine(destination, "a.txt");
        File.WriteAllText(existing, "private");
        File.SetUnixFileMode(existing, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        ZipArchiveOperations.Extract(path, destination, true, "synthetic-password");
        Assert.Equal("alpha", File.ReadAllText(existing));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(existing));
    }

    private static int FindCentralDirectory(byte[] bytes)
    {
        for (int index = 0; index < bytes.Length - 4; index++)
            if (bytes[index] == 0x50 && bytes[index + 1] == 0x4B && bytes[index + 2] == 0x01 && bytes[index + 3] == 0x02) return index;
        throw new InvalidOperationException("Synthetic ZIP has no central directory.");
    }

    public void Dispose()
    {
        if (Directory.Exists(testRoot))
        {
            Directory.Delete(testRoot, recursive: true);
        }
    }

    private string CreateSourceTree()
    {
        string source = Path.Combine(testRoot, "source");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(Path.Combine(source, "nested"));
        Directory.CreateDirectory(Path.Combine(source, "empty"));
        File.WriteAllText(Path.Combine(source, "a.txt"), "alpha");
        File.WriteAllBytes(Path.Combine(source, "nested", "b.bin"), new byte[] { 0, 1, 2, 255 });
        return source;
    }
}
