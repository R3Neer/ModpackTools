# Native tool process sample

This process-start sample uses Linux x64, kernel 6.18.64, glibc 2.41, SDK 11.0.101 and Python 3.12.14. Both fixtures are Release Native AOT builds of `Tests/CoreContracts`.

| Fixture | Source commit | Binary SHA-256 |
| --- | --- | --- |
| Direct launch checkpoint | `7fb67458f6a66c3ee85088a7f855dac14b410ae9` | `ea408817ffbcf084d6e8b4a51a482cf1bcb8886622b72ea2ac7bd262ac3af0c1` |
| Unix ownership and fault contracts | `1997d06ce5af7101ed9895cdf182907d8e1cbcd1` | `f6eb1bf40e1cee8868bc33dac6b623065096b8a0f044f1b7d7b8c2f7f7fa3cc5` |

Build the two source revisions in separate checkouts using the pinned SDK. Run `dotnet restore Tests/CoreContracts --locked-mode` followed by `dotnet publish Tests/CoreContracts -c Release --no-restore -o OUTPUT_DIRECTORY` in each checkout. From this checkout run:

```sh
python docs/migration/benchmarks/native-processes/measure.py \
  --direct DIRECT_OUTPUT_DIRECTORY/CoreContracts \
  --owned OWNED_OUTPUT_DIRECTORY/CoreContracts
```

Each workload had three warmups and 20 measured runs interleaved in a fixed random order on a shared host with a warm page cache. The test tool prints eight-bit text to stdout and stderr. The harness stops timing when it has received both streams and the launched process has exited. It verifies those streams after each run. The owned case includes request parsing, helper and guard startup, tool startup, result encoding and group cleanup. The direct cases measure the fixture alone.

The direct checkpoint took a median 5.960 ms. The current direct workload took 5.813 ms and the owned workload took 43.080 ms. The checkpoint predates Unix ownership, so it has no comparable owned workload. [Raw Linux data](sample-linux-x64.json)

The benchmark used a Linux subreaper to collect any fixture orphans after each measured run. It collected one orphaned guard per owned invocation in this environment. A killed guard cannot access the stage. Its exit record persists until the host reaps it.
