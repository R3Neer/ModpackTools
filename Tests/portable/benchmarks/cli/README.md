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
