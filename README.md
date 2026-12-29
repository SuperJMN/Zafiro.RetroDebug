# Zafiro.RetroDebug

One command for inspecting a ROM from the terminal, a script or a coding agent.
Open a cartridge, drive the controller, stop at a function and look at the bytes,
registers and picture together. The CLI runs the Zafiro debuggers in process.
It needs no separate emulator, MCP registration or network service.

| System | ID | Cartridge | Debugger package | Native operations |
| --- | --- | --- | --- | ---: |
| Game Boy family | gb | .gb, .gbc | Zafiro.GameBoy.Debug.Mcp 0.0.24 | 46 |
| NES | nes | .nes | Zafiro.Nes.Debug.Mcp 0.0.14 | 43 |
| Master System | sms | .sms | Zafiro.MasterSystem.Debug.Mcp 0.0.6 | 51 |
| Game Gear | gg | .gg | shared with Master System | 51 |
| Mega Drive / Genesis | md | .gen, .md, .bin, .smd | Zafiro.MegaDrive.Debug.Mcp 0.0.3 | 50 |

## Install

With the .NET 10 SDK, install the tool from NuGet:

```sh
dotnet tool install --global Zafiro.RetroDebug
```

## Start with a ROM

Build a RetroSharp cartridge and its matching symbols together. For example,
`retrosharp --target md --out game.gen --symbols-out game.sym game.rcs`.
Then, from one working directory, run the following commands.

```sh
retrodebug open game.gen --symbols game.sym
retrodebug break 'Main()'
retrodebug continue
retrodebug registers
retrodebug disassemble --count 8
retrodebug find player --limit 10
retrodebug close
```

Omit `--symbols` for ROMs without symbols. The file extension selects the
machine. Use `--system` to override it, especially for ambiguous .bin files.
Sega loaders also accept a ZIP with one supported ROM. For region, mapper and
FM settings see `retrodebug call load_rom --system sms --help`.

## Sessions and scripts

Each `open` starts a local process for that user, working directory and
`--session` name (default `default`). Calls in the same session take turns over
a local named pipe. The emulator stays in memory between commands, including
the breakpoints and last writers. Opening over a live session fails. Use
`close` to release it. An idle process exits after one hour without CLI calls.
Save a snapshot first if you need to return later.

```sh
retrodebug --session left open game.gen
retrodebug --session right open game.gen
retrodebug --session left press left --frames 30
retrodebug --session right press right --frames 30
retrodebug --session left screenshot left.png
retrodebug --session right screenshot right.png
retrodebug --session left close
retrodebug --session right close
```

Use `retrodebug script investigation.rdbg --json` for a reproducible run in a
fresh, disposable session. `script -` reads standard input. Each nonblank line
is a command without the executable name. Use single or double quotes for
spaces, an outer pair of single quotes for JSON, and a leading `#` for comments.
Paths are relative to the invoking directory. Scripts never evaluate shell
expressions. They stop at the first error and release the emulator on exit.

The following example uses RetroSharp's Mega Drive Sprite Draw sample.
Choose fresh paths for artifacts. The CLI refuses to overwrite a screenshot.

```text
open sprite.gen --symbols sprite.sym
run 10
assert x == 40
screenshot before.png
press right --frames 60
read x y
assert x == 100
screenshot after.png
sprites
close
```

## Debugging from an agent

Start with `retrodebug --help`. Use `retrodebug read --help` for a command,
`retrodebug capabilities --system md` for the available names, and
`retrodebug call trace_writes --system md --help --json` for one complete
schema. `capabilities --json` returns the full catalog. All discovery works
without a running session.

`--json` returns one JSON value per successful command on stdout, including
one line per command in a script. Errors go to stderr with an exit status
of 1. Failed assertions and unmet frame deadlines exit with 2. A breakpoint,
watchpoint or execution limit can end a run early. Inspect the returned stop
reason and actual frames before assuming that every requested frame ran.

| Task | Example |
| --- | --- |
| Find and inspect a variable | `find health`, `resolve health`, `read health lives` |
| Read a word or a byte range | `read x --length 2 --signed`, `read 0xFF0000 --length 32` |
| Patch bytes in the running machine | `write 0xFF0000 01FF` |
| Inspect execution | `state`, `step 5`, `over`, `out`, `registers`, `disassemble 'Main()'` |
| Stop at code | `break 'Main()'`, `continue`, `breakpoints`, `clear-break ID` |
| Stop on a bus access | `watchpoint health --access write`, `continue`, `last-writer health`, `clear-watch ID` |
| Sample changes | `watch x --frames 120 --changes-only` |
| Check a value at frame boundaries | `hold right`, `until 'x >= 100' --max-frames 120`, `release` |
| Inspect the picture | `sprites`, `tilemap`, `region 0 0 16 16`, `screenshot frame.png` |
| Save frames 10, 20, …, 100 | `screenshot --every 10 --frames 100 --out captures` |
| Repeat from a snapshot | `save before.state`, `press a --frames 5`, `load before.state` |

Use explicit hexadecimal addresses like `0xC000` or decimal numbers with the
common commands. Byte strings for `write` follow memory order. `read` returns
hex bytes and an integer for lengths 1 through 4. The default is unsigned
little-endian for RetroSharp variables. Select `--endian big` for native 68000
words. `watch`, `until` and `assert` accept the same numeric options and check
the initial value at frame +0. The comparison operators are `== != < <= > >=`.
Use `condition 'D0 == 0x10'` for instruction-level conditions on Mega Drive.
Use `continue` for exact breakpoint stops. Frame stepping follows the native
backend's breakpoint semantics. On banked Game Boy and NES code check which
bank is mapped at a stop. The two backends break on the CPU address.

## Hardware operations

```sh
retrodebug md vdp
retrodebug md z80
retrodebug md ym2612
retrodebug read 0xF000 --space vram --length 32
retrodebug trace writes --space vram --frames 3 --max-entries 64 --json
retrodebug audio mix.wav --frames 60
retrodebug call run_input_timeline --segments '[{"frames":60,"buttons":"right a"}]'
```

The system prefix checks the active machine. Other examples include
`nes mapper`, `gb oam`, `sms vdp`, `gg psg` and `trace video --frames 1`.
For a Game Boy session, `open demo.gb --command-port 0` enables the optional
loopback RetroArch command endpoint. Use `endpoint`, `start-realtime` and
`stop-realtime` for an external host. Stop real-time play before exact stepping.

`call OPERATION` invokes the underlying adapter directly. Arguments can be
positional or named, e.g. `call read_memory --address 0xC000 --length 16`.
Options accept camelCase or kebab-case. Use JSON for array and object inputs.
Native argument formats, bounds and file rules come from the selected debugger.
For example, Game Boy and NES use `--steps '[{"frames":5,"buttons":["a"]}]'`
for `run_input_timeline`. Snapshots are backend and ROM specific. They do
not serialize the CLI session or its debugger configuration.

To expose the original tools to an MCP client, start a separate
`retrodebug mcp --system md` process over stdio. This mode has its own
emulator, uses native symbol parsers and serves the original tool names.
`sms` and `gg` select the same adapter. Use the correct extension or the
native loader's system option. The CLI also accepts spaces in Sega labels.

## Build from source

The .NET 10 SDK restores the pinned debugger packages and builds the CLI,
including the emulator assemblies and their command adapters. No sibling
checkout is required. Tests run small synthetic cartridges through the CLI.

```sh
dotnet test -c Release
dotnet pack src -c Release -o artifacts
dotnet tool install --global Zafiro.RetroDebug --source ./artifacts
```

For a standalone executable, select a runtime identifier for your machine.

```sh
dotnet publish src -c Release -r linux-x64 --self-contained true \
  -p:PackAsTool=false -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true \
  -o artifacts/linux-x64
```

The NuGet package includes the debugger packages' third-party notices and
license files under `notices/`. Keep those notices with binary distributions.

## License

The source code in this repository is available under the [MIT License](LICENSE).
The NuGet package and standalone builds also contain the debugger packages, and
the NES debugger includes code under WTFPL and GPL-3.0-or-later. Its terms apply
to those binaries, so the package declares `MIT AND WTFPL AND GPL-3.0-or-later`.
