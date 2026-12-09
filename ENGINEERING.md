# Engineering walkthrough

## Reproduce the comparison

Use the [README setup](README.md) to start the bundled demo and run the checks.

Create both demo snapshots, select the newer one, and restore it into an empty directory. Compare hashes and inspect reused chunks.

## Verify the result

Matching restore hashes verify content. Reused bytes reflect identical chunks, while a checksum failure must block restoration before exposing a completed destination.

## Explain the tradeoff

Fixed-size chunks keep offsets simple. Insertions near the start of a file can shift later chunk boundaries, making content-defined chunking a useful comparison.
