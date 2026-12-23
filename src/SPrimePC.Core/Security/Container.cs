using System.Security.Cryptography;
using System.Text;

namespace SPrimePC.Core.Security;

public readonly record struct Progress(double Fraction, string Text);

/// <summary>Packs a file or folder into one encrypted .splock file and back.</summary>
public static class Container
{
    public const string Extension = ".splock";

    sealed record Entry(string Relative, bool IsFolder, long Length, FileAttributes Attributes, long Created, long Modified);

    // Only plain attributes are kept; anything else is meaningless on the restored copy.
    const FileAttributes Kept = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive;
    const FileAttributes NotLocal = FileAttributes.ReparsePoint | FileAttributes.Offline | (FileAttributes)0x400000;

    /// <summary>
    /// Encrypts <paramref name="source"/> and removes the original. The original is only touched after the
    /// encrypted copy has been read back and compared, so an interruption at any point leaves a full copy.
    /// </summary>
    /// <returns>Path of originals that could not be fully deleted, or null when everything was removed.</returns>
    public static string? Lock(string source, string container, byte[] masterKey, WrappedKey recovery,
        IProgress<Progress>? progress = null, CancellationToken ct = default)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        if (File.Exists(container)) throw new IOException("A locked copy already exists: " + container);
        var entries = List(source);
        var total = Math.Max(1, entries.Sum(e => e.Length));
        RequireSpace(container, total + total / 100 + 10_000_000);

        var part = container + ".part-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            var hashes = WritePart(source, part, entries, masterKey, recovery, total, progress, ct);
            Verify(part, entries, hashes, masterKey, total, progress, ct);
            File.Move(part, container);
        }
        catch
        {
            TryDeleteFile(part);
            throw;
        }

        // Moving first proves nothing has the originals open, and stops anyone writing to them.
        var old = source + ".old-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            Move(source, old);
        }
        catch (Exception e)
        {
            TryDeleteFile(container);
            throw new IOException("Something in this folder is open in another program. Close it and try again. Nothing was changed.", e);
        }
        if (!Unchanged(entries, List(old)))
        {
            Move(old, source);
            TryDeleteFile(container);
            throw new IOException("Files changed while locking. Nothing was changed. Please try again.");
        }
        progress?.Report(new(1, "Removing originals"));
        return DeleteTree(old) ? null : old;
    }

    /// <summary>Restores a container next to itself and deletes it. Returns the restored path.</summary>
    public static string Unlock(string container, string target, byte[] masterKey,
        IProgress<Progress>? progress = null, CancellationToken ct = default)
    {
        var size = Math.Max(1, new FileInfo(container).Length);
        RequireSpace(target, size + 10_000_000);
        var temp = target + ".opening-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            Directory.CreateDirectory(temp);
            bool isFolder;
            using (var file = File.OpenRead(container))
            using (var reader = Open(file, masterKey))
            {
                isFolder = reader.ReadBoolean();
                var folders = new List<Entry>();
                ForEach(reader, entry =>
                {
                    ct.ThrowIfCancellationRequested();
                    var path = Inside(temp, entry.Relative);
                    if (entry.IsFolder) { Directory.CreateDirectory(path); folders.Add(entry); return; }
                    using (var output = new FileStream(path, FileMode.CreateNew))
                    {
                        Copy(reader.BaseStream, output, entry.Length, null, n =>
                            progress?.Report(new(Math.Min(1, (double)file.Position / size), entry.Relative)), ct);
                        output.Flush(flushToDisk: true); // the container is deleted right after this
                    }
                    Stamp(new FileInfo(path), entry);
                });
                // Folder dates last, because creating files inside them changes the dates.
                foreach (var folder in Enumerable.Reverse(folders)) Stamp(new DirectoryInfo(Inside(temp, folder.Relative)), folder);
            }
            target = FreeName(target);
            if (isFolder) Directory.Move(temp, target);
            else
            {
                File.Move(Directory.GetFiles(temp).Single(), target);
                Directory.Delete(temp);
            }
        }
        catch
        {
            if (Directory.Exists(temp)) DeleteTree(temp);
            throw;
        }
        TryDeleteFile(container);
        return target;
    }

    public static bool BelongsTo(string container, byte[] masterKey)
    {
        using var file = File.OpenRead(container);
        return SealedHeader.Read(file).KeyId.SequenceEqual(SealedHeader.IdOf(masterKey));
    }

    /// <summary>Gets the key of a container made on another install. Null when the recovery key is wrong.</summary>
    public static byte[]? KeyFromRecovery(string container, string recoveryKey)
    {
        using var file = File.OpenRead(container);
        return KeyWrap.Unwrap(SealedHeader.Read(file).Recovery, RecoveryKey.Normalize(recoveryKey));
    }

    static List<byte[]> WritePart(string source, string part, List<Entry> entries, byte[] masterKey, WrappedKey recovery,
        long total, IProgress<Progress>? progress, CancellationToken ct)
    {
        var hashes = new List<byte[]>();
        var isFolder = Directory.Exists(source);
        long done = 0;
        using var file = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
        var header = SealedHeader.Write(file, masterKey, recovery);
        using var sealing = new SealingStream(file, header.FileKey(masterKey), header.Hash);
        using var writer = new BinaryWriter(sealing, Encoding.UTF8, leaveOpen: true);
        writer.Write(isFolder);
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            writer.Write((byte)1);
            writer.Write(entry.Relative);
            writer.Write(entry.IsFolder);
            writer.Write(entry.Length);
            writer.Write((int)(entry.Attributes & Kept));
            writer.Write(entry.Created);
            writer.Write(entry.Modified);
            if (entry.IsFolder) continue;
            var path = isFolder ? Path.Combine(source, entry.Relative) : source;
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length != entry.Length) throw new IOException("File changed while locking: " + entry.Relative);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Copy(input, sealing, entry.Length, hash, n =>
                progress?.Report(new((done += n) * 0.6 / total, "Encrypting " + entry.Relative)), ct);
            hashes.Add(hash.GetHashAndReset());
        }
        writer.Write((byte)0);
        writer.Flush();
        sealing.Complete();
        file.Flush(flushToDisk: true);
        return hashes;
    }

    static void Verify(string part, List<Entry> entries, List<byte[]> hashes, byte[] masterKey, long total,
        IProgress<Progress>? progress, CancellationToken ct)
    {
        using var file = File.OpenRead(part);
        using var reader = Open(file, masterKey);
        reader.ReadBoolean();
        int seen = 0, files = 0;
        long done = 0;
        ForEach(reader, entry =>
        {
            var expected = entries[seen++];
            var same = entry == expected with { Attributes = expected.Attributes & Kept };
            if (same && !entry.IsFolder)
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                Copy(reader.BaseStream, Stream.Null, entry.Length, hash, n =>
                    progress?.Report(new(0.6 + (done += n) * 0.4 / total, "Checking " + entry.Relative)), ct);
                same = hash.GetHashAndReset().SequenceEqual(hashes[files++]);
            }
            if (!same) throw new InvalidDataException("The encrypted copy did not match the original. Nothing was changed.");
        });
        if (seen != entries.Count) throw new InvalidDataException("The encrypted copy is incomplete. Nothing was changed.");
    }

    // Names of single files and the archive attribute change with the move itself, so only size and dates count.
    static bool Unchanged(List<Entry> before, List<Entry> after) =>
        before.Count == after.Count && before.Zip(after).All(p =>
            p.First.Length == p.Second.Length && p.First.Modified == p.Second.Modified &&
            p.First.IsFolder == p.Second.IsFolder && (before.Count == 1 || p.First.Relative == p.Second.Relative));

    static BinaryReader Open(Stream file, byte[] masterKey)
    {
        var header = SealedHeader.Read(file);
        if (!header.KeyId.SequenceEqual(SealedHeader.IdOf(masterKey)))
            throw new UnauthorizedAccessException("This file was locked with a different key.");
        return new BinaryReader(new OpeningStream(file, header.FileKey(masterKey), header.Hash), Encoding.UTF8);
    }

    static void ForEach(BinaryReader reader, Action<Entry> action)
    {
        while (reader.ReadByte() == 1)
            action(new Entry(reader.ReadString(), reader.ReadBoolean(), reader.ReadInt64(),
                (FileAttributes)reader.ReadInt32(), reader.ReadInt64(), reader.ReadInt64()));
    }

    static List<Entry> List(string source)
    {
        if (File.Exists(source)) return [ToEntry(new FileInfo(source), Path.GetFileName(source))];
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0 };
        // Links are rejected before recursion matters, because ToEntry throws on the first one.
        return [.. new DirectoryInfo(source).EnumerateFileSystemInfos("*", options)
            .Select(i => ToEntry(i, Path.GetRelativePath(source, i.FullName)))
            .OrderBy(e => e.Relative, StringComparer.Ordinal)];
    }

    static Entry ToEntry(FileSystemInfo info, string relative)
    {
        if ((info.Attributes & NotLocal) != 0)
            throw new IOException($"\"{relative}\" is a link or a cloud-only file, so this can't be encrypted safely.");
        // Folder dates and attributes shift on their own, so they are not part of the change check.
        return info is FileInfo f
            ? new Entry(relative, false, f.Length, f.Attributes, f.CreationTimeUtc.Ticks, f.LastWriteTimeUtc.Ticks)
            : new Entry(relative, true, 0, info.Attributes & Kept, 0, 0);
    }

    static void Stamp(FileSystemInfo info, Entry entry)
    {
        if (!entry.IsFolder)
        {
            info.CreationTimeUtc = new DateTime(entry.Created, DateTimeKind.Utc);
            info.LastWriteTimeUtc = new DateTime(entry.Modified, DateTimeKind.Utc);
        }
        if (entry.Attributes != 0) info.Attributes = entry.Attributes;
    }

    static void Copy(Stream input, Stream output, long length, IncrementalHash? hash, Action<int> copied, CancellationToken ct)
    {
        var buffer = new byte[1 << 18];
        while (length > 0)
        {
            ct.ThrowIfCancellationRequested();
            var n = input.Read(buffer, 0, (int)Math.Min(buffer.Length, length));
            if (n == 0) throw new EndOfStreamException("A file ended earlier than expected.");
            hash?.AppendData(buffer, 0, n);
            output.Write(buffer, 0, n);
            length -= n;
            copied(n);
        }
    }

    static string Inside(string root, string relative)
    {
        var full = Path.GetFullPath(Path.Combine(root, relative));
        return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? full : throw new InvalidDataException("The locked file contains an unsafe path.");
    }

    static string FreeName(string path)
    {
        if (!Path.Exists(path)) return path;
        var folder = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 1; ; i++)
        {
            var candidate = Path.Combine(folder, $"{name} (restored{(i == 1 ? "" : " " + i)}){ext}");
            if (!Path.Exists(candidate)) return candidate;
        }
    }

    static void RequireSpace(string path, long bytes)
    {
        var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace;
        if (free < bytes)
            throw new IOException($"Not enough free space: about {Sizes.Format(bytes)} is needed and {Sizes.Format(free)} is free.");
    }

    static void Move(string from, string to)
    {
        if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to);
    }

    static bool DeleteTree(string path)
    {
        try
        {
            if (File.Exists(path)) { File.SetAttributes(path, FileAttributes.Normal); File.Delete(path); return true; }
            foreach (var info in new DirectoryInfo(path).EnumerateFileSystemInfos("*",
                         new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
                if ((info.Attributes & FileAttributes.ReadOnly) != 0) info.Attributes &= ~FileAttributes.ReadOnly;
            Directory.Delete(path, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    static void TryDeleteFile(string path)
    {
        try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
