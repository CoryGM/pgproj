# Moving from pgproj to hkmast

Before 0.6.0 this tool was called pgproj. It is now the **Hidden Key Model and Schema Tool**, and its command is `hkmast`. It is the same tool: your SQL
files need no change, and a database pgproj published to has nothing to redo.

## Install it

The packages have a new name, so an update of `pgproj` does not bring it. Install `hkmast` ([Installing](../../README.md#installing)), then remove `pgproj`:

| Installed with | Then remove the old one |
|---|---|
| the .NET tool | `dotnet tool uninstall --global pgproj` |
| apt | `sudo apt remove pgproj` |
| dnf | `sudo dnf remove pgproj` |
| the Windows installer | nothing: installing `hkmast` replaces pgproj |

The apt and dnf repositories are the same ones, with the same signing key: if `pgproj` came from `https://packages.hiddenkeyadventures.com`, then
`sudo apt update && sudo apt install hkmast` or `sudo dnf install hkmast` is enough. There is no `pgproj` command any more, so change it in your scripts and
pipelines.

## What to rename

Everything but the command still works under its old name until 1.0.

| Old | New | Until you rename it |
|---|---|---|
| the command `pgproj` | `hkmast` | not found |
| `pgproj.json` | `hkmast.json` | read, with a warning, when the folder has no `hkmast.json` |
| `PGPROJ_TARGET_CONNECTION`, `PGPROJ_SOURCE_CONNECTION` | `HKMAST_TARGET_CONNECTION`, `HKMAST_SOURCE_CONNECTION` | read, with a warning, when the new one is not set |
| `PGPROJ_VAR_<name>` | `HKMAST_VAR_<name>` | read, with a warning, when the new one is not set |
| `-- pgproj: run when=...` in a deploy script | `-- hkmast: run when=...` | read the same way |
| `current_setting('pgproj.tenant_schema')` and `'pgproj.tenant_id'` in a tenant's script | `'hkmast.tenant_schema'`, `'hkmast.tenant_id'` | `publish` sets both |

- A project file given with `--project` may have any name, so `--project db/pgproj.json` goes on working, without a warning.
- A warning does not change the exit code, and `--quiet` hides it.
- `init` does not write an `hkmast.json` beside a `pgproj.json` unless you give `--force`.
- A diagram or a page pgproj generated is still known as the tool's own, so `--erd` and `document` back it up rather than keep it.

## The library

The package `PgProj.Engine` is now `Hkmast.Engine`, the namespaces start with `Hkmast`, and `PgProjEngine` is `HkmastEngine`. Nothing else in its API changed. The
build error `PGPROJ001` is `HKMAST001`.
