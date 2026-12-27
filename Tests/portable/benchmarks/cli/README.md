# Command routing and process startup

The harness runs two local AOT apphosts as independent processes in alternating order. It drops three warm-up processes per case and executable, takes 25 observations each, and compares decoded protocol output on every invocation. It does not time the network. The binding case builds a typed content request and stops at the expected missing-root check.

```sh
python Tests/portable/benchmarks/cli/commands.py /path/to/before /path/to/after > commands.csv
```

These Linux x64 runs use .NET SDK 11.0.101, the bundled Packwiz archive and a warm filesystem cache. The first binary was built at 5b0440d. The second includes the CLI of 06815a5 on the core at 6513694. The span includes the R3CLI frame and filesystem fixes. The results describe end-to-end command latency and cannot isolate a single method. The shared sample ran with concurrent compilers. Both raw series are retained to show sensitivity to runner load.

| Case | Earlier median ms | Updated median ms | Earlier shared ms | Updated shared ms |
|---|---:|---:|---:|---:|
| Version | 15.381 | 12.046 | 57.782 | 63.716 |
| Command help | 32.457 | 33.073 | 35.840 | 27.796 |
| Current project | 11.041 | 10.259 | 44.924 | 43.834 |
| Bind add request | 23.140 | 21.095 | 64.395 | 63.792 |

There is no consistent startup penalty large enough to justify indexing this small route table. Linear dispatch avoids a second registry and leaves the editorial help JSON unloaded for ordinary commands. The primary benefit of the change is removing divergent copies of option parsing. Transaction receipts still reserve output capacity before committing when failure to report a mutation could mislead callers.

## Removal preflight

`removal.py` times the full native command in a disposable local Packwiz project.
The fixture has one removable JAR, 128 configuration files of 4 KiB each and
the project metadata created by the CLI. Configure the SDK and build the
native CLI at `c2306a5` and `6150d59` with the same pinned Packwiz dependency.
Supply the two core executables and the verified Packwiz binary.

```sh
python Tests/portable/benchmarks/cli/removal.py /before/modpacktools /after/modpacktools /tools/packwiz > removal.csv
```

The explicit path runs the human CLI with `--yes --json`. The reviewed path
starts a preview and supplies the resulting review token to a second process.
Two warmups precede 15 alternating measurements per version and case. The
harness checks that the transaction receipts match, the JAR is absent and the
bytes of `pack.toml` and `index.toml` are identical across samples. These are
warm-cache observations on a shared Linux x64 host with SDK 11.0.101.

| Case | Earlier median ms | Updated median ms | Change |
|---|---:|---:|---:|
| Explicit approval | 328.67 | 242.38 | −26.3% |
| Preview and approved application | 373.82 | 282.64 | −24.4% |

[Raw samples](removal-linux-x64.csv) include process startup, stage creation,
Packwiz refresh and publication. Preparing the pack three times made the third
refresh redundant. The explicit path keeps its dry run and verifies the write
set on application. With a review token the final stage checks the source
fingerprint, changes and displayed facts before any pending journal is published.
The integration suite counts Packwiz refresh calls and rejects stale reviews
even with presentation disabled. It imposes no machine-dependent latency target.

## Retained response memory

Use the CLI contract project to measure responses separately from startup.
The environment-only repair fixture points to an existing local executable,
checks its availability and performs no installation or provider request. The
transaction cases encode the same small synthetic change or an empty plan.
The harness checks the JSON bytes for stability across repetitions. For the
baseline, apply only the harness, test entry point and managed POSIX build
target to `5365cd5`.

```sh
dotnet build Tests/CliContracts -c Release
DOTNET_TieredCompilation=0 dotnet run --no-build -c Release --project Tests/CliContracts -- --measure-receipts
```

Ten samples per case after two warm-ups. Linux x64, SDK 11.0.101, Release JIT.
Backing bytes are the actual capacity of the managed array that the response
retains until delivery. They do not measure resident memory. Allocations use
the process-wide managed allocation counter. The reported medians include
the configuration lookup in the first case.

| Case | JSON bytes | Previous backing bytes | New backing bytes | Previous allocated bytes | New allocated bytes |
|---|---:|---:|---:|---:|---:|
| Healthy environment repair | 543 | 67,108,864 | 626 | 67,285,072 | 176,840 |
| Preview | 239 | 4,194,543 | 256 | 4,196,160 | 1,592 |
| Dry run | 239 | 4,194,543 | 256 | 4,196,160 | 1,592 |
| Empty change set | 186 | 4,194,490 | 256 | 4,195,920 | 1,400 |
| Committed change | 239 | 4,194,543 | 4,194,543 | 4,196,160 | 4,196,160 |

[Before](receipts-before.csv) and [after](receipts-after.csv) record each
sample. Retain the diagnostic reserve before real modifications so an
allocation failure cannot erase a successful receipt. Avoid allocating the
reserve when nothing will be published. CI checks the distinction with
`--verify-receipts` without depending on GC scheduling.
