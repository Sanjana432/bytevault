# ByteVault

ByteVault snapshots small directories, reuses unchanged chunks across versions, and restores verified files to a new directory. Its read-only dashboard shows how much space the snapshots share and whether any referenced chunks are missing or have the wrong size.

## Run the sample

Install the .NET 10 SDK. From the repository root, create a fictional release archive.

~~~sh
dotnet run -- demo vault-demo
dotnet run -- serve vault-demo/store
~~~

The sample creates two versions of a folder containing a 128 KiB asset and a short checklist. Only the checklist changes, so both versions share the two asset chunks. Open [the snapshot audit](http://127.0.0.1:8200/) and select each version to inspect its files and chunk counts. The demo takes a new or empty destination.

## Archive your files

~~~sh
dotnet run -- snapshot ./store ./source "First release"
dotnet run -- list ./store
dotnet run -- verify ./store SNAPSHOT_ID
dotnet run -- restore ./store SNAPSHOT_ID ./new-output
~~~

Use a snapshot ID from the list. Start with a source directory separate from the vault. The restore parent must exist and the output directory must be new.

## Storage and recovery

The C# engine breaks regular files into 64 KiB chunks and names each chunk by its SHA-256 digest. It writes and flushes a temporary file in the chunk directory before publishing it with a rename. The manifest is published after all of its chunks are present. An interrupted run can leave unused chunks, which a later snapshot can reuse.

Verification reads each referenced chunk and checks both its length and digest. Restore verifies chunks while assembling the output in a temporary directory, then renames that directory to the requested destination. The dashboard reads sizes and existence from disk. Use the verify command to check the contents.

The ASP.NET Core interface binds to loopback and provides two read-only JSON endpoints.

| Route | Result |
|---|---|
| GET /api/audit | Storage totals and snapshot summaries |
| GET /api/snapshots/{id} | File paths, sizes, and chunk counts for one version |

## Limits

One snapshot supports up to 256 files and 64 MiB of file data. The archive saves regular file contents and relative paths. The tool rejects symbolic links, reparse points, and non-portable paths. It assumes a trusted archive on a local filesystem and a source directory that stays stable during capture. Permissions, timestamps, empty directories, encryption, remote replication, and pruning are outside this implementation.

## Checks

~~~sh
dotnet run --project tests/ByteVault.Checks.csproj
node --check wwwroot/app.js
~~~

The .NET checks use disposable directories to exercise chunk reuse, exact restore, content corruption, invalid metadata, existing targets, and linked entries. The GitHub workflow also restores the demo through the CLI and checks both HTTP endpoints and the dashboard.

[Engineering walkthrough](ENGINEERING.md) covers a reproducible comparison, the expected evidence, and the model boundary.
