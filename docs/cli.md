# `xbf` command-line reference

`xbf` extracts compiled XAML (XBF) resources from Windows DLLs and EXEs, and turns XBF v1 files (Windows 8.1 and
Windows Phone 8.1) back into XAML or into JSON. It runs on Linux, Windows and macOS. Run in a terminal with no
arguments, it opens an interactive viewer instead.

* [Installing](#installing)
* [Synopsis](#synopsis)
* [Commands](#commands): [`extract`](#xbf-extract), [`xaml`](#xbf-xaml), [`json`](#xbf-json), [`info`](#xbf-info),
  [`ui`](#xbf-ui), [no arguments](#xbf-with-no-arguments), [`help`](#xbf-help)
* [Inputs and outputs](#inputs-and-outputs)
* [Exit codes and output streams](#exit-codes-and-output-streams)
* [Using `xbf` in scripts](#using-xbf-in-scripts)
* [The viewer](#the-viewer)

## Installing

`xbf` needs the .NET 10 SDK to build. On Fedora:

```sh
sudo dnf install dotnet-sdk-10.0
```

Then, from the repository root, either run it in place:

```sh
dotnet run --project XbfTool -- info BUTTON.GENERIC.XBF
```

or publish it once and put it on the `PATH`:

```sh
# Needs the .NET 10 runtime wherever it runs (about 19 MB).
dotnet publish XbfTool -c Release -o ~/.local/share/xbf
ln -s ~/.local/share/xbf/xbf ~/.local/bin/xbf

# Or self-contained, for a machine without .NET (about 83 MB). Keep libonigwrap.so, the syntax highlighter's
# native library, next to the xbf binary.
dotnet publish XbfTool -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -o ~/.local/share/xbf
```

The examples below assume `xbf` is on the `PATH`.

## Synopsis

```text
xbf
xbf ui      [<file>]
xbf extract <pe-file>...      -o <dir> [--type <type>]
xbf xaml    <file-or-dir>...  -o <dir>
xbf json    <file-or-dir>...  -o <dir>
xbf info    <file>...
xbf help | -h | --help
```

The command comes first. Options and inputs follow in any order.

| Option | Commands | Meaning |
|---|---|---|
| `-o <dir>`, `--output <dir>` | `extract`, `xaml`, `json` (required) | The directory to write to. It is created if it doesn't exist. |
| `--type <type>` | `extract` | The resource type to extract: a number, such as `256`, or a type name. Matched case-insensitively. Default `256`. |

Any other argument that starts with `-` is an error (exit code 2). If an option is given more than once, the last one
wins.

## Commands

### `xbf extract`

```sh
xbf extract <pe-file>... -o <dir> [--type <type>]
```

Writes every resource of the given type from each DLL or EXE to `<dir>`, as a file named after the resource.
Windows 8.1 and Windows Phone 8.1 keep compiled XAML as resources of type 256, named after the file, so the default
extracts the XBF files: `Windows.UI.Xaml.Phone.dll` from the Windows Phone 8.1 emulator image gives 60 of them, such
as `BUTTON.GENERIC.XBF` and `THEMERESOURCES.XBF`.

* Every resource of the type is written, whether or not it is XBF. The summary line counts the XBF ones.
* Characters that can't be in a file name are replaced with `_`. When two resources have the same name (in different
  languages), the second is written as `<name>.<language>`, such as `BUTTON.GENERIC.XBF.1031`.
* Inputs must be files; directories are not expanded.
* Existing files in `<dir>` are overwritten.

```console
$ xbf extract Windows.UI.Xaml.Phone.dll -o xbf
Windows.UI.Xaml.Phone.dll: 60 resources of type 256 (60 XBF)
```

A file that isn't a valid PE file prints `FAILED <path>: <reason>` to standard error and makes the exit code 1; the
other inputs are still processed.

### `xbf xaml`

```sh
xbf xaml <file-or-dir>... -o <dir>
```

Decompiles each XBF v1 file to XAML. A directory input means every `.xbf` file directly inside it (not in
subdirectories), in name order. Each output is named after its input: lower-cased, with a `.GENERIC` suffix dropped,
so `BUTTON.GENERIC.XBF` becomes `button.xaml`. Existing files are overwritten.

```console
$ xbf xaml xbf -o xaml
60 of 60 converted to XAML in xaml
```

XBF v2 files (Windows 10 and later) are detected and reported as failures:

```text
FAILED xbf/APP.XBF: XBF version 2.0 is not supported. Only XBF v1 files (Windows 8.1 / Windows Phone 8.1) can be decompiled.
```

### `xbf json`

```sh
xbf json <file-or-dir>... -o <dir>
```

Writes the resources, styles, setters, template trees, parts, visual states and animations of each `.xbf` or
`.xaml` file as JSON in the `xbf-json/1` format (see the [README](../README.md#the-json-xbf-json1)). A directory
input means every `.xbf` **and** `.xaml` file directly inside it. Outputs are named as for `xaml`, with `.json`.

A `.xaml` input, such as the SDK's design-time `generic.xaml`, gives the same shape as a compiled one, so runtime
and design-time files can be compared field by field (`tools/compare-json.py` does this).

`json` also writes `index.json` in `<dir>`, listing every input in order, whether it succeeded or not:

```json
{
  "format": "xbf-json/1",
  "files": [
    { "input": "BUTTON.GENERIC.XBF", "output": "button.json",
      "source": { "kind": "xbf", "xbfVersion": "1.0", "nodeEncoding": "Byte" }, "ok": true },
    { "input": "APP.XBF", "output": "app.json", "ok": false,
      "error": "XBF version 2.0 is not supported. ..." }
  ]
}
```

### `xbf info`

```sh
xbf info <file>...
```

Prints the header, node encoding and table sizes of each XBF file to standard output. Inputs must be files.

```console
$ xbf info xbf/BUTTON.GENERIC.XBF
BUTTON.GENERIC.XBF
  version        1.0
  node encoding  Byte
  metadata size  2778
  node size      1384
  hash
  strings        72
  assemblies     1
  type ns        3
  types          25
  properties     26
  xml ns         2
  root           Windows.UI.Xaml.ResourceDictionary
```

`node encoding` is `Byte` (one-byte node tags, the usual case) or `Word` (32-bit tags), as described in the
README's format notes.

### `xbf ui`

```sh
xbf ui [<file>]
```

Opens the [interactive viewer](#the-viewer), optionally with a file: an `.xbf` file, or a DLL/EXE whose XBF
resources are listed to pick from. It takes no options and at most one file.

The viewer needs a terminal. If standard input or standard output is redirected, `xbf ui` prints
`ui needs a terminal: input and output must not be redirected.` and exits with 2.

### `xbf` with no arguments

* In a terminal (standard input and standard output both a terminal, and `TERM` not `dumb`): opens the viewer,
  as `xbf ui` does.
* Otherwise, for example in a pipeline, under `cron` or in CI: prints the usage text to standard output and exits
  with 2. It never waits for input, so a script that runs `xbf` by mistake fails instead of hanging.

### `xbf help`

`xbf help`, `xbf -h` and `xbf --help` print the usage text to standard output and exit with 0.

## Inputs and outputs

| | `extract` | `xaml` | `json` | `info` |
|---|---|---|---|---|
| Inputs | DLL/EXE files | `.xbf` files, directories | `.xbf`/`.xaml` files, directories | `.xbf` files |
| Directory input | not expanded | `*.xbf` directly inside | `*.xbf`, `*.xaml` directly inside | not expanded |
| Output | `<dir>/<RESOURCE NAME>` | `<dir>/<stem>.xaml` | `<dir>/<stem>.json`, `<dir>/index.json` | standard output |

* Extensions are matched case-insensitively (`.XBF` and `.xbf` alike).
* A file named directly is always processed, whatever its extension: `xbf xaml resource.bin -o out` works.
* Two inputs with the same stem (`a/BUTTON.GENERIC.XBF` and `b/button.xbf`) write the same output file; the
  later one wins.

## Exit codes and output streams

| Code | Meaning |
|---|---|
| `0` | Every input succeeded. |
| `1` | At least one input failed. For `xaml` and `json`, also when there were no inputs to convert, such as an empty directory. |
| `2` | Usage error: an unknown command or option, a missing `-o` or input, an option without its value, or `ui` (or no arguments) without a terminal. Nothing was processed. |

* Standard output gets results: one summary line per command (`extract`: one per input), and `info`'s report.
* Standard error gets one `FAILED <path>: <reason>` line per failed input, and usage errors followed by
  `Run 'xbf --help' for usage.`
* A failed input doesn't stop the others.

## Using `xbf` in scripts

```sh
#!/usr/bin/env bash
set -euo pipefail

dll=/mnt/wp81/Windows/System32/Windows.UI.Xaml.Phone.dll
work=$(mktemp -d)

xbf extract "$dll" -o "$work/xbf"

# Exit code 1 means some files failed; carry on with the rest, and list the failures.
xbf json "$work/xbf" -o "$work/json" || true
jq -r '.files[] | select(.ok | not) | "\(.input): \(.error)"' "$work/json/index.json"

xbf xaml "$work/xbf" -o "$work/xaml"
```

* Use the exit code, not the text, to detect failure; for `json`, `index.json` says which files failed and why.
* Messages are in English and not localised, but their wording may change between versions. Don't parse them.
* `xbf` never prompts. Only `xbf ui`, or no arguments in a terminal, is interactive.

## The viewer

![The viewer showing the XBF resources of a DLL, with the XAML of BUTTON.GENERIC.XBF](images/xbf-viewer.png)

The left pane lists the file, or each XBF resource of a DLL. Expanding one shows its object tree (objects, their
properties and values) and its metadata (header, string, type, property and namespace tables). The right pane shows
the XAML of the file the selected node belongs to, highlighted as XML. A file that can't be decompiled, such as XBF
v2, shows why. Resources are decompiled when first selected, so large DLLs open quickly.

| Key | Action |
|---|---|
| `F2`, `Ctrl+O` | Open an `.xbf` file or a DLL/EXE |
| `F3`, `Ctrl+S` | Save the shown XAML |
| `F4`, `Ctrl+J` | Save the shown file as `xbf-json/1` JSON |
| `Tab`, `Shift+Tab` | Move between the tree and the XAML |
| `Up`, `Down`, `Page Up`, `Page Down` | Move in the tree, or scroll the XAML |
| `Right`, `Left` | Expand or collapse a tree node; scroll the XAML sideways |
| `Ctrl+Home`, `Ctrl+End` | Top or bottom of the XAML |
| `F10`, `Alt+F`, `Alt+V` | The menus. GNOME Terminal takes `F10` for its own menu unless that is turned off in its preferences. |
| `Esc` | Close the open menu or dialog; otherwise quit |
| `Ctrl+Q` | Quit |

The save dialogs suggest the CLI's output name (`button.xaml`) in the opened file's directory, and ask before
replacing a file (Enter keeps the existing one). The mouse works too: click a node to select it, and scroll the XAML
with the wheel.

| The metadata tables | A file that can't be decompiled | Saving |
|---|---|---|
| ![Metadata of BUTTON.GENERIC.XBF, with its type namespaces expanded](images/xbf-viewer-metadata.png) | ![An XBF v2 resource, with the reason it can't be decompiled](images/xbf-viewer-error.png) | ![The Save XAML dialog](images/xbf-viewer-save.png) |

The screenshots show a sample DLL built for the tests, not a Microsoft file.
