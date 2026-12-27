# Native launcher startup

The harness measures fresh process invocations of `--version` with the filesystem
cache warmed. It compares the direct core, the adjacent launcher from an unpacked
package, and the managed launcher under an installed application root. The
machine and human cases verify the expected stream separation before recording
each sample. Packaging, installation, and warm-up calls are outside the timed
samples. Every child has closed stdin, redirected streams, an empty PATH, and a
private configuration and recovery environment.

Publish the CLI, launcher, and setup projects in Release Native AOT for the same
host. Use the resulting executables with their platform suffixes.

```sh
python3 Tests/portable/benchmarks/distribution/launcher_benchmark.py \
  --core /path/to/cli/modpacktools \
  --launcher /path/to/launcher/modpack \
  --setup /path/to/setup/modpacktools-setup \
  --assets . \
  --output-dir /tmp/modpacktools-launch-results
```

The results include elapsed milliseconds and stream sizes for every round. The
metadata identifies the input executables, package and host. The managed route
includes full package verification and version admission in the stable launcher
and the versioned launcher. The standalone route verifies the complete package
once. Direct core timing measures its command startup without either launcher.

On Linux x64, the warm-cache medians from 20 fresh processes per case were:

| Launch route | Machine | Human |
| --- | ---: | ---: |
| Direct core | 8.946 ms | 7.836 ms |
| Standalone launcher | 59.814 ms | 55.083 ms |
| Managed launcher | 115.309 ms | 111.799 ms |

| Evidence | Contents |
| --- | --- |
| [Linux x64 raw samples](linux-x64/samples.csv) | Warm-ups and measured rounds for all six routes |
| [Linux x64 metadata](linux-x64/metadata.json) | Workload, pinned SDK, binary digests, package identity and environment |
