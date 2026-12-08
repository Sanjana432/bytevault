using System.Security.Cryptography;

namespace ByteVault;

public sealed record VaultTotals(int Snapshots, int Files, long LogicalBytes, int UniqueChunks, long ReferencedBytes,
    int StoredChunks, long StoredBytes, int MissingChunks, int MisSizedChunks);
public sealed record AuditReport(int ChunkSizeBytes, VaultTotals Totals, SnapshotSummary[] Snapshots);
public sealed record FileSummary(string Path, long Bytes, int ChunkCount);
public sealed record SnapshotDetail(string Id, string Label, DateTimeOffset CreatedUtc, int FileCount, long LogicalBytes,
    int UniqueChunks, FileSummary[] Files);

public sealed partial class Vault
{
    public SnapshotSummary Verify(string id)
    {
        Manifest manifest = Load(id);
        var expected = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (SnapshotFile file in manifest.Files) AddSizes(file, expected);
        var buffer = new byte[ChunkSize];
        foreach (var (hash, count) in expected) ReadChunk(hash, count, buffer);
        return Summary(manifest);
    }

    public SnapshotSummary Restore(string id, string destination)
    {
        Manifest manifest = Load(id);
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        string parent = Path.GetDirectoryName(target) ?? throw new ArgumentException("Choose a new non-root directory.");
        VaultPaths.NoLinkedAncestors(parent);
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("The restore parent directory does not exist.");
        if (VaultPaths.HasEntry(target)) throw new IOException("The restore target must be a new directory.");
        if (VaultPaths.Contains(root, target)) throw new ArgumentException("Choose a restore target outside the vault.");

        string stage = Path.Combine(parent, ".bytevault-restore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            var buffer = new byte[ChunkSize];
            foreach (SnapshotFile entry in manifest.Files)
            {
                string targetFile = VaultPaths.Into(stage, entry.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
                using var file = new FileStream(targetFile, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                long remaining = entry.Bytes;
                foreach (string hash in entry.Chunks)
                {
                    int count = (int)Math.Min(ChunkSize, remaining);
                    ReadChunk(hash, count, buffer);
                    file.Write(buffer.AsSpan(0, count));
                    remaining -= count;
                }
                file.Flush(flushToDisk: true);
            }
            Directory.Move(stage, target);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
        return Summary(manifest);
    }

    private void ReadChunk(string hash, int count, Span<byte> buffer)
    {
        string path = ChunkPath(hash);
        if (!VaultPaths.HasEntry(path)) throw new InvalidDataException("Missing chunk " + hash + ".");
        VaultPaths.RejectLink(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length != count || file.ReadAtLeast(buffer[..count], count, false) != count ||
            file.ReadByte() != -1 || Convert.ToHexStringLower(SHA256.HashData(buffer[..count])) != hash)
            throw new InvalidDataException("Chunk failed integrity verification: " + hash + ".");
    }

    public SnapshotSummary[] List() => ReadManifests().Select(Summary).ToArray();

    private Manifest[] ReadManifests() => Directory.EnumerateFiles(manifests, "*.json")
        .Select(path => Load(Path.GetFileNameWithoutExtension(path)))
        .OrderByDescending(manifest => manifest.CreatedUtc).ThenBy(manifest => manifest.Id, StringComparer.Ordinal)
        .ToArray();

    private static SnapshotSummary Summary(Manifest manifest) => new(
        manifest.Id, manifest.Label, manifest.CreatedUtc, manifest.Files.Count,
        manifest.Files.Sum(file => file.Bytes),
        manifest.Files.SelectMany(file => file.Chunks).Distinct(StringComparer.Ordinal).Count());

    public SnapshotDetail Detail(string id)
    {
        Manifest manifest = Load(id);
        SnapshotSummary summary = Summary(manifest);
        return new SnapshotDetail(summary.Id, summary.Label, summary.CreatedUtc, summary.FileCount,
            summary.LogicalBytes, summary.UniqueChunks,
            manifest.Files.Select(file => new FileSummary(file.Path, file.Bytes, file.Chunks.Count)).ToArray());
    }

    public AuditReport Audit()
    {
        Manifest[] snapshots = ReadManifests();
        SnapshotSummary[] summaries = snapshots.Select(Summary).ToArray();
        var referenced = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var snapshot in snapshots)
            foreach (SnapshotFile file in snapshot.Files)
                AddSizes(file, referenced);

        var stored = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFiles(chunks))
        {
            string hash = Path.GetFileName(path);
            if (!ChunkId().IsMatch(hash)) continue;
            VaultPaths.RejectLink(path);
            stored.Add(hash, new FileInfo(path).Length);
        }
        var totals = new VaultTotals(summaries.Length, summaries.Sum(snapshot => snapshot.FileCount),
            summaries.Sum(snapshot => snapshot.LogicalBytes), referenced.Count,
            referenced.Values.Sum(size => (long)size), stored.Count, stored.Values.Sum(),
            referenced.Count(item => !stored.ContainsKey(item.Key)),
            referenced.Count(item => stored.TryGetValue(item.Key, out long size) && size != item.Value));
        return new AuditReport(ChunkSize, totals, summaries);
    }
}
