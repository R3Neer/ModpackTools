# ModpackTools

Manage Minecraft Java modpacks built with Packwiz on **Windows x64, Linux x64 and
macOS on Apple Silicon**. The native `modpack` launcher renders commands with
R3CLI. You can run it without installing .NET, Nushell or PowerShell. Use
`modpack --no-human` for JSON or import the optional Nushell module for records.

ModpackTools checks declared dependencies without launching Minecraft. Use
`--strict` to stop when verification is incomplete. A clean report still needs
a play test.

## Installation

Choose the archive for your system from the
[releases page](https://github.com/R3Neer/ModpackTools/releases) and get
`SHA256SUMS` for the same version. Version 6 uses these package names.

| Host | Archive | Check the downloaded file |
|---|---|---|
| Windows x64 | `ModpackTools-Native-win-x64-6.0.0.zip` | `Get-FileHash .\ModpackTools-Native-win-x64-6.0.0.zip` |
| Linux x64 with glibc | `ModpackTools-Native-linux-x64-6.0.0.zip` | `sha256sum ModpackTools-Native-linux-x64-6.0.0.zip` |
| macOS arm64 | `ModpackTools-Native-osx-arm64-6.0.0.zip` | `shasum -a 256 ModpackTools-Native-osx-arm64-6.0.0.zip` |

Compare the full digest with a trusted copy before extracting or running any
program. The ZIP packages carry checksums. The build does not provide a Windows
publisher certificate or Apple notarization. Follow your system's trust policy.

### Standalone use

Extract the complete ZIP into its own empty directory. On Linux or macOS use
`unzip` or an extractor that preserves executable permissions. Run
`./modpack --help` there, or `.\modpack.exe --help` on Windows. The launcher
checks the packaged files. Keep them together and store your projects elsewhere.
Add the extracted directory to your PATH if you want to run `modpack` by name.

### Managed installation

For in-place updates and rollback, run the extracted `modpacktools-setup`
(`modpacktools-setup.exe` on Windows). Supply a **new directory**, the original
ZIP and the trusted digest. Replace the three placeholders with your values.

```text
./modpacktools-setup install --root "<app-directory>" --package "<original-zip>" --sha256 "<trusted-sha256>"
```

Keep the application root separate from checkouts, configuration, state and
projects. Setup verifies the package and runs the native commands before
activating it. Add the application's `bin` directory to PATH or run
`<app-directory>/bin/modpack` directly. Setup leaves profiles, PATH and plugins
alone. You can pass `--nu <path-to-nu>` at installation to check the optional
Nushell integration too.

## Updates and rollback

Use the managed launcher to check for a newer stable native release, review the
change, or install a verified local package.

```text
modpack self-update --check
modpack self-update
modpack self-update --package "<original-zip>" --sha256 "<trusted-sha256>"
```

Approval defaults to No. Use `--yes` for an unattended update. A local package
can replace a build with the same version. A lower version also needs
`--allow-downgrade`. For a standalone installation, extract the new package
in a separate folder and switch to it after verifying it.

Use the installed helper in `<app-directory>/bin` to return to the previous
version. After closing older sessions, run `cleanup` only if you want to remove
eligible rollback versions.

```text
modpacktools-setup rollback --root "<app-directory>"
modpacktools-setup cleanup --root "<app-directory>"
```

Cleanup retains active, pinned, modified or uncertain trees. Preserve the paths
it reports. On Windows, updating from 5.0.0 through its existing launcher or
rolling back to it still needs its working Nushell executable. The extracted 6.0
setup also supports `update --root ... --package ... --sha256 ...`.

## Five-minute workflow

Create a directory for your projects first. Run the wizard in a terminal,
enter that directory and either choose an existing Packwiz executable or accept
`auto`. Confirm to save both settings together.

```text
modpack config init
modpack doctor
modpack doctor --fix
```

If Packwiz is missing, `doctor --fix` offers the verified build. Linux and macOS
packages include it. Windows downloads it and checks its pinned hash. Git and a
local Minecraft installation are optional. For scripts, replace the wizard with
`modpack config set root "<existing-directory>"` and, if needed,
`modpack config set packwiz "<executable>"`.

Create a new project or register an existing Packwiz directory immediately under
your configured root.

```text
modpack project create vanilla-plus --name "Vanilla Plus" --minecraft 1.21.1 --loader fabric
modpack project register existing-pack --path "<existing-packwiz-directory>"
```

Choose the project with `-p`. The following example previews an installation
before applying it and checking the exported pack. Searches, new projects and
remote content resolution can require internet access.

```text
modpack -p vanilla-plus project status
modpack -p vanilla-plus content search sodium
modpack -p vanilla-plus content add sodium lithium --dry-run
modpack -p vanilla-plus content add sodium lithium
modpack -p vanilla-plus content list
modpack -p vanilla-plus doctor
modpack -p vanilla-plus build
modpack -p vanilla-plus diff
```

Set `MODPACKTOOLS_PROJECT` in your environment to select a default for subsequent
commands. Examples below that omit `-p` assume a selected project.

## Command map

Use `modpack --help` or `modpack -h` for the generated overview and
`modpack <command> --help` or `modpack <command> -h` for full syntax, notes and examples.

The normal workflow is:

1. **Inspect:** `project status`, `content list`, `content versions` and `doctor` show the current
   project and any known or unverifiable requirements.
2. **Preview:** add `--dry-run` to project mutations and builds to see the complete
   batch without changing project files.
3. **Apply:** ModpackTools resolves selectors against one initial view, freezes the
   plan and commits it as one transaction.
4. **Check:** run `doctor`; use `--details` for every incomplete requirement or
   `--strict` when incomplete coverage must fail.
5. **Build:** `build` validates again, refreshes Packwiz, exports in isolation and
   verifies the result.
6. **Compare:** `diff` shows semantic differences between the project and the
   newest `.mrpack`, ignoring ZIP timestamps and compression details.

Global `--project <id>` or `-p <id>` selects a project for one command and is
accepted before or after the command:

```text
modpack -p vanilla-plus content list --category unclassified
modpack doctor --project vanilla-plus
modpack -p vanilla-plus build
```

An explicit selector applies only to that command and does not replace the session selection.

| Area | Command | Purpose |
|---|---|---|
| Projects | `project list/current/use/status` | Discover, select and inspect projects. |
| Projects | `project create/register` | Create a new project or register an existing Packwiz project. |
| Content | `content list/search` | Inspect installed content or search compatible Modrinth content. |
| Content | `content add/remove` | Install or remove checked transactional batches. |
| Content | `content versions/update` | List compatible releases and update managed content. |
| Content | `content pin/unpin` | Prevent or permit automatic version changes. |
| Content | `category` | Create, list, remove, assign and clear editorial categories. |
| Content | `mod set-side` | Correct whether mods are distributed to clients, hosts or both. |
| Content | `resource-pack` | Enable, move or disable resource packs through Default Options. |
| Build | `doctor` | Diagnose and safely repair the environment or selected project. |
| Build | `build` | Validate and export a checked `.mrpack`. |
| Build | `diff` | Compare project content with the latest build. |
| Configuration | `config` | Read or change the project root and Packwiz executable. |
| Configuration | `self-update` | Check for or install a stable ModpackTools release. |

Global options are `-h/--help`, `-V/--version`, `-p/--project`,
`--color auto|always|never` and `--ascii`. Common mutation shorthands are
`-n/--dry-run` and `-y/--yes`.

`modpack content search` can run without a selected project. With a project,
results are filtered by its Minecraft version and loader. Without one, search is
global; its numbered results can later be passed to `content add <number>` after
selecting a target project, where normal compatibility validation still applies.

## Native output and optional Nushell integration

| Invocation | stdout | stderr |
|---|---|---|
| `modpack project list` | Empty | Human view |
| `modpack project list --json` | One JSON result | Human view |
| `modpack project list --no-human` | One JSON result | Empty on normal execution |
| `modpacktools project list --json --no-human` | One protocol 1 result | Empty on normal execution |

Use `--no-human` in scripts. The direct host `modpacktools` defaults to JSON.
The launcher adds `--json` when given `--no-human`. A launcher failure before
the host starts, such as a package verification failure, reports on stderr.
Check the exit status as well as the response.

The optional Nushell module returns records and lists. To use it, import
`<app-directory>/control/Nushell/modpack.nu` from a managed installation, or
`Nushell/modpack.nu` from the standalone package. For example, in Nushell 0.116.1
on Windows you can use the following commands.

```nu
use 'D:/Minecraft/Tools/ModpackTools-App/control/Nushell/modpack.nu' *
modpack project use vanilla-plus
modpack content list --type mod --no-human | where side == client | sort-by name
modpack project list --no-human | select id name
```

The imported `project use` sets `MODPACKTOOLS_PROJECT` for that Nu session.
The external command only validates and reports the selection. It cannot change
its parent shell. To run the native wizard from Nu, invoke the external launcher
with `^modpack config init`. Reopen Nushell after updating a loaded module.
See `docs/nushell.md` in the source repository.

## Inventory and selectors

Inventory filters compose:

```text
modpack content list --type mod --category performance --side client
modpack content list --type resourcepack --state active
modpack content list --source local --match graves
modpack content list --category unclassified
modpack content list --verify
```

Supported filters include:

- `--type all|mod|resourcepack|shaderpack`
- `--category <id|saved-number|unclassified>`
- `--side client|host|both|unknown`
- `--source packwiz|local|builtin|missing`
- `--state all|active|inactive`
- `--match <text>`

`content list --verify` downloads missing verification artifacts and refreshes health.
The default inventory uses local data and valid caches without new downloads.

Commands accept names, stable IDs, filenames and, where documented, saved numbers.
Search results, inventory entries, categories and version lists have separate number
scopes. Project-filtered searches and the other lists are project-bound and expire
after 24 hours; global-search numbers may be reused after selecting a project. An
invalid or ambiguous selector cancels the whole batch; duplicates are consolidated
in first-use order.

## Removing content

```text
modpack content remove sodium iris -n
modpack -p vanilla-plus content remove 3 7
modpack content remove fabric-api --cascade --autoremove -n
modpack content remove sodium -y
```

`content remove` accepts installed names, stable IDs, filenames and saved inventory
numbers, including local mods, resource packs and shaders. An invalid or ambiguous
selector cancels the entire batch. Use `--type mod|resourcepack|shaderpack` to
disambiguate explicit selectors; it does not restrict dependency expansion.

The command previews the complete plan before confirmation, which defaults to no.
`--yes` applies without prompting; `--dry-run` only previews. A changed file plan
is rejected before commit. All changes use the shared transaction and recovery
engine, including Packwiz index refresh and editorial metadata cleanup.

By default, removing a required dependency fails and lists the affected dependents.
`--cascade` also removes those dependents, transitively, using the declared
dependency validator. Optional recommendations do not trigger a cascade.

`--autoremove` also removes automatically installed dependencies left unused by
this operation, including orphaned cycles. It preserves explicitly installed
content, local files, pins, shared dependencies and unrelated pre-existing orphans.
Reachability conservatively retains alternatives and conditional references.
Automatic cleanup requires complete dependency verification; if metadata is
incomplete, resolve it or omit `--autoremove`. It is not a standalone global prune.

Requested or cascaded pins require `content unpin` first. Unrelated existing conflicts
remain reported; `--strict` requires a clean resulting graph and complete
verification. These checks do not prove Minecraft runtime compatibility.

Removing an active resource pack also removes its Default Options reference,
preserving the remaining priority order. Configuration files, worlds and category
definitions are retained. Built-in resources cannot be uninstalled separately from
their owning mod. If a Packwiz-managed artifact exists locally, its hash must match
the metadata before removal. The previous build is retained; run `modpack build`
to export the changed pack.

## Dependency resolution and pins

```text
modpack content add sodium lithium --category performance -n
modpack content update sodium --to 2
modpack content update --all --type resourcepack
modpack content pin sodium lithium
modpack content unpin sodium
```

The resolver works on the batch as a whole. It can backtrack across compatible releases, enforce installed constraints, resolve transitive requirements, detect cycles and minimize unnecessary changes.

`remove` refuses to break known required dependencies unless `--cascade` includes affected dependents. `--autoremove` can remove dependencies left unused by that operation while preserving explicit content, pins, local files and shared requirements. Incomplete metadata blocks speculative automatic cleanup.

Automatic downgrades require `--allow-downgrade`. Pinned content must be explicitly unpinned before an operation may change it.

See `docs/dependency-engine.md` in the source repository.

## Transaction model

Mutating commands share one transaction layer:

```text
resolve
  |
validate complete plan
  |
stage outside project
  |
re-check project fingerprint
  |
commit
  |
verify / rollback if required
```

Content add, update, pin and unpin operations, category and mod metadata batches, resource ordering,
project repairs and builds use the same transaction layer.

Important guarantees:

- preparation occurs outside the pack;
- project state is fingerprinted before preparation and again before commit;
- concurrent changes abort instead of being silently merged;
- failed commits restore modified bytes and remove only files created by that transaction;
- pending recovery journals are handled before another write;
- `--dry-run` exercises the same planning and validation path without committing.

On Windows, normal OneDrive Files On-Demand directories are supported. Real symlinks, junctions and linked paths remain blocked because their external targets cannot be rolled back safely.

## Doctor, build and verification

```text
modpack doctor
modpack -p vanilla-plus doctor --details
modpack doctor --fix --dry-run
modpack doctor --fix --yes --allow-downgrade
modpack build --strict
```

`doctor` separates three concepts that should not be collapsed into one green checkmark:

- known required problems;
- incomplete verification coverage;
- stale build artifacts.

`doctor --fix` repairs only issues for which ModpackTools has a determinate safe action. It does not guess editorial metadata, arbitrarily remove content, install Minecraft or silently rebuild a stale artifact.

`build` validates the project, optionally refreshes Packwiz state, exports in isolation and checks the result before replacing the previous artifact. The staged export excludes local `.modpack/` metadata and `dist/` history. If an old index references either, run a normal build to refresh it before using `--no-refresh`. The `--open` option requests a desktop file browser when available.

## Resource-pack priority

When `config/defaultoptions-common.toml` exists, enabled resource-pack order can be edited transactionally:

```text
modpack resource-pack enable "Fresh Animations" --position 1
modpack resource-pack move A B C --position 2
modpack resource-pack disable A B
modpack content add <resource-pack> --enable-at 1
```

Position 1 is the highest visible Minecraft priority. For a batch, selected packs
are removed first and inserted as one ordered block. `move` requires every selected
pack to be active; disabling an inactive pack is a no-op. `content add --enable-at
<n>` installs and activates a resource-pack
batch at that position in the same transaction.

## Project model and sources of truth

```text
MyPack/
|-- pack.toml
|-- index.toml
|-- .modpack/
    |-- project.psd1
    |-- metadata.psd1
|-- mods/
|-- config/
|-- resourcepacks/
|-- shaderpacks/
|-- dist/
```

| Data | Source of truth |
| --- | --- |
| Minecraft, loader, technical versions, files, hashes, provider IDs and managed sides | Packwiz files |
| Stable project ID, display/build identity and optional Java version | `.modpack/project.psd1` |
| Categories, display overrides, notes and explicit/transitive intent | `.modpack/metadata.psd1` |
| Enabled resource-pack order | `config/defaultoptions-common.toml` |
| Generated installable artifacts | `dist/` |

## Configuration and recovery

| Host | Configuration and caches | Recovery state |
|---|---|---|
| Windows | `%LOCALAPPDATA%/ModpackTools` | `%LOCALAPPDATA%/ModpackTools/native-state` |
| Linux | `$XDG_CONFIG_HOME/modpacktools` or `~/.config/modpacktools` | `$XDG_STATE_HOME/modpacktools` or `~/.local/state/modpacktools` |
| macOS | `~/Library/Application Support/ModpackTools` | `~/Library/Application Support/ModpackTools/native-state` |

`MODPACKTOOLS_CONFIG_HOME` and `MODPACKTOOLS_STATE_HOME` override their
respective directories. Use absolute paths. Existing supported PSD1 data is
read directly. Keep recovery state outside projects and installations. Preserve
pending journals before moving state or changing the override. Setup also
accepts `--state <directory>`. Use the same selection for updates, rollback
and cleanup.

Set `R3CLI_CONFIG` to a TOML file for native presentation. For example, this
configuration disables movement and uses ASCII decoration.

```toml
[output]
colour = "auto"
characters = "ascii"
motion = "never"
```

`--color auto|always|never` and `--ascii` override the corresponding preferences
for one command. `NO_COLOR` suppresses automatic colors. The optional Nushell
adapter keeps its own `theme.toml` at the configuration root. Its
`MODPACKTOOLS_CORE_PATH` override is intended for development with a directly
imported module.

## Troubleshooting

- If the native wizard is unavailable, check that stdin and stderr are terminals
  and `CI` is unset. Use `config set` for noninteractive sessions.
- If the wrong command loads, check PATH and any Nushell import. Use
  `modpack --version` to identify the native version even with a broken theme.
- For incomplete dependency verification, use `modpack doctor --details`.
- On Windows, an external tool can hit a working-directory limit. ModpackTools
  uses a short alias only when it already identifies the same directory.
  Resolve pending transactions before choosing a shorter state location.
- Preserve any recovery paths reported by a failed operation before retrying.

## Building

Use the SDK in `global.json`, Python 3.11 or later, and the
[Native AOT build prerequisites](https://learn.microsoft.com/dotnet/core/deploying/native-aot/)
for the target operating system. Linux and macOS builds also require Go 1.27.5.
Build on the target architecture. The build downloads locked dependencies and
uses the pinned R3CLI submodule.

```text
git submodule update --init external/R3CLI
python scripts/build_native.py --contracts
```

Find the verified ZIP and `SHA256SUMS` under `artifacts/release`. CI runs
the native contracts, installation tests and terminal tests on each host.
See `docs/releasing.md` for publication and `docs/r3cli-integration.md` for the
presentation and command boundaries.

MIT. See [LICENSE](LICENSE).
