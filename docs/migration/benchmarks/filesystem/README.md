# Linux native transaction staging

The sample compares two guarded POSIX filesystem candidates for a dry-run
transaction. The first synchronizes every staged file to disk. The second
synchronizes files used for recovery and protected publication, while
disposable staging copies are flushed for readback without a disk sync.
Both candidates verify the copied content against the complete original
fingerprint.

The fixture contains 384 files of 4,096 bytes each in 24 nested directories.
Both candidates run the same `--inspect-project-transaction` dry run, including
process startup, source inspection, copying, verification, and cleanup. The
first trial per candidate warms the filesystem cache and is excluded from the
median. The following five trials alternate candidate order. The harness
checks complete copy counts and matching fingerprints before reporting.

| Candidate | Median end-to-end | Staged files | Total staged bytes |
|---|---:|---:|---:|
| Synchronize every copy | 457.563 ms | 384 | 1,572,864 |
| Synchronize recovery and publication files | 206.246 ms | 384 | 1,572,864 |

Environment was Debian 13, Linux 6.18.64 x86-64, overlayfs in the shared
workspace, .NET SDK 11.0.101 and runtime packs 11.0.1, Release Native AOT. The
reported time includes filesystem and startup variation. These samples
measure dry-run work and make no power-loss or cross-platform performance claim.
The separate native compatibility test verifies recovery after the writer
process is killed.

Run [measure.py](measure.py) with the two published contract executables in
candidate order. To build the synchronize-every-copy candidate, change
`CopyVerifiedPosix` to call `output.Flush(flushToDisk: true)` and publish again
in an isolated checkout. The sample predates the final native shim and the
replacement recheck, which were tested independently.

```sh
python3 docs/migration/benchmarks/filesystem/measure.py \
  /path/to/sync-all/CoreContracts /path/to/bounded-sync/CoreContracts
```

[Raw Linux x64 samples](sample-linux-x64.csv)
