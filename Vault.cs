using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ByteVault;

public sealed record SnapshotFile(string Path, long Bytes, List<string> Chunks);
public sealed record Manifest(int Format, string Id, string Label, DateTimeOffset CreatedUtc, int ChunkSizeBytes, List<SnapshotFile> Files);
public sealed record SnapshotSummary(string Id, string Label, DateTimeOffset CreatedUtc, int FileCount, long LogicalBytes, int UniqueChunks);

public sealed partial class Vault
{
    public const int ChunkSize = 64 * 1024;
    private const int MaxFiles = 256;
    private const long MaxSnapshotBytes = 64 * 1024 * 1024;
    private const int MaxManifestBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions DiskJson = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 16,
        WriteIndented = true
    };

    private readonly string root;
    private readonly string chunks;
    private readonly string manifests;

    public Vault(string root, bool create = false)
    {
        this.root = Path.GetFullPath(root);
        chunks = Path.Combine(this.root, "chunks");
        manifests = Path.Combine(this.root, "manifests");
        foreach (string folder in new[] { this.root, chunks, manifests })
        {
            VaultPaths.NoLinkedAncestors(folder);
            if (create) Directory.CreateDirectory(folder);
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Missing vault directory: " + folder);
        }
    }

    public SnapshotSummary Snapshot(string sourcePath, string label)
    {
        ValidateLabel(label);
        string source = Path.GetFullPath(sourcePath);
        VaultPaths.NoLinkedAncestors(source);
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException("The source directory does not exist.");
        if (VaultPaths.Contains(source, root) || VaultPaths.Contains(root, source))
            throw new ArgumentException("The source and vault must be separate directories.");

        string[] files = SourceFiles(source);
        var written = new HashSet<string>(StringComparer.Ordinal);
        var listed = new List<SnapshotFile>();
        var buffer = new byte[ChunkSize];
        long total = 0;
        foreach (string relative in files)
        {
            string path = VaultPaths.Into(source, relative);
            VaultPaths.RejectLink(path);
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var hashes = new List<string>();
            long bytes = 0;
            int count;
            while ((count = file.ReadAtLeast(buffer, buffer.Length, false)) > 0)
            {
                total += count;
                if (total > MaxSnapshotBytes) throw new InvalidDataException("A snapshot is limited to 64 MiB.");
                bytes += count;
                var payload = buffer.AsSpan(0, count);
                string hash = Convert.ToHexStringLower(SHA256.HashData(payload));
                if (written.Add(hash)) StoreChunk(hash, payload);
                hashes.Add(hash);
            }
            listed.Add(new SnapshotFile(relative, bytes, hashes));
        }

        var manifest = new Manifest(1, Guid.NewGuid().ToString("N"), label, DateTimeOffset.UtcNow, ChunkSize, listed);
        byte[] document = JsonSerializer.SerializeToUtf8Bytes(manifest, DiskJson);
        if (document.Length > MaxManifestBytes) throw new InvalidDataException("The manifest is larger than 1 MiB.");
        WriteAtomic(ManifestPath(manifest.Id), document);
        return Summary(manifest);
    }

    private static string[] SourceFiles(string source)
    {
        var visited = new Stack<string>();
        visited.Push(source);
        var files = new List<string>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int entries = 0;
        while (visited.TryPop(out string? folder))
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(folder))
            {
                if (++entries > 4096) throw new InvalidDataException("A source supports up to 4,096 directory entries.");
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                    throw new InvalidDataException("Unsupported linked or device entry: " + path);
                string relative = Path.GetRelativePath(source, path).Replace(Path.DirectorySeparatorChar, '/');
                VaultPaths.ValidateRelative(relative);
                if (!paths.Add(relative)) throw new InvalidDataException("Two entries differ only by case: " + relative);
                if ((attributes & FileAttributes.Directory) != 0) visited.Push(path);
                else if (files.Count >= MaxFiles) throw new InvalidDataException("A snapshot is limited to 256 files.");
                else files.Add(relative);
            }
        }
        return files.Order(StringComparer.Ordinal).ToArray();
    }

    private void StoreChunk(string hash, ReadOnlySpan<byte> payload)
    {
        string target = ChunkPath(hash);
        if (!VaultPaths.HasEntry(target))
        {
            try { WriteAtomic(target, payload); return; }
            catch (IOException) when (VaultPaths.HasEntry(target)) { }
        }
        ReadChunk(hash, payload.Length, new byte[payload.Length]);
    }

    private static void WriteAtomic(string target, ReadOnlySpan<byte> bytes)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(target)!, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, target);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public Manifest Load(string id)
    {
        if (!SnapshotId().IsMatch(id)) throw new ArgumentException("Use a 32-character snapshot ID.");
        string path = ManifestPath(id);
        if (!VaultPaths.HasEntry(path)) throw new FileNotFoundException("Snapshot " + id + " does not exist.");
        VaultPaths.RejectLink(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > MaxManifestBytes) throw new InvalidDataException("The manifest is larger than 1 MiB.");
        var document = new byte[(int)file.Length];
        file.ReadExactly(document);
        try
        {
            var manifest = JsonSerializer.Deserialize<Manifest>(document, DiskJson);
            if (manifest is null || manifest.Id != id || manifest.Format != 1 ||
                manifest.ChunkSizeBytes != ChunkSize || manifest.CreatedUtc == default || manifest.Files is null ||
                manifest.Files.Count > MaxFiles)
                throw new InvalidDataException("Invalid snapshot manifest.");
            ValidateLabel(manifest.Label);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var directories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var expected = new Dictionary<string, int>(StringComparer.Ordinal);
            long total = 0;
            foreach (SnapshotFile entry in manifest.Files)
            {
                if (entry is null || entry.Bytes < 0 || entry.Bytes > MaxSnapshotBytes || entry.Chunks is null ||
                    entry.Chunks.Count != (entry.Bytes + ChunkSize - 1) / ChunkSize)
                    throw new InvalidDataException("Invalid snapshot file entry.");
                VaultPaths.ValidateRelative(entry.Path);
                if (!names.Add(entry.Path)) throw new InvalidDataException("Duplicate manifest path: " + entry.Path);
                int slash = entry.Path.LastIndexOf('/');
                while (slash >= 0)
                {
                    string directory = entry.Path[..slash];
                    if (directories.TryGetValue(directory, out string? prior) && prior != directory)
                        throw new InvalidDataException("Conflicting directory names in the manifest.");
                    directories[directory] = directory;
                    slash = directory.LastIndexOf('/');
                }
                total += entry.Bytes;
                if (total > MaxSnapshotBytes) throw new InvalidDataException("A snapshot is limited to 64 MiB.");
                AddSizes(entry, expected);
            }
            if (names.Overlaps(directories.Keys)) throw new InvalidDataException("A manifest path is both a file and directory.");
            return manifest;
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Invalid snapshot manifest JSON.", error);
        }
    }

    private static void AddSizes(SnapshotFile entry, Dictionary<string, int> expected)
    {
        for (int index = 0; index < entry.Chunks.Count; index++)
        {
            string hash = entry.Chunks[index];
            int count = (int)Math.Min(ChunkSize, entry.Bytes - (long)index * ChunkSize);
            if (hash is null || !ChunkId().IsMatch(hash)) throw new InvalidDataException("Invalid chunk hash in the manifest.");
            if (expected.TryGetValue(hash, out int previous) && previous != count)
                throw new InvalidDataException("Inconsistent lengths for a shared chunk.");
            expected[hash] = count;
        }
    }

    private static void ValidateLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label) || label.Length > 64 || label.Any(char.IsControl))
            throw new InvalidDataException("A label must contain 1 to 64 printable characters.");
    }

    private string ChunkPath(string hash) => Path.Combine(chunks, hash);
    private string ManifestPath(string id) => Path.Combine(manifests, id + ".json");

    [GeneratedRegex(@"\A[0-9a-f]{32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SnapshotId();

    [GeneratedRegex(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ChunkId();
}
