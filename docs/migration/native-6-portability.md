# Native 6 portability review

The native targets are Windows x64, Linux x64 with glibc and macOS arm64.
The pinned SDK, locked restores and Native AOT publication run on each target.
The Windows 5.0.0 native bootstrap and protocol 1 remain compatibility inputs.
The [product guide](../../README.md) describes the supported invocation and
the [release guide](../releasing.md) covers the exact tested artifacts.

On each CI host the [workspace comparison](../../Tests/portable/compare_workspace.py)
uses the native executable and the managed build of the same CLI. It compares
decoded responses with and without presentation, including empty inventory,
local files, dependency warnings, dry runs and empty, scalar and array diffs.
The host-specific application directory is checked before normalization.

## Boundaries and verification

| Surface | Implementation decision | Checks |
|---|---|---|
| Command parsing | One route table supplies dispatch, accepted options and usage. Help reuses shared descriptions. The existing configuration and update grammars retain their stricter validation. | [CLI contracts](../../Tests/CliContracts/Program.cs) bind declarations, typed requests and approvals. [Protocol comparison](../../Tests/portable/compare_protocol.py) compares independent processes. |
| Human and machine output | [R3CLI integration](../r3cli-integration.md) separates typed results from terminal policy. Approval is independent of the original arguments. | [Presentation](../../Tests/portable/test_presentation.py) checks every help topic, diagnostics, themes and streams. [Terminal cases](../../Tests/portable/test_terminal.py) use PTYs and ConPTY. |
| Configuration | The wizard validates a project root and Packwiz path before saving both. The automatic wizard stays off for dry runs and explicit approval. Doctor can save the project root separately and includes that commit in its repair receipt. | Decline, invalid tool, missing root, redirected input and empty PATH are exercised in isolated homes. |
| Local files | Directory handles establish identity. Windows uses native handles and file IDs. Unix opens relative to verified directory descriptors, checks file type and uses advisory leases. Case-only local artifact matches depend on physical identity. | CoreContracts exercises links, aliases, independent inventories, concurrent changes and transaction limits. [Process-level tests](../../Tests/compatibility/test-native-filesystem.py) exercise crash recovery and contention on Unix. |
| Tool execution | Windows uses a Job and explicit handles. Unix uses an owned process group and a guard. Linux hosts reap their own adopted processes when supported. A desktop reveal has detached streams and remains optional. | Native contracts cover cancellation, output limits, descendant cleanup, host interruption, launcher paths and unrelated child processes. |
| Builds and removals | Stage outside the project. Exclude local metadata and build history from exports. Validate source and write set before publishing. The final removal stage checks any supplied review token. | [Offline workflow](../../Tests/portable/test_operations.py) invokes Packwiz, inspects the ZIP, repeats builds, checks diff and invalidates a stale review. |
| Native distribution | Validate the host RID, exact role list, file lengths, hashes, executable format and permissions. Preserve the existing Windows file list. | [Distribution tests](../../Tests/compatibility/test_portable_distribution.py) compare the actual candidate, check tampering and exercise install, update and rollback. Windows also uses the released 5.0.0 updater. [Optional Unix Nu tests](../../Tests/portable/test_nushell.py) cover selection and update. |

For a local differential run, build an independent protocol 1 reference from
the previous version and a native candidate, then run the comparator from
the candidate checkout.

```sh
python Tests/portable/compare_protocol.py /path/to/reference/modpacktools /path/to/candidate/modpacktools
```

The local reference used version 5.0.0 source with the build target updated
for the Linux .NET 11 toolchain. The comparison normalizes the executable's
own path and public version and checks topic names, usage and option labels
while allowing edited descriptions and the new setup entry. It does not
exercise a published Windows binary on Linux. Windows CI downloads the
published archive by pinned SHA-256 for the real upgrade check.

## Performance decisions

- [Command and removal samples](../../Tests/portable/benchmarks/cli/README.md)
  support linear dispatch for the current route table. Reusing the review
  when checking the final removal stage eliminated one full Packwiz refresh.
  Measured response buffers also showed unnecessary diagnostic reserves on
  previews and healthy environments. Retain the reserve before a real write.
- [Transaction samples](benchmarks/filesystem/README.md) show that forcing
  every disposable staging copy to durable storage dominated a small-file
  workload. Recovery records, backups and committed writes retain their
  durability checks. Temporary copies still undergo fingerprint verification.
- [Process samples](benchmarks/native-processes/README.md) quantify the cost
  of ownership versus direct execution. Retain the guard for cancellation
  and containment. The early sample predates the Linux host's targeted
  child reaping, which now has its own process contract.
- [Launcher samples](../../Tests/portable/benchmarks/distribution/README.md)
  show the cost of checking package files and holding a version pin. Keep those
  checks across each launch. Caching their success could miss changes made
  after installation or retirement races.

These measurements describe the listed workloads on shared Linux hosts.
CI tests observable behavior and invocation counts. Absolute latency varies
across machines and filesystems.

## Limits

Local filesystem guards assume a filesystem with the tested directory and lock
semantics. The application cannot guarantee atomic recovery on an arbitrary
network share. Health checks inspect metadata and artifacts. They cannot certify
a working Minecraft installation. The interactive launcher cannot change a
parent shell's project selection. The optional module can change its Nu session.
Animation needs a terminal with suitable cursor control. Uncoordinated writers
can interrupt a VT display, so use static motion when sharing a terminal.
