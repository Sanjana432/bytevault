using System.Text.Json;
using ByteVault;

internal static class Program
{
    private static readonly JsonSerializerOptions ConsoleJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static int Main(string[] args)
    {
        try
        {
            switch (args)
            {
                case ["snapshot", var store, var source]:
                    Print(new Vault(store, create: true).Snapshot(source, "Snapshot"));
                    break;
                case ["snapshot", var store, var source, var label]:
                    Print(new Vault(store, create: true).Snapshot(source, label));
                    break;
                case ["list", var store]:
                    Print(new Vault(store).List());
                    break;
                case ["verify", var store, var snapshot]:
                    Print(new Vault(store).Verify(snapshot));
                    break;
                case ["restore", var store, var snapshot, var destination]:
                    Print(new Vault(store).Restore(snapshot, destination));
                    break;
                case ["demo", var destination]:
                    Demo(destination);
                    break;
                case ["serve", var store]:
                    Serve(new Vault(store), 8200);
                    break;
                case ["serve", var store, var portText] when int.TryParse(portText, out int port) && port is >= 1 and <= 65535:
                    Serve(new Vault(store), port);
                    break;
                default:
                    Console.Error.WriteLine("""
                        Usage: ByteVault snapshot STORE SOURCE [LABEL]
                               ByteVault list STORE
                               ByteVault verify STORE SNAPSHOT
                               ByteVault restore STORE SNAPSHOT NEW_DIRECTORY
                               ByteVault demo EMPTY_WORKSPACE
                               ByteVault serve STORE [PORT]
                        """);
                    return 2;
            }
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            Console.Error.WriteLine("ByteVault: " + error.Message);
            return 1;
        }
    }

    private static void Serve(Vault vault, int port)
    {
        var application = WebApplication.CreateSlimBuilder().Build();
        application.Use(async (context, next) =>
        {
            context.Response.Headers["Cache-Control"] = "no-store";
            context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; frame-ancestors 'none'; base-uri 'none'";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            await next(context);
        });
        application.UseDefaultFiles();
        application.UseStaticFiles();
        application.MapGet("/api/audit", () => Request(vault.Audit));
        application.MapGet("/api/snapshots/{id}", (string id) => Request(() => vault.Detail(id)));
        application.Run("http://127.0.0.1:" + port);
    }

    private static IResult Request<T>(Func<T> action)
    {
        try { return Results.Json(action()); }
        catch (FileNotFoundException error) { return Results.Json(new { error = error.Message }, statusCode: 404); }
        catch (ArgumentException error) { return Results.Json(new { error = error.Message }, statusCode: 400); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return Results.Json(new { error = error.Message }, statusCode: 422);
        }
    }

    private static void Demo(string path)
    {
        string home = Path.GetFullPath(path);
        VaultPaths.NoLinkedAncestors(home);
        if (Directory.Exists(home) && Directory.EnumerateFileSystemEntries(home).Any())
            throw new ArgumentException("Choose an empty demo workspace.");
        string source = Path.Combine(home, "source");
        string data = Path.Combine(source, "assets");
        string store = Path.Combine(home, "store");
        Directory.CreateDirectory(data);
        var asset = new byte[Vault.ChunkSize * 2];
        for (int index = 0; index < asset.Length; index++)
            asset[index] = (byte)(index + index / Vault.ChunkSize);
        File.WriteAllBytes(Path.Combine(data, "reference.bin"), asset);
        string notes = Path.Combine(source, "notes.txt");
        File.WriteAllText(notes, "Release checklist\nReview reference assets.\n");
        var vault = new Vault(store, create: true);
        SnapshotSummary first = vault.Snapshot(source, "Initial release");
        File.WriteAllText(notes, "Release checklist\nReview reference assets.\nSign off the checksums.\n");
        SnapshotSummary second = vault.Snapshot(source, "Updated checklist");
        Print(new { store, source, first, second, totals = vault.Audit().Totals });
    }

    private static void Print<T>(T value) => Console.WriteLine(JsonSerializer.Serialize(value, ConsoleJson));
}
