using System.Text.Json;
using ByteVault;

Check("Snapshots share chunks and restore their own bytes", RestoreVersions);
Check("Failed verification leaves the destination untouched", RejectsCorruptChunk);
Check("Unreadable manifests and existing targets are rejected", RejectsInvalidInputs);
Check("Linked source entries cannot be included", RejectsLinkedSource);
Console.WriteLine("ByteVault checks complete.");

static void Check(string name, Action<string> run)
{
    string root = Directory.CreateTempSubdirectory("bytevault-check-").FullName;
    try
    {
        run(root);
        Console.WriteLine("PASS " + name);
    }
    catch (CheckSkipped error)
    {
        Console.WriteLine("SKIP " + name + " (" + error.Message + ")");
    }
    finally
    {
        Directory.Delete(root, recursive: true);
    }
}

static void RestoreVersions(string root)
{
    string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
    string store = Path.Combine(root, "store");
    var vault = new Vault(store, create: true);
    string assets = Directory.CreateDirectory(Path.Combine(source, "assets")).FullName;
    var stable = new byte[2 * Vault.ChunkSize];
    Array.Fill(stable, (byte)7, Vault.ChunkSize, Vault.ChunkSize);
    File.WriteAllBytes(Path.Combine(assets, "reference.bin"), stable);
    File.WriteAllBytes(Path.Combine(assets, "empty.txt"), []);
    File.WriteAllText(Path.Combine(source, "note.txt"), "draft");
    var before = vault.Snapshot(source, "Before");
    File.WriteAllText(Path.Combine(source, "note.txt"), "ready to ship");
    var after = vault.Snapshot(source, "After");

    var audit = vault.Audit().Totals;
    Require(audit.Snapshots == 2 && audit.Files == 6, "Expected two snapshots with three files each.");
    Require(audit.UniqueChunks == 4 && audit.StoredChunks == 4 && audit.MissingChunks == 0 && audit.MisSizedChunks == 0,
        "The two unchanged chunks must be stored once.");
    Require(audit.LogicalBytes - audit.ReferencedBytes == stable.Length, "Unexpected chunk reuse total.");
    Require(vault.Verify(before.Id) == before && vault.Verify(after.Id) == after, "Verification did not return both snapshots.");
    Require(vault.Detail(after.Id).Files.Single(file => file.Path == "assets/reference.bin").ChunkCount == 2,
        "Expected the audit detail to list both binary chunks.");

    string restoredBefore = Path.Combine(root, "before");
    string restoredAfter = Path.Combine(root, "after");
    vault.Restore(before.Id, restoredBefore);
    vault.Restore(after.Id, restoredAfter);
    Require(File.ReadAllText(Path.Combine(restoredBefore, "note.txt")) == "draft", "Earlier file content changed.");
    Require(File.ReadAllText(Path.Combine(restoredAfter, "note.txt")) == "ready to ship", "Latest file content changed.");
    Require(File.ReadAllBytes(Path.Combine(restoredAfter, "assets", "reference.bin")).SequenceEqual(stable),
        "Restored binary data differs.");
    Require(new FileInfo(Path.Combine(restoredAfter, "assets", "empty.txt")).Length == 0, "Empty file was not restored.");
}

static void RejectsCorruptChunk(string root)
{
    string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
    string store = Path.Combine(root, "store");
    var vault = new Vault(store, create: true);
    File.WriteAllBytes(Path.Combine(source, "a.bin"), [1, 2, 3]);
    var snapshot = vault.Snapshot(source, "Valid");
    string chunk = Directory.GetFiles(Path.Combine(store, "chunks")).Single();
    File.WriteAllBytes(chunk, [8, 9, 0]);

    Require(vault.Audit().Totals.MisSizedChunks == 0, "Same-size changes should pass metadata checks.");
    Reject<InvalidDataException>(() => vault.Verify(snapshot.Id));
    string destination = Path.Combine(root, "restore");
    Reject<InvalidDataException>(() => vault.Restore(snapshot.Id, destination));
    Require(!Directory.Exists(destination), "Corrupted data produced a restore destination.");
    Require(!Directory.EnumerateDirectories(root, ".bytevault-restore-*").Any(), "A temporary restore remained.");

    File.Delete(chunk);
    Require(vault.Audit().Totals.MissingChunks == 1, "The audit missed a missing chunk.");
}

static void RejectsInvalidInputs(string root)
{
    string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
    string store = Path.Combine(root, "store");
    var vault = new Vault(store, create: true);
    File.WriteAllText(Path.Combine(source, "note.txt"), "preserved");
    Reject<InvalidDataException>(() => vault.Snapshot(source, new string('x', 65)));
    var snapshot = vault.Snapshot(source, "Valid");
    Reject<IOException>(() => vault.Restore(snapshot.Id, source));
    Require(File.ReadAllText(Path.Combine(source, "note.txt")) == "preserved", "An existing target was modified.");

    string manifestFile = Path.Combine(store, "manifests", snapshot.Id + ".json");
    var manifest = vault.Load(snapshot.Id);
    manifest.Files[0] = manifest.Files[0] with { Path = new string('x', 121) };
    File.WriteAllText(manifestFile, JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    Reject<InvalidDataException>(() => vault.Load(snapshot.Id));
    Reject<ArgumentException>(() => vault.Load("invalid"));
}

static void RejectsLinkedSource(string root)
{
    string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
    string target = Path.Combine(root, "target.txt");
    File.WriteAllText(target, "fixture");
    try
    {
        File.CreateSymbolicLink(Path.Combine(source, "linked.txt"), target);
    }
    catch (Exception error) when (OperatingSystem.IsWindows() &&
        (error is IOException or UnauthorizedAccessException))
    {
        throw new CheckSkipped("Windows symbolic link privileges unavailable");
    }
    var vault = new Vault(Path.Combine(root, "store"), create: true);
    Reject<InvalidDataException>(() => vault.Snapshot(source, "Linked source"));
    Require(vault.List().Length == 0, "A rejected source produced a manifest.");
}

static void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException("Expected " + typeof(T).Name + ".");
}

static void Require(bool value, string reason)
{
    if (!value) throw new InvalidOperationException(reason);
}

sealed class CheckSkipped(string reason) : Exception(reason);
