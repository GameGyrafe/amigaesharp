# Status

## Minimum system: Amiga 1200 (decision)

The minimum system is now an **Amiga 1200: 68020, AGA, 2 MB chip RAM, Kickstart 3.1, hard disk install**. Classic builds use `-m68020` (target table, smoke test), the CLI defaults to `--model A1200`, and the docs and `AGENTS.md` say so. Planned beyond classic 68k: PowerPC (AmigaOS 4, MorphOS), RTG cards and AROS. Support for A500/A600, 68000 and Kickstart 1.x/2.x is dropped. Older "Kickstart 2.04 / A500+" results below are historical: they were true when run and are not part of the matrix any more.
- Cleanup done: the host fake's default chip budget is 2 MB (also in the host-gcc exec shim), and comments and `docs/MEMORY.md` no longer describe a stock A500. 136 unit tests pass.
- **68020 instructions used on purpose:** `Fix * Fix` is now `(a * b) >> 16` through a 64-bit product, which gcc turns into a single `muls.l` with a 64-bit result (checked in the compiled output: no helper call); the 68000 four-partial-product version is gone. `Fix / Fix` calls a prelude function `es_fixdiv` (new `[Native]` attribute for extern methods the emitter defines itself) that uses one `divs.l` (64/32) when the quotient fits in 32 bits and the software 64-bit divide when it does not; division by zero gives 0 on the Amiga and throws on the host. Verified: all 225 pairs of 15 edge values (negative, `int.MinValue`, quotients that overflow) match an independent exact-integer reference on Kickstart 3.1 (A1200), the same computation passes under host gcc (the portable path) in a unit test, 137 unit tests pass, and the 17-sample A1200 regression gives 300 `ok` with no `FAIL`. Not verified: speed (no cycle measurement was made, so the gain is expected, not measured), 68030/040/060, and `divs.l` on real hardware.
- **AROS (m68k) via FS-UAE's built-in AROS ROM replacement, `--model A1200`, no Kickstart:** the m68k builds run unchanged (same hunk executables). 15 of 17 samples print only `ok` lines (hello, phase2, memory, generics, properties, operators, language, cards, rummy, sound, collections, rtg, inherit, lambdas, linq). **2 checks fail, both pixel read-backs in graphics:** `samples/aga` "the blitted pixels have the 24-bit colours of the image" and `samples/screen` "blitted card matches the planar data pixel for pixel". Investigated for `screen`: on the AROS ROM replacement a blit leaves a destination pixel unchanged when the source pixel's palette index is 0, as if index 0 were transparent (every wrong pixel had expected index 0 and kept the old background colour; the other 5000+ pixels were right; it happens at word-aligned and unaligned x and at different rows). Giving the blit zero-filled planes instead of NULL planes for the missing depth did not change it, so it is not the NULL-plane convention. `aga` fails on the same kind of pixel (not separately confirmed). This looks like a quirk of that AROS version's `BltBitMapRastPort` (real AmigaOS copies index 0 like any colour), not a bug in E#; no workaround was added. A real AROS install was not tried. The ROM replacement is not a real AROS install: native AROS (hosted or x86/ARM, new toolchain image) is not built or run, and nothing was run on real AROS hardware.
- **AROS x86-64 target (`--target aros`, new):** defines `AMIGA`, `AROS`, `X86_64`; compiler `x86_64-aros-gcc` 9.1.0 from the toolchain image `amigadev/crosstools@sha256:9c4e978301da6b6584d68d4014caa1fa9e2689529e79e71f7190d40d1cb62e50` (about 5.4 GB on its own; it is now also a stage of the combined `esharp-amiga-toolchain` image from `docker/Dockerfile`, which is 5.66 GB with all four compilers; `docker/smoke-test.sh` builds an x86-64 ELF with it, and `linq` and `cards` were built with `--target aros --docker esharp-amiga-toolchain`; running those builds on hosted AROS from the combined image was not repeated), with `--sysroot=/opt/x86_64-aros`. All 17 samples compile to AROS ELF executables. **Run on hosted AROS (x86-64, nightly 20261104, `linux-x86_64-system` archive, run headless under xvfb with a patched `S:Startup-Sequence`; output to a file):** all 11 pure-computation samples ran: hello, phase2 (32 ok), generics, operators, properties, collections (20 ok), inherit (24 ok), language (28 ok), lambdas (16 ok), linq (37 ok), and memory (18 ok, 1 FAIL: "chip block is in the chip address range", which assumes 32-bit chip addresses). The first run exposed a real bug: `string.Length` was emitted as `__builtin_strlen`, which became an undefined `strlen` symbol that the AROS loader resolved wrongly (garbage length, crash in `Hashing_Text`). It is now an emitted `es_strlen` helper, libc-free on every target. A booted AROS x86-64 ISO under QEMU (software emulation) reached the Workbench desktop, but no E# program was run there. Not verified: the screen, sound, file and input samples (see below), real AROS hardware, and hosted AROS i386. **64-bit pointer port (done):** tag lists are pointer-sized (`nuint[]`; the emitter now maps `nint`/`nuint` to `intptr_t`/`uintptr_t`), file handles are `nuint`, the BitMap is built with typed writes, and struct offsets (Window, Screen, IntuiMessage, IOAudio) have a 64-bit set under `#if X86_64`, measured with `offsetof()` against the AROS headers. Pool items are 8-byte aligned. On hosted AROS x86-64: `screen` passes completely (including the card blit pixel for pixel, which fails on the m68k ROM replacement), `aga` passes its fallback checks, `rtg` passes except "the native screen is not RTG" (every AROS screen is RTG, so that check cannot hold there), file loading in `sound` passes (write, load, delete), `memory` passes with its 32-bit chip-address check skipped on AROS. **Higher resolution on AROS (cards, rummy):** after the 320x200 self-checks the games open a 640x400 screen. On an RTG mode they use a second asset set, drawn at that size and not enlarged: `tools/CardArt --hd` draws 64x80 cards with vector shapes (anti-aliased suits, stroke-drawn rank letters, court cards, pip layouts, card back, arrows) and a smoothed copy of the 5x7 font, edges baked against the table or button colour because the blit mask is one bit. The set is one 896x496 sheet (56 colours, 24-bit palette) generated once into `samples/shared/cards-hd/Assets.g.cs` under `#if AROS` and used by both games through an `esharp.include` file (the CLI adds the listed directories to the sample's sources) (new manifest key `"if"`), so the m68k builds do not carry it. Without an RTG mode they fall back to the 32x40 art drawn 2x2 (`Video.BlitMaskedScaled`, unit-tested). Seen working with scripted input on hosted AROS. `cards` now checks the drawn 64x80 card against the sheet pixel for pixel (it passes on hosted AROS, nightly 20261106; the 20261104 nightly is gone from SourceForge); `rummy` does the same for a normal glyph, a big glyph and the card back (all pass); the other glyphs, the court cards and the full rummy screen were reviewed by eye only. The A1200 / Kickstart 3.1 regression is unchanged (300 ok, no FAIL). The one generated source is about 2.5 MB. **Sound on AROS (works):** the earlier hang was the host's ALSA setup, not E# or AROS itself. AROS's `audio.device` is AHI-based; on a headless host with no usable sound card its ALSA mode hangs (in `OpenDevice`, or in the first write when the ALSA config is only half valid; a `ctl null` line is not a real ALSA plugin). With AHI's `void` mode as the only audio mode (it takes samples and paces them in real time, no card needed; `tools/aros-hosted/aros-hosted.sh` sets this up in its scratch copy of the archive) `sound` passes completely on hosted AROS (21 ok, no FAIL): writes finish after the right time, looping voices keep playing and two voices play together. One platform change was needed: AROS's `audio.device` shares its channels, so four requests for "any one channel" got units 1, 2, 1, 2 and a later request stole an earlier one's channel (its writes then failed with ADIOERR_NOALLOCATION); on AROS `Sound.Open` now asks for one fixed channel per voice (`#if AROS`; the Amiga path is unchanged and `sound` on the A1200 / Kickstart 3.1 still gives 21 ok). Real audible output on AROS (a real card) was not tried. The 64-bit IOAudio offsets are right (open, key and unit read back correctly), `cards` and `rummy` run on hosted AROS under Xvfb with scripted XTEST input (cards: three clicks on the higher/lower buttons gave three right guesses; rummy: a click on the stock drew a card, 36 left) and their self-checks pass (rummy 27 ok); screenshots taken with `xwd` look right. The harness (Xvfb, a patched `S:Startup-Sequence`, a ctypes XTEST helper) is `tools/aros-hosted/aros-hosted.sh` (re-run on the 20261106 nightly with `cards`). gcc still warns about incompatible pointer types and BPTR integer conversions (no behaviour change). The A1200 / Kickstart 3.1 regression after the port gives the same 300 `ok` lines and no FAIL as before. A 32-bit AROS (i386) toolchain was not found as an image.
- **Kept on purpose:** `HasAga()` and `HasRtg()` with their fallbacks. A classic A1200 always has AGA, but PowerPC, RTG-only and AROS targets may not, so the checks stay as the portable way to ask. **Not yet done:** using 68020 instructions deliberately and AROS (a new target, untested).
- Verified after the change: all 17 samples built with `-m68020` and run on Kickstart 3.1 (A1200) in FS-UAE: 300 `ok` lines, no `FAIL` (the script shows only the last 25 lines of each sample, so long ones are truncated), 136 unit tests pass. Not verified: PowerPC, real hardware, a 68000/Kickstart 2.04 run (no longer supported).

## Native AROS in a QEMU PC VM: `--aros-vm` (issue #222)

All of this ran on the dev host only (2027-01-02), in QEMU 10.2 with software emulation (TCG; `/dev/kvm` was not usable
there), never on a real PC. The `aros` and `aros-i386` targets without `--aros-vm` run on hosted AROS as before; that path is
unchanged.

- **Runner (new):** `esharp run|test --target aros --aros-vm` boots native AROS pc-x86_64 in `qemu-system-x86_64`, and
  `--target aros-i386 --aros-vm` pc-i386 in `qemu-system-i386` (`src/ESharp.Cli/ArosVm.cs`, [tools/arosvm](../tools/arosvm/README.md)).
  The boot image is a test copy of a pinned AROS nightly boot ISO, made once per user by `tools/arosvm/fetch-aros.sh x86_64|i386`
  (or `esharp arosvm fetch`) in `${XDG_CACHE_HOME:-~/.cache}/esharp/arosvm` (`ESHARP_AROS_VM`): the download is checked by
  sha256, then `xorriso` (in a throwaway container of the pinned Debian image) writes the copy with the ISO's first boot entry
  plus `debug=serial` and no menu wait, and a hook in `S:User-Startup`. Nothing of AROS is in the repository. Every run boots
  that copy from a read-only CD with a second CD `ESTEST:` (the program, `autorun`, `estype`); the hook runs `ESTEST:autorun`
  before Wanderer, the program's output goes to `RAM:` and `estype FOLLOW` copies each line to the kernel debug output, which
  goes to the serial port; the return code follows the program. There is no hard disk, so nothing is written and no overlay is
  needed. `--screenshot` saves a QMP screendump after `SHOT`, `--serial` the kernel and Trace lines; an AROS alert during the run
  counts as a failure in `esharp test`. One run at a time (a lock, a check for a running QEMU on the cache, the pid file of the
  other VM runners). `esharp doctor` and `esharp arosvm check` show the cache. Not there yet: `--input`, `--files`, a Wanderer start.
- **Pins:** the nightly 20270101 for both ports: `AROS-20270101-pc-x86_64-boot-iso.zip` sha256
  `a17fa9d80e2fafea45ad6a182da0f5a14896fae92c3361de84f2f73fda6ce6be` and `AROS-20270101-pc-i386-boot-iso.zip` sha256
  `a29fe511507252b29641d39175c2161810773dc631f43f511833aae8b2779b58` (SourceForge's MD5 files matched too). It is not the
  hosted pins' date: on 2027-01-02 the SourceForge `nightly2` folder kept only 20261224 to 20270101, and only 20270101 had the pc
  ISOs. The programs built by the pinned toolchains (the `x86_64-aros-gcc` 9.1.0 of the Amiga toolchain image, the `i386-aros-gcc`
  6.5.0 of `esharp-aros-i386`) ran on it unchanged. `fetch-aros.sh --archive <zip>` takes a kept copy once it is rotated out.
- **Boot time under TCG:** the program starts 4 to 5 s after the QEMU start (the runner prints it), on both ports; a whole
  `esharp test` of a pure sample (host run, AROS build, boot, run, quit) took 10 to 11 s.
- **`esharp test --aros-vm` results, pc-x86_64** (`--docker esharp-amiga-toolchain`), the same ok lines as the host, return code 0,
  no alert: language 39 ok, linq 37, objects 24 (also with `--args "SEED=42 auto"`), patterns 23, closures 38, collections 20,
  generics 24, inherit 24, lambdas 16, operators 20, properties 18, refs 18, names 12, dates 19, iff 34 (the E# reader and
  writer: no `iffparse.library` on the CD was checked for), memory 19, phase2 32, screen 23 (the card blit pixel for pixel),
  sound 21, controls 12 (after the sample change below). `retcode --args TARGETRC=5` fails as it should ("AROS returned 5, the
  host 0"). **pc-i386** (`--docker esharp-aros-i386`): language 39, linq 37, objects 24, patterns 23, closures 38, inherit 24,
  lambdas 16, refs 18, iff 34, controls 12, screen 23, sound 21, memory 19, all as the host.
- **amigalibdemo on pc-x86_64** (the E# library in `ESTEST:Libs`, added to `LIBS:`): 34 ok, 2 FAIL, return code 10. The two
  FAILs are the exact free-memory checks "all memory back after the expunge" and "all memory back after the delayed expunge":
  after the expunge about 297 KB more memory was free than before (1039240912, then 1039538016), so the memory flush freed more
  than the library gave back (a leak would show less), and the run's output file in `RAM:` changes between the two
  measurements, as with the MorphOS runner, where the sample skips these checks. The sample was not changed; the other 34
  (two openers with their own data, every function, expunge, reload, open count) pass.
- **controls (sample change):** native AROS's lowlevel.library takes a forced port type but then reads the port as "not
  available" (kind 0; no joystick in the VM), as AmigaOS 4 does; the two checks that read the forced kind back failed. The
  sample's `KindOrNotAvail` now accepts that answer on AROS too (`#if PPC || AROS`, with a note line); hosted AROS refuses the
  forced type, so it never gets there.
- **Graphics (bonus):** `cards` runs its self-checks: pc-x86_64 16 ok (with the high-resolution card pixel for pixel, as on hosted
  AROS), pc-i386 15 ok (no high-resolution mode there, so the 2x2 fallback art; that check does not run); the five click checks
  stay host-only without `--input`, so `esharp test` reports them missing. Screenshots (read with the character map): on pc-x86_64
  the display is 1280x800 and cards' 640x400 screen sits in its top-left corner (green table, three cards, the card back, the
  Higher and Lower buttons); on pc-i386 the display is 640x480 with the same picture in 640x400 (a reduced palette: the
  colours differ by a step). `gui` on pc-x86_64 opens its GadTools window on a 1280x800 Workbench screen (title bar, the string
  gadget with its label, the Hello button and the text line are drawn; Wanderer is not running yet, so the screen is grey) and
  then waits for a click that cannot come without `--input`, so the run ends at the timeout (2 ok before that).
- **A crash seen and fixed in the harness:** `estype`, built with the usual C startup code, crashed in one boot out of four when
  started with `Run` (an "Illegal address access" alert in exec's `RemHead` at the start of the process, before it sent a line).
  It now has its own entry point, no C library, and reads its arguments with `ReadArgs`; in 17 loop boots and about 40 CLI runs
  since, no alert came. The cause inside AROS was not looked for.
- **Verified:** the unit tests (`ArosVmTests`: cache folder, QEMU command line, `autorun`, the serial parse with kernel lines, the
  alert count, the CD images, the option checks, and `estype.c` itself run on the host C compiler against stand-ins for the AROS
  calls), and `ESHARP_AROS_VM_TESTS=1 dotnet test --filter ArosVmTests` (boots pc-x86_64: output, `SHOT` and a later line,
  return code 5, the Trace line in the serial file, a screenshot; 8 s). **Not verified:** real PC hardware, KVM (`-accel kvm` is used
  when `/dev/kvm` opens; only TCG ran), the EFI boot of the ISO (the test copy keeps only its BIOS boot entry), amigalibdemo on pc-i386, MUI (Zune), boopsi, requesters, `--input`, the samples not listed above, and a
  local (non-Docker) AROS toolchain building `estype`.

## Optional arguments left out of a call (issue #88)

- **What was wrong.** C has no default arguments, and a call that left out optional arguments (`F()` for `F(int n = 5)`) passed too few arguments in C. An implicit `base()` call to a constructor whose parameters are all optional was ES0099 (#87).
- **Now** the emitter fills in each left-out parameter with its default value, in parameter order, so named arguments that skip parameters work too (`G(c: 9)`). This covers method, instance, interface, delegate and event calls, `new`, `this(...)` and `base(...)`, the implicit `base()` of a constructor without an initializer and of a class without a constructor, and held delegate calls (#175). Raising an event (`Ev(c: 8)`, `Ev?.Invoke(c: 9)`) runs the arguments into temporaries in the order written and passes them by parameter, so named arguments that skip or reorder parameters (`Ev(b: 2, a: 1)`, wrong before this change too) reach each handler in the right places (`CEmitter.Closures.cs` `EventRaise`). Defaults are constants (numbers, `bool`, `char`, strings, enums, `null`) or `default`; an `in` parameter gets the value through a compound literal (`src/ESharp.Compiler/CEmitter.Order.cs` `CallArgs`, `DefaultArgument`; `CEmitter.cs` `ImplicitBaseConstructor`).
- **Also fixed:** a whole-number `float` or `double` constant (`float f = 2` as a default, or the literal `2f`) is written with a fraction (`2.0f`, `3.0`): `2f` is not a C number (`ConstantLiteral`). A parameter slot that `CallArgs` cannot fill is ES0099 instead of a silent `0`, and an implicit `base()` whose constructor has no source reports at the class.
- **Still ES0099:** a left-out parameter with no default value (`[Optional]` alone), a caller-information parameter (`[CallerLineNumber]` and the others), a `decimal` or `Nullable<T>` default, a call that leaves out optional arguments before a `params` array, and an implicit `base()` whose constructor has a `params` array or a parameter with no default. The implicit `base()` message now points at the class or constructor name, without nested quotes.
- **Verified (2026-11-29, Windows 11, MinGW-w64 gcc 16.2):** `OptionalArgumentTests` (12 tests) compile the programs and run the generated C with host gcc (`-Wall -Werror`); the PlatformSubclassTests case that expected ES0099 now runs and gets `N == 5`. `dotnet test`: 1035 passed, 8 skipped, 1 failed: `NewIconsTests.The_floppy_pack_strip_script_leaves_the_icon_as_EsNewIcons_false_writes_it`, which fails the same way on main on this machine (no `python3`, exit 9009). Generated m68k C (`build --emit-only`, the 51 sample programs, not `samples/packages`): the same as main for every sample. Not verified: clang `-Wall -Werror` (CI's), the new tests under the sanitizers, any emulator, os4, AROS, MorphOS and real hardware.
- **Re-verified after review (2026-12-27, rebased on main, same machine):** `OptionalArgumentTests` (13 tests) pass, including the new event test (`Ev(c: 8)`, `Ev?.Invoke(c: 9)`, `Ev(b: 5)`, `Ev(b: 2, a: 1)`, side effects in source order, `Ev()`), which fails without the `EventRaise` change (`812 912 513 213 742 74 123`); the floating-point test now covers `float f = 2`, `double d = 3` and the literal `2f`. `dotnet test`: 1077 passed, 11 skipped, 1 failed (the same `NewIconsTests` case, no `python3`, exit 9009). Not verified: as above.
- **Verbatim names (`@class`, follow-up to #187, 2026-12-29):** a named argument with a verbatim name (`F(@class: 1)`, `Ev(@class: 9, a: 1)`) threw `IndexOutOfRangeException` in the compiler, and a parameter or local named `@class` was written into the C with its `@` (a gcc error). Both came from reading a name as its source text (`Identifier.Text`, with the `@`) instead of its value (`Identifier.ValueText`); the compiler and the analyzer now use the value everywhere, and so does the type list of an E# shared library's `[LibraryBinding]` (namespace parts too) and the sdl emitter that matches statics against it (`OpenerOf` built `@event.@class` with `ToDisplayString`, the list said `Lib.@class` before and would have said `event.class`). The two differ only for verbatim and escaped names, and no sample or library source uses one, and the generated m68k C (`build --emit-only`, the 51 sample programs, not `samples/packages`) is byte for byte the same as on main. Verified: `OptionalArgumentTests.Named_arguments_with_verbatim_names_find_their_parameters` runs the C with host gcc (`16 32 19`), and fails without the change; `Verbatim_and_escaped_names_reach_the_C_by_value` (initializer fields, a `\u0061bc` local, `out var @do`, `is var @class`, `foreach (var @int ...)`, host gcc); `AmigaLibraryTests.On_sdl_a_library_type_with_verbatim_names_keeps_its_statics_per_opener` (a library type `@event.@class` on sdl: each opener has its own static, host gcc `5 2`; fails without the list change); `dotnet test` on Linux: 1096 passed, 4 skipped. Not verified: any emulator or VM (the samples' C is the same).

## MorphOS: the last sample runs in the VM: asl, wbstart, precompiled packages, boopsi drag (issue #182)

All of this was run in the MorphOS 3.21 QEMU pegasos2 VM only (the maintainer's VM, `ESHARP_MORPHOS_VM=<vm dir>`,
`--docker esharp-amiga-toolchain`, 2026-12-29); real MorphOS hardware: not verified. The four items the step 3 section below
listed as not run now run. No E# bug showed up; the only code change is in the morphos runner (two options and two input steps).

- **Runner: `esharp run --target morphos --files <dir>` and `--desktop` (new, morphos only; other targets refuse them).**
  `--files` puts the folder on the CD as `ESTEST:Files` and `autorun` copies it into `RAM:` (`Copy ESTEST:Files/#? RAM: ALL QUIET`)
  before the program. `--desktop` does not start the program: `autorun` writes the start marker and a `SHOT` line and returns,
  the Startup-Sequence goes on to `LoadWB`, and Ambient shows the `ESTEST` CD on its desktop; the `--input` script, sent after
  that `SHOT`, waits for Ambient and starts the program from its icon; the run ends after the input and the screenshot (no output
  is read: a Workbench start has none). The input script has two new steps for morphos: `dbl X,Y` (a double-click: two clicks
  180 ms apart) and `sleep S`. Without the new options the `autorun` script is the same text as before (a unit test compares it).
  tools/morphosvm/README.md and docs/GUIDE.md describe them.
- **samples/asl (verified):** `run samples/asl --target morphos --files <dir with a file asl-open>`: the file requester opens on
  the sample's 640x256 2-plane screen (in the corner of a 640x480 mode). Its frames and gadgets are drawn, but no text at all
  (title, labels, buttons, list entries; read at `--step 1`): the same thing as `Text` on a program's screen in this VM (issue
  #197, the emulated card); asl's own drawing, not E#'s, so nothing in E# changes it, and the positions were found by trying,
  with `sleep` steps between the tries. After 12 pairs of small moves, `screen 640,256;click 300,247` (the File field), the keys
  32,33,40,11,24,25,18,54 (`asl-open`) and `click 200,235` (OK) printed "result: picked RAM:asl-open" and "ok the requester
  returned" (4 ok, the 3 before SHOT and that one; 0 FAIL); the same with `click 440,235` (Cancel) printed "result: cancelled".
  OK with an empty File field also prints "result: cancelled": `Asl.PickFile` returns null when no file name was given (as
  documented). Without `--files` the sample stops before the requester, as before (3 ok).
- **wbstart, a Workbench start by double-click (verified):** `run samples/wbstart --target morphos --desktop --input "sleep 40;dbl
  200,70;sleep 6;dbl 250,220;sleep 8" --screenshot shot.png`. A shot after `sleep 40` shows Ambient with the icons MorphOS,
  Trashcan, ESTEST, Work and Ram Disk along the top (labels read at `--step 1`); a double-click on the ESTEST icon opened its
  drawer with one icon (the program's, the E# icon; Ambient shows only files with a `.info`), and a double-click on that started
  it: the window shows "Arguments 2", "SEED 42", "AUTO yes" and "Stack (not read)", so the arguments are the icon's tool types
  (WbStart.csproj, `SEED=42;AUTO`), as on the other targets. The program was not closed (the run ends with the screenshot).
- **Precompiled packages (verified):** Tween and Checksum packed with their binaries for all six targets into a local folder feed
  (`dotnet pack ... "-p:EsCommand=dotnet run --project $PWD/src/ESharp.Cli --"`, `NUGET_PACKAGES` an empty folder, never
  published), TweenDemo restored from it; `esharp test samples/packages/TweenDemo --target morphos`: "Package
  ESharpSample.Checksum 1.0.0: linked from its precompiled morphos binary (2 object(s)); its sources are not compiled" and
  "Package ESharpSample.Tween 1.0.0: linked from its precompiled morphos binary (1 object(s), 2 generic copies)", host 22 ok,
  MorphOS 22 ok, 0 FAIL, return code 0, "Host and MorphOS agree on every check". `run --screenshot`: the ball sprite at five
  points along the arc and the grey bar at the bottom on the 320x200 screen with "TWEEN + PACKAGE ART" in it (read at `--step 1`).
- **boopsi slider drag (verified):** `run samples/boopsi --target morphos --args WAIT --input "<12 pairs of small
  moves>click 67,69;rel 81,24;down;rel -40,0;rel -40,0;up;click 200,120;key 64;key 1;key 2;key 10;key 10;key 68;click 51,42"`:
  the knob (at 45 of 100, x 138 to 158 at y 90 to 97 in the window) was held and moved 80 pixels left: "slider at 35", "at 25",
  "at 15", "at 5", "slider released", then "events: 1 click(s), 4 slider update(s), last position 5, 1 Return(s), 6 key(s)",
  "text accepted: Amiga 1200", "ok the slider's moves arrived and match its position", boopsi: all ok. A shot of the same run
  without the close shows the knob at the left end of the slider.
- **Tests:** `MorphOsVmTests`: the `autorun` text without options, `--files` (the copy before the program, the folder copy),
  `--desktop` (no program line, the `SHOT` line the host reads), `dbl` and `sleep`, and the two options refused for other targets.
  Generated C: no file under src/ESharp.Compiler, src/ESharp.Runtime or src/ESharp.Platform changed, so the C of every target is
  the same as before. `dotnet test`: 1101 passed, 4 skipped, 0 failed.

## MorphOS: serial Trace, Trace.Where offsets and `esharp addr` (issue #213)

All of this was run in the MorphOS 3.21 QEMU VM only (`esharp run --target morphos`); real MorphOS hardware: not verified.

- **Trace.Line/Value/Write (verified):** they already went out through `RawPutChar` (the MorphOS runner work); docs/DEBUGGING.md
  said otherwise and is fixed. `esharp run samples/trace --target morphos --trace --serial f` printed `trace sample done, sum 14` and
  the nine trace lines (`trace start`, `square arg=1`, `sum=1`, ..., `negative: n=-42`, `trace end`) in the serial file, apart from
  the program output (the runner keeps the program's `ES: ` lines and its return code marker out of what `--serial` writes).
- **Trace.Where (verified):** on MorphOS it now prints `label: hunk N offset 0x…` from sysdebug.library's `SysDebugFindSeg`, the
  numbers MorphOS's own exception report uses (`[Hunk 1 Offset 0x…]`). If the library does not open, the line gives the address.
  The C is only in the C of a morphos build: the C of trace, crash, hello and cards for m68k, os4, aros and sdl (with and without
  `--trace`) is byte for byte the same as before; for morphos only crash with `--trace` differs.
- **MorphOS hunk numbers (found, verified for samples/crash):** a probe build that asked `SysDebugFindSeg` about a symbol of every
  loaded section gave: the loaded sections in section-table order counted from 1 (`.text` 1, `.init` 2, `.ctdt` 4, `.rodata` 5,
  `.ctors` 6, `.dtors` 7, `.data` 8, `.bss` 10), with `.sbss` in the hunk of `.sdata` (9), after its bytes. `esharp addr --target
  morphos` uses that numbering for `hunk N offset X` and for the report's `[Hunk N Offset X]` (and lists each section's hunk).
  Empty sections: not seen, left out (a guess).
- **samples/crash (verified):** `esharp run samples/crash --target morphos --trace --serial f --args CRASH`: the trace has `main: hunk 1
  offset 0x17f0`, `checksum: hunk 1 offset 0x11e0`, `divide: hunk 1 offset 0x18c4`, `poke: hunk 1 offset 0x18e8` (the `bl` of each
  call in the disassembly); `esharp addr` maps them to Crash.cs 51, 27, 38 and 44. The zero divide does not trap. The write through
  the null reference gives an exception report on the serial port (`Exception 3 <Illegal Data Access at 00000000 ...>`), whose
  `SRR0[...] -> ESTEST:crash [Hunk 1 Offset 0x000018f8]` maps to Crash.cs:45 (`_box!.Value = value;`, Poke inlined into Main at 61),
  the faulting `stw`. Then the program went on (`still running: nothing trapped`, return code 0), in all three runs; earlier notes
  below said the program ended there, which these runs did not show. No requester on the screen (screenshot after SHOT: the plain screen).
- **Tests:** `dotnet test` 1080 passed, 4 skipped, 0 failed; new: the MorphOS report lines parsed, the hunk numbering on the section table of the
  crash build, the MorphOS Trace.Where C built with host gcc against a stand-in sysdebug.library, and (with the toolchain image) a
  morphos build of samples/crash whose trace calls, faulting store, `.data` field and `.sbss` variable map through `esharp addr`.

## PowerPC: `[Interrupt]` vertical blank servers on AmigaOS 4 and MorphOS (issue #200)

`[Interrupt]` methods and `Interrupts.AddVBlank` / `RemoveVBlank` were `ES0099` (and `AddVBlank` returned -1) on the PowerPC targets.
They now work there; sdl keeps its `ES0099`.
- **MorphOS:** exec calls a server through the 68k emulation, as on the classic Amiga (is_Data in a1, the result in d0). `&M` is a
  `const struct EmulLibEntry` gate with TRAP_LIB, the same kind `[HookEntry]` uses there; its function reads is_Data from `REG_A1` and
  returns what `M_isr` returns (0 for a void method, so the chain goes on). The node stays NT_INTERRUPT.
- **AmigaOS 4:** the server is native PowerPC. `Interrupts.AddVBlank` writes the node type NT_EXTINTERRUPT (20, a native server) instead of
  NT_INTERRUPT, and `&M` is `M_os4(context, SysBase, is_Data)`, a C function that returns `M_isr(is_Data)`. The argument order (exception
  context, SysBase, is_Data) is the one the VM run below confirms (the second server counts through its is_Data); the `struct Interrupt`
  layout is the m68k one on both PowerPC systems (`#pragma pack(2)` in their headers), so `Layout`'s m68k offsets apply.
- The extra declarations and functions are written only into the os4 and morphos C (`CEmitter.Asm.cs`, under `IsDefined("PPC")`, with
  `#elif defined(__MORPHOS__)` / `#elif defined(__amigaos4__)` branches), so the m68k, AROS and sdl C is unchanged. `samples/interrupts`
  now runs its interrupt part on every Amiga target (`#if !SDL`).

Verified:
- MorphOS 3.21 in the QEMU pegasos2 VM: `esharp test samples/interrupts --target morphos --docker esharp-amiga-toolchain`: host 14 ok,
  MorphOS 14 ok, rc 0, "Host and MorphOS agree on every check"; both servers counted 25 in 25 frames, the removed server stopped, the
  other kept running, and the program ended cleanly with the second server taken off by `[AtExit]`.
- AmigaOS 4.1 in the QEMU pegasos2 VM: `esharp test samples/interrupts --target os4 --docker esharp-amiga-toolchain`: host 14 ok, OS4 14 ok,
  rc 0, "Host and OS4 agree on every check"; 25 and 25 in 25 frames, as on MorphOS.
- A1200, Kickstart 3.1 (40.069) in FS-UAE: `esharp test samples/interrupts --target m68k` still 14 ok on both sides.
- Generated C (`build --emit-only`) of interrupts, hello, cards, boopsi, language, closures, gui and mui for m68k, aros and sdl is byte for
  byte the same as before, except the sdl C of `samples/interrupts`, whose note line now says "no [Interrupt] servers on sdl". The os4 and
  morphos C of those samples other than interrupts is unchanged too.
- Unit tests (`CEmitterAsmTests`): the PowerPC text (the MorphOS gate, the AmigaOS 4 native server, none of it in the m68k or AROS C); both
  PowerPC server forms called with host gcc as the system calls them (a stand-in emulation header for MorphOS's a1), is_Data passed and 0
  returned for a void method; the os4 and morphos C compiled in the esharp-amiga-toolchain image with the target's flags (the server
  symbol defined). `dotnet test`: 1076 passed, 4 skipped, 0 failed.

Not verified: real PowerPC hardware (AmigaOS 4 or MorphOS), other interrupt chains than INTB_VERTB, the server's stack use on a busy
system, and how many frames a vertical blank is on real hardware (in both VMs the chain ran once per frame of `Frame.Wait`).

## MorphOS: Fonts text shows in the VM (issue #197)

`Fonts.Draw` (graphics `Text` with a ROM or disk font, `samples/fonts`) drew nothing on a `Video` screen in the MorphOS 3.21 VM. A probe
in the VM (ReadPixel dumps of the text rectangle and a QMP screenshot looked at with `tools/shotmap.py`) showed:

- On a `Video` screen (a card screen, depth 2) `Text` in JAM1 and JAM2 leaves every pixel of the text rectangle at colour 0 (ReadPixel
  dump); COMPLEMENT draws the glyphs. A first probe at depths 1, 3 and 8 counted pixels that were not colour 0 and got the same count
  for JAM1, JAM2 and a rectangle without text, so it says nothing either way (those depths were not dumped). So it is the same gap as BltTemplate in issue #189 (the glyphs go to the
  card as a template, which QEMU's emulated Rage 128 does not carry out); not checked on real hardware.
- `Text` into a one-plane bitmap of the program's own in memory (no card) draws the glyphs, and BltPattern with that plane as the mask
  puts the same pixels on the card screen (read back).
- On the Workbench screen (24-bit, a window of the program's own, before Ambient starts) `Text` draws in every mode, and the GadTools
  labels of `samples/gui` show in its screenshot. So system text on the Workbench screen is not affected; text on a program's own
  pen-based screen is.

Change (all `#if MORPHOS`, in `Fonts.Draw` and a new `Video.TextStrip`): in JAM1 or JAM2 the line is drawn with `Text` into a one-plane
strip (chip-flagged memory, a rast port with no layer, a 16-pixel margin on both sides so kerned glyphs stay inside it; allocated once,
grown when needed, freed by `Video.Close`), then put on the screen with `Video.Template` (BltPattern). JAM2 first fills the character
cells (TextLength x font height) in the B pen, as `Text` does. COMPLEMENT keeps the plain `Text`. New bindings `Graphics.GetDrMd` and
`Graphics.GetBPen` (graphics v39, vectors from the toolchain image's fd), only called on MorphOS. Limits: glyph pixels outside the
TextLength x height box are left out, and a line with x or y below 0 is not drawn (Template's rule; the window clipped such text before).

Verified (2026-12-27, MorphOS 3.21 in QEMU 10.2.1 pegasos2, the maintainer's VM, `ESHARP_MORPHOS_VM=<vm dir>`, `--docker
esharp-amiga-toolchain`):
- `esharp test samples/fonts --target morphos`: host 8 ok, MorphOS 8 ok, 0 FAIL, return code 0, they agree ("text was drawn in
  topaz" and "nothing was drawn below it" pass; no ruby font in the VM's FONTS:, so the disk-font line is skipped there).
- `esharp run samples/fonts --target morphos --screenshot`: "Hello from topaz 8" in white at (8, 24) in the 640x480 mode, on its
  colour-0 cells. The rest of that screen shows a green-olive colour, not the colour 0 set by the sample (the sample never clears
  the screen; not looked into).
- `esharp test samples/textspeed --target morphos`: 1 ok, 0 FAIL, they agree (it uses `Font`, already on BltPattern since #189; its
  screenshot shows the lines of text). `samples/fontasset` re-run: host 21 ok, MorphOS 21 ok.
- `samples/gui --target morphos --screenshot` (no input, so it ran into the 60 s timeout as expected): the window and its GadTools
  labels show text.
- The generated C of `fonts`, `textspeed`, `cards`, `gui` and `fontasset` (`build --emit-only`) is byte-identical to main on m68k, os4,
  aros and sdl (fonts and gui have no sdl build); it changes on MorphOS only. `dotnet test`: 1062 passed, 4 skipped, 0 failed; new:
  `CEmitterTests.Fonts_sample_compiles_for_morphos_with_text_through_a_one_plane_strip`.

Not verified: disk fonts on MorphOS (none of ruby's size in the VM), proportional, styled or outline fonts there, `Fonts.Draw` with double
buffering on MorphOS, real hardware and other MorphOS display drivers, and whether the colours of the screenshot are the palette's.

## MorphOS: drawing on the screen in the VM (issue #189)

`samples/fontasset` (14 ok, 7 FAIL) and `samples/dbuffer` (24 ok, 6 FAIL) now pass on MorphOS 3.21 in the VM. Found with small probe
programs in the VM (ReadPixel read-backs, QMP screenshots looked at with `tools/shotmap.py`, and one run with QEMU's `ati_mm_write`
trace). The screen that `Video.Open` gets there is a graphics card screen (Rage 128 Pro emulated by QEMU's `ati-vga`; a 640 x 480
mode, the screen bitmap is not planar), whatever depth is asked for (3, 4 and 8 tried). What was found:

- **BltTemplate and Text draw nothing on that screen** (JAM1 and JAM2; COMPLEMENT does draw). The trace shows why: the driver sends
  the template to the card as host data (mono expansion), which QEMU 10.2's emulated card does not carry out. So it is an emulator gap,
  most likely not a MorphOS one (not checked on real hardware). BltPattern with the template as the mask, in JAM1 and the A pen, draws
  the same pixels there (read back and seen in the screenshot), so `Video.Template` (behind `Font` and `BitmapFont`) uses BltPattern
  on MorphOS (`#if MORPHOS`); the other targets keep BltTemplate. The diskfont/topaz `Text` path (`Fonts`, `samples/fonts`) is
  fixed the same way since issue #197 (section above).
- **A planar blit onto the card screen draws nothing** (BltBitMapRastPort and BltBitMap from a planar bitmap, full depth or not; the
  screen then shows an older picture where the blit went), while BltMaskBitMapRastPort from the same planar bitmap draws it. On
  MorphOS `Video.Blit`/`BlitRegion` now use BltMaskBitMapRastPort with a mask of all ones, and planes that a shallower image does not
  have point at a zeroed buffer instead of NULL (a plain blit with NULL planes read back other pixels; the masked blit with NULL planes
  was not tried). Both buffers are allocated once and
  grown when needed, freed by `Video.Close`. Why the plain blit fails (MorphOS or the emulated card) was not found.
- **Screen buffers (Swap) do not work there:** after `ChangeScreenBuffer` the display did not change (screenshot), drawing through a
  rast port on the screen's own buffer (SB_SCREEN_BITMAP) went to the other buffer, and ReadPixel through it kept returning the old
  pixels. So on MorphOS `Video.EnableDoubleBuffer` uses the offscreen bitmap (`VideoBuffering.Copy`), and its copy at each `Flip`
  is the masked blit above (the offscreen bitmap AllocBitMap gives there is planar: the friend bitmap is only followed with
  BMF_MINPLANES, which E# does not ask for). Whether the swap works on real hardware was not tried.
- **The screen title bar:** MorphOS draws an empty title bar over the top 19 rows of a quiet (`SA_Quiet`) screen, in front of the
  backdrop window (drawing there was read back but not seen). `Video.Open` adds `SA_ShowTitle` false on MorphOS; the top rows show now.

Verified (2026-12-26, MorphOS 3.21 in QEMU 10.2.1 pegasos2, the maintainer's VM; `esharp test --target morphos --docker
esharp-amiga-toolchain` with `ESHARP_MORPHOS_VM=<vm dir>`): `samples/fontasset` host 21 ok, MorphOS 21 ok, 0 FAIL, return code 0, they
agree; `samples/dbuffer` host 30 ok, MorphOS 30 ok, 0 FAIL, return code 0, they agree ("buffering: copy", about 1430 ms per 50
frames, the VM is not real time; 997 and 993 ms since the frame pacing of issue #203); `samples/cards` 15 of 20 checks without input, 0 FAIL, as before. Screenshots (`run --screenshot`):
fontasset shows every line of text, the scale 2 and 4 text, the wide red line and both captions in the corner of the 640 x 480 mode;
dbuffer shows its last frame (bars, the moving bar, "DOUBLE BUFFER" and "COPY"). The other targets' C is unchanged in these paths
(all under `#if MORPHOS`; the new BltPattern binding is not called there); re-run anyway: `esharp test` of fontasset and dbuffer on
m68k (A1200, Kickstart 3.1 40.069, FS-UAE): 21 ok and 30 ok ("swap"), host and Amiga agree; on sdl (`--docker esharp-sdl`): 21 ok and
30 ok, host and SDL agree. `dotnet test`: 1060 passed, 4 skipped, 0 failed; new or changed: `DoubleBufferTests.Dbuffer_sample_compiles_for_morphos_with_the_offscreen_bitmap_and_masked_blits`
and `FontAssetTests.The_font_sample_compiles_for_every_target` (morphos: BltPattern, no BltTemplate). Not verified: os4 (its code is
unchanged), MorphOS on real hardware, other MorphOS display drivers, `Video.BlitMasked` with an image shallower than the screen on
MorphOS, and speed of the masked blit against the plain one.

## MorphOS: the remaining samples in the VM (issue #182, step 3)

Every sample under `samples/` was run on MorphOS 3.21 in the VM except `fonts` and `textspeed` (issue #197) and the ones already
listed in the runner section below. `esharp test --target morphos --docker esharp-amiga-toolchain` (host vs MorphOS) unless the line says
`run`; "agree" means no differences and the return codes match. Where the host and MorphOS counts differ, the row names the check that is only on one side (a run line has no host to compare, and `#if AMIGA` code adds or drops checks).

| sample | host | MorphOS | result |
| --- | --- | --- | --- |
| aga | 6 ok | 6 ok, rc 0 | agree ("AGA chipset": the 8-bitplane screen, 256 colours, pixels and pen 255 pass) |
| assets | 17 ok | 17 ok, rc 0 | agree (after the sound fix below; before: 16 ok, 1 FAIL; re-run after the #199 changes: 17 ok) |
| asl | 4 ok | 3 ok, rc 0 | without `RAM:asl-open` the file requester part is not run (host-only difference "the requester returned"); with `run --files` (2026-12-29, the section above) the requester opens and OK picks `RAM:asl-open`, Cancel cancels (4 ok) |
| boopsi | 37 ok | 37 ok, rc 0 | agree; `run --args WAIT` (issue #209, window text drawn: title, "Hello", "Quit" and the edit field's text read at `--step 1`): `click 67,69` (button), `click 230,93` (slider page), `click 200,120` and keys 64,1,2,10,10,68 (Amiga raw codes), `click 51,42` (close gadget) printed "1 click(s), 1 slider update(s), last position 55, 1 Return(s), 6 key(s) in the edit hook", "text accepted: Amiga 1200", boopsi: all ok; the m68k run (FS-UAE) with the m68k input gives the same kinds of events (button, slider, release, many slider updates for the drag); a drag with `down`/`up` on the knob (2026-12-29, the section above): slider at 35, 25, 15, 5, released, all ok |
| chipcheck | 6 ok | 6 ok, rc 0 | agree after a MorphOS skip (below; before: 2 ok, 4 FAIL) |
| controls | 12 ok | 12 ok, rc 0 | agree after a MorphOS note (below; before: 1 FAIL) |
| crash | 1 ok | 1 ok, rc 0 | agree; `run --trace --serial f --args CRASH`: see below |
| hwinfo | 0 ok | 0 ok, rc 0 | prints its report (exec 51.67, graphics 51.14, intuition 60.50, dos 51.75, AGA yes, 1003110376 free fast bytes); no ok lines, so TEST FAILED on both sides, as for hello |
| interrupts | 14 ok | 14 ok, rc 0 | agree since issue #200 (the `[Interrupt]` servers through a 68k gate; 25 and 25 in 25 frames); before: 6 ok, the 8 `[Interrupt]` checks missing |
| keys | 8 ok | 8 ok, rc 0 | agree; `run --input "click 960,540;...;key ..."` showed the keys reaching the program |
| mainargs | 0 ok, rc 5 | 0 ok, rc 5 | agree with `--args 'ONE "two words" RC=5'`: 3 arguments, the quoted one kept together, return code 5 on both |
| mui | 32 ok | 32 ok, rc 0 | agree: MorphOS's own MUI (muimaster.library 22.4) runs the wrappers; `run --args WAIT` (issue #209, the window's text is drawn: title, "Hello", "Quit", labels, list lines read at `--step 1`): `click 895,385;click 975,436;click 940,460;key 68;click 920,605;click 990,385` gave "events: 1 Hello press(es), 2 slider change(s), last 43, 1 Return(s), list entry 1" and "mui: all ok" (without the name click and key 68: 0 Return(s)); m68k with MUI 3.8 (FS-UAE, Kickstart 3.1 A1200, 2026-12-30, the AGENTS.md input line: Hello, slider page, name field with " 1200" typed and Return, list line 2, Quit): the same events line, "event: name: E# on MUI 1200", 33 ok, 0 FAIL, mui: all ok (see "MUI wrappers") |
| muiclass | 26 ok | 26 ok, rc 0 | agree; `run --args "WAIT CLICKS"` (issue #209, window text drawn: "Custom classes" title, "Quit"): `click 850,560;down;rel -40,0;rel -40,0;up;click 1100,560;click 950,638` gave "level 6, slider 6, 2 click(s), 6 move(s); other graph 68, 1 click(s)", "ok a click reached a graph (MUIM_HandleEvent)", muiclass: all ok; m68k with MUI 3.8 (FS-UAE, Kickstart 3.1, the AGENTS.md input line): "level 20, slider 20, 2 click(s), 9 move(s); other graph 17, 1 click(s)", muiclass: all ok |
| muicheck | 0 ok | 0 ok, rc 0 | prints `muimaster.library 22.4` (no ok lines by design) |
| rtg | 7 ok | 7 ok, rc 0 | agree |
| rummy | 36 ok | 28 ok, rc 0 | the 28 checks before SHOT agree; the 8 after it are the host's simulated input; `run --input "screen 320,200;click 300,100;click 112,64;click 92,154;key 69"` delivered the three clicks at those pixels and Esc (exit 0); a shot after the stock click shows the table, the bot's backs, stock and pile, and 8 cards in the hand (shotmap) |
| screen | 23 ok | 23 ok, rc 0 | agree |
| sound | 21 ok | 21 ok, rc 0 | agree after the channel fix, the runner's `-audiodev none` and the MorphOS repeat buffer (below, issue #199; before: 18 ok, 3 FAIL, then 20 ok, 1 FAIL) |
| timing | 10 ok | 10 ok, rc 0 | agree since issue #203 (frames paced to a grid of frame ends, below): 50 WaitVBlank calls took 1028, 1018 and 1024 ms in three runs, ten frames owed 9 steps; before: 8 ok, 2 skipped (and before that 1 FAIL) |
| guiclass | 9 ok | 8 ok | the one check the target lacks is the host-only "OnClicked twice and OnChanged once" (the host script clicks twice and changes a field; the target run is one Hello click and the close, so it has the `#if AMIGA` reply and close checks only); `run --input "click 206,93;click 52,40"` (as for gui): Hello clicked, `OnClicked`, close, "reply: Hello, Amiga!" |
| packages/TweenDemo | 22 ok | 22 ok, rc 0 | agree; sources only (a scratch feed, `EsPrecompile=false`); with the precompiled morphos binaries of Tween and Checksum (2026-12-29, the section above) 22 ok both, they agree |
| packages/CounterDemo | 9 ok | 9 ok, rc 0 | agree |
| requester | 2 ok | 3 ok | the run counts one more than the test: `--args SCREEN` adds the check "game screen opens" (without it host and target both give 2: button counts, the chosen button); with `--args "SCREEN ANSWER=n"` on a 320x256 screen the three buttons were found by shotmap and clicked: answers 0, 1, 2 each "ok the chosen button". On the Workbench screen (issue #201) the requester does open, with no code change: it appears only some seconds after SHOT (a screenshot right after SHOT, or a few small moves, shows the empty desktop; the run was misread as "no window"), is small (about 150x105 pixels in the 1920x1080 display, centred) and its text is drawn (issue #206: it was reported missing, but the text is only tiny, 7 pixel glyphs in a 1920x1080 display, and a coarse shotmap `--step` skips them; at `--step 1` and in a black/white dump of the screenshot the body reads "Quit the game?" and "100% sure? (% as typed)", the buttons "Yes", "Maybe", "No", with the same picture after 8 and after 25 pairs of small moves; the EasyStruct E# fills in was not the cause and no code changed). After 8 pairs of small moves, clicks at x 905, 978 and 1028 (y 580) answered 0, 1 and 2, each with "ok the chosen button" (VM run, 2026-12-27); the game-screen case ("SCREEN ANSWER=1") still answered 1 |
| filereq | 1 ok | 2 ok | the target has one extra check, "a file to pick is written" (`RAM:filereq-hello.txt`, `#if AMIGA`), before the one both sides have; the requester opens on the Workbench screen and its text is drawn (issue #209: a screenshot after 12 pairs of small moves, looked at with `--step 1` and a black/white dump: the window title, the Parent/Drawer/File/Pattern labels and the buttons "OK" and "Cancel" read; the glyphs are 7 pixels high in the 1920x1080 display, so the earlier "not drawn" note was the same misreading as for the message requester, #206; the button labels sit a little left of the button centres, not looked into): clicking the buttons works: `click 685,842` (OK, with `--args EXPECT=RAM:filereq-hello.txt`) gave "picked RAM:filereq-hello.txt" and "ok the expected path was picked", `click 1286,842` (Cancel) gave "result: cancelled", Save mode (`--args "SAVE EXPECT=RAM:filereq-hello.txt"`, 16 pairs of moves; with 12 the click was lost once) picked it too; `key 68` (Return) picked `RAM:filereq-hello.txt` ("picked RAM:filereq-hello.txt", also with `SAVE`), `key 69` (Esc) gave "result: cancelled" |
| wbstart | 0 ok | 0 ok | `run --args "SEED=7 AUTO" --input "click 52,40"`: "arguments 2, SEED 7, AUTO yes, stack (not read)", the close gadget ends it (exit 0). From Ambient by double-click (`run --desktop`, 2026-12-29, the section above): the window shows the icon's tool types (Arguments 2, SEED 42, AUTO yes) |

- **Fixed (MorphOS only, the C of the other targets is unchanged, compared by bytes for sound, assets, controls, chipcheck and
  timing on m68k, os4, aros, aros-i386 and sdl):**
  - `Sound.Open`: audio.device on MorphOS hands out its channels like AROS's: four requests for "any one channel" gave units 1, 2, 1, 2
    (read back from the IORequest), so the third took the first one's channel and its write failed at once with ADIOERR_NOALLOCATION
    (-10). Asking for one fixed channel per voice (`#if AROS || MORPHOS`) fixes that: "a playing voice is busy", the looping sample and two
    voices now pass.
  - Sound writes that never finished (issue #199): the cause was the VM, not MorphOS or E#. The pegasos2 board has a VIA AC97 (QEMU's
    `via-ac97`, PCI 00:0c.5) and MorphOS drives it, but without `-audiodev` QEMU picks a default sound backend from the host, and on a host
    with no sound output that backend never took the AC97's samples, so the card's DMA did not move and audio.device never replied (a probe:
    every write still busy after 400 `Dos.Delay(1)` calls). The runner now passes `-audiodev none,id=snd0` and `-M pegasos2,audiodev=snd0`:
    QEMU's `none` backend takes the samples in real time without playing them. With it (and with `wav`, which writes what the card plays to
    a file) the writes finish. The `wav` capture showed a second thing: MorphOS's audio.device starts each cycle of a write on the next 20 ms
    step of its mixer, so a 32-byte square repeated 40 times through `ioa_Cycles` came out as 40 single cycles 20 ms apart (0.9 s instead of
    91 ms), and a looping 32-byte sample buzzed at 50 Hz instead of 440 Hz. A single long cycle plays right: a 1280-byte square at period
    251 lasted 90.6 ms in the capture. So on MorphOS `Sound.Play` writes the repeats of a short sample into a 64 KB buffer of the voice's own
    and sends fewer, longer cycles (`#if MORPHOS`; a count of cycles is kept exact, a loop gets as many copies as fit, so it restarts with a
    gap every 64 KB instead of every cycle). Captured again after the change: the 40 cycles came out as one tone of 439 Hz and a loop as
    504 ms of 441 Hz without a gap. In that capture the first sound after `Open` lost about its first 20 ms (70.6 ms of the 90.6), not looked
    into. Whether real Pegasos hardware or another MorphOS machine behaves the same: not verified (nothing was heard, only captured).
  - `samples/chipcheck`: `AvailMem(MEMF_CHIP)` does not go down by an allocation on MorphOS (drop 0, as in `samples/memory`), so the four
    drop checks are skipped there (they still print the drops).
  - `samples/controls`: MorphOS's lowlevel.library keeps answering "game controller" for port 1 after `Joystick.Force(1, false)`
    (kind 1 before and after), so that check accepts it there with a note.
  - `samples/timing` (issue #203): in the VM WaitTOF does not wait, so `Frame.WaitVBlank` paces with its own timer.device request (issue
    #57). Padded from the previous frame's return, the frames lasted about 27 ms instead of 20 (50 waits took 1374 to 1652 ms; the OS4 VM gives
    1000 ms with the same code), so ten frames owed 13 steps. Probes in the VM (temporary output, E clock read before and after each wait, 12
    waits per length): a timer.device wait of 1, 2, 5, 10, 15 and 19 ms most often came back 0.15 to 0.5 ms late (1.15, 2.16, 5.23, 10.26,
    15.18, 19.21 ms at best), but now and then 15 to 30 ms late (the longest 51 ms for a 15 ms wait), so the average was 1.2 to 4.5 ms for the
    short waits and about 27 ms for the 15 and 19 ms ones. That is not a fixed granularity: a loop that only reads the E clock for one second
    did not get the processor 19 times, for up to 30 ms each, at task priority 0 and also at 2, so the program's task simply does not run for
    those stretches (another task or the emulation; not looked into further). No wait that starts from the previous return can make that up.
    So on MorphOS (`#if MORPHOS`, only once the display is marked as one whose WaitTOF does not wait) each frame now ends one frame after the
    previous frame's end, not after its return: a late frame is made up by a shorter next one. The wait is timer.device up to 1 ms before the
    frame end (the usual lateness is under 0.5 ms), then a spin on the E clock (ReadEClock) of at most 3 ms to the end; a wait that came back
    late does not spin, and a frame more than four frames late (a stall) starts the grid again from now instead of running a burst of frames
    without waits. With it `esharp test samples/timing --target morphos` gives 10 ok, 0 FAIL in three runs (1028, 1018, 1024 ms for 50
    frames, ten frames owe 9 steps) and the sample's MorphOS skip is gone; `samples/dbuffer` gives 30 ok (50 whole-screen frames 997 and 993
    ms). AmigaOS 4 is unchanged (its VM already gives 1000 ms). Real MorphOS hardware: not verified (there WaitTOF may well wait, and then
    none of this runs). Tests: `dotnet test` 1077 passed, 4 skipped, 0 failed, with a new case of the shimmed native timing test
    (`morphoslate`: the MorphOS C against a shim whose every third timer wait comes back 25 ms late; 50 frames within 990 to 1030 ms,
    1410 ms without the change). The C of timing, cards, hello and controls for m68k, os4, aros and sdl is byte for byte the same as before
    (timing only in its `#line` numbers, as the sample lost its skip lines).
- **Crash on MorphOS (checked):** `run samples/crash --trace --serial f --args CRASH`: no trap was seen for the zero divide (the sample says PowerPC integer
  division by zero gives a result and has no fault; not checked further); the write through a null reference made MorphOS print an exception dump to the serial port
  ("Exception 3 ... Illegal Data Access at 00000000 ... Store is not allowed", the stack history with `ESTEST:crash [Hunk 1 Offset ...]`),
  the shell's program ended, the run went on to the end of its time and the screen was the plain desktop. (Since issue #213: Trace.Where
  gives hunk and offset, `esharp addr` maps the report's lines, and the program was seen to go on after the store; see that section.)
- **Tests:** `dotnet test` 1061 passed, 4 skipped, 0 failed (before the new tests); the new `MorphOsSampleTests` (sound channel per voice on morphos and aros but not m68k/os4, the chipcheck and timing skips only on morphos) 6 passed. For #199: `dotnet test` 1072 passed, 4 skipped, 0 failed (the runner test now also checks `-audiodev none,id=snd0` and
  `-M pegasos2,audiodev=snd0`; a new `MorphOsSampleTests` case checks that only the morphos C has the repeat buffer). The C of `sound` for
  m68k, os4, aros, aros-i386 and sdl is byte for byte the same as before the change.
- **Not run or not verified:** `fonts` and `textspeed` (issue #197; since run, see that section); real hardware. The m68k comparison of the `mui` interactive run is done (2026-12-30, the mui row of the table above). The `[Interrupt]`
  servers (#200) run (the interrupts row of the table above); `Requester.Show` on the Workbench screen (#201) works (the requester row of the table above) and the audio.device writes (#199) are fixed (above).

## MorphOS shared libraries: `.library` from E# for `--target morphos` (issue #182, step 4)

An `EsOutputType` `AmigaLibrary` project now builds for `--target morphos` (it was ES0134): `esharp build samples/amigalib --target
morphos --docker esharp-amiga-toolchain` writes `obj/morphos/amigalib.library`, the same `.fd` file and the same C# binding as for
the other targets, and samples/amigalibdemo calls it in the MorphOS VM. The facts come from the toolchain image's ppc-morphos
headers (read in place, nothing copied) and from runs in the VM.

- **The library form, and why.** MorphOS runs 68k code in its emulation; a library's jump table serves 68k and PowerPC callers alike,
  and each vector tells the emulation whether its function is 68k code or native PowerPC code. The functions of an E# library are
  native PowerPC functions of the plain kind (the vector table starts with `FUNCARRAY_32BIT_NATIVE`): no C parameters, the base and the
  arguments read from the caller's emulated 68k registers (`REG_A6`, `REG_D0`, ... through the emulation handle), the result in
  `r3`, which becomes the caller's d0. So the registers of the `.fd` file are the real interface on MorphOS too, the jump table is
  the usual one, and a 68k program could call the library (not tried). Not chosen: `FUNCARRAY_32BIT_SYSTEMV` entries (the arguments
  as in an ordinary PowerPC C call), which 68k code cannot call and which would need its own call path in the binding.
- **The file.** A relocatable PowerPC ELF without a C library: `__start` returns -1, a C `struct Resident` with `RTF_PPC |
  RTF_EXTENDED`, and an init function (PowerPC; it gets the segment list and SysBase) that makes the base itself with MakeLibrary
  from the vector table and adds it with AddLibrary. Open, close, expunge and every entry read `REG_A6` and their arguments first:
  every system call they make sets the same emulated registers. `es_d` is r14 (gcc for ppc-morphos uses r13 for small data; this C
  has none, only absolute relocations, checked in the built file). Each opener gets a copy of the base and jump table with its data
  block after it, placed so that the block is 8-byte aligned, and `CacheClearE` over the copy (`CacheClearU` from PowerPC code makes
  MorphOS print "CacheClearU: called from PPC code!" in the debug output, seen in the VM).
- **The program side.** A `[LibraryCall]` on MorphOS sets the emulated registers from the arguments, `REG_A6` to the opener's base,
  and calls the vector through the emulation (`EmulCallDirectOS` with the negative offset), as the SDK's inline macros call a
  library from PowerPC code. `SharedLibrary.OpenCount` reads exec's list as on m68k.
- **Expunge: at the next memory flush, not at the last close.** When the library removes its own base from exec's list (`Remove`)
  and frees it at the last close of a library with a pending expunge, MorphOS 3.21 still found it by name afterwards (a C test in the
  VM: the node unlinked, FindName found it) and the next OpenLibrary crashed (an "Exception 3 in Emulation" alert). When exec itself
  calls Expunge at a memory flush and gets the segment list back, it is cleaned up properly: four rounds of two openers, close and
  flush gave the same free memory each time. So on MorphOS the last Close leaves the library marked (`LIBF_DELEXP`) and the next
  memory flush (`FlushUnused`, or any allocation exec cannot satisfy otherwise) expunges it. samples/amigalibdemo checks it that way
  on MorphOS ("still in memory and marked after the last close", "expunged at the next memory flush").
- **Runner.** `MorphOsVm.Run` puts every `.library` next to the program into the CD's `Libs` drawer, and `autorun` adds
  `ESTEST:Libs` to `LIBS:`.

**Verified (2026-12-26):**
- `esharp test samples/amigalibdemo --target morphos --docker esharp-amiga-toolchain` in the MorphOS 3.21 VM (`ESHARP_MORPHOS_VM`,
  `ESHARP_QEMU_DATA`), three runs: host 32 ok, 0 FAIL, 6 skipped; MorphOS 35 ok, 0 FAIL, 3 skipped, return code 0, "Host and MorphOS
  agree on every check", TEST PASSED. The second process ran at the same time (the first made 100 to 1300 calls while the second
  made 20000). Skipped on MorphOS: "expunged at the last close" (see above; the two flush checks run instead) and the two exact
  free-memory checks ("all memory back after the expunge", "all memory back after a delayed expunge"): in every run the free memory
  was 1072 bytes lower, which is the run's output file in `RAM:` growing between the measurements (the runner appends the program's
  output there). Skipped on the host: those flush checks and the Amiga-only memory and process checks, as before.
- `AmigaLibraryCliTests.An_E_sharp_library_gives_its_memory_back_in_the_morphos_vm` (with `ESHARP_MORPHOS_VM_TESTS=1`): a program that
  prints only at the end, three rounds of two openers and a flush, then a delayed expunge: the free memory is the same as before, to
  the byte, after both; passed twice.
- Unit tests: `The_MorphOS_library_C_has_a_PPC_Resident_native_functions_and_r14_for_the_openers_data` (the C's structure),
  `The_MorphOS_library_works_through_its_vectors_with_the_emulated_registers` (the MorphOS part of the C built with the host gcc on
  x86-64 against a stand-in of the headers it includes, with the emulated registers as an array: the Resident's fields, init, two
  openers each with its own data block, 8-byte aligned, every function through its vector, close, an expunge while open only marks
  it, the last close leaves it in the list, the flush's expunge gives the segment list back with every block and pool freed), the
  `[LibraryCall]` C for MorphOS, the host-gcc openers test for the MorphOS C,
  `The_MorphOS_library_and_the_demo_build_in_the_image_with_nothing_undefined` (with esharp-amiga-toolchain: `ppc-morphos-nm` shows
  nothing undefined, `__abox__`, `__start`, the Resident and the vector table; the RTC_MATCHWORD and `FUNCARRAY_32BIT_NATIVE` in the
  data; `$VER`), `AmigaLibraryCliTests` builds the demo for morphos (emit-only) and checks the call, and `MorphOsVmTests` the
  `Assign LIBS:` line.
- The other targets are unchanged: `build --emit-only` of amigalib, amigalibdemo, hello, language, closures and iff for m68k, os4,
  aros and aros-i386 (and those programs for sdl) gives the same C as main, apart from the `#line` numbers of the demo (its source
  changed) and, on sdl, the demo's two new skip lines. `esharp test samples/amigalibdemo --target m68k --model A1200 --kickstart <rom>`
  (Kickstart 3.1, 40.069): host 32 ok, 6 skipped; Amiga 36 ok, 0 FAIL, return code 0, they agree; `--target sdl --docker esharp-sdl`:
  32 ok, 6 skipped on both, they agree.
- `dotnet test`: 1059 tests, 1055 passed, 4 skipped (the SDK-backed BindGen test and the three VM tests that need `ESHARP_OS4_VM`/`ESHARP_MORPHOS_VM_TESTS`), 0 failed.

**Not verified:** a 68k program calling the MorphOS library (it should work through the same jump table; not tried), MorphOS on real
hardware, callers that are not E# programs, a library with `[LibraryBase]` classes or graphics or intuition calls on MorphOS, and
why MorphOS still finds a base that the library removed itself (the work-around above does not need it).

## MorphOS runner: `esharp run/test --target morphos` in a QEMU pegasos2 VM (issue #182, step 2)

The morphos target now runs, unattended, in a MorphOS 3.21 VM in QEMU 10.2 (`-M pegasos2`, QEMU's own Virtual Open Firmware
loading the MorphOS `boot.img`, no firmware ROM), which the maintainer owns; no MorphOS file is in the repo. `ESHARP_MORPHOS_VM`
names the VM directory (`boot.img`, `mos.img`, optional `qemu-data`); `ESHARP_QEMU_DATA` adds a QEMU data dir (this host's QEMU
package lacks `pegasos2.dtb`). Set-up, QEMU options, the OHCI controller, the tablet stretch and the hook:
[tools/morphosvm/README.md](../tools/morphosvm/README.md). The design follows the os4 runner (`MorphOsVm.cs` next to `Os4Vm.cs`,
which shares its lock, stale-pid, CD and helper-build code):

- **Each run** boots a fresh qcow2 overlay of `mos.img` (deleted afterwards; `mos.img` is never opened for writing by a run) with
  a CD labelled `ESTEST` (the program, `autorun`, `estype`). A one-time hook at the end of `S:User-Startup` executes
  `ESTEST:autorun` when that volume is there; the MorphOS Startup-Sequence runs `S:User-Startup` just before `LoadWB`, so the
  program starts before Ambient, 9 to 13 s after QEMU starts. A whole `esharp run samples/hello --target morphos` takes 15 to
  19 s (6 runs).
- **Output:** `tools/morphosvm/estype.c` (built with `ppc-morphos-gcc -noixemul`, embedded in esharp) writes lines with exec's
  `RawPutChar`, which MorphOS sends to the serial port (a time stamp `12.345| ` in front of each line, which the host removes).
  The program's output is appended to `RAM:esharp-out` and `estype -f` follows that file in the background, so lines arrive while
  the program runs. **Found (verified):** the MorphOS pipe (`program | estype`, the os4 way) hands the output over only when the
  program ends: two lines four seconds apart arrived together, and `samples/gui` never showed `SHOT` while it waited for a
  click. With the follower they arrive four seconds apart and `SHOT` comes in time. The pipe also delivers one empty line
  first, as on AmigaOS 4.1. 300 lines of up to 310 characters and a 3000-character line came through complete and in order
  (checked with the piped helper, before the follower). **Verified with the follower (2026-12-25):** a program writing 300 lines
  of 306 characters, a 4008-character line and a last line without a line feed, with `--trace` lines between them (`Trace.Write`
  + `Trace.Value` + a 120-character `Trace.Line` after every output line, and a `Trace.Write` without a line feed at the end):
  `esharp test --target morphos --trace` 302 ok on both sides, they agree; all 600 Trace lines whole in the serial file. The
  follower sends a line longer than 4095 characters as two lines (host test with the real estype.c on stand-in calls; such an
  ok line would differ from the host's). The return code is a marker after the program (`$RC`).
- **Screenshot, input, quit** go through QEMU's QMP socket (`screendump`, `input-send-event`, `quit`). Input: a USB tablet and
  keyboard on an extra PCI OHCI controller (MorphOS cannot use the board's VIA USB, and the PS/2 mouse buttons do nothing).
  **Found (verified):** MorphOS maps the tablet's range onto the front screen, not the display (a 320x200 program screen in a
  640x480 mode gets the whole range), and stretches it by about 1.1115 / 1.1117 around that screen's centre; the runner undoes
  that. `click X,Y` uses display pixels, `screen W,H` first switches to the pixels of a smaller program screen.
- **Hook:** `esharp morphosvm install-hook` (and `remove-hook`) types `Execute >NIL: ESTEST:change` into Ambient's Execute
  Command requester (Right Amiga+E, Right Amiga+X to clear the field it fills with the last command), waits for the
  confirmation on the serial port, copies `mos.img` to a backup next to it, commits the overlay and checks the result in a
  second boot.
- **Trace on MorphOS:** `Trace.Write/Line/Value` used to compile to nothing on MorphOS; they now call `RawPutChar` (as on AROS).
  Each Trace line is collected and sent in one piece with interrupts disabled (as the follower sends its lines), so a follower
  line cannot land in the middle of a Trace line (**found (verified):** in a first try that sent `Trace.Write` text at once,
  `trace ES: ok 27 ...` turned up in the long run above and that ok line was lost to the comparison). Text
  from `Trace.Write` without a line feed waits for the next line feed; what is left when the program ends goes out then, with a
  line feed (atexit: a gcc destructor did not run under the MorphOS start-up code). Lines over 512 characters go in pieces.
- **Build fixes for MorphOS found by the runs** (gcc 15 makes `-Wincompatible-pointer-types` an error, and the MorphOS proto
  macros assign each argument to the declared parameter type): library calls pass pointer arguments through `void *` on MorphOS
  only (`samples/names` and `samples/dates` did not build before; the C of the other targets is unchanged), and the timer base is
  declared `struct Library *` on MorphOS, as its `proto/timer.h` has it (`samples/fontasset` and `samples/dbuffer` did not build
  before). `samples/memory`: MorphOS's `AvailMem(MEMF_CHIP)` stays at 2088960 across a 4096-byte chip allocation (no separate
  chip RAM), so that check is skipped there with a note giving the numbers.
- **Verified (2026-12-25, MorphOS 3.21, QEMU 10.2.1, the maintainer's VM; host vs MorphOS, `esharp test --target morphos --docker
  esharp-amiga-toolchain`, each 0 FAIL, return code 0, they agree):** language 39 ok, collections 20, closures 38, linq 37,
  phase2 32, objects 24, generics 24, inherit 24, patterns 23, refs 18, lambdas 16, operators 20, properties 18, names 12,
  dates 19, iff 34 (with iffparse.library, which MorphOS has), memory 19; samples/hello prints `Hello from E#!` on both (no ok
  lines, so `esharp test` says TEST FAILED for it on the host too). `samples/retcode --args TARGETRC=5`: 1 ok, "MorphOS returned 5,
  the host 0", TEST FAILED as meant. `samples/trace --trace --serial f`: the Trace lines (trace start ... trace end) reach the file.
  `samples/cards`: 15 of 20 checks without input, as on m68k; `run --screenshot` shows the 320x200 game screen in the corner of
  the 640x480 mode (green table, header bar, the card face and back, the two buttons), looked at with shotmap; `run --input
  "screen 320,200;click 80,140;click 240,140;key 69"`: the program saw the clicks at exactly (80,140) and (240,140) ("guess
  higher: right", "guess lower: right"), then quit on Esc. `samples/gui` (GadTools on the Workbench screen, opened before
  Ambient): `--input "click 206,93;click 52,40"` hit the Hello button and the close gadget: 7 ok lines, "reply: Hello, Amiga!".
  The VM unit test (`MorphOsVmTests.Program_runs_in_the_morphos_vm_when_one_is_configured`, with `ESHARP_MORPHOS_VM_TESTS=1`):
  output, return code 5, the Trace line and a screenshot. The hook was installed on `mos.img` with `install-hook` (backup made,
  check boot saw it).
- **Failing on MorphOS (recorded, issue #189):** pixel read-backs in `samples/fontasset` (7 FAIL) and `samples/dbuffer` (6 FAIL).
  Fixed since: see "MorphOS: drawing on the screen in the VM" above.
- **Seen once:** one boot (of about 40) stopped after the kernel mounted the CD: no output, the run ended at its timeout; the
  same sample passed on the next run, and 6 runs of hello in a row all passed. A run that times out now saves the screen as
  `obj/morphos/run/timeout.png`.
- **Not verified:** `remove-hook` (not run: the hook stays installed); a crash on MorphOS (what the screen and serial show, and
  that the run ends at the timeout); the tablet stretch on screens other than 1920x1080 and 320x200; drags (`down`/`rel`/`up`)
  on MorphOS; the samples of the table above that were not run completely (step 3); `--toolchain` with a local `ppc-morphos-gcc` for the helper; real MorphOS hardware. A MorphOS
  `.library` was refused (ES0134) when this was written; it builds since step 4, see "MorphOS shared libraries".

## Amiga shared libraries from E# (issue #154, part 3)

A project with `EsOutputType` `AmigaLibrary` builds an AmigaOS shared library: `esharp build` writes `obj/<target>/<name>.library`, a
`.fd` file and a C# binding, and an E# program that names the library's folder in `esharp.include` opens it with OpenLibrary and calls
it through the binding. Each opener has its own copy of the library's E# data (the maintainer's decision). How to use it:
docs/GUIDE.md, "Amiga shared libraries (.library)"; how it is built: docs/ARCHITECTURE.md, "Amiga shared libraries". m68k AmigaOS 3.x
first (below), then AROS x86-64 and AmigaOS 4 (2026-11-27, see "AROS x86-64 and AmigaOS 4" further down), then per-opener data on
sdl and AROS i386 (2026-11-27, see "Per-opener data on sdl, and AROS i386"), then MorphOS (2026-12-26, see "MorphOS shared
libraries"; until then ES0134). A library build for sdl, which has no shared libraries, is ES0134 (no invalid output).

- **Exported functions:** public static methods marked `[LibraryFunction]` (new attribute), plain values only (integers up to 32 bits,
  `bool`, `string`, pointers to numbers, void, pointers and structs of fields); anything else is ES0130-ES0133 or ES0135. Vectors in
  declaration order from -30; numbers in d0-d7, pointers in a0-a3, overflow into the other kind's free registers (12 arguments at most;
  a4 and a5 are not used). The `.fd` file has `##base _<Name>Base` and `##bias 30`; BindGen's fd reader reads it back in a unit test.
- **Per-opener data (the choice):** all E# variables of the library (static fields, properties and events of every class, the
  platform's too, and the runtime's state) are members of one data block per opener, reached through register a4 (a gcc global
  register variable; the rest of the file never uses a4). The block lies right after the opener's copy of the library base, which
  OpenLibrary returns: Open copies the jump table and the head, runs the static initializers there and gives the opener an exec memory
  pool; each vector's entry sets a4 from the base in a6 and restores the caller's a4 on the way out. Not chosen: gcc's `-fbaserel`
  small-data model with a copy of the data hunk per opener (it relies on the linker's data relocations and cannot be run in the host
  tests). Close runs the `[AtExit]` methods, deletes the pool and frees the copy; Expunge frees the base when the open count is 0, else
  at the last Close. SysBase and dos, graphics and intuition (when the code calls them) are opened at init and shared.
- **No C startup, our own RomTag:** the library is linked with `-nostartfiles -nostdlib` and libgcc only (GPL 3 with the GCC Runtime
  Library Exception); `memcpy`, `memset`, `memmove`, `memcmp` are our own. Found on the way: Kickstart 3.1's ramlib did not load a
  library whose RomTag was 470 bytes into the code hunk (OpenLibrary returned NULL by name and by path, while LoadSeg and InitResident
  by hand worked), and loads it with the RomTag right after the `moveq #-1,d0; rts` at the start of the file, so the RomTag is written
  there in top-level asm.
- **Program side:** `[LibraryCall(offset, "registers")]` (new attribute) on a static extern whose first parameter is the base: the
  emitter writes the register call (`jsr offset(a6)`); ES0136 for a bad declaration, ES0099 off m68k. `SharedLibrary` (platform) opens,
  closes, counts (`FindName` in exec's list under Forbid), flushes (an allocation exec cannot satisfy, so it expunges unused
  libraries) and asks an open library to go at its last Close (`ExpungeWhenClosed`: RemLibrary). On the host the library's code is compiled into the program and each opener gets a deep copy of the start values of the
  library's statics, swapped in and out around each call. On sdl the library's code is compiled in too, and since 2026-11-27 each opener
  has its own copy of the library's statics in C (see "Per-opener data on sdl, and AROS i386").
- **ES0134 (not in a library yet):** `[EntryPoint]`, `Args`, `[ChipRam]`, `[Interrupt]`, `[HookEntry]` (so BOOPSI hooks and MUI
  dispatchers), amiga.lib functions. A fatal runtime error in library code is a recoverable alert (0x000100E5) and the calling task
  waits.
- **Verified (Linux x86-64, 2026-11-25):** `dotnet test`: 816 passed, 2 skipped (the SDK-backed BindGen test and the OS4 VM test),
  among them `AmigaLibraryTests` (register assignment, the rules, the `.fd` file, the binding compiled into a program for m68k and sdl,
  `[LibraryCall]` checks, and the library's C built with the host gcc under AddressSanitizer and LeakSanitizer: two openers with their
  own counters, arrays, objects and auto-property, a struct filled through a pointer, string arguments and results, a new opener in
  the same memory starting fresh, nothing left after the teardown), `SharedLibraryHostTests` and `AmigaLibraryCliTests` (build of both
  samples for m68k, sdl and os4, `esharp test` of the demo on the host, and the built m68k file: hunk header, `moveq #-1,d0; rts`, the
  RomTag's match word, the `$VER` string).
  `esharp test samples/amigalibdemo --target m68k --docker <pinned m68k image> --model A1200 --kickstart <rom>` with Kickstart 3.1
  (40.069): host 32 ok, 0 FAIL, 4 skipped (the memory and second-process checks are Amiga-only); Amiga 36 ok, 0 FAIL, return code 0,
  "Host and Amiga agree on every check". The run opens `amigalib.library` (built by the same command, copied to `DH0:Libs` in FS-UAE)
  twice and checks: separate bases, open count +2, a newer version refused, separate counters, call counts, history objects and
  statistics, reset of one opener only, bool results, nine arguments (the ninth in a0), Adler-32 of caller memory, string argument and
  result, a struct filled through a pointer, a dos.library call inside the library, a third opener starting from the initial data, the
  open count dropping on each Close, expunge on a memory flush (not in exec's list afterwards) with the free memory exactly as before
  the opens (after one warm-up cycle), a memory flush leaving an open library alone, an expunge asked for while open
  (`ExpungeWhenClosed`, exec RemLibrary: LIBF_DELEXP) that happens at the last Close, with the free memory again exactly as before (so
  the segment list our Close returns is unloaded), a second process (the demo started again with `CHILD` through `SystemTagList`, asynchronous)
  making 20000 calls with its own opener while the first made 1300 with its own (both counts right), open count 0 after both, and a
  fresh load after the expunge. The same with Kickstart 3.0 (39.106): Amiga 36 ok, 0 FAIL (the first process made 1100 calls).
  `--target sdl --docker esharp-sdl` at the time: 21 ok, 0 FAIL, 15 skipped (the 11 checks that need per-opener data and the 4
  Amiga-only ones), "Host and SDL agree" (now 32 ok, 4 skipped: see "Per-opener data on sdl, and AROS i386").
  Found on the way: a memory flush (FlushUnused) while the library is open does not reach its Expunge on Kickstart 3.1, so the delayed
  expunge is asked for with RemLibrary.
  Text output only, no screenshots.
- **AROS x86-64 and AmigaOS 4 (2026-11-27):** the same project and binding, `--target aros` and `--target os4`.
  - **AROS:** a C `struct Resident` (LDDemon finds it in the loaded file), RTF_AUTOINIT with a table of function addresses (AROS's jump
    table holds addresses, 8 bytes each; vector -30 is LVO 5), init with AROS_UFH3 and open, close, expunge and every function with the
    AROS_LH macros of the AROS headers in the toolchain image, so the base comes as the AROS ABI passes it (x86-64: an ordinary
    argument after the others). Per opener a copy of the base with the data after it, as on m68k; r15 (callee-saved) is the global
    register that points at it. The program calls with AROS_LC through its opener's jump table. Found on the way: the program-side
    open count read `SysBase->LibList` through the SDK's `struct ExecBase` and got the memory list on the hosted nightly (the running
    AROS has more before LibList than the headers say), so on AROS the library list is now found from exec's own node in it (the
    ln_Pred chain ends at the list header), not through the struct.
  - **AmigaOS 4:** a `struct Resident` with RTF_NATIVE | RTF_AUTOINIT whose CreateLibrary tags give the base size, the init function
    and two interfaces: the manager `__library` (Open, Close, Expunge) and `main` (Obtain, Release, Expunge, Clone, then the library
    functions). `main` is IFLF_PRIVATE: each opener's GetInterface gets its own clone (made by our Clone with MakeInterface, IFLF_CLONED
    and IFLF_CLONE_EXPUNGE), whose data area (MIT_DataSize) holds the opener's data; r14 points at it inside the library. The binding's
    `Open` is OpenLibrary plus GetInterface(`main`, 1), `Base` is that interface, every call goes through its function table with it as
    Self, and `Close` is DropInterface (the clone and its data go in its Expunge) plus CloseLibrary. Found on the way: DeleteInterface
    calls the interface's Expunge, so our Expunge clears the clone flags before it calls DeleteInterface (it recursed until the stack ran
    out before). For the same reason a clone gets IFLF_CLONED and IFLF_CLONE_EXPUNGE only once its data is set up: a clone whose data
    area is too small, or whose memory pool cannot be made, is deleted without tearing down data that was never made (review of #169;
    the host test `The_AmigaOS_4_library_clones_and_expunges_its_main_interface_as_exec_would_call_it` runs the AmigaOS 4 C on x86-64
    against a stand-in for exec's interface calls, both failure paths included). The library links no libauto: it opens dos (and graphics, intuition when used) and their main
    interfaces itself.
  - Only the facts (macro names, struct and tag names, vector order) were taken from the AROS and AmigaOS 4 headers in the toolchain
    image; no SDK or autodoc text is in the repository.
  - **Verified (Linux x86-64):** `esharp test samples/amigalibdemo --target aros --docker esharp-amiga-toolchain` (hosted AROS x86-64 in
    the esharp-aros-hosted image, nightly 20261114): host 32 ok, 0 FAIL, 4 skipped; AROS 36 ok, 0 FAIL, return code 0, 0 traps, "Host
    and AROS agree on every check": every check the m68k run has, among them two openers with their own data, every function, the
    expunge on a memory flush and the delayed one with the free memory exactly as before, the open count, and a second process making
    20000 calls with its own opener while the first made 2100. `tools/aros-hosted/aros-hosted.sh amigalibdemo --docker
    esharp-aros-hosted` (copies the library into the fresh tree's Libs): the same ok lines.
    `ESHARP_OS4_VM=<vm> esharp test samples/amigalibdemo --target os4 --docker esharp-amiga-toolchain` (AmigaOS 4.1 in the QEMU
    pegasos2 VM): host 32 ok, 4 skipped; OS4 33 ok, 0 FAIL, 3 skipped, return code 0, "Host and OS4 agree on every check" (three runs
    in a row with the final code). In one earlier run the library was no longer in memory after both processes had closed it (open
    count -1 instead of 0): something in AmigaOS 4 had asked it to expunge while they had it open, so it went at their last Close (our
    Expunge marks LIBF_DELEXP then). The demo accepts -1 there on AmigaOS 4 and prints the count when it is not 0. The manager's Open
    and Close count under Forbid, as two tasks may open and close at the same time.
    Skipped on OS4, with the reason printed: "expunged when nobody has it open" and the two exact free-memory checks. AmigaOS 4 did
    not expunge a library nobody had open on a failed `AllocVec` (2 GB, 4 GB or the free memory plus 4 KB), nor after `C:Avail FLUSH`,
    and bullet.library (open count 0) stayed in memory too, so `FlushUnused` cannot expunge there; the demo's warm-up and the delayed
    expunge use `ExpungeWhenClosed` instead, which works ("expunged at the last close" ok). AvailMem on AmigaOS 4 moved by about 220 KB
    between two points of the run on its own, so an exact before and after says nothing there. The m68k run is unchanged: with
    Kickstart 3.1 (40.069), A1200, host 32 ok + 4 skipped, Amiga 36 ok, 0 FAIL, "Host and Amiga agree"; the m68k library's C, the
    `.library`, the `.fd`, the binding and the demo's executable are byte for byte what main builds.
  - `dotnet test`: 861 passed, 2 skipped (the SDK-backed BindGen test and the OS4 VM test), 0 failed.
  - Tests: `AmigaLibraryTests` builds the library for every target (ES0134 with the reason for aros-i386 (built since, see below), morphos (built since, see "MorphOS shared libraries") and sdl, and no C),
    checks the AROS and AmigaOS 4 C (Resident, AROS_LH entries and LVOs, the interfaces and their tags, r15 and r14), runs the AROS and
    AmigaOS 4 library C's openers with the host gcc, and runs the AROS part itself on the x86-64 host against a stand-in of the few AROS
    headers it includes (gcc on Linux x86-64 only: a global register variable needs gcc): what InitResident does with the Resident
    (MakeLibrary from the init table, init), two openers through LVO 1, the functions through their LVOs with the base after the
    arguments, close, an expunge while open (LIBF_DELEXP) and the delayed expunge at the last close giving the segment list back with
    every block and pool freed. The program side: AROS_LC with the LVO, the AmigaOS 4 call through the interface's table, ES0099 for
    MorphOS. `AmigaLibraryCliTests`: emit-only builds of the library and the demo for aros and os4, refusals for aros-i386 (built since) and morphos.
    CI's toolchain job builds the demo and its library for m68k, aros and os4.
  - **Not verified on AROS and AmigaOS 4:** a library that calls graphics or intuition (only dos was used), `[LibraryBase]` classes in
    a library, callers that are not E# programs, `esharp addr` on library code, native AROS (not hosted) and real AmigaOS 4 hardware,
    AmigaOS 4 versions other than the VM's, and whether AmigaOS 4 unloads the segment list our last Close returns (the free memory
    could not be compared exactly there). On MorphOS a library was not built then (ES0134; built since, see "MorphOS shared libraries"); AROS i386: see the next point.
- **Per-opener data on sdl, and AROS i386 (2026-11-27):**
  - **sdl:** the game compiles the library's code in (as before), and now each `Open` gets its own copy of the static fields,
    properties and events of the library's types. The binding's struct carries a new attribute, `[LibraryBinding(name, types)]`
    (the types the binding already listed for the host); on sdl the compiler (`CEmitter.Openers.cs`) makes those statics members of
    `struct es_ol_<n>`, one per library, reached through a pointer that the binding's `SharedLibrary.Enter`/`Leave` set around each
    call to the calling opener's block (and, after it, back to what it was before: Enter pushes the library's previous opener and the running object list on a small stack of 256 levels and Leave pops them, so a call into one opener from inside another's call, as a callback from a library function into the program that calls a second opener does, puts the first opener's data back instead of the zeroed "no opener" block; issue #178, run with host gcc under the sanitizers: `On_sdl_Enter_and_Leave_nest_and_restore_the_previous_opener`, which fails without the stack). `Open` allocates the block, copies the
    constant start values in and runs the other static initializers and the static constructors of the library's types there (not at
    the start of the game); `Close` runs their `[AtExit]` methods with that opener's data (not at the end of the game) and frees every
    object the library's code made during that opener's calls (`es_new` links an object made during a call into its opener's list;
    `Heap.Free` unlinks it), then the block. The open count, `FlushUnused` and `ExpungeWhenClosed` stay as they were. No opener
    stays current between calls (outside a call the pointer is the zeroed block), so any number of openers can be alive at once; the game is one thread, and the demo's
    second process is Amiga-only, so no threads were added. The platform's and the runtime's own state (text ring, closure counters)
    stay the game's, unlike in a `.library`. With precompiled package binaries linked into the game, an opener's objects are not
    freed at its `Close` (the binaries free objects with the C library's `free`), the data is still per opener: not run, only read
    through. The host is unchanged (statics swapped by reflection; the host never runs `[AtExit]` methods).
  - **Review leftovers (issue #178):** the AmigaOS 4 manager's Close already ignored a close at open count 0 (`if (lib_OpenCnt > 0)`;
    the field is unsigned, so a stray close could not show as -1); the host-gcc test of the generated OS4 C now makes two stray closes
    after the matching ones and checks the count stays 0, then the expunge still works. The AROS library's comment about the data
    block's 16-byte alignment did not match the AROS headers (`LIB_VECTSIZE` is a pointer, 8 on x86-64, 4 on i386, so a copy's base
    is only pointer aligned inside the 16-aligned AllocMem block); the comment now says so, the data needs no more, and no code
    changed. The generated m68k C of `samples/amigalib` and `samples/amigalibdemo` is identical to main's apart from `#line` paths
    and the linked `amigalibdemo` and `amigalib.library` are byte-identical (so no emulator run was needed); the OS4 C is unchanged
    (the VM was not run) and the AROS C differs by a comment only (hosted AROS was not re-run). `esharp test samples/amigalibdemo
    --target sdl --docker esharp-sdl`: 32 ok, 0 FAIL, 4 skipped, host and SDL agree. `samples/filereq` on Kickstart 3.1 with the exact
    line now in AGENTS.md: Cancel gives "result: cancelled" (2 ok), OK with `EXPECT=RAM:filereq-hello.txt` gives "picked
    RAM:filereq-hello.txt" (2 ok). The sdl file dialog's new filter name was not seen on a desktop (not verified).
  - **AROS i386:** `--target aros-i386` now builds the `.library`, from the same C as AROS x86-64: the i386 SDK in the
    esharp-aros-i386 image has its own `AROS_LH` and `AROS_LC` macros, which pass the base in eax (regparm(1)) and the arguments on the
    stack, and the jump table holds 4-byte addresses. The only i386 differences in the C are the `#if` guard and the register for the
    opener's data: esi, callee-saved in the i386 ABI (r15 on x86-64). The library's own structs (`struct es_lib_head`) come from the
    SDK's headers, so no `Layout.g.cs` offsets are needed for it. The x86-64 C is unchanged (the i386 text is written only for an
    i386 build).
  - **Verified (Linux x86-64, 2026-11-27):** `esharp test samples/amigalibdemo --target sdl --docker esharp-sdl`: host 32 ok, 0 FAIL,
    4 skipped; SDL 32 ok, 0 FAIL, 4 skipped (the memory and second-process checks are Amiga-only), return code 0, "Host and SDL agree
    on every check"; the 11 checks that need per-opener data, which were skipped on sdl before, now run (separate counters, call
    counts, history objects, statistics, reset of one opener, a third opener starting fresh, the other opener still working after a
    close, the opener keeping its data through a delayed expunge, a fresh load after the expunge). `esharp test samples/amigalibdemo
    --target aros-i386 --docker esharp-aros-i386` (hosted AROS i386 in the esharp-aros-hosted-i386 image): host 32 ok, 4 skipped;
    AROS 36 ok, 0 FAIL, return code 0, 0 traps, "Host and AROS agree on every check", among them the second process (20000 calls with
    its own opener while the first made 2100) and the expunges with the free memory exactly as before. m68k, AROS x86-64 and AmigaOS 4
    were not run again: their output is the same as main's, byte for byte, built with the same images (the demo's executable and
    `amigalib.library` for m68k, aros and os4; the generated C of the library is identical, the demo's C differs only in `#line`
    numbers: the demo's source lost the lines only sdl compiled, which moved the lines after them).
  - `dotnet test`: 886 passed, 2 skipped (the SDK-backed BindGen test and the OS4 VM test), 0 failed.
  - Tests: `AmigaLibraryTests.On_sdl_each_opener_has_its_own_statics_static_constructor_objects_and_AtExit` compiles a library with
    statics, an array, objects, an auto-property, a static constructor, a static event and an `[AtExit]` method into an sdl program
    and runs the C with the host gcc under AddressSanitizer and LeakSanitizer (two openers, objects replaced with `Heap.Free`, a close
    while another opener stays open, a third opener starting fresh, every opener's objects freed by its Close);
    `The_AROS_i386_library_C_is_the_AROS_library_with_esi_for_the_openers_data` (the i386 C is the x86-64 C apart from the guard and
    the register); `AmigaLibraryCliTests` builds the library and the demo for aros-i386 and checks the sdl demo's per-opener C.
- **Not verified:** MorphOS libraries (done since: see "MorphOS shared libraries"), callers that are not E# programs (C or assembler with the `.fd` file: not tried; no C header or proto file is written), real hardware,
  `esharp addr` on library code, a library with `[LibraryBase]` classes (bases per opener) or with graphics or intuition calls in the
  emulator, very large per-opener data, and the hardware test pack (the demo is not in it).

## C# evaluation order for arguments and operands (issue #181)

- **What was wrong.** C leaves the order of function arguments, of most binary operands, of the elements of an initializer list and of an assignment's place against its value unspecified, and the emitter passed C# operands straight through, so `M2(Next(), Next())` printed 21 in the C build where dotnet prints 12 (gcc on x86-64 and m68k evaluates arguments right to left), `M3(Fld, Next(), Next())` after a held delegate argument gave 2112, and `field += Bump()` with a `Bump` that changes `field` added to the new value.
- **Now** every target evaluates in C# order (`src/ESharp.Compiler/CEmitter.Order.cs`). Each operand of a construct is classified: it runs code of the program (a call, an assignment, `++`, a property with a body, a user-defined operator or conversion, `new`), it reads state that code can change (a field or auto-property some code writes outside the constructors of its own object, an array, span or pointer element, a ref, a local that a code-running operand writes or that a lambda writes or whose ref or address is kept, a volatile field), or neither (constants, `this`, lambdas and method groups, other locals and parameters, fields nothing else writes, `string.Length`, `Cast.StringToPtr`). When an operand runs code, the operands before the last such one that run code or read state, and that last one too when a state-reading operand follows it, go into temporaries in order (a statement expression; statements before a local array declaration or a constructor initializer), and the construct is emitted as before with the temporaries in their place. So a construct where at most one operand runs code and the others are stable keeps its direct form.
- **Covered:** method, static and local function calls, instance calls with a code-running receiver (a struct receiver by address, so the call still changes the element: `pts[I()].Shift(J())`), interface and delegate calls (the delegate first; `Pick()(x, y)`; `?.Invoke` evaluates the arguments in order only when the delegate is not null; a held delegate (#175) keeps `HeldCall`'s own order), constructor arguments (`new C(...)`, struct constructors, `this(...)` and `base(...)`), struct object initializers (a C designated initializer list) and class ones (already statements in order), tuple elements, array initializers, binary operators other than `&&`, `||`, `??` and string `+` (already ordered: string concatenation and interpolation holes are formatted piece by piece), `x = v` and `x op= v` (the place's address first when `v` runs code and the place can move, and for `op=` the old value too when `v` can change it: `a[I()] += J()`, `Get().f = J()`, `fld += Bump()`, user operators), setters and indexers with a body (receiver, indexes, then the getter for `op=`, then the value), deconstruction targets (their places before the right side), `ref`/`out`/`in` arguments mixed with code-running ones (the address goes into the temporary), element access `p[I()]` with a code-running pointer or span, and LINQ: the `Enumerable.Range` start and count, then each `Take`/`Skip` count in chain order, then the `Contains` value or `Aggregate` seed (before, the terminal argument ran before the counts); a `Range` start that runs code or that the loop can change is read once (before, it was read for every element: `Enumerable.Range(Start(), 3)` called `Start` three times), and a code-running `Range` count of a sorted chain once (it was read twice).
- **Also fixed:** a named argument out of position (`M2(b: 1, a: 2)`) went to the wrong parameter in C; arguments are now passed in parameter order (evaluated in the order written).
- **ES0099 instead of a different result:** a call of a delegate variable that `+=`, `-=` or `Heap.Free` can change (held around the call, #175) with named arguments next to arguments that run code; an array-typed operand that would need a temporary (C arrays cannot be copied; not reachable today, arrays are passed as spans); LINQ over an array reached through an object that a `Take`/`Skip` count or the terminal argument can change.
- **Formatted strings (review of #183):** an interpolated string or a string concatenation is formatted into one of eight static buffers, so it is never put in a temporary ahead of code: its holes are its operands (read in order, into temporaries only where code outside the string comes later), and the text is formatted in the construct after every code-running operand outside it. Before, an interpolation of a written field (or one whose holes run code) next to a later call went into a temporary, and a call that formatted 8 or more strings reused its buffer: `Len2($"abc{v}", Fmt9())` printed 21 where dotnet and main's C print 41. A string with stable holes (a constant interpolation, locals) now counts as stable. A string that a method returns (text it formatted into one of the buffers) held in a temporary while a later operand formats 8 or more strings was not handled here: see issue #184 below.
- **Not covered:** the order of two traps (two bounds checks in operands that run no code); writes made from an interrupt server or another task.
- **Generated C:** compared with main (m68k, `build --emit-only`, the 51 sample programs under `samples/`, not `samples/packages`): unchanged for amigalib, amigalibdemo, chipcheck, controls, crash, gui, guiclass, hello, hwinfo, lambdas, linq, mainargs, memory, muicheck, objects, operators, patterns, refs, retcode, trace and wbstart; changed for aga, asl, assets, boopsi, cards, closures, collections, dates, dbuffer, filereq, fontasset, fonts, generics, iff, inherit, interrupts, keys, language, mui, muiclass, names, phase2, properties, requester, rtg, rummy, screen, sound, textspeed and timing (1 to 15 ordered constructs each, many in shared platform code such as `Frame` and the double-buffer copy in `Video`; the rest of the differences are renumbered temporaries).
- **Verified (2026-11-29):** `EvaluationOrderTests` (7 tests, 58 checks; the formatted-string test fails with the emitter before the review fix): each shape runs on dotnet and as host-gcc C (`-Wall -Werror`, under AddressSanitizer, LeakSanitizer and UBSan) with the same ok lines, written so that the old order prints FAIL (with the emitter of main, 4 of the 5 runtime tests fail); the direct form for stable operands; the ES0099 case. `dotnet test`: 1022 passed, 0 failed, 2 skipped. After the review fix the generated C of the samples changed only in samples/iff (a path formatted after the `Iff.Id` call next to it) and samples/boopsi (a constant interpolation no longer forces a temporary); re-run then: samples/iff 34 ok on m68k (Kickstart 3.1, FS-UAE) and sdl, samples/boopsi 37 ok on m68k, host and target agree. Every changed sample builds for m68k (`esharp build --target m68k --docker <m68k image>`). `esharp test --target m68k --model A1200 --kickstart <rom>` (Kickstart 3.1, 40.069) in FS-UAE: samples/language 39 ok, samples/closures 38 ok, samples/iff 34 ok, samples/phase2 32 ok, samples/boopsi 37 ok, 0 FAIL, return code 0, host and Amiga agree each time; `--target sdl --docker esharp-sdl`: language 39 ok, closures 38 ok, iff 34 ok, phase2 32 ok, host and SDL agree. Not verified: the other changed samples in an emulator, os4, hosted AROS, MorphOS and real hardware; the clang `-Wall -Werror` pass is CI's.

## Shifts, `string +=` and returned strings (issue #184)

Four gaps found in the review of #183 (`src/ESharp.Compiler/CEmitter.cs` `ShiftText`, `CompoundValue`; `CEmitter.Order.cs` `StringTemp`):

- **`>>>` and `>>>=`** wrote the C# operator into the C (gcc: syntax error). They now shift the unsigned value of the same width (`(int32_t)((uint32_t)(a) >> n)`); smaller types promote to `int` as in C#; on `uint` and `ulong` it is `>>`.
- **Shift counts:** C# masks the count by 31 (63 for `long` and `ulong`); C does not define a count out of range. A constant count is masked when the C is made, any other count in the C (`n & 31`), for `<<`, `>>`, `>>>` and the compound forms, negative counts included. A constant shift folds to its value. A left shift of a signed value (negative, or overflowing) is undefined in C and wraps in C#; it is now done on the unsigned value. A right shift or an unsigned left shift with a constant count in range keeps the plain C operator. `nint`/`nuint` shifts are left as they were.
- **`s += x` on a string** (`x` a call, an interpolation, a concatenation, a char, bool, enum or number) emitted `const char* + const char*` (gcc: error). It is now `s = s + x` through string formatting (the old text is read first, a place that is not a plain name is evaluated once, properties and element places included). The result is one of the 8 static buffers, as for any concatenation.
- **A string that a call returns, held in a temporary** by the evaluation-order code while a later operand runs code (`Take(Fmt(7), Fmt9())`, `Fmt9` formatting 9 strings) could be overwritten. The temporary is checked at run time (`es_in_ring`): text in the eight formatting buffers is saved in a 128-byte array of the construct and copied back into a fresh buffer after the last temporary (the last code-running operand then goes into a temporary too); any other string (a literal, a stored string) is passed on as it is, so a callee that keeps it keeps a valid pointer (review of #185: the first version copied every string into an array that ended with the construct, leaving a dangling pointer in a callee that stored it). No shape is ES0099 for this any more (`new Foo(Name(), Count())` and `string p = Pick(Name(), Count())` build again). `es_in_ring` and `es_copy_to` are emitted only when used.

**Verified (2026-11-29, re-run after the review of #185 with the saved-copy fix: `dotnet test` 1030 passed, 2 skipped, 0 failed; samples/iff on m68k Kickstart 3.1 and on sdl 34 ok, host and target agree; the other sample runs below are from before that fix and not repeated):** `OperatorShapeTests` (9 tests: `>>>` on every width and promoted type; every shift operator and compound form on int, uint, long, ulong, short, byte and char for the counts 0, 1, 7, 31, 32, 33, 63, 64, 65, 100, -1, -31, -32, -33, -64, int.MinValue and int.MaxValue, as variable and as constant counts, with the variable and constant outputs required to be equal; signed left shifts that wrap; shifts with operands that run code; `string +=` on locals, fields, elements, properties and call results with calls, interpolations, concatenations, chars, bools and ints; the returned string a literal that a callee keeps, a returned string in a string result and a constructor argument). Each runs on dotnet and as host-gcc C (`-Wall -Werror`, AddressSanitizer, LeakSanitizer and UBSan) with the same output; with the emitter of main these tests fail (gcc rejects the C, or the output differs). Generated m68k C compared with main (`build --emit-only`, the 51 sample programs, not `samples/packages`): changed for aga, assets, cards, dbuffer, fontasset, generics, hwinfo, iff, operators, phase2, properties, rummy, screen, sound and textspeed (the sdl C the same minus hwinfo); every difference is a signed left shift through the unsigned type, a right shift or left shift with a masked count (`1 << n`, `128 >> (x & 7)`), a folded constant shift in samples/screen, and in samples/iff the one returned string (`Iff.PathString` held while `Files.WriteAll`'s span argument runs code) now copied. `esharp test --target m68k --model A1200 --kickstart <rom>` (Kickstart 3.1, 40.069) in FS-UAE, host and Amiga agree, 0 FAIL, return code 0: samples/iff 34 ok, fontasset 21, dbuffer 30, phase2 32, operators 20, properties 18, generics 24, language 39, aga 6, assets 17, screen 23, sound 21, textspeed 1; `--target sdl --docker esharp-sdl`: the same counts, host and SDL agree (iff, fontasset, dbuffer, phase2, operators, properties, generics, language, aga, assets, screen, sound, textspeed, cards 20, rummy 36). samples/hwinfo prints no ok lines: it ran on m68k and sdl and the changed lines print exec.library version 40 revision 10. samples/cards and samples/rummy on m68k: `esharp test` without `--input` runs 15 of 20 and 28 of 36 checks (the checks that need a click are missing, the same as with main's emitter); samples/cards `run --input "click 400,300;rel -80,50;press;key 9"` runs all its checks including "masked card matches the sheet pixel for pixel". Not verified: os4, hosted AROS, MorphOS and real hardware; clang `-Wall -Werror` (CI; clang is not installed on the dev host); `>>>` on `nint`.

## Holes that format 8 or more strings (issue #186)

An interpolated string or a concatenation took its output buffer (one of the eight static ring buffers) before its holes ran, so a hole that formatted strings could wrap the ring onto it, and a later hole could overwrite the text an earlier hole returned from the ring: `$"{Fmt(7)}-{Fmt9()}"` and `Fmt(7) + Fmt9s()` printed other text in C than on dotnet (present on main before #185). `FormatParts` (`CEmitter.cs`) now counts what the holes format (`CountFormatted`: nested interpolations, concatenations and `Substring` calls; `CallsFormatting`/`MethodFormats`: a call to a method whose body, or whose callees' bodies, format strings, a virtual, interface or delegate call counting as formatting; a method with no body does not). When that adds up to 8 or more, the holes are evaluated first, in order, into locals (a string hole copied into a 128-byte array when it is in the ring and a later hole can format, `es_in_ring`/`es_copy_to`), and the buffer is taken after the last one. Otherwise the direct form is kept. No shape is ES0099.

Also from the review of #185: the GUIDE says that each string restored by the ordering code takes one more ring buffer; the two empty helper entries that were printed when `es_in_ring`/`es_copy_to` are unused are left out (the `#line` numbers of most samples moved by two lines); the always-true assert in `OperatorShapeTests` is a real check.

From the review of this change: `MethodFormats` no longer keeps an answer worked out while a method it leans on is still being looked at (mutually recursive `Ax`/`Bx`: `Bx` was kept as "does not format" when `Ax` was visited first); `CountFormatted` counts a string-returning call with arguments as one more ring buffer, as the copy back into the ring by the ordering code (`CEmitter.Order.cs`) takes one. Two more tests in `OperatorShapeTests`, both failing without the fix. After this fix `dotnet test` 1035 passed, 2 skipped, 0 failed (host gcc); the emulator and sdl runs below are from before it and not repeated.

**Verified (2026-12-25):** `dotnet test` 1033 passed, 2 skipped, 0 failed (host gcc; the clang pass is CI's). 3 new tests in `OperatorShapeTests` (interpolations with holes formatting 7 to 16 strings, nested interpolations, alignment, order of the holes; concatenation chains, `+=`, nested sums; nine interpolations inside the holes of one), each run on dotnet and as host-gcc C (`-Wall -Werror`, sanitizers) with the same output; all three fail with the emitter of main. Generated m68k C compared with main (`build --emit-only`, the 51 sample programs; samples/packages and samples/shared do not build with `--emit-only` on main either): the C of 24 samples differs only in `#line` numbers (the two removed helper entries); samples/objects differs in the code too: the line that prints `Args.Count`, `Args.Get(0)`, `Args.Int` and `Args.Has` reads its holes first (`Args.Get` and `Args.Int` format with `Substring`), and the unused helpers appear. `esharp test --target m68k --model A1200 --kickstart <rom>` (Kickstart 3.1, 40.069) in FS-UAE: samples/language 39 ok, samples/objects 24 ok (`--args "SEED=42 auto"`), 0 FAIL, return code 0, host and Amiga agree; `--target sdl --docker esharp-sdl`: language 39 ok, objects 24 ok, host and SDL agree. Not verified: the other 22 samples whose C changed only in `#line` numbers in an emulator, os4, hosted AROS, MorphOS and real hardware; clang `-Wall -Werror` (CI).

## Delegates: borrowed arguments and code-running arguments and operands held (issue #175)

- **What #171 refused, now built soundly.** For a delegate variable that also has `+=`/`-=`, the copy check refused (ES0099) passing it to a borrowed parameter (`Fire(d)`), calling it with arguments that run code (`d(Get())`, `Changed?.Invoke(Score)` with a property that has a body), a `+=`/`-=` whose operand runs code (`F += Make()`) and `d is { }`, because C evaluates the delegate and that code in either order and a borrowed copy can outlive a `+=` in the callee. Now each is built with the list held while the code runs (`es_frame_hold` / `es_frame_release` from #174, frame counts only), in C#'s evaluation order, so the program gives dotnet's answer (`CEmitter.Closures.cs`: `HoldsWhenShared`, `HeldArguments`, `HeldArgumentCall`, `HeldCall`, `HeldCompound`; `CEmitter.Linq.cs`: `LinqSnapshots`). A variable is held when some `+=`, `-=` or `Heap.Free` can change it (a local or parameter in its own function, a field, static or auto-property anywhere in the program); it owns every value it holds, so its environment is a heap frame or null.
  - `Fire(d)`: `d` given to a borrowed (not `[Owned]`, by value, delegate-typed, not a type parameter) parameter is loaded into a temporary, held, and released when the call returns; a borrowed parameter cannot be kept past the call (ES0012), so that is enough for a `+=`, `-=` or `Heap.Free` on `d` made by the callee or by code it runs. Covered: a method or local function of the program (not extern, `[Native]`, an extension or a constructor) and a call of a delegate, with every argument by value, positional and one per parameter, and a receiver that runs no code; arguments before the last held one that run code go into temporaries first (for a delegate call they must run no code). Several held arguments, a value that is read, and instance methods are covered.
  - `d(Get())`, `d.Invoke(...)`, `d?.Invoke(Score)`: `d` is loaded and held first, then the arguments are evaluated into temporaries in order (C#'s order: the delegate, then the arguments; `?.Invoke` on null evaluates none), then the list loaded is called. A `+=` an argument makes shows on the next call, as in dotnet.
  - `d += Make()` / `d -= Pick()`: the place of `d` is taken once, its value loaded and held, then the operand runs, and the new value is the loaded one with the operand added or removed (a `+=` the operand makes on `d` is lost, as in dotnet); whatever `d` holds by then gives up `d`'s reference only after the new value is made, so an operand that ends in `d` itself (`d += (Ready() ? d : x)`) is fine. An operand with code is also allowed when `d` is the operand of a `+=`/`-=` on another variable or an event.
  - `d is { }`, `d is not { }`, `d is { } _`: pointer tests (a designation, `{ } e`, is still a copy).
  - LINQ: a delegate variable given to an inlined LINQ operator (`arr.Count(d)`, `arr.Where(d).Select(..)`, OrderBy keys, Aggregate) is loaded once before the loop and held until it ends; a `foreach` over such a chain releases it by a cleanup on any way out of the body (`return`, `break`; the emitter has no `goto`). This needs nothing C# evaluates before `d` to run code: the source, the steps before it and the call's earlier arguments (the `Aggregate` seed), as the loop loads `d` before them. Else a variable with `+=`/`-=` stays ES0099, and one that is only freed is read in the loop as before (`arr.Take(N()).Count(d)` and `arr.Aggregate(Seed(), d)` then call what `N()` or `Seed()` put in, as dotnet does; DelegateHoldTests).
- **The two holes #176 left are closed** for a variable that is only `Heap.Free`d: a closure that frees its variable while running through a borrowed parameter (`Run(d)`) or an inlined LINQ operator (`arr.Count(d)`) now keeps its frame until the call or loop is done (both were heap-use-after-free: with the hold switched off, the freed-only test fails with an AddressSanitizer report). Still not covered for such a variable (as before): a constructor argument, an argument of a call on a receiver that runs code, a named, `in`, `ref` or `params` argument, and a delegate call with code before the argument.
- **Still ES0099** for a variable with `+=`/`-=`: those uncovered shapes, an `[Owned]` argument or a setter value next to code, a comparison with an operand that runs code (`bx == d` with a user-defined conversion), designations (`d is { } e`), and every copy (`e = d`, returns, stores, `in` arguments).
- Calls of and arguments from variables that no `+=`, `-=` or `Heap.Free` can change are unchanged: the generated C (m68k, `build --emit-only`) of every sample directory under `samples/` (not `samples/packages` and `samples/shared`, which are not programs of their own) is byte-identical to main before the new `samples/closures` checks.
- **Verified (2026-11-28):** `DelegateHoldTests` (7 tests, 15 cases), each program run on dotnet and as host-gcc C under AddressSanitizer, LeakSanitizer and UBSan with the same output and `Heap.LiveClosures()` back to its start: borrowed arguments with the callee growing, emptying and freeing the variable, given twice, a value read, code-running arguments before and after it, an instance method, a delegate call and a lambda over a captured local (15 ok); the freed-only holes through a borrowed parameter, `Count`, `Select`+`Sum`, a `foreach` over `Where` and a `return` out of it (6 ok); a multicast predicate emptied and grown by its own entry inside `Count` and `Where` (4 ok); code-running arguments that grow, empty and free the delegate, `?.Invoke` with a property that has a body (and on null, no argument run), two arguments in order (9 ok); `+=`/`-=` operands that grow or free the variable, end in it, or return a new lambda, also on a captured local (7 ok); `is { }` patterns (2 ok); the uncovered shapes still ES0099 (8 cases); no hold for a variable nothing changes. `HeapClosureTests`: the 11 shapes #171 refused now build and run clean under the sanitizers; `in` arguments and `bx == d` stay ES0099. `samples/closures` has 6 new checks (38 in all): host 38 ok; `esharp test samples/closures --target m68k --model A1200 --kickstart <rom>` (Kickstart 3.1, 40.069) in FS-UAE: Amiga 38 ok, 0 FAIL, return code 0, host and Amiga agree; `--target sdl --docker esharp-sdl`: SDL 38 ok, host and SDL agree. Not verified: os4, hosted AROS, MorphOS and real hardware runs of the new checks; the clang `-Wall -Werror` pass is CI's.

## Delegate ownership: `[Owned]` in a `when` guard, `d -= d` inside `d` (issues #173, #174)

- **A hand-over in a switch section's `case ... when` guard (issue #173).** The `[Owned]` last-use analysis (`MovesAt`, `OnOtherBranch` in `CEmitter.Closures.cs`) took two switch sections as exclusive even when one use was in a section's `when` guard. A guard runs before every later section is matched, and before the default section wherever it is written, and when it fails control goes on to them, so `switch (k) { case 0 when Take(d): break; default: d(); break; }` handed the list over in the guard and then called it (a use after free), and `default: Heap.Free(ref d);` freed it twice. Now a guard and another section are exclusive only when that section is an earlier one without a default label (its body ran instead of the guard), and two guards in different sections never are (`SectionsExclusive`); otherwise the callee takes a reference of its own, as for a hand-over in an `if` condition. The other positions that run only sometimes were already handled: only the branches of an `if`, `?:`, switch statement and switch expression count as exclusive (not a condition, an `&&`, `||` or `??` operand, a loop condition, or a switch expression's pattern or `when` clause), so a hand-over there is never the last use of anything after it.
- **Removing or freeing the running closure from inside its own call (issue #174).** A delegate variable holding one closure was called as `d.fn(d.env)` with no reference held (only the multicast trampoline held its list), so `d -= d` (or `Heap.Free(ref d)`) run by the call, through another closure, released the closure's frame while it was still running. Now a call of a delegate variable that some `-=` or `Heap.Free(ref ...)` can empty (a local or parameter in its own function, a field, static or auto-property anywhere in the program) holds the frame around the call (`es_frame_hold` / `es_frame_release`, frame counts only, so `Heap.LiveClosures()` inside the call is as on dotnet), also for `d.Invoke(...)` and `d?.Invoke(...)` (`HoldsAroundCall`, `HeldCall`). The variable owns every value it holds (the `+=`/`-=` check, or every value new for a variable that is only freed), so its environment is a heap frame or null. dotnet semantics are kept: the call runs the value the variable had when it started, so the running closure completes, the later entries of a multicast list still run (the list is a snapshot), and an entry added meanwhile waits for the next call. Calls of variables with no `-=` and no `Heap.Free` are unchanged. Not covered (closed by issue #175, see above): a call that is not a direct `d(...)`, `d.Invoke(...)` or `d?.Invoke(...)` of the variable, for a variable that is only `Heap.Free`d: a call inside an inlined LINQ operator (`arr.Where(d)` where `d`'s closure frees `d`) and a call through a borrowed parameter (`Run(d)`, `Run` calling its parameter) still free the closure while it runs (a heap-use-after-free under ASan; already so on main; for a variable with a `-=` these shapes are ES0099); a delegate type with a `ref` return (left as before; `+=`/`-=` are ES0099 for it), and a `Heap.Free` of a variable that is also given copies of other delegates (it does not own its value, as before).
- **Verified (2026-11-28):** `dotnet test` 982 passed, 2 skipped (the OS4 VM and SDK-backed BindGen tests), 0 failed (host gcc; the clang `-Wall -Werror` pass is CI's). 6 new tests in `DelegateOwnershipTests`, each run on dotnet and as host-gcc C under AddressSanitizer, LeakSanitizer and UBSan with the same output and `Heap.LiveClosures()` back to its start: hand-overs in `when` guards followed by a later case, a default section (also one written before the guard), the next label of the same section, an earlier section (handed over for good) and a switch expression's `when` clause (12 ok); hand-overs in an `if` condition, `?:` branches, `||`, `??` and a loop condition (9 ok); `d -= d` of a local, a field and a `Func<int>` that then reads its captured variable, through `d()`, `d.Invoke()` and `d?.Invoke()`, a multicast list emptied by its first entry (the second still runs), an entry added during the call, `Heap.Free(ref d)` during the call, and a field removed and replaced during its call (11 ok); a held `Func<int>` whose value is thrown away (a statement, `.Invoke()` as a statement, a `for` incrementor, a void lambda body) takes the void form, since a statement expression that ends in an unused result is `-Wunused-value`, an error under clang `-Werror` (3 ok, and a check of the C); and checks of the generated C (a retain at a guard's hand-over, none for the earlier section; `es_frame_hold` only for a variable that `-=` or `Heap.Free` can empty). The `when` guard and `d -= d` run tests fail without the change (ASan reports in the C output). The generated C (m68k, `build --emit-only`) of `samples/lambdas` and `samples/language` differs from main only by the new unused `es_frame_hold` runtime function and the `#line` numbers after it; `samples/closures` also holds the frame around 16 calls (of the delegates it frees with `Heap.Free` or empties with `-=`). `esharp test samples/closures --target m68k` on A1200 / Kickstart 3.1 (40.069) in FS-UAE: host 32 ok, Amiga 32 ok, 0 FAIL, return code 0, host and Amiga agree; `--target sdl --docker esharp-sdl`: SDL 32 ok, host agrees. Not verified for this change: os4, hosted AROS, MorphOS and real hardware runs.

## `object` and boxing refused with ES0099 (issue #172)

- E# has no `object` type: `object k = 1;` and a type pattern on it gave C that gcc rejected (`unknown type name 'Es_System_Object'`). Now ES0099, before any C is emitted, for the type `object`, `System.ValueType` and `System.Enum` anywhere a C type is needed (locals, fields, statics, parameters, returns, arrays) and for a value type converted to one of them (boxing; also bool, char, enums, structs). Not refused: string concatenation and interpolation, `null`, and `object.Equals` / `ReferenceEquals` on class references (reference equality). `Equals` / `ReferenceEquals` with value-type arguments are refused by the `ObjectEquals` check with its own ES0099 message ("Equals on a struct or enum ..." or "... with a value that is not a class reference (boxing)"), not by the object-type message.
- Boxing itself (a heap box with an owner, unboxing, `is`/`as`/type patterns on `object`) is not supported; deliberately refused instead of half-built.
- Verified: `CEmitterTests.Object_and_boxing_are_refused_with_ES0099_never_invalid_C` (12 shapes, message checked); full `dotnet test` 988 passed, 2 skipped. The generated C of samples/language, objects and patterns (m68k, `--emit-only`) is byte-identical to main, so no emulator run was needed. Not verified: shapes that reach `object` only through library code, other than those in the test.

## Delegate `+=` / `-=` outside events; static reference fields in structs (issue #164)

- **`d += x` and `d -= x` on a delegate that is not an event** (local, parameter, field, static, auto-property) gave C that gcc rejected. They are now multicast as in dotnet: a multicast delegate is `{ trampoline, es_mc }`, the `es_mc` a reference-counted frame (the closures' `es_frame`) holding one `{ fn, env }` per entry (the events' `es_dg`), with one closure reference each. Invoking calls every entry in order and returns the last result; `-=` removes the last matching entry (or the last matching run, for a multicast operand), no match changes nothing, removing the last entry leaves `null`, `+= null` is a no-op. A new lambda hands its reference over, any other value gets a new one (as `E += x`). The variable owns its reference: `+=`/`-=` drop the old value's, `Heap.Free(ref d)` releases the entries; given to an `[Owned]` parameter or a hand-over setter at its last use, a multicast local hands its list over (no extra reference, so no leak). So the target must hold only values it owns: ES0099 for a borrowed (not `[Owned]`) parameter, and for a variable, field or property that is anywhere given a copy of another delegate (a variable, field, parameter, or a call that may return one, through `=`, `??=`, an initializer or a parameter default) or written another way (a `ref` or `out` argument other than `Heap.Free`, a `ref` to it, a deconstruction, a pattern or `out var` declaration); only lambdas, method groups, null and calls that return a new lambda count as owned. A copy of the target shares its list's pointer, and `d += x` / `d -= x` release that list, so the compiler refuses `+=`/`-=` on a delegate variable that may be copied (issue #166; `CEmitter.Closures.cs`, `CopyOutlivesCompound`, `SafeRead`). The rule is a whitelist, sound by construction: every read of a variable that has a `+=`/`-=` (in its own function for a local or parameter, anywhere in the program for a field, static or property) must be one of these, and any other read (of any syntax: an assignment's value, an initializer, an argument, a pattern or property pattern, an operator operand, a constructor initializer, a return, a form E# supports later) makes every `+=`/`-=` on it ES0099, wherever it is (also after the last `+=`); the message names the read's line. The whitelist: a write (`d = x`, `d ??= x`, the target of `d += x` / `d -= x`) whose value is thrown away (a statement, a `for` initializer or incrementor, an object initializer entry, the expression body of a void method, accessor, local function or lambda), with an operand of `+=`/`-=` that runs no code; a call `d(...)`, `d.Invoke(...)`, `d?.Invoke(...)` with arguments that run no code (the trampoline holds its own reference while the entries run); `==` and `!=` (null tests and delegate comparisons, the other operand running no code) and `d is null`, `d is not null`; the operand of a `+=`/`-=` on a delegate variable or event (`d += d`, `g -= d`, `E += d`, `d += (c ? d : x)`; the helpers take references of their own) whose value is thrown away and whose operand runs no code; `Heap.Free(ref d)`; an `[Owned]` argument (the rest of the call running no code) and the value of a setter with a body (both take a reference of their own, or the whole list at the variable's last use); and a move, `Action x = P;` (or `x = P;`) into a local directly followed by `P = null;`, where every link of P before the variable is `this`, a type, a local, a parameter or a field (no property or call). "Runs no code" means only literals, locals, parameters, `this`, fields, auto-properties, built-in operators and conversions (no user-defined conversion applied by the context either), `?:`, `??`, lambdas and method groups. Tested with host gcc under ASan/LSan (`HeapClosureTests`: diagnostic cases for every shape of the three re-reviews (property patterns, a property link in a move, user-defined operators, `: base(...)` and `: this(...)`, `case ... when` guards, earlier arguments, copies after the last `+=`), and run tests of each whitelisted form and the move). The generated C of every sample (`build --emit-only`, m68k) is byte-identical to the branch's base, and no sample gets an ES0099. A read refused only because an argument or operand next to it runs code (`G(Grow())`, `F += Make()`, a user-defined implicit conversion applied to an argument or operand) gets its own message. Not checked: a `+=` on a shared field from an `[Interrupt]` server or another task (the rule is per program text, not per task), a copy used after `Heap.Free(ref d)` (a use after free, as for any delegate) and `ref` locals (a `ref` to the target is itself ES0099 for `+=`/`-=`). A `-=` that removes the running delegate from inside its own call (`d -= d` in a closure that `d` holds alone) freed the closure while it ran until issue #174 (see the next section). Delegate `==`/`!=` compare the function and the environment, and two multicast delegates are equal when their entries are (they all share one trampoline). The variable and a kept operand are heap closures (the stack form is never used). One trampoline and add/remove pair per delegate type (`CEmitter.Closures.cs`, `DelegateCompound`).
- **ES0099 (clear, never invalid C):** binary `d + x` and `d - x` on delegates (gcc rejected them before; the combined delegate would have no owner), a property with accessors, a `ref`/`out`/`in` delegate variable, a delegate type with `ref`/`out` parameters or a ref return, and builds of precompiled packages or Amiga libraries (the trampoline's address is the identity of a multicast delegate, so it must be one function per program).
- **ES0010** no longer rejects static (or const) fields: a static field is one variable, not part of a value, so `static int[] Table = { 1, 2, 3 };` and a static `Action` or class instance in a struct (generic or not) are allowed; instance fields of reference type are still refused.
- Verified: `HeapClosureTests` (host gcc, also under AddressSanitizer and LeakSanitizer: the ES0099 ownership cases (also `out`, `ref`, `??=`, pattern, ref local and deconstruction writes, and binary `+`/`-`), `??=` with a lambda and `+=` after `Heap.Free`, a multicast local handed to an `[Owned]` parameter and to a setter (LeakSanitizer clean), delegate equality, order, `-=` of the last match, null, kept variables, `Func`, field, static, auto-property, a multicast delegate added to itself and removed as a run, `Heap.LiveClosures` back to its start; ES0099 cases; static reference fields in structs) and `SubsetAnalyzerTests`; `samples/closures` (9 new checks, 32 ok): `esharp test` on m68k (A1200, Kickstart 3.1) 32 ok, host and Amiga agree, and on sdl 32 ok, host and SDL agree. Not verified: AmigaOS 4 and hosted AROS runs of the new checks, and the 68020 build with Kickstart 3.0.

## Emitter fixes: delegate == method group, static fields in structs, base interfaces (issue #161)

Three programs that gcc rejected now build and give dotnet's answer.

- **A delegate compared with a method group** (`a == F`, `F == a`, `!=`): the method group is the delegate it converts to, and the compare is on the function (the method's wrapper, one per method), as for two delegates.
- **Static fields in structs**, generic or not (`struct Box<T> { static int Count; }`): they were only emitted for classes, so the C used an undeclared symbol. Each instantiation has its own fields, initializers (also ones that run code) and static constructor, as in C#.
- **An interface value converted to a base interface** (`interface IB : IA`, then `IA a = b;`, `(IA)b`, passing, returning), and a call of a base interface's method through the derived one (`b.A()`). Each interface table (`X_vtbl`) now holds one pointer to the table of every base interface for the same class (`es_up_...`), filled in with the class's tables; the conversion is the same object with that table (null stays null). Casting an interface value to an interface it does not derive from is `ES0099`, as `is`/`as` between interfaces still are.
- **Precompiled packages (split builds):** a generic struct copy's static fields have one owner, as a class's static fields did: the binary that makes the copy defines them, the program declares them, and a copy the program alone makes is the program's. The base-interface pointers need no knowledge of the other side: the owner of a class fills its tables, the binary and the program lay an interface's table out from the same declaration, and a conversion only reads the pointer. Tested with a binary that converts and calls through the program's classes and the program doing the same with the binary's.
- Verified: `Issue161Tests` (host gcc compile and run: method group compares, statics in generic and plain structs with initializers, a static constructor and deferred initializers, base-interface conversions through variables, casts, arguments, returns, null and calls) and `PrecompiledTests.Static_fields_of_generic_structs_and_base_interface_conversions_in_a_split_build`. `samples/objects` has 3 new checks (24 in all): host 24 ok; `esharp test --target m68k --model A1200 --kickstart <rom>` on Kickstart 3.1 (40.069) in FS-UAE 24 ok, host and Amiga agree; `--target sdl` 24 ok, host and SDL agree. Not verified: os4, morphos and AROS runs of the new checks.

## IFF in E#: `Iff` on every target (part of issue #155)

Step 2 of #155. `Iff`/`IffFile` (`src/ESharp.Platform/Iff.cs`) keep their public calls and now exist on sdl and the dotnet host
too. The reader and writer are E# code over `Files`: a file being written is built in memory (`Mem.AllocFast`, grown by doubling)
and written by `Finish`; a file being read is loaded whole by `Files.ReadAll`. Facts used (EA IFF 85): a group is an id (FORM, LIST,
CAT, PROP), a big-endian 32-bit size and a 4-byte type; a chunk is an id, a big-endian size and the data, followed by a pad byte
when the size is odd (not counted in the size).

- **Which implementation:** sdl and the host: always the E# code. Amiga targets: iffparse.library when `Exec.OpenLibrary` opens it
  (the Amiga keeps it: it is the system's own code and what other programs on the machine use), the E# code when it cannot be
  opened or when `Iff.ForceBuiltIn` is set. `Iff.Open()` now only tells which one is in use (it used to be the check that stopped a
  program without the library); `Create`/`OpenRead` open the library themselves. The host fake (`Iff.HostAvailable`) is gone: the
  host runs the E# code.
- **Additions** (all optional, existing code is unchanged): `IffFile.BeginGroup(group, type)` and `EndGroup()` for nested groups
  (`Iff.IdForm`, `IdList`, `IdCat`, `IdProp`), `ChunkType`, `ChunkDepth`, `Damaged`. Reading steps into groups as iffparse's raw step does; do
  not `Read` a group (iffparse then returns its raw contents and steps past what is inside; the E# code returns 0 bytes).
- **Damaged files:** `OpenRead` fails for a missing file, one under 12 bytes, one that does not start with FORM or whose FORM size is
  under 4. A FORM size past the end of the file is allowed (cut file: the chunks before the cut are read); `Next()` then returns
  false with `Damaged` set when a chunk or group does not fit (size past the end, group under 4 bytes, a header cut short) or
  the file ended before its FORM did. A last odd chunk without its pad byte is accepted. The E# reader checks a chunk or group
  against the end of the group it is in (not only the FORM's); the iffparse path checks it against the file's length (it reports a cut
  chunk itself and only fails when its data is read, so the wrapper follows the position by the sizes and stops with `Damaged` the
  same way; not against its parent group). `Create` writes the 12-byte header at once, so an
  unwritable path gives a closed file there rather than at `Finish`. `Files.WriteAll` on the host now returns false for an IO error
  instead of throwing.
- **Review fixes (PR 159):** (1) the E# state (buffer, length, group stack, reader position) is in a heap block behind
  `IffFile.St`, shared by every copy of the struct; before, a copy passed by value to a helper freed the caller's buffer on a grow
  (use after free, found with ASan on sdl). The iffparse path keeps its group depth and "chunk open" in the same block, and now
  refuses the same misuse the E# writer does (write or `EndChunk` with no chunk open, a chunk or group inside a chunk, `Finish` with a
  chunk or group open). (2) `IffFile.ChunkDepth` (0 directly in the file's FORM) tells where a group ends: the two nestings
  `FORM{FORM X{A} B}` and `FORM{FORM X{A B}}` read differently on both implementations; at most `Iff.MaxDepth` (16) groups deep. (3) The
  iffparse run is `run samples/iff ... --mui 3.8 --workbench <wb>` (AGENTS.md): `--mui` is what assigns `LIBS:` to the Workbench disk,
  and the sample does not use MUI. (4) The damaged-file, nesting and misuse checks now run with both implementations (a tag in the
  check name says which). Differences found on the iffparse path: it refuses a group of type 0 (the E# writer accepts it), and it
  reported a chunk that ran past the end of the file (fixed as above). A copy of an `IffFile` does not see what `Next` set in another
  copy (`ChunkId` and the like are per copy); the file position is shared.
- **samples/iff** now runs everywhere: it writes a FORM ESHP with a header, an odd-sized, a 300-byte (two `Write` calls) and an
  empty chunk, a LIST holding a PROP and a FORM, a CAT holding a FORM of another type, and a last chunk (464 bytes), once with
  `Iff` as it is configured and once with `ForceBuiltIn`, and checks the two files are equal and have the FNV-1a sum `17dcd906`
  (the same bytes were made independently with a Python script from the format facts). It reads each file with each reader,
  walks the 13 steps (sizes, ids, types, depths, bytes), and checks cut files, a non-IFF file, a missing file, the two nestings, a
  writer passed by value to a helper (8000-byte chunk, a grow) and misuse of a writer, the last four with each implementation.
  34 ok lines on every target; a first line says which implementation is in use.
- **The writer's path:** the E# writer copies the path given to `Create` into memory owned by the file's state block (freed with
  it) and writes the file under that copy at `Finish`, so a path built at run time (`$"save{slot}.iff"`, which on the C targets lives
  in one of the 8 ring buffers) is still right after any number of other formatted strings. On the dotnet host the copy keeps the
  string's UTF-16 units, so every character survives (a host test writes `euro€Ж😀7.iff` and checks its size and that no other file
  appears). The iffparse path uses the path only inside `Create`. `Iff.Create("")` (or any path the file system refuses) returns a
  closed file on every target, the host included. `IffFile` has no managed field, so it is an unmanaged struct on the dotnet host
  (`IffFile*`, `sizeof`, `Pool<IffFile>`; a host test checks it). `samples/iff` creates a file with a path built at run time,
  formats 9 more strings, finishes, and checks the file has its name and its 24 bytes and that no file appeared under one of the
  other strings, with each implementation. Verified: `dotnet test` 805 tests, 803 passed, 2 skipped, 0 failed (with main merged, the
  host path tests included); the generated C of `samples/iff` (m68k, sdl) is unchanged by those host fixes and the merge; `esharp test samples/iff` on A1200 Kickstart 3.1 FS-UAE without
  `LIBS:` ("using the built-in E# reader and writer") and with `--mui 3.8 --workbench <wb>` ("using iffparse.library"): host 34,
  Amiga 34, agree, return code 0; `--target sdl` (esharp-sdl): 34, agree; `--target aros` (hosted AROS x86-64, iffparse.library):
  34, 0 traps, agree. Not run again: os4.

Verified:
- `dotnet test`: 791 tests, 789 passed, 2 skipped (the OS4 VM and SDK-backed BindGen ones), 0 failed. New or changed tests: host run of the sample (16 ok), the byte layout, a
  hand-made file with a nested LIST/PROP and an odd last chunk without pad, nested groups written with sizes and misuse refused, an
  ILBM written by `Iff` and loaded by `Ilbm.Read` (the asset reader), every prefix of a file read without a crash and with `Damaged`
  set, the sample compiled for m68k, os4, aros and sdl, and built with the host gcc for sdl (with address/undefined sanitizers when
  the machine has them): 28 ok and the sum `17dcd906` (the sample now includes a writer passed by value to a helper, which is
  what ASan caught before the fix). After the review fixes: 791 tests, 789 passed, 2 skipped, 0 failed.
- A1200, Kickstart 3.1 (40.069), FS-UAE, the pinned m68k image, program on DH0 and the Workbench 3.1 disk 2 read-only as DF0 with
  `LIBS:` assigned to `DF0:Libs`: "using iffparse.library", 28 ok, 0 FAIL (after the review fixes, run with `--mui 3.8 --workbench <wb>`, see AGENTS.md; the damaged, nesting and misuse checks ran on the library too), return code 0; the file written through iffparse.library has
  the same size and bytes as the E# writer's (check "the E# writer's bytes are the other writer's bytes", and sum `17dcd906`
  equal to the reference), and the library reader walks the E# writer's file. Without `LIBS:` (the same disk as DF0, no assign):
  "using the built-in E# reader and writer", 28 ok, 0 FAIL. `esharp test samples/iff --target m68k` (no `LIBS:`): host 28, Amiga 28, no
  differences. `--target sdl` (esharp-sdl image): 28 ok, agree. `--target aros` (hosted AROS x86-64; iffparse.library there, so the library path ran): 28 ok, 0 traps, agree.
  `--target os4` (QEMU VM): 28 ok, agree (whether the VM has iffparse.library was not looked at, so which implementation ran is not known).
- Not verified: the iffparse path of MorphOS and i386 AROS, AmigaOS 4 and AROS with and without the library separately, MorphOS, PowerPC real hardware, real Amiga hardware, big
  files (the whole file is held in memory: a 10 MB IFF needs 10 MB), reading a file written by another program than E# and
  iffparse (apart from the hand-made one in the tests), LZ/ByteRun1 (not part of IFF itself; `Ilbm` in the asset tools decodes
  pictures at build time), Kickstart 3.0.

## Precompiled per-target libraries in E# packages, and `esharp verify-package` (issue #154, part 2)

`dotnet pack` of an `EsLibrary` project now builds the library for every target in `EsTargets` into a static library and packs it
beside the DLL (`lib/net10.0/esharp-bin/<target>/library.a` and `binary.json`; sdl as `sdl-linux-x64`), as agreed in the issue. Games
built by the same E# link it instead of compiling the package's sources. How to use it: docs/GUIDE.md, "Precompiled binaries"; how
it is built: docs/ARCHITECTURE.md, "Precompiled binaries".

- **Pack step:** the Sdk targets (`EsPackBinaries`, `EsPrecompile`, default true) call the esharp tool (`EsCommand`, default `esharp`;
  `EsPrecompileArgs` for images) as `esharp precompile`: a library mode of the compiler (no program, no `main`: an init function
  `es_pkginit_<id>`, the package's code defined with external linkage, everything else declared) compiled per target with that
  target's toolchain (image given, `ESHARP_TOOLCHAIN_<T>`, the default image when present, or a compiler of the pinned version on
  PATH), the package's C files as objects of their own, `ar rcsD`. The pack fails (ESL016) when a listed target has no toolchain.
  `binary.json`: target, E# stamp (tool version + compiler assembly MVID), configuration, generic copies' C names, runtime pieces,
  library bases, method-group wrappers it defines and uses, objects, SHA-256, sources hash. A package that calls the sdl C runtime's
  natives itself cannot be precompiled (ES0125), nor yet one that uses other E# packages (precompile skips it: sources only).
- **Game build:** a binary for the target with this stamp and configuration is linked (`linked from its precompiled m68k binary ...;
  its sources are not compiled`); otherwise the sources, with warning ES0124 (other E#, `--debug`/`--trace`, no binary for the target);
  `--from-source` forces sources. Generic copies the binary holds are declared, the program emits only the others (over its own types).
  The runtime's state is the program's (extern in the binary); `main` runs the platform's initializers, then each binary's init, then
  the program's (with binaries only). Hand-made objects stay refused: a binary must be what its `binary.json` lists (files, SHA-256,
  archive members, including the Amiga hunk library form of m68k-amigaos-ar), and any other prebuilt file in a package is ES0118.
- **`esharp verify-package <nupkg | folder>`:** rebuilds each binary from the shipped sources and compares bytes (VERIFIED, or FAIL and
  exit code 1).
- **Verified (Linux x86-64, 2026-11-25):** `dotnet test`: 792 tests, 790 passed, 2 skipped (the SDK-backed BindGen test and the OS4 VM
  test), including `PrecompiledTests` (library C and program C built with the host gcc, linked and run: same output as the source
  build; `Pair<Mine>`/`Pick<Mine>` over a program type emitted by the program, `Pick<int>` only referenced; `is` and a switch on
  interface values of a package class and a program class; `is`, `as`, a type switch and a stored interface value tested inside the
  binary on program classes derived from an `[Extensible]` package class (with and without virtual members) and on unrelated program
  classes; an event handler added in the package and removed in the program (and
  the other way), a platform method used as a delegate in the package, same-named generics in two namespaces: same output as the
  source build; ES0125 for a library build with an E# dependency; ES0124 on another stamp, a debug build and a target without a
  binary; the binary folder checks) and `PrecompiledRoundTripTests` (Tween and Checksum packed
  through the Sdk step with this build's esharp: sdl with the host gcc and m68k in the pinned image; TweenDemo links both, its C has
  `Es_Tween_Ease_InQuad` declared but not defined; a changed stamp falls back with ES0124; an unlisted `extra.o` and a loose `fast.a`
  give ES0118; verify-package passes, and fails on a tampered archive with and without its hash updated; two precompiles in
  different folders give the same bytes; a missing toolchain stops with ESL016). `tools/package-smoke.sh` with the packed tool and the
  pinned m68k image: passes, including a library packed with binaries by the installed tool, linked into a game and VERIFIED.
  By hand, Tween, Checksum and Counter packed with binaries for all their targets (m68k, os4, morphos, aros, aros-i386, and sdl for
  the first two) and `esharp verify-package` on each: every binary rebuilt byte for byte (m68k with the pinned m68k image, which gives
  the same bytes as `esharp-amiga-toolchain`). Then with those binaries linked: `esharp test samples/packages/TweenDemo --target m68k
  --docker <pinned m68k image> --model A1200 --kickstart <rom>` (Kickstart 3.1): host 22 ok, Amiga 22 ok, 0 FAIL, return code 0;
  CounterDemo 9 ok both sides; TweenDemo `--target sdl --docker esharp-sdl` 22 ok; hosted AROS x86-64 TweenDemo 22 ok and CounterDemo
  9 ok, 0 traps; AmigaOS 4.1 VM TweenDemo 21 ok, 1 skipped (as from source) and CounterDemo 9 ok. The m68k screenshot of TweenDemo
  (ball along the tween, package sprite) is byte-identical with and without the binaries. After the review fixes (one interface
  table and one method-group wrapper per link, runtime linkage at its definitions, copies keyed by qualified name, no binaries for
  packages with E# dependencies) Tween, Checksum and Counter were packed again with binaries for all their targets, verify-package
  VERIFIED each, and the linked runs were repeated with the same results: m68k (Kickstart 3.1) TweenDemo 22/22 and CounterDemo 9/9,
  sdl TweenDemo 22, hosted AROS x86-64 22 and 9 (0 traps), AmigaOS 4.1 VM 21 + 1 skipped and 9; the screenshot was not re-taken.
- **Build time (TweenDemo, m68k, pinned image, 3 runs each):** `esharp build` 2.9-3.0 s with the binaries and 2.9-3.2 s from source,
  no measurable difference: the build is dominated by starting Docker for the three compiler runs, and these libraries are small
  (Tween's m68k binary is 5 KB). The C the game compiles shrinks from 3109 to 2646 lines, and the m68k gcc step alone (inside one
  container, 5 runs) takes 156-167 ms with the binaries against 197-205 ms from source.
- **Not verified:** the morphos and aros-i386 binaries linked into a program and run (they build and verify; no morphos runner, and
  aros-i386 runs were not made), a local toolchain for m68k and the other Amiga targets in the pack (sdl with the host gcc only; Docker
  builds always run in `/work`), Windows and macOS (the pack step and the round trip test run on Linux only), packages with
  `[Interrupt]` or `[HookEntry]` methods or MUI custom classes as binaries, `esharp addr` in binary code (not mapped), real hardware.
  `.library` (part 3 of #154): see "Amiga shared libraries from E#" (m68k).

## Bitmap fonts as assets on every target (part of issue #155, last step)

`assets.json` has a `"fonts"` list: a font image (PNG or ILBM, a grid of equal glyph cells) becomes glyph bits in `Assets.g.cs` and a nested
static class per font (`Assets.Slant.Draw/DrawChar/DrawInt/Width/Height/Has/Pixel`) that calls `ESharp.Platform.BitmapFont`
(`src/ESharp.Platform/BitmapFont.cs`); the generator is `src/ESharp.Assets/FontImage.cs` and `AssetBuilder.cs`. The same calls draw text on
m68k, os4, morphos, aros, sdl and the host, with no diskfont.library and no file at run time, so `Fonts` (Amiga-only) stays what it was. How
to use it: docs/GUIDE.md, "Assets". Decisions:

- **Fixed cells only.** Every glyph has the same cell, spacing is part of it, a string is `length * CellWidth * scale` wide. Proportional
  widths were left out (no clean way to say them in a PNG grid without a second input).
- **Ink** is an opaque pixel that is not the top-left pixel's colour (or any opaque pixel when that one is transparent). Data is 1 bit per pixel,
  `(CellWidth + 7) / 8` bytes per glyph row, most significant bit leftmost; plain static data, not chip RAM. `esharp assets` reports the size as
  glyph data and leaves it out of the chip total; a font with no ink pixel at all is a warning.
- **Drawing.** Amiga: one `BltTemplate` per piece of a line (strip of 640 x 32 pixels in chip RAM: a piece is at most 32 rows high, so scale 3 for a 9-row cell), and the
  per-run rectangle fallback when a piece does not fit or starts left of or above the screen (the same design as the built-in `Font`);
  sdl and the host: `Video.FillRect` per run of pixels. The core is static methods that take the glyph data as a `ReadOnlySpan<byte>`
  because E# arrays cannot be fields of a class (an instance-based `BitmapFont` was tried first and rejected by the emitter, ES0099).
- **Errors** (generator): cell not 1..64, `first`/`count` outside 0..255, image width not a whole number of cells, columns that do not fit,
  an image too short for the glyphs, a missing `cellWidth`/`cellHeight`/`count`, a name that is not an identifier.
- **Sample** `samples/fontasset` (21 checks): the font `slant.png` (a bold, slanted variant of the built-in 5x7 font, 9x9 cells, 95 glyphs, made by
  `dotnet run --project tools/AssetSamples -- --font samples/fontasset`) drawn at scales 1, 2 and 4, with a newline, `DrawChar`, `DrawInt`, a missing
  character, text clipped at the left and top, a line wider than one strip, colours; every pixel is compared with the glyph bits of the generated data
  (decoded in the sample, not through the font code).

**Verified (2026-11-27, Linux dev host):**
- `dotnet test`: 878 passed, 2 skipped, 0 failed (880). New: `FontAssetTests` (generator: bit order, one and two bytes per row, background rules, every error, the manifest output, the committed
  `Assets.g.cs` equal to a fresh one; the sample compiles for m68k, os4, morphos, aros, aros-i386 and sdl; the sample built and run headless in the esharp-sdl image
  with its screenshot compared pixel for pixel with the glyph data) and `HostTargetTests.Fontasset_sample_draws_the_asset_font_on_the_host_framebuffer`.
- `esharp test samples/fontasset` against the host: m68k on Kickstart 3.1 (40.069), `--model A1200`, FS-UAE: 21 ok, 0 FAIL, return code 0, host and Amiga agree;
  sdl in the esharp-sdl image: 21 ok, 0 FAIL; hosted AROS x86-64 (`--target aros`, esharp-aros-hosted): 21 ok, 0 FAIL, 0 traps; AmigaOS 4.1 VM (`--target os4`): 21 ok, 0 FAIL.
- Screenshots checked with the character map tool: sdl (640 x 256, exact frame: the two lines of all 95 characters, the clipped "EF" at the top, the scale 2 and 4 text) and
  FS-UAE (the emulator window, the screen scaled down, so only the layout and the glyph shapes were looked at; the pixel comparison is the exact check).

**Not verified:** MorphOS and real hardware (compiled for morphos only), aros-i386 run (compiled only), Kickstart 3.0, the speed of the Amiga text path (no timing taken), cell heights above
32 rows or scales that make a piece taller than the strip on the Amiga (these take the rectangle path; covered at scale 4 for a 9-row cell, 36 rows), font images that are ILBM (the reader is the existing one, no
font test uses it), proportional fonts (not supported). Found on the way and not changed: a `const string` local compiled for sdl gives gcc's "duplicate 'const' declaration specifier" (a warning that
`-Werror` makes an error); the sample uses a plain `string` local.

## File requester on every target: `FileRequester` (part of issue #155, step 3)

`FileRequester.Open(title, drawer, file, pattern)` and `FileRequester.Save(...)` (`src/ESharp.Platform/FileRequester.cs`) return the chosen
path or null (cancel, no asl.library, no desktop). How to use it: docs/GUIDE.md, "Platform APIs". `Asl` stays the Amiga-level API (ES0102 on sdl);
`Asl.Pick(title, drawer, file, pattern, save)` is new and `Asl.PickFile` calls it. Fonts as assets are the last step (next section).

- **Amiga (m68k, os4, morphos, aros).** asl.library: `ASLFR_TitleText`, `InitialDrawer`, `InitialFile`, `InitialPattern` + `DoPatterns`
  (when a pattern is given), `DoSaveMode`, and the `Video` window when one is open. The path is drawer and file joined with dos.library
  `AddPart` (new binding, LVO -882; null when no file name is chosen or the path does not fit in 255 bytes, never the bare drawer), copied into the program's buffer before the requester is freed. The new tag values and `fr_Drawer`/`fr_File`
  offsets are in `Layout.g.cs` (`tools/BindGen/structs.txt`; the tag values are the same on every target).
- **sdl.** `es_sdl_file_dialog` in `es_sdl.h`: `SDL_ShowFileDialogWithProperties` (open or save, no multiple selection, the title, the start
  folder and file, the game's window as parent). The callback only copies the path and sets a flag (it may run on another thread); the caller pumps events
  and waits. `#?.png` and `#?.(png|jpg)` become the filter `png` / `png;jpg`, named "Files (*.png)" / "Files (*.png, *.jpg)" (not the raw AmigaDOS pattern, issue #178; the name is not seen on a desktop here), other patterns show all files. With the dummy or offscreen video driver
  (headless runs) it returns null at once and prints the reason to standard error instead of waiting for a callback that never comes.
- **Host.** `FileRequester.HostPick` is the scripted answer (null until set), with the arguments of the last call recorded.
- **Sample** `samples/filereq`: writes `RAM:filereq-hello.txt` on the Amiga, prints SHOT, shows Open (Save with `SAVE`) starting in `RAM:`/`/tmp` with that name and the pattern `#?.txt`,
  and checks the result against `EXPECT=path` (default: a cancel).

**Verified (2026-11-26, Linux dev host):**
- `dotnet test`: 829 passed, 2 skipped, 0 failed (831). New: `FileRequesterTests` (the Amiga platform code with host gcc against a fake asl.library: the tags passed, drawer and file joined with AddPart, strings copied before the requester is freed, cancel; the host fake) and `SdlTargetTests.FileRequester_returns_null_without_hanging_when_headless_in_the_image`.
- A1200, Kickstart 3.1 (40.069) in FS-UAE with the Workbench 3.1 disk's Libs as `LIBS:` (`--mui 3.8 --workbench`): the requester is drawn with its title, drawer, file and pattern gadgets and four buttons (checked with a screenshot, character map); a scripted click on Cancel gives "result: cancelled" (2 ok), a click on OK gives "picked RAM:filereq-hello.txt" (2 ok), Return in the file gadget too, and `SAVE` with OK picks the same (2 ok). Without `LIBS:` there is no asl.library and the sample reports a cancel. Re-run after the empty-name and overflow fix (review of #167): OK still picks "RAM:filereq-hello.txt" (2 ok). Null for an empty name and for a path that does not fit is checked with host gcc against the fake asl.library only, not in an emulator.
- sdl in the esharp-sdl image, headless (offscreen video): `esharp run` prints "result: cancelled", 1 ok, no hang, and "SDL: no file dialog without a desktop (video driver offscreen)" on stderr; `esharp test samples/filereq --target sdl`: host and SDL agree (1 ok, 0 FAIL).
- `--target os4` and `--target aros` build the sample (the C compiles; the warnings are the existing ones in `Asl` and `Files`).

**Not verified:** an SDL file dialog on a real desktop (Linux needs a desktop portal or zenity for it; the Xvfb here has none), Windows and macOS, Wayland, the filter for patterns other than the extension forms,
the requester on AmigaOS 4.1 (VM not run), hosted AROS (the sample ran and printed SHOT; the requester did not return to a scripted key in the one try, so not verified), Kickstart 3.0, MorphOS, real hardware, a requester on a `Video` screen (the code path is the one `Asl.PickFile` already had).

## SDL joystick and a portable message box (part of issue #155)

The first step of #155 (SDL versions of the Amiga-only APIs): `Joystick` on SDL game pads, and a new message box,
`Requester.Show`, on every target. The file requester (see "File requester on every target") and fonts as assets are later steps (IFF in E# is the section above). How to use both:
docs/GUIDE.md, "Platform APIs".

- **Joystick on SDL.** `Joystick.cs` is no longer `#if !SDL`; the Amiga branch (lowlevel.library) is unchanged, the host
  fake is unchanged, and SDL uses the host's bit values (the same bits as lowlevel's), so game code does not change. The C
  side is in `es_sdl.h` (`es_sdl_joy_*`, SDL's gamepad API with gamepad events off: each `Read`/`Kind` calls
  `SDL_UpdateGamepads`, which also notices pads plugged in or out). Port 1 is the first pad, port 0 the second; when the
  port-1 pad goes, the port-0 pad moves to port 1. Fire = south, Fire2 = east, Yellow = west, Green = north, Forward/Reverse =
  right/left shoulder, Play = Start; directions from the d-pad and the left stick past a dead zone of 8192 (a quarter); both
  ends of an axis at once read as neither. `Kind`: `KindGamepad` with a pad; without one `KindMouse` on port 0 (decided: the
  desktop pointer is the mouse port's device, as on the Amiga) and `KindNone` on port 1. `Force` keeps a forced kind per port
  as lowlevel does (a forced joystick reads only the directions, Fire and Fire2); `Close` clears it. Keyboard stand-in:
  `Joystick.KeyboardStandIn` (new on every target, default off, only SDL acts on it): with no pad on port 1, the cursor keys,
  Space (Fire) and Left Alt (Fire2) read as a joystick there (`Kind` 1 = `KindJoystick`); the held keys are tracked from the
  window's key down/up events in `Input.Poll` (cleared when the window loses focus). SDL-only test hooks plug in virtual pads
  (`SDL_AttachVirtualJoystick` with a 15-button, 6-axis gamepad description): `Joystick.SdlAttachVirtual`,
  `SdlVirtualButton`, `SdlVirtualAxis`, `SdlDetachVirtual`, and `SdlVirtualKey` for the stand-in keys. `Joystick` left
  the ES0102 list (`LowLevel` stays).
- **Message box.** `src/ESharp.Platform/Requester.cs`: `Requester.Show(title, text, buttons)` with buttons as `"Yes|No"` (up
  to 8; empty is one `OK`), returning the chosen button's index from the left, and the last button when no box can be shown
  or it is closed without a button (the Amiga's negative-answer convention). `Requester.Count` counts the buttons.
  - Amiga targets: intuition.library `EasyRequestArgs`, LVO -588, `[Since(36)]` (from the AROS `intuition_lib.fd`: bias
    30 + 6 x 93; the neighbours `LockPubScreen` -510 and `OpenWindowTagList` -606 bound already match the same count), on the
    `Video` window's screen when one is open, else the default public screen. The `struct EasyStruct` offsets are measured
    into `Layout.g.cs` (`EasyStructSize`, `EasyFlags`, `EasyTitle`, `EasyTextFormat`, `EasyGadgetFormat`; 20 bytes on
    m68k/i386, 32 on x86-64) by `tools/BindGen/layouts.sh`, from the new lines in `tools/BindGen/structs.txt`. The text and the
    button list are copied with every `%` doubled (EasyRequest formats both like printf); the title is not a format.
    EasyRequest's 1, 2, ..., 0 (rightmost) is mapped to 0, 1, ..., n-1.
  - SDL: `es_sdl_message_box`, `SDL_ShowMessageBox` with `SDL_MESSAGEBOX_BUTTONS_LEFT_TO_RIGHT`, Return on the first button and
    Esc on the last, over the game's window. Without a desktop SDL answers "No message system available": the call returns
    the last button and prints `SDL: no message box (...)` to standard error.
  - Host: `Requester.HostSet(n)` presets the answer (default -1: the last button), `HostShown` counts the calls.
- **Sample.** `samples/requester`: prints SHOT, shows "Quit the game?" / "100% sure? (% as typed)" with Yes|Maybe|No and checks
  the answer against `ANSWER=n` (default 2, the last button); `SCREEN` shows it on a 320x256 `Video` screen. On the host the
  answer is preset from `ANSWER`, so `esharp test` agrees with any target run that picks the same button.

**Verified (2026-11-24, Linux dev host):**
- `dotnet test`: 775 passed, 2 skipped, 0 failed (777). New: `SdlTargetTests` (Joystick and Requester compile for sdl and pull in the SDL runtime;
  ES0102 now checked with `LowLevel`; in the esharp-sdl image (SDL 3.4.20) a program built with `-Wall -Werror` and run headless
  that drives SDL virtual pads: **32 ok, 0 FAIL**: nothing before Open, port 1 none / port 0 mouse without a pad, a pad plugged
  in after Open appears on port 1, each of south/east/west/north/shoulders/Start on its bit, d-pad up-left and down-right,
  a stick move of 6000 inside the dead zone, 30000 / -32768 / 32767 outside, a second pad on port 0 with its Fire only there,
  Force to a joystick (no CD32 buttons) and back, unplugging the first pad moves the second to port 1, Close, the keyboard
  stand-in off (keys read 0) and on (Up+Space, Left+Left Alt), a pad taking over port 1 from the keys and the keys back when it
  goes, and the headless message box answering the last button). `RequesterTests` (6): the Amiga build of `Requester` (AROS
  x86-64 symbols) compiled with the host gcc against a fake `EasyRequestArgs` that prints the EasyStruct it gets: size 32,
  flags 0, null window/IDCMP/args, the title as given, `%` doubled in the text and the buttons, an empty list sent as `OK`, and
  1/2/0/5 mapped to 0/1/2 and the last button; the call is emitted on every Amiga target; the sdl build; the host fake; the
  sample builds for m68k and sdl and runs on dotnet with `ANSWER=1`.
- `esharp test samples/controls --target sdl --docker esharp-sdl`: host 12 ok, SDL 12 ok, 0 FAIL, return code 0, "Host and SDL
  agree on every check" (no pad in the image: `Kind(1)` 0 and bits 0, `Force` and the kinds it reads back as on the host). The
  sample needed no `#if`: everything it uses exists on SDL now.
- Message box, **A1200 / Kickstart 3.1 (40.069) in FS-UAE**, `esharp run samples/requester ... --headless --model A1200
  --kickstart <rom>`: the screenshot after SHOT shows the requester at the top left of the Workbench screen, title "E#
  requester", both text lines (the `%` signs shown as typed) and Yes, Maybe, No left to right. Answered with `--input`: `click
  400,300;rel -92,-124` puts the pointer on Maybe (seen in a screenshot); `press` there with `ANSWER=1` gives `answer 1`, `rel
  -110,0;press` with `ANSWER=0` `answer 0`, `rel 115,0;press` with `ANSWER=2` `answer 2` (EasyRequest's 0), 2 ok each. With
  `--args "SCREEN ANSWER=2"` the requester opens on the 320x256 game screen (dark blue, the green bar visible below it);
  `click 400,300;rel -92,-124;rel 330,0;press` hits No: `answer 2`, 3 ok. A first, longer text line (47 characters) made the
  requester wider than the lores screen there, with No off the edge: hence the GUIDE's advice to keep lines short.
- **Hosted AROS x86-64** (esharp-aros-hosted): the screenshot shows the requester centred on the Workbench screen with the same
  text and buttons (so the 64-bit EasyStruct offsets are right); clicks at (320,320), (399,320), (480,320) gave answers 0, 1, 2
  with the matching `ANSWER`, 2 ok each, 0 traps.
- **AmigaOS 4.1 VM** (QEMU pegasos2): the screenshot shows the requester centred on the Workbench screen; `click 638,557` (Maybe)
  with `ANSWER=1` gave `answer 1`, `click 733,557` (No) with `ANSWER=2` `answer 2`, 2 ok each.
- **SDL headless**: `esharp test samples/requester --target sdl --docker esharp-sdl`: host 2 ok, SDL 2 ok (`answer 2`, the
  documented fallback, with `SDL: no message box (No message system available)` on stderr), agree; with `--args SCREEN` 3 ok
  both. **SDL under Xvfb** (by hand, not in the suite: the binary built in the image run in it with `SDL_VIDEODRIVER=x11` on an
  Xvfb display of the dev host, no window manager): SDL's own X11 message box appears centred (info icon, the two lines, Yes
  Maybe No left to right, captured with `xwd`); XTEST clicks on the buttons gave answers 1, 2 and 0 with the matching
  `ANSWER`. XTEST keys (Return, Esc) did not reach it there (no window manager, so no focus); not looked into further.
- Regression of the Amiga `Joystick` branch: `esharp test samples/controls --target m68k --model A1200 --kickstart <rom>` (no
  `Libs:` in that setup): Amiga 9 ok, the no-lowlevel path as before; `--target aros` on hosted AROS: 9 ok, 0 traps, lowlevel
  present and refusing a forced port type, as before. `Layout.g.cs` regenerated with `tools/BindGen/layouts.sh` (m68k, AROS
  x86-64, AROS i386 images): only the five EasyStruct lines are new.

**Not verified:** real game pads (only SDL virtual pads; the mapping relies on SDL's gamepad database for real ones), more than
two pads, rumble or analogue values (not part of the API), the keyboard stand-in with a real keyboard on a desktop (tested
with key events pushed into SDL's queue), Windows and macOS (SDL's native message boxes there, gamepads), Wayland message boxes
(SDL uses zenity there), Return/Esc in SDL's X11 message box, the requester on Kickstart 3.0, MorphOS and AROS i386 (generated C
only, in `RequesterTests`), real hardware, the lowlevel path of `samples/controls` re-run with `Libs:` on Kickstart 3.1
(the Amiga code is unchanged), and `samples/requester` in the hardware pack (not added).

## Library project template: `esharp new --library` (issue #154, part 1)

`esharp new --library <name>` writes an E# library project (`ProjectTemplate.WriteLibrary`): the library `<name>/` (`EsLibrary`,
`EsTargets` all six, `EsFeatures` empty, `ImplicitUsings` disabled, `PackageId` `MyCompany.<name>` as a placeholder to change
(the `AmigaESharp` prefix is reserved), MIT, README packed, a public sample class `Counter` in the namespace `<name>`), a demo
program `<name>.Demo/` that references the library from the folder feed and prints three `ok` lines, a `nuget.config` with the
local feed `feed/`, `.gitignore`, the `.vscode/` files of a program project (tasks work on the demo, one more packs the library;
launch debugs the demo) and a README with the pack, restore and test steps. Both csproj files reference AmigaESharp.Sdk at the
tool's version (package), or, from a checkout or with `--source`, the Host and Analyzers projects; the library then imports the Sdk's
`buildTransitive` targets from the checkout, because a project reference does not bring a package's build files. A library
packed from a checkout depends on the checkout's `ESharp.Target.Host` project, so the README says to make a library to publish
with `--package`. The precompiled libraries are part 2 (see "Precompiled per-target libraries in E# packages"); `.library` (part 3) is not done. How to use it: docs/GUIDE.md, "Libraries".

- **Also:** `samples/packages/CounterDemo` now calls `Close()` (frees the two gadgets the constructors added) before `Heap.Free`
  when `Open` fails, as the #152 review asked; a unit test checks the order in the source. That failure path itself is not run
  anywhere (the window opens in every verified run).
- **Verified (Linux x86-64, 2026-11-24):** `dotnet test`: 775 tests, 773 passed, 2 skipped (the SDK-backed BindGen test and the
  OS4 VM test), including the new `ProjectTemplateTests` (files, csproj properties, checkout variant, the library and demo compiled
  and run with host gcc, `esharp new --library` through the CLI) and `PackageRoundTripTests.Library_template_packs_restores_from_its_feed_and_the_demo_builds_and_tests`
  (pack into the template's feed with a test-made Sdk package, restore, `dotnet build`, `esharp build --emit-only`, the host run of
  `esharp test`: 3 ok, and the m68k build when the pinned image is local). By hand with a real `dotnet pack src/ESharp.Sdk` feed:
  `esharp new --library x --package 0.1.0-dev`, pack, restore, `esharp test` (host 3 ok), and the same in a checkout-mode project;
  `esharp test x.Demo --target m68k --docker <pinned m68k image> --model A1200 --kickstart <rom>`: Amiga 3 ok, 0 FAIL, return code 0,
  host and Amiga agree. CounterDemo on Kickstart 3.1 (`--model A1200`): host 9 ok, Amiga 9 ok, 0 FAIL.
- **Not verified:** the template on Windows and macOS, in VS Code itself (tasks, launch), the library packed from the template on os4, aros or sdl,
  restore of the Sdk from nuget.org for the template (the package mode with the released Sdk version), and the optional `dotnet new` template (not added).

## E# library packages, part 4: classes derived from package classes (issue #31)

The last code item of #31: a class of the program (or of another package) may derive from a package class marked
`[Extensible]`, as from `GtWindow`. How to use it: docs/GUIDE.md, "Libraries", "Classes to derive from".

- **Compiler.** Package code is compiled from its sources with the program (user trees), so the hierarchy is built as within
  one program: class tables, the derived struct starting with the package's, constructor chaining into the package's
  constructor, overrides called from package code, `base.` calls, abstract members, `is`/`as`, `Heap.Free` through the base
  type. No emitter change was needed. `PackageChecks` now gives ES0117 only when the base class has no `[Extensible]`; the
  message says so: "'Dog' derives from 'Zoo.Animal' of package 'Sample.Zoo', which is not marked [Extensible]; only package
  classes made for it (marked [Extensible] in the package) can be base classes of another package's or the program's
  classes". Within one package any class may still derive from any other.
- **IDE / `dotnet build` of the game.** There the package is a referenced assembly. `SubsetAnalyzer.CheckClass` recognises an
  E# package assembly by `[assembly: ESharp.EsLibrary("<PackageId>")]` (new attribute in ESharp.Runtime; the Sdk targets add
  it to every `EsLibrary=true` build through an `AssemblyAttribute` item, in the generated assembly info, which is not embedded),
  or, without it, by a reference to ESharp.Runtime/ESharp.Platform (then named by its assembly name). An `[Extensible]` base
  from such an assembly is accepted; one without is ES0117 with the same message as `esharp build`; other metadata bases
  stay ES0007. ES0117 joined the analyzer's supported diagnostics.
- **Found on the way and fixed:** (1) the analyzer reported ES0008 in the IDE for a call of a package's generic method
  (TweenDemo's `Lerp.Pick`: `dotnet build` of the game failed; it had not been tried before), since only E#'s own library
  assemblies were exempt; package assemblies are now too, as in `esharp build`, where they are source. (2) `esharp build`
  skipped every source of a project that lies below any folder named `obj` or `bin` (it tested the full path), so a project
  under a temporary folder in `obj/` had "no .cs files"; only `obj/` and `bin/` below the project folder are skipped now.
- **Sample.** `Tween` has `Mover` (`[Extensible]`: a point along a `Tween<Point>`, virtual `Shape` (the curve, linear) and
  `OnArrived`, both called by its `Step`). `TweenDemo` derives `Hopper` (ease-in curve, one hop back on the first arrival) and
  has 2 new checks (22 in all). `tools/package-smoke.sh`: the smoke library has an `[Extensible]` `Counter` and a plain
  `Box`; the game's `Fast : Counter` builds with `dotnet build` and `esharp build`, and `Bad : Box` is ES0117 in both.

**Verified (2026-11-23):**
- `dotnet test`: 759 passed, 2 skipped (the OS4 VM and SDK-backed BindGen tests), 0 failed. New in `PackageTests`: a package with an
  abstract `[Extensible]` class (virtual and abstract members, a constructor with an argument, a static count) and a program
  with `Game.Actor` (same simple name as the package's `Anim.Actor`), a class without overrides of `Move` and a class two levels
  down, built for m68k and for sdl and run with the host gcc (5 ok lines each: overrides called from package code, base call
  into the package, `is`/`as`, program objects passed to package code, the package constructor run for each); ES0117 for a
  non-`[Extensible]` package class (exact message), none within one package, ES0117 for a class of another package; the
  analyzer against the package compiled to a DLL in memory (with and without the assembly attribute): no ES0007/ES0117 for the
  same program, ES0117 with the same message as `esharp build` for the plain class, no ES0008 for a package's generic method,
  ES0007 for a .NET base. `PackageRoundTripTests`: the packed Tween DLL has `[EsLibrary("ESharpSample.Tween")]` and
  `[Extensible]` on `Mover` (not on a plain class added in the test's copy), `dotnet build` of TweenDemo passes, a `Bad :
  Tween.Plain` file makes both `dotnet build` and `esharp build` fail with the same ES0117, host 22 ok, the m68k build.
- `TweenDemo` from a local feed (Sdk, Tween and Checksum packed from this checkout, empty `NUGET_PACKAGES`), `esharp test
  --target m68k --docker <m68k image> --model A1200 --kickstart <Kickstart 3.1 rom>`: host 22 ok, Amiga 22 ok, 0 FAIL, return
  code 0, "Host and Amiga agree on every check" ("hopper x after one frame 6" on both). `esharp run ... --headless
  --screenshot`: the same picture as before (five blue balls on the orange dotted path, the grey "TWEEN + PACKAGE ART" bar;
  the mover is not drawn).
- `--target sdl --docker esharp-sdl`: 22 ok both sides, agree. `--target aros --docker esharp-amiga-toolchain` (hosted AROS
  x86-64): 22 ok, return code 0, 0 traps, agree. `--target os4 --docker esharp-amiga-toolchain` in the AmigaOS 4.1 VM: 21 ok,
  1 skipped ("package sound plays", as before), return code 0, agree.
- `tools/package-smoke.sh` with `dotnet pack ESharp.sln -c Release -p:Version=0.1.0-local.1` and the m68k image: passed.

**Not verified:** morphos and aros-i386 runs of the sample; real hardware; Windows CI runs the new tests (not run locally);
the analyzer in an actual IDE (Visual Studio, VS Code) rather than `dotnet build` and in-memory compilations (the same
analyzer and metadata).

**Package class derived from `GtWindow` (follow-up, issue #147):** a package class marked `[Extensible]` that derives from the
platform `[Extensible]` `GtWindow`, with a game class derived from it, was tried: the test
`A_package_class_derived_from_a_platform_Extensible_class_has_a_game_class_derived_from_it` (`PackageTests`) compiles it with m68k
options and builds and runs the generated C with the host gcc (constructors, overrides through three levels, `is`/`as`, `Heap.Free`
through the base type; since #151 the gadget is no longer freed while linked into the window and no alias outlives it; Open and Close cannot be compiled
with the host gcc, so the real lifecycle is in CounterDemo); without `[Extensible]` on the package class the game gets ES0117. Run on targets
since #151 with `samples/packages/CounterDemo` (below). Not run: sdl (GtWindow is Amiga-only), morphos, the IDE/DLL view of it, and a derived package class on real hardware. After the
`hopper = null` change in TweenDemo, `esharp test samples/packages/TweenDemo --target m68k --model A1200` with Kickstart 3.1 was
re-run: host and Amiga agree, 22 ok, 0 FAIL, return code 0 (no screenshot; the other targets were not re-run after that line).
`samples/packages/CounterDemo` (#151) uses a new package, `samples/packages/Counter` (`ESharpSample.Counter`: `CounterWindow`, an `[Extensible]` class
derived from `GtWindow` with two buttons, a count and a `virtual OnPlus`), and derives the game's `Score` from it. It runs the real lifecycle:
Open (a second Open is refused), clicks and a close request through `Dispatch` (so no input is needed), Close, `Heap.Free` of the window, no
alias left. `esharp test samples/packages/CounterDemo` with `--target m68k --docker <m68k image> --model A1200 --kickstart <rom>` (Kickstart 3.1,
FS-UAE): host 9 ok, Amiga 9 ok, 0 FAIL, return code 0, they agree. `--target aros --docker esharp-amiga-toolchain` (hosted AROS x86-64): 9 ok,
0 trap(s), agree. `--target os4 --docker esharp-amiga-toolchain` (AmigaOS 4.1 VM): 9 ok, agree. No screenshot was taken; the window itself was not looked at
(only the checks ran), and sdl, MorphOS and AROS i386 were not run.

Changing an `[Extensible]` class's protected or virtual members breaks games derived from it, also across package versions and
through a platform base such as `GtWindow`; there is no check for that, so treat it as a major version (docs/GUIDE.md,
"Libraries", "Classes to derive from").

## E# library packages, part 3: C files and headers in packages (issue #31)

Item 2 of the maintainer's decision of 2026-11-21 ("C files and headers in packages come later"), and the "Assets in packages
(#140)" items of issue #141. Programs have no C files of their own (their C is the generated file, plus the C runtime the emitter
pastes in for `es_std_*`/`es_sdl_*` [Native] calls), so packages get one way of their own. How to use it: docs/GUIDE.md,
"Libraries", "C in a library".

- **Layout.** A library with feature `NativeC` keeps C source in `native/common/` (every target) and `native/<target>/` (m68k,
  os4, morphos, aros, aros-i386, sdl), one level deep, `.c` and `.h` only; a target's file replaces the common file of the same
  name. The Sdk step (`EsLibraryNativeFiles`) embeds them as `esharp/native/<folder>/<name>` and writes `"native": { "prefix",
  "files" }` into the manifest (still format 1: an older esharp refuses a manifest with `native`, and an `esharp/native/`
  resource, with its "not supported yet" / "not known" messages). ESL006 now fires only for C files outside that layout, any
  other file in `native/`, and prebuilt code anywhere in the project (`.o`, `.obj`, `.a`, `.lib`, `.so`, `.dylib`); ESL014: a
  bad native prefix; ESL015: NativeC without C files or C files without NativeC. ES0118 at the game's build: the same rules for
  what the DLL carries (a C file in `esharp/src/`, a bad folder or name, prebuilt code), files the manifest lists that the DLL
  lacks or the other way round, NativeC and `native` not going together, a bad prefix, and asset inputs (`esharp/assets/*`,
  the specific message is back).
- **Build.** For the chosen target the game's build takes the common files plus the target's (none with a `.c`, while the package declares `[Native]` externs for its C in the C# compiled for the target: ES0119; a library with C for some targets only and C# for the others builds on the others), writes
  them to `obj/<target>/esharp-native/<package id>/` and compiles each `.c` as a translation unit of its own in the same compiler
  command as the program's C (Docker or `--toolchain`; not in the `-c` object that `esharp addr` reads). The build prints them:
  `native C (prefix cksum_; compiled into the program, runs with its privileges): native/common/adler32.c, native/m68k/cksum_tune.h`.
- **Headers and prototypes.** No include path is added: `#include "x.h"` in a package's C finds its own folder, and the
  program's C never includes a package header. The program gets a prototype per `[Native]` extern whose C name has the
  package's prefix, made from the C# declaration (numbers, bool, string, pointers to those or void; others ES0121); each
  package `.c` includes the same prototypes (`esharp_natives.h`) first, so a C definition that does not match its C#
  declaration does not compile (tested with the host gcc: "conflicting types", named at the package file through a `#line`).
- **Symbol clashes.** Every function and variable a package's C exports must start with its native prefix (`EsNativePrefix`,
  default from the package id; not `es_`, which is E#'s own): ES0120, from a light reading of the C source (comments, strings and
  preprocessor lines left out; file-level definitions that are not `static`, K&R definitions and `extern` with an initializer
  included; the name inside a parenthesised declarator, as in `void (*hook)(int);` or `int (*table[4])(void);`). Two packages
  with overlapping prefixes: ES0122. Names made by macros escape the reading; then the linker's duplicate-symbol error stops
  the build: a build with package C passes `-fno-common`, because the pinned m68k gcc 6.5 defaults to `-fcommon` and would
  merge `int x;` of two packages into one variable without a word (checked in the m68k image: two files with `int
  shared_count;` link by default and fail with "multiple definition of `shared_count'" with the flag).
- **Security and licence.** The GUIDE says plainly that a package's C runs with the game's privileges (on AmigaOS 3: the whole
  machine) and that the build prints every C file it compiles; the copyleft check covers the package as a whole.
- **#141 (assets in packages):** the manifest's assets namespace and class now come from the `Assets.g.cs` the package carries
  (its `namespace X;` and `public static class Y` lines; `assets.json`'s only when the file has neither), so a stale
  `Assets.g.cs` (ESL011 is a warning) no longer gives a manifest that names a class the package lacks; the regex reading of
  `assets.json` has a comment on why the first `"namespace"`/`"class"` keys are the top-level ones; `Ball.cs` notes that the
  pointer handed to `Sound.Play` outlives the `fixed` block (fine: static C data on every E# target; the host fake keeps
  nothing); `esharp/assets/*` resources have their specific ES0118 message again.
- **Sample:** `samples/packages/Checksum` (`ESharpSample.Checksum`, prefix `cksum_`): `Adler32.cs` with `[Native("cksum_adler32")]`
  and a C# version under `#if HOST`, `native/common/adler32.c` (Adler-32, written for this sample, with a `static` helper),
  `native/common/cksum_tune.h` (1 byte per pass) and `native/m68k/cksum_tune.h` (8, replaces it on m68k). `TweenDemo` now uses
  both packages: 2 new checks ("Wikipedia" is 0x11E60398; the blip sample's checksum whole, in two slices and by the game's own
  C# loop agree), 20 checks in all.

**Verified (2026-11-23):**
- `dotnet test`: 755 passed, 2 skipped (the OS4 VM and SDK-backed BindGen tests), 0 failed. New in `PackageTests`: a package
  with `common/fx.c`, `common/fx_tune.h` and `m68k/fx_tune.h` built for m68k, its C compiled with the program's C under the host
  gcc and run (4 lines: a string to C, a 16.16 multiply, a sum through a pointer, the m68k header in use), the prototypes in the
  program's C and no package header there, the output files and the `#line`; a C definition that does not match its C#
  declaration fails to compile ("conflicting types" at `<package Sample.Fx 1.0.0>/native/common/fx.c`); ES0119 (m68k-only C
  built for os4), ES0120 (3 unprefixed names among static, extern, prototype, typedef and struct declarations), ES0122, ES0121
  (`ref`, struct, struct pointer; an `es_` extern is left alone), the ES0118 manifest/resource cases, the C reading on a file
  of awkward declarations (function pointer variables and arrays, K&R, `extern` with an initializer), two packages that define
  the same variable through a macro (no ES0120; with `-fno-common` the host link fails naming it, with `-fcommon` it links),
  the default prefix, the printed file list per target. `PackageRoundTripTests`: real `dotnet build`s
  of `Checksum` with `stray.c`, `native/m68k/fast.o`, `native/amigaos/x.c`, `libfast.a` (ESL006), without NativeC (ESL015), with
  prefix `es_cksum_` (ESL014); a warning-free pack whose DLL carries the three C files and the manifest's `native` and whose
  .nupkg has no C, object or archive files beside the DLL; the game restored with both packages, host 20 ok, the m68k Docker
  build with the m68k header and the prototypes; a stale `assets.json` class rename gives ESL011 and a manifest that still names
  `Tween.Art`.
- `TweenDemo` from a local feed (Sdk, Tween and Checksum packed from this checkout, empty `NUGET_PACKAGES`), `esharp test
  --target m68k --docker <m68k image> --model A1200 --kickstart <Kickstart 3.1 rom>`: host 20 ok, Amiga 20 ok, 0 FAIL, return
  code 0, "Host and Amiga agree on every check". `esharp run ... --headless --screenshot`: the same picture as in part 2 (five
  blue shaded balls on an orange dotted in-out path, the grey "TWEEN + PACKAGE ART" bar).
- After `-fno-common` was added to builds with package C, the TweenDemo `esharp test` runs were repeated: m68k (Kickstart 3.1,
  A1200) 20 ok both sides, agree; sdl 20 ok, agree; hosted AROS x86-64 20 ok, return code 0, 0 traps, agree.
- The same game with `--target sdl --docker esharp-sdl`: 20 ok both sides, agree (the common header used); `--target aros
  --docker esharp-amiga-toolchain` (hosted AROS x86-64): 20 ok, return code 0, 0 traps, agree.
- `--toolchain` (the m68k toolchain copied out of the pinned image) against `--docker`: the TweenDemo executable (25,316 bytes),
  its C and its .info are byte-identical (before `-fno-common` was added; re-run after it, see the follow-ups of #144 below).
- `tools/package-smoke.sh` with `dotnet pack ESharp.sln -c Release -p:Version=0.1.0-local.311` and the m68k image: passed; the
  smoke library now has `native/common/triple.c` with the default prefix `esharpsmoke_lib_`, the game calls it, the emit-only C
  has the prototype, and the m68k build compiles the package C.

**Follow-ups from the reviews of #142 and #143 (issue #144), verified 2026-11-23:**
- ES0119 only when the package has prefixed `[Native]` externs compiled for the target (`PackageTests`: os4 without a `.c` and with
  an extern is ES0119; the same C-for-m68k-only package with its extern under `#if M68K` builds for os4; a package without externs
  builds). ES0123 (new): a `[Native]` extern in the program, or in another package, whose C name starts with a package's prefix is
  refused (it would be an implicit declaration in the program's C): by name given and by method name, and from another package.
  File names that differ only in case across `native/` folders are refused: `PathProblem`, the ES0118 reading of a DLL, the manifest
  list and the SDK library task (ESL006, a real `dotnet build` of `Checksum` with `native/os4/Cksum_Tune.h`, a folder of its own so it is a different file on Windows too).
- `-fno-common` on the other compilers, two files that both define `int shared_count;` plus a `main`, linked with the compiler of
  the `esharp-amiga-toolchain` and `esharp-aros-i386` images: m68k (gcc 6.5.0), AROS x86-64 (gcc 9.1.0), AROS i386 (gcc 6.5.0) and
  MorphOS (gcc 15.2.0) merge the variables silently by default (no "multiple definition") and report "multiple definition of
  `shared_count'" with `-fno-common`; AmigaOS 4 (gcc 11.5.0) reports it by default and with the flag. The flag is accepted by all of
  them, so nothing needed another flag. (The AROS links also stop for missing start files and libraries outside a real build; the
  duplicate-symbol line is the one counted. Only the compilers were run, not an esharp build for each target.)
- `tools/local-toolchain/compare.sh` on `packages/TweenDemo` (a sample in a sub-folder now works; Sdk, Tween and Checksum packed from
  this checkout, empty package cache), after `-fno-common`: executable (25,316 bytes), `.info` (3,549 bytes) and generated C (115,309 bytes)
  identical between `--toolchain` and `--docker`. Nothing in the generated code changed in this work, so TweenDemo was not run again on
  Kickstart 3.1.
- Host test state: `Cast_host_tables_survive_parallel_use` moved to `PlatformHostTests` and extended with `ObjectToPtr`/`PtrToObject`
  round trips (16 threads, 16,000 objects: same object same address, no two objects one address). Audit of the test classes that run
  samples in process: `Args`, `Dos.Out` and `Trace.Out` are per execution flow already; `HostTargetTests` reset the process-wide `Mem`
  tables (`HostMem.Capture`), set `GtWindow.HostCanOpen` and share its one fake queue, while the `BoopsiHost` classes use the same
  state, so `HostTargetTests` joined that collection. `HeapClosureTests`, `TraceAddrTests` and `MainArgsTests` run samples that
  use only per-flow or managed state and stay out.

**Not done / not verified:** os4, morphos and aros-i386 runs of the sample with package C (the os4 VM was not run for this; the
C is plain and target-neutral, but that is not a run); real hardware; the linker backstop through an `esharp build` on targets other than m68k
and the host gcc (the compilers of the images were run directly, see the follow-ups above); package C in
`esharp addr` (its line table is the program's only); passing E# structs to a package's C (refused, ES0121); per-package C
flags or defines (none: the target's flags apply, plus `-fno-common`); the morphos and aros-i386 builds of the sample; Windows CI runs the new
tests (not run locally). Deriving from package classes (ES0117): done since, see part 4.

## E# library packages, part 2: assets in packages (issue #31)

Item 3 of the maintainer's decision of 2026-11-21 ("assets in packages come later"): a library can now ship images and sounds.
C files in packages stay out (ES0118 and ESL006 still refuse them). How to use it: docs/GUIDE.md, "Libraries", "Assets in a
library".

- **Design: the package carries the converted `Assets.g.cs`, not the PNG/ILBM/WAV inputs.** A library with an `assets.json` in
  its project folder commits the `Assets.g.cs` that `esharp assets <library dir>` writes, as a program does. It is an ordinary
  source of the library: compiled into the HOST DLL (IDE, `dotnet test`, the host side of `esharp test`) and embedded as
  `esharp/src/Assets.g.cs`; the manifest says so with `"assets": { "source", "namespace", "class" }` (still format 1: an older
  esharp refuses a manifest with `assets` with its "not supported yet" message). Why: the conversion does not depend on the
  target (one `Assets.g.cs` already serves every target of a program; colours, depth, dither and AGA are per image in
  `assets.json`), so shipping the result gives the game exactly the bytes the library author built and tested, whatever esharp
  version the game uses, keeps the HOST DLL and the Amiga build on the same data, and leaves the game's build nothing to convert.
  The inputs are not in the package (the round trip checks the .nupkg). If a target-dependent conversion is ever added, the
  manifest can name the inputs as well.
- **Library build** (`AmigaESharp.Sdk.targets`): an inline task reads the namespace, class and input files of `assets.json`.
  ESL005 (error, was "assets not supported"): no `Assets.g.cs` next to it. ESL011 (warning): `assets.json` or a listed input
  differs from what `Assets.g.cs` was made from (or an input is missing): run `esharp assets` again. `esharp assets` writes
  an `// input sha256:<hex> <file>` line per input at the top of `Assets.g.cs` and the check compares contents, not file
  times, so a fresh clone (git writes `Assets.g.cs` before its inputs) does not warn; an `Assets.g.cs` without those lines
  is checked by time. ESL012 (error): no `"namespace"` in
  `assets.json` (the class would be `Assets.Assets`, open to clashes). ESL013 (error): `Assets.g.cs` removed from `Compile`.
- **Game build:** the package's `Assets.g.cs` is parsed as any package source: `[ChipRam]` data is `__chip` on m68k, a plain
  static array on the other targets, listed in the chip report and counted by `--chip-budget`, with C names that carry the
  namespace (`Es_Tween_Art_BallPlanes`). `esharp build` prints `assets: Tween.Art (Assets.g.cs; ...)` under the package line.
  The same asset class in the game (its own `assets.json`) or in two packages is ES0115, whose message now says that the type
  comes from an `assets.json`. ES0118: a manifest `assets` entry it cannot read, or one whose source the package does not carry;
  an unknown `esharp/...` resource is "not known (a library made for a newer E#?)".
- **Library packages review items (#138, "Library packages (#137)"):** a `Compile` item from outside the project folder without
  a `Link` is still skipped, now with warning ESL010 naming the file; `SetLinkMetadataAutomatically=false` is set only when the
  project does not set it (with `true`, the SDK links such a file by its name and it is embedded; tested); a path on another
  drive (absolute after `MakeRelative`, Windows) counts as outside; generated files under obj/ and bin/ are dropped before
  the outside check, so an obj/ outside the project folder should give no warning (not tried); the GUIDE's lib/ref and outside-file sentences
  now follow the community-id / `AmigaESharp.*` pair.
- **Sample:** `samples/packages/Tween` has `assets.json` with `ball.png` (16x16 shaded ball, 3 colours + transparent, masked) and
  `blip.wav` (480 samples at 8000 Hz, a falling square tone), both drawn in code by `tools/AssetSamples --tween` (original, no
  third-party art), the generated `Assets.g.cs` (class `Tween.Art`, 576 bytes of chip RAM) and `Ball.cs` (palette, masked draw,
  play the blip). `TweenDemo` checks the asset data, plays the blip, draws the ball at five points of an in-out tween on a
  320x200x3 screen, checks a drawn pixel and a masked corner, prints `SHOT` (18 checks, was 12).

**Verified (2026-11-22):**
- `dotnet test`: 741 passed, 2 skipped (the OS4 VM and SDK-backed BindGen tests), 0 failed. New in `PackageTests`: a package
  whose `Assets.g.cs` is made by `AssetBuilder` from a PNG and a WAV written by the test, compiled for m68k (the planes, mask and
  sample lines are `static __chip`, the palette is not; the chip report lists the three arrays with their sizes at
  `<package Sample.Art 1.0.0>/Assets.g.cs(line)`), for os4 (no `__chip`), and the m68k C built and run with the host gcc
  (6 ok: sizes, mask, palette and planes agree, signed sample bytes, the game's own `Sprites` next to the package's); the
  clash cases (game and package, two packages; two packages in their own namespaces build); the manifest `assets` problems.
  `PackageRoundTripTests`: ESL005, ESL012 and ESL011 from real `dotnet build`s (no ESL011 with every input newer than
  `Assets.g.cs` and unchanged, as after a clone; ESL011 for a changed `ball.png` with an older time; the time fallback), a warning-free `dotnet pack`, the manifest's
  assets, four embedded sources, no PNG/WAV/assets.json in the .nupkg, the `assets:` and chip report lines, host 18 ok, the
  m68k Docker build, and the ball planes in the game's C equal to the library's `Assets.g.cs`; ESL010 naming `Outside.cs`, and
  with `SetLinkMetadataAutomatically=true` `Outside.cs` embedded. `AssetTests`: the committed Tween `Assets.g.cs` is what the
  pipeline writes. The clang run of the tests was not repeated locally (no clang here); CI runs it.
- `TweenDemo` from a local feed (Sdk and Tween packed from this checkout, `NUGET_PACKAGES` empty), `esharp test --target m68k
  --docker <m68k image> --model A1200 --kickstart <Kickstart 3.1 rom>`: host 18 ok, Amiga 18 ok, 0 FAIL, return code 0, "Host
  and Amiga agree on every check". `esharp run ... --headless --screenshot`: the screenshot shows five blue shaded balls with
  their highlight at the upper left, round with no square edges (masked), on an orange dotted in-out path from lower
  left to upper right, and the grey bar with "TWEEN + PACKAGE ART".
- The same game with `--target sdl --docker esharp-sdl`: 18 ok both sides, agree; `--target aros --docker esharp-amiga-toolchain`
  (hosted AROS x86-64): 18 ok, return code 0, 0 traps, agree; `--target os4` in the AmigaOS 4.1 VM: 17 ok, 1 skipped (no sound
  hardware in the VM: "package sound plays"), return code 0, agree.
- `tools/package-smoke.sh` with `dotnet pack ESharp.sln -c Release -p:Version=0.1.0-local.231` and the m68k image: passed; the
  smoke library now has an `assets.json` with a 4-sample WAV made by `printf`, converted by the packed tool's `esharp assets`;
  the game's emit-only C has `static __chip uint8_t Es_SmokeLib_Sounds_TickData[4] = { 0, 100, 156, 0 };`, its program reads the
  sample, and the m68k build passes.

**Not done / not verified:** C files and headers in packages (ES0118, ESL006); an `assets.json` in a subfolder of a library
is not the library's assets (only the project folder's counts; its `Assets.g.cs` would still be embedded as a plain source);
the other-drive outside check was not run on Windows (no second drive here; CI's Windows job runs the round trip without it);
the morphos and aros-i386 builds of the sample; real hardware; the MSBuild step in Visual Studio's .NET Framework MSBuild
(the inline tasks use only what that MSBuild has, not tried).

## E# library packages, part 1: embedded sources, loader and checks (issue #31)

The first wave of the maintainer's decision of 2026-11-21: a library is a .NET class library whose DLL carries its C# sources
and a manifest as embedded resources; `esharp build`, `run` and `test` find the E# packages of a restored project in
`obj/project.assets.json` and compile their sources with the program. How to write and use one: docs/GUIDE.md, "Libraries".

- **Embedding:** `src/ESharp.Sdk/buildTransitive/AmigaESharp.Sdk.targets`, now in the AmigaESharp.Sdk package. A project with
  `EsLibrary=true` gets `HOST` defined, its C# files as `esharp/src/<path>` and a manifest `esharp/library.json` (format 1,
  id, version, `EsTargets`, `minSdk` = `EsMinSdkVersion` or the referenced Sdk's version read from its nuspec, `EsFeatures`,
  `PackageLicenseExpression`, and `defines`: the library's own `DefineConstants` symbols without DEBUG/TRACE/RELEASE/HOST, which
  `esharp build` defines for that package's files only), and the `esharp` package tag. The manifest is written by an MSBuild inline task that escapes every string, so quotes and backslashes in the id or licence stay valid JSON. It stops with ESL001-ESL009 (ESL007 is no longer used) on missing
  or unknown targets, unknown features, `ImplicitUsings`, an `assets.json`, C files, `<Using>` items (ESL008: their generated file is not embedded) or an E# target symbol in `DefineConstants` (ESL009). A `Compile` item from outside the project folder without a `Link` (source-only package contentFiles) is skipped, not embedded. `[Interrupt]` and `[HookEntry]` are features too (`Interrupt`, `HookEntry`).
- **Loading** (`Packages.cs`, `PackageStep.cs`): every package of the restore (direct and transitive) whose compile DLL has the
  manifest, read through System.Reflection.Metadata; others are skipped (a direct reference that is not an E# library gets a
  warning). No restore: an error that says to run `dotnet restore`; a csproj newer than the restore: a warning. The build
  prints each package with its licence, file count and declared features. The host run of `esharp test` references the
  package DLLs.
- **Checks** (`PackageChecks.cs`): package code is in the program's user set, so C# errors, the subset rules, ES0101 and
  ES0099 apply and are reported at `<package Id Version>/File.cs(line,col)` (also in the `#line` directives). New: ES0110
  target not listed, ES0111 GPL/LGPL/AGPL licence (an SPDX expression where every OR choice is GPL-family; opt out with
  `EsAllowCopyleft` in the program's csproj, then a warning), ES0112 newer E# needed (skipped for `-dev` builds; `esharp test` checks the manifest before the host run), ES0113
  `[AmigaLib]`/`[Native]`/`[InlineAsm]`/`[Interrupt]`/`[HookEntry]` declared in the package, or a platform `[AmigaLib]`/`[Native]` extern called from it
  (`Exec.AllocVec`, `Dos.PutStr` on the Amiga targets; per target, so `Dos.PutStr` is fine on sdl), without `EsFeatures`, ES0114 entry point in a package, ES0115
  the same type in a package and the program or two packages (also `partial`), ES0116 `internal` package member used from
  outside (also through inheritance: a `base(...)` call or the implicit `base()` to an internal constructor, an override of an internal or `private protected` member), ES0117 class derived from a package class (not supported then; since part 4 only from one not marked `[Extensible]`), ES0118 unusable package (assets, C files, newer
  manifest format, bad path, a reserved or invalid symbol in `defines`). Same simple type names in different namespaces get prefixed C names as before.
- **Sample** `samples/packages`: the library `Tween` (`ESharpSample.Tween`: easing curves, a generic `Tween<T>` struct, a generic
  method, fixed point, an internal helper) and the game `TweenDemo` (12 checks, including its own `Ease` class next to the
  package's `Tween.Ease`). `.gitignore` had `**/packages/*`; `samples/packages/*` is re-included.

**Verified (2026-11-21):**
- `dotnet test`: 721 passed, 2 skipped (the OS4 VM and SDK-backed BindGen tests), 0 failed. New: `PackageTests` (32: in-memory
  packages; the program with package generics, two packages with the same type name, compiled with the host gcc and run;
  every check above; licence expressions) and `PackageRoundTripTests` (the samples/packages projects copied to a temp folder,
  `dotnet pack` of the library into a local folder feed with an AmigaESharp.Sdk assembled from the test build, `dotnet restore`
  of the game from that feed only with its own package cache, the manifest read back, `esharp build --emit-only`, the host
  run of `esharp test` (12 ok) and, with the m68k image in docker, the m68k build; 8 s here). The clang run of the tests
  (`ESHARP_TEST_CC=clang`) was not repeated locally (no clang on this host); CI runs it.
- `TweenDemo` from a local feed, `esharp test --target m68k --docker <m68k image> --model A1200 --kickstart <Kickstart 3.1 rom>`:
  host 12 ok, Amiga 12 ok, 0 FAIL, return code 0, "Host and Amiga agree on every check".
- The same game, `--target os4 --docker esharp-amiga-toolchain` in the AmigaOS 4.1 VM: 12 ok, return code 0, agree; and
  `--target aros --docker esharp-amiga-toolchain` on hosted AROS x86-64 (esharp-aros-hosted): 12 ok, return code 0, 0 traps, agree.
- `tools/package-smoke.sh` with `dotnet pack ESharp.sln -p:Version=0.1.0-local.31` and the m68k image: passed, now also with an
  E# library packed against the packed Sdk into a second local feed (the nuget.config maps `AmigaESharp.*` and `ESharpSmoke.*`
  to the local feeds only, so `--add-source` is gone from the tool install): the error before restore, the package line,
  `esharp test` and `dotnet run` of a game that uses it, ES0110 for `--target os4` (the library lists m68k and sdl), ES0111
  for its GPL-3.0-only 1.0.1, the `EsAllowCopyleft` warning, and the m68k build.
- Review follow-up: `PackageTests` has a package calling `Exec.AllocVec`/`FreeVec` and `Dos.PutStr` (ES0113 for each method
  once; with `AmigaLib` declared it builds and runs with the host gcc; the same `Dos.PutStr` call needs nothing on sdl) and a
  package with its own symbol (the `#if` branch of its file and not of the program's, also through the generic expansion,
  run with the host gcc; reserved and invalid symbols are ES0118). The round trip now also builds the library with a `<Using>`
  item (ESL008) and with `AMIGA` in `DefineConstants` (ESL009), and packs it with a symbol of its own, read back from the
  manifest. Found on the way and fixed: a generic method in a class whose closing brace had `#else`, disabled text and
  `#endif` in front of it failed to compile (the generic copies' `#line` was inserted by re-parsing that trivia as text);
  `CEmitterTests` has a program for it, built and run with the host gcc. The m68k C of all 45 samples is byte for byte
  the same as before the change, so the emulator and VM runs were not repeated.
- The samples/packages/README.md steps in the checkout (with `NUGET_PACKAGES` set to an empty folder): host 12 ok.

**Not done / not verified:** assets (done since, see part 2) and C files in packages (refused with a clear error; a later wave of #31); deriving from
package classes (ES0117; done since, see part 4); pruning unused package code (all of a package is emitted, like program code); a game using a
library through a ProjectReference (use a package, or `esharp.include` for local folders); `[assembly: RequiresLib]` in a
package applies to the whole program (one assembly); the morphos, aros-i386 and sdl builds of the sample (the library lists
them; not run); Windows (CI runs the unit tests there, including the round trip without the m68k build); real hardware;
publishing a library to nuget.org (never done for the sample or the tests).

## `esharp addr` for any hunk layout, AROS and AmigaOS 4 (issue #126)

`esharp addr` read hunk 0 only and assumed three hunks. It now reads the m68k exe's hunk table itself (types, sizes, memory
flags, HUNK_SYMBOL), and every m68k build also writes `<name>.map` (the linker map), so an offset in any hunk is placed in the
program's object, the start-up code or a library member: code through the object's line table, data, bss, chip data and chip bss
to the nearest symbol of the object (the static field). Both m68k compiles now use `-fno-reorder-functions` (otherwise cold functions
go to a second code section of the object, also named `.text`, and its line table is ambiguous); the exe's bytes change with it.
ELF builds (aros, aros-i386, os4, morphos) also link `<name>.debug` (`-g -gdwarf-4`, same code; the os4 binutils read no DWARF 5),
and `esharp addr` takes what their crash reports print: the AROS alert's `Segment N .text ... Offset` and `Function ... Offset`
lines, the Grim Reaper's `Function()+0x…` (and section and offset, or a file address). New: `Trace.Where("label")` writes the
call's address in the same form (m68k: hunk and offset by walking the segment list; AROS: debug.library `DecodeLocationA`;
os4: `_start+0x…`), `[Native("c_name")]` (a native method with a C name of its own), a `#line` back to the C file after each user
function (platform functions after it had inherited the `.cs` file and made-up line numbers), and `samples/crash` (chip data and
chip bss, five hunks; `CRASH` crashes on purpose). Details in [DEBUGGING.md](DEBUGGING.md#from-a-crash-address-to-a-c-line-esharp-addr).

- Verified: `dotnet test` 685 passed, 2 skipped (the SDK-backed BindGen tests), with the Docker tests run: the m68k crash
  sample has five hunks, offsets in its data, bss, chip data and chip bss map to `Weights`, `_calls`, `Pattern` and `Buffer`; for
  aros, aros-i386 and os4 the `.text` of exe and `.debug` are identical and each `Trace.Where` call found in the disassembly maps
  to its line (also inlined: "Divide (inlined into Main at Crash.cs:60)").
- Verified, Kickstart 3.1 (40.069), FS-UAE, A1200: `esharp run samples/crash --trace --serial trace.txt --args CRASH` gives
  `main: hunk 0 offset 0x912`, `checksum: hunk 0 offset 0x7f8`, `divide: hunk 0 offset 0x99a`, which `esharp addr` maps to
  Crash.cs:51, 27 and 38; then the "Software Failure" requester `dh0:crash Program failed (error #80000005)` (screenshot), no
  `poke` line. `esharp test samples/crash --target m68k` (no CRASH): 1 ok on host and Amiga.
- Verified, hosted AROS (x86-64 and i386 images): the alert lines (x86-64 `Offset 0xD15` / `Function ... Offset 0xA5`, i386
  `Offset 0x00000B9D` / `0x000000B1`) map to Crash.cs:39 `return a / b;` in Divide inlined into Main at line 60, the faulting
  `idiv`; the `Trace.Where` lines (`segment 1 .text offset ...`) map to 51, 27, 38.
- Verified, AmigaOS 4.1 VM: the divide does not trap on PowerPC, the null write does (DSI); the kernel crash log on the serial
  port, `ip : ESTEST:crash:Es_CrashSample_Program_Main()+0x108 (section 1 @ 0x1114)`, maps to Crash.cs:45 `_box!.Value = value;`
  (Poke, inlined into Main at line 61), the trace lines `_start+0x…` to 51, 27, 38, 44. The log's "section 1 @" values were 4
  below the section offset of the same instruction (for ip, lr and `_start`, in both crashes produced); the symbol form is exact
  and is the one used when a whole line is pasted.
- m68k regression after `-fno-reorder-functions` (it changes every m68k exe), Kickstart 3.1 (40.069), FS-UAE, A1200, the pinned
  m68k image: `tools/hwpack/build.sh` (44 programs plus Summary) and `run-emulated.sh obj/hwtest --rom <rom> --wb <wb>` (hard
  disk, no MUI): 35 programs with the emulator's ok count, the same counts as on main, `hello`, `mainargs`, `trace` and
  `muicheck` text only, `mui` and `muiclass` "skipped, MUI is not installed", no FAIL. `esharp test --target m68k --kickstart
  <rom>`: crash 1, interrupts 14, closures 23, objects 21 ok, host and Amiga agree. Run in review and again on the PR head.
- Follow-ups from the review of #128 (issue #129): the Docker tests of `AddrTests` are now one fact per image and show as skipped (with
  the image named) when the image is not in the local docker, instead of returning early as passed; the platform-code check looks up
  an address inside `Args.Has` and asserts the "runtime/platform code" report with no `.cs` line; an AROS "segment N .text" whose number
  disagrees with the section name uses the name (with a note); on m68k an inlined callee gets an "inlined into" note, read from
  `DW_TAG_inlined_subroutine` in `objdump --dwarf=info`/`Ranges` of the `-g` object (the binutils' `addr2line` cannot read the
  amiga-format object; the note names the function, not the call line); missing binutils no longer suggest `--emit-only`; the linker
  map is written as `esharp-link.map` and moved to `<name>.map` (a comma in the project name broke `-Wl,-Map,<name>.map`);
  DEBUGGING.md has the current hunk size and says `run --args CRASH` ends with a timeout by design. Verified: `dotnet test` 689 passed,
  2 skipped (SDK-backed BindGen, OS4 VM), with the m68k, aros, aros-i386 and os4 Docker tests run; `esharp addr samples/crash 0 99a`
  (m68k) gives "Divide (inlined into Main)", `Segment 7 .text offset 0xd15` (aros) uses the name; the m68k exe is byte for byte the
  same as before the change; Kickstart 3.1 (40.069) A1200 in FS-UAE: `esharp test samples/crash --target m68k` 1 ok, host and Amiga
  agree, and `run --args CRASH --trace --serial` gives the same three trace lines (`0x912`, `0x7f8`, `0x99a`) and then the timeout.
  Not verified: the m68k inline note on a program whose inlining has several levels; MorphOS.
- Built only: morphos (the `.debug` link works and `esharp addr` lists its sections and maps a symbol offset to a line).
- Not verified: a real Amiga (SegTracker, Enforcer, MuForce), a Workbench start for `Trace.Where` on m68k (`pr_SegList` entry 3),
  MorphOS at run time, the Grim Reaper's own window (the same report was read from the serial log), whether the os4 "@" offset is
  always 4 below, `esharp addr --toolchain` with a local ELF toolchain.

## Local toolchains, part 1 (issue #122)

Docker stays the default way to build. A second way, a toolchain on the developer's machine, is now configurable:
`--toolchain <dir>` (the install prefix holding `bin/<compiler>`), `ESHARP_TOOLCHAIN_<TARGET>` or `ESHARP_TOOLCHAIN`, else PATH;
AROS sysroot from the folder or `--sysroot` / `ESHARP_SYSROOT_AROS[_I386]`; the compiler's `-dumpversion` must match the pinned
image's (`--any-cc-version` overrides); clear errors for a missing folder, a missing compiler and another version
(`src/ESharp.Cli/Toolchain.cs`). A local compiler now runs in the output folder with the same relative command line as in
Docker. `esharp addr` takes `--toolchain` too, and an os4 run builds its estype helper with the same local compiler.
`esharp doctor` reports, per target, Docker (image present) and local (compiler, version, source), then FS-UAE, Xvfb, xwd,
the Kickstart setting, the OS4 VM, the hosted AROS images and the MUI cache; offline, exit code 0 (`src/ESharp.Cli/Doctor.cs`).
`esharp new` adds the VS Code tasks "E#: build (m68k, local toolchain)" and "E#: run in FS-UAE (local toolchain)", which pass
`--toolchain ${config:esharp.toolchain}`, and `.vscode/settings.json` with `"esharp.toolchain": ""`, so the variable always
resolves (VS Code does not resolve a `${config:...}` for a setting defined nowhere); empty counts as not given, and then the
variables or PATH apply. A local build runs the compiler in the output folder, as Docker does, so relative `--cflags` paths
are taken from there (GUIDE). Research
note with the options per platform, versions and licences: [design/TOOLCHAINS.md](design/TOOLCHAINS.md).

- Verified (Linux x86-64, 2026-11-21): the m68k toolchain copied out of the pinned image (`docker create` + `docker cp`
  of `/opt/m68k-amigaos` into a scratch folder) builds `samples/hello` (4,840 bytes) and `samples/cards` (68,508 bytes) with
  `--toolchain`, byte-identical to `--docker` builds of the same source, and the same `.info` and `.c`
  (`tools/local-toolchain/compare.sh`). The `.o` written for `esharp addr` differs (its debug info holds the build folder:
  `/work` in the container). The locally built cards ran in FS-UAE on Kickstart 3.1 (A1200, headless): 14 ok lines, the
  scripted click on Higher ("guess higher: right"), the screenshot shows the table with four cards, the deck, the 9 of clubs and
  the two buttons. `esharp doctor` on the dev host listed all six targets as building by Docker, m68k also by the local
  toolchain (6.5.0b, from `ESHARP_TOOLCHAIN_M68K`), sdl's local gcc without pkg-config `sdl3`, FS-UAE 3.2.35, the OS4 VM and
  both hosted AROS images.
- CI: the Linux `test` job runs `tools/local-toolchain/compare.sh` for hello and cards and prints `esharp doctor` (a step in
  the existing job, not a new check).
- Unit tests (`ToolchainTests`, `ProjectTemplateTests`): lookup order, the empty option, ESHARP_TOOLCHAIN for Amiga targets
  only, PATH, every error message, the AROS sysroot rules, the version check, the command line a local build passes (a fake
  gcc script; Unix only), `--docker` with `--toolchain`, the doctor report with fakes (only `docker version` and
  `docker image inspect` are run) and its exit code, and the new VS Code tasks.
- Found (verified): copies of the os4, morphos, aros and aros-i386 toolchains out of their images do not work in another
  folder (os4 and morphos: `stdint.h` not found; AROS: `collect-aros` runs `/opt/.../bin/x86_64-aros-ld`). They only work at the
  image's own path, which needs a root install; not tried, so local builds of those targets are **not verified**.
- Not verified: local toolchains on macOS and Windows (part 2 of #122, by hand), a self-built AmigaPorts m68k-amigaos-gcc,
  the VS Code tasks in VS Code itself (the unit test checks the files `esharp new` writes, including the empty
  `esharp.toolchain` in `.vscode/settings.json`; nobody has run the tasks in VS Code), `esharp addr --toolchain` against a real crash, an os4 run with a local compiler.

### Local toolchains, part 2: macOS and Windows (issue #122)

- Done: setup instructions for a local m68k toolchain on macOS (Intel and Apple Silicon, AmigaPorts m68k-amigaos-gcc with
  Homebrew's tools), Windows (MSYS2) and Windows with WSL2 (the Linux route), with the legacy gcc 6.5.0b branch switch the pinned
  version needs, how to check with `esharp doctor` and by comparing a build with the Docker build, and a paste-back checklist
  (GUIDE, "Local m68k toolchain on macOS and Windows"). **Every step in it is not verified**: nobody has run it on a Mac or a
  Windows machine; it is written from the AmigaPorts build pages. Whether the self-built toolchain gives bytes identical to the
  Docker image's is also not known (same gcc branch, but libnix, NDK and binutils come from the checkout).
- Code: `Toolchain` and `Doctor` take the kind of machine as a parameter (`Toolchain.HostOs`), so the Windows rules (`.exe`
  added once, `;` as the PATH separator with quoted entries, folders with spaces, a `--cc` without `.exe`) and the macOS and
  Windows advice in the error messages and in the doctor report are unit tested on the Linux host (`ToolchainTests`). Not run on
  real Windows or macOS machines here; the Windows CI job runs the same tests on Windows.
- Generated code is unchanged (no emitter or runtime change).

## `esharp test` on hosted AROS, and the target program's return code (issue #118)

- **`esharp test --target aros` and `--target aros-i386`** build for that target (`--docker` is the toolchain image as for build:
  `esharp-amiga-toolchain`, or `esharp-aros-i386` by default for aros-i386) and run the program on hosted AROS in Docker: the
  `esharp-aros-hosted` image for aros, `esharp-aros-hosted-i386` for aros-i386 (`docker/aros-hosted`; `--aros-image <image>` names
  another; the image's `AROS_HOSTED_ARCH` must match the target or the run stops with a message). The runner is
  `src/ESharp.Cli/ArosHosted.cs`, self-contained so that the installed tool needs no checkout: it writes the program, the
  `S:Startup-Sequence` lines and a small bash script into `obj/<target>/run`, mounts that as `/esrun` and runs the script in the
  image. The script copies the image's pristine AROS tree (never patched in place), puts the lines after AROS's own `FailAt 21`,
  boots `AROSBootstrap` under Xvfb, waits up to `--timeout` seconds for the done marker and copies the output, the return code and
  the debug log back. The ok/FAIL lines are compared with the host run as for the other targets; a `Trap` line in AROS's debug
  output counts as a failure. `tools/aros-hosted/aros-hosted.sh` stays for screenshots, input and Wanderer runs.
- **Return code:** `esharp test` prints the target program's return code and fails when it is non-zero while the host returned 0
  (a different code when the host already failed is only noted). m68k (FS-UAE): the headless `S:Startup-sequence` raises `FailAt`
  first, so a return of 10 or more no longer ends the script before the done marker, and writes `RC $RC` to a file after the
  program. os4: the autorun script runs `Execute ESTEST:esrun | ESTEST:estype`; `esrun` runs the program and then writes
  `ESHARP-RC <nonce> $RC` straight to the debug port with `estype -t` (the pipe hid the program's code before). AROS: an
  `Echo "RC $RC"` line after the program. sdl: the exit code as before. A runner that cannot read it says "return code unknown".
  `esharp run --headless` (m68k, os4) prints `the program returned N` when it is non-zero. New `samples/retcode`: one ok line, and
  with `--args TARGETRC=n` the target build's Main returns n while the host returns 0, so the test fails on the return code alone.
- **morphos:** `esharp test --target morphos` stops with "no runner for morphos" (build it with `esharp build --target morphos`).
- **Verified:** `dotnet test`: 657 passed, 2 skipped (OS4 VM and an SDK path, opt-in), 0 failed. New unit tests (`ArosHostedTests`, `Os4VmTests`): the AROS startup lines, the run
  script, RC and trap parsing, the image per target, the FS-UAE startup lines, the os4 `autorun`/`esrun` scripts and the RC marker
  in the serial parser (another run's marker ignored), the morphos message, and the verdict (return code against the host, traps,
  FAIL lines, missing checks).
  - Hosted AROS x86-64 (`esharp-aros-hosted`, nightly 20261114): `esharp test --target aros --docker esharp-amiga-toolchain`:
    language 39 ok, linq 37 ok, closures 23 ok, mui 32 ok (Zune), each with return code 0, 0 traps, host and AROS agree.
  - Hosted AROS i386 (`esharp-aros-hosted-i386`, nightly 20261116): `--target aros-i386 --docker` (esharp-aros-i386): language 39 ok,
    mui 32 ok, return code 0, 0 traps, they agree.
  - A1200 / Kickstart 3.1 (40.069) in FS-UAE: `esharp test --target m68k --model A1200 --kickstart <rom>`: language 39 ok, closures
    23 ok, return code 0, they agree. With FS-UAE's built-in AROS ROM: `samples/retcode --args TARGETRC=25` shows return code 25
    (above the old FailAt limit), and `esharp run samples/hello --headless` still prints `Hello from E#!`.
  - AmigaOS 4.1 in the QEMU VM: `esharp test samples/language --target os4`: 39 ok, return code 0, they agree (output order and the
    first line unchanged by the `Execute` wrapper).
  - Deliberate non-zero return (`samples/retcode --args TARGETRC=n`), each "1 ok, 0 FAIL", "host and target agree on every check" and
    TEST FAILED with "... returned n, the host 0": m68k Kickstart 3.1 (n = 5), os4 (5), hosted AROS x86-64 (5), hosted AROS i386 (7).
    Without the argument: return code 0 and TEST PASSED on m68k Kickstart 3.1 and hosted AROS x86-64.
  - A crash on hosted AROS x86-64 (a throwaway program that writes to an unmapped address after one ok line, not committed):
    AROS logs `[KRN] Trap signal 11`, the program never reaches the done marker, and `esharp test --timeout 40` prints the trap
    line, says "did not finish within 40s (1 trap line(s))" and fails. `esharp test --target morphos` prints the no-runner message
    and exits 1.
- **Not verified:** a crash on os4 still ends at the timeout (the Grim Reaper waits), so its return code is never seen; m68k crashes
  (a guru) likewise end at the timeout. The return code of a Workbench start. Windows and macOS hosts for the AROS runner (it
  needs Docker with Linux containers and passes the caller's uid/gid). `esharp run --target aros` (not added: the script does it).

## NuGet packages: AmigaESharp.Tool and AmigaESharp.Sdk

E# is packed as two nuget.org packages (the ID `esharp` is taken, so the prefix is `AmigaESharp`; `amigaesharp.tool` and `amigaesharp.sdk` were free when checked on 2026-11-13). **Published:** 0.1.1 is on nuget.org (2026-11-14, Release run 43534423320 started by hand: test, pack, smoke test, trusted-publishing push, tag `v0.1.1` and GitHub release all passed). Every later push to main that changes more than Markdown or workflows releases `0.1.<run number>`.

- **AmigaESharp.Tool** (`src/ESharp.Cli`, `PackAsTool`, command `esharp`): the compiler with the Runtime/Platform sources and the C runtime headers embedded (as before), the asset pipeline, the project template, the FS-UAE / SDL / os4 harnesses, and two new folders next to `esharp.dll`: `host/` (ESharp.Runtime, ESharp.Platform, ESharp.Target.Host built with `HOST`, copied from the build of `ESharp.Target.Host`) and `os4vm/` (`os4vm.py`, `estype.c`, README). `esharp test` builds the host run against `host/` (by DLL reference) unless `ESHARP_ROOT` names a checkout; a checkout found by walking up is only the last fallback. New commands: `esharp --version` (also `esharp version`) and `esharp os4vm check|start|install-hook|remove-hook` (runs the shipped `os4vm.py` with `python3 -I`). A docker exit code 125 (usually an image that is not there) now says that `esharp-amiga-toolchain`/`esharp-sdl` are built from the repository and names the pinned m68k image.
- **AmigaESharp.Sdk** (`src/ESharp.Sdk`, packaging only): `lib/net10.0` holds ESharp.Runtime, ESharp.Platform and ESharp.Target.Host; `analyzers/dotnet/cs` holds ESharp.Analyzers. No package dependencies.
- **`esharp new`:** an installed tool writes `<PackageReference Include="AmigaESharp.Sdk" Version="<tool version>" />` and tasks that call `esharp` (on PATH after `dotnet tool install -g`); `--package [version]` forces that. A CLI that runs from a checkout (or `--source [dir]`, or `ESHARP_ROOT`) writes the old ProjectReference csproj (contributors). The template program now also prints one check (`ok sum of 1 to 10`) so `esharp test` works on a new project.
- **Package icon:** both packages carry `src/icon.png` (`PackageIcon`), a procedural red and white checkered ball with a drop shadow, redrawn by `tools/PackageIcon` (original artwork, no existing image used).
- **Versioning:** `Directory.Build.props` holds one version for both packages (local builds are `0.1.0-dev`) and the package metadata (MIT expression, Gyrafe Software, repository URL, `src/PackageReadme.md` as the package README with the Amiga E credit). The release passes `-p:Version=$VERSION_PREFIX.<run number>$RELEASE_SUFFIX` (`VERSION_PREFIX` is `0.1` in `release.yml`); no versioning tool was added.
- **CI:** `.github/workflows/ci.yml` has a `packages` job: pack with version `0.0.0-ci.<run>`, then `tools/package-smoke.sh` (install the tool into a tool path from the folder feed, `esharp new`, `dotnet build` and run, the packaged analyzer gives ES0001 for a `try`, `esharp test`, `esharp build --emit-only`, an m68k build in the pinned image). `.github/workflows/release.yml` runs on every push to main (except `**.md` and `.github/workflows/**` only) and on demand: test, pack, the same smoke test, upload the packages as an artifact, then a separate `publish` job (the only one with `id-token: write`) logs in with `NuGet/login` (trusted publishing, a short-lived key) and runs `dotnet nuget push --skip-duplicate`; after that a `github-release` job tags the commit `vX.Y.Z` and creates a GitHub release with the packages.

Verified (2026-11-13, this host, packages `0.1.0-local.1` in a folder feed under the scratch directory, a separate NuGet cache, no ESHARP_ROOT, everything outside the repository):
- `dotnet test`: 415 tests, 413 passed, 2 skipped (as before), including new tests for the package csproj, the tasks calling `esharp`, the version, the `host/` and `os4vm/` files next to the CLI, the DLL-reference host project, `esharp new --package/--source` through the CLI, and the template program compiled to C and run with host gcc.
- `dotnet tool install AmigaESharp.Tool --tool-path ...`; `esharp --version` prints `0.1.0-local.1`; `esharp new demo` writes the PackageReference; `dotnet build` and `dotnet run` print `Hello from E#!` and `ok sum of 1 to 10`; a `try` gives `error ES0001` in `dotnet build` (analyzer from the package); `esharp test` passes on the host; `esharp build --emit-only` and `esharp build --target m68k --docker <pinned m68k image>` work.
- `esharp test --target m68k --docker <pinned m68k image> --model A1200 --kickstart <Kickstart 3.1 40.069>` of the new project: host 1 ok, Amiga 1 ok, no differences, TEST PASSED.
- `samples/screen` copied outside the repository: `esharp assets` regenerates an identical `Assets.g.cs`; `esharp run screen --headless --model A1200 --kickstart <3.1> --screenshot` prints 23 ok, no FAIL, and the screenshot shows the rectangles, the card and the font.
- `tools/package-smoke.sh` passes locally with the pinned m68k image; `esharp os4vm --help` runs the shipped script; `esharp test samples/language` from the checkout (now through `host/`) gives 39 ok.

Not verified:
- Checked after the 0.1.1 release (Linux x86-64, 2026-11-14): `dotnet tool install AmigaESharp.Tool --version 0.1.1` from nuget.org into a tool path, `esharp new demo` (PackageReference AmigaESharp.Sdk 0.1.1), `dotnet run` (Hello from E#!) and `esharp test` (1 ok). The `packages` CI job runs on every PR. Not verified from nuget.org: an m68k build or emulator run with the installed tool, Windows and macOS installs, and how the nuget.org README page renders.
- `esharp os4vm install-hook`/`start` from the installed tool (only `--help`); `--target os4`, `sdl` and `aros` runs from the installed tool; Windows and macOS installs; VS Code with the package csproj.
- Still needs a checkout: the toolchain images `esharp-amiga-toolchain` (all four Amiga targets) and `esharp-sdl` (`docker build` from `docker/` and `docker/sdl`; the m68k-only pinned image works without one), `tools/aros-hosted/aros-hosted.sh` (expects `samples/<name>/obj/aros`), `tools/hwpack` (builds the repository's samples), BindGen, CardArt and AssetSamples.
- (Historical, 0.1.1:) library packages as in issue #31 were not started then; they are now, see "E# library packages" parts 1 to 4. The Amiga build still uses the Runtime and Platform sources embedded in the tool, so the Sdk package version must match the tool's (the template writes the tool's version).

## Double buffer: `Video.EnableDoubleBuffer` and `Video.Flip` (samples/dbuffer, issue #66 part 1)

A game can redraw the whole screen without flicker: after `Video.EnableDoubleBuffer()` every drawing call (`FillRect`, `Blit`,
`BlitRegion`, `BlitMasked`, `BlitMaskedScaled`, `Font`, `Fonts.Draw`, and `GetPixel` for reading) goes to a back buffer that is not on
display, and `Video.Flip()` shows it in one go and waits for the display to take it (one frame, counted in `Frame.Count`). The API is
the same on every target: `EnableDoubleBuffer()` (true if on), `EnableBackBuffer()` (ask for the copy mode below), `Flip()` (without
double buffering it is just `WaitVBlank`), `DisableDoubleBuffer()` (the frame on display stays and drawing goes to it again; `Close` does
it too), `IsDoubleBuffered()` and `Buffering()`, a new enum `VideoBuffering { Single, Swap, Copy }`. Existing programs that never turn
it on are unchanged. The back buffer starts as a copy of the screen. After a `Flip` it holds an older frame: the one before the frame
just shown with `Swap`, the frame just shown with `Copy`. So redraw the whole screen each frame (or all that changed in the last two).

Limits: with `Swap`, Intuition still draws on the screen's own bitmap, which is not on display while the second one is shown, so anything
Intuition draws (the backdrop window, an ASL requester) can be invisible and the next `Flip` overwrites it. `Asl.PickFile` therefore turns
double buffering off first (the frame on display stays); enable it again after the requester. `DisableDoubleBuffer` retries the switch
back to the screen's own bitmap for about ten seconds (500 frames); if the system still refuses it leaks the two buffers and their ports
instead of freeing the bitmap that is on display (tested in the shim with a `ChangeScreenBuffer` that never succeeds).

- **Classic (m68k, graphics/intuition v39):** `Swap` uses two screen bitmaps: `AllocScreenBuffer` with `SB_SCREEN_BITMAP` (the
  screen's own) and `SB_COPY_BITMAP` (a second one, in chip RAM: width x height x depth / 8 bytes, 30 KB for 320x256x3, 50 KB for
  320x256x5, 80 KB for 320x256x8), `ChangeScreenBuffer` at `Flip`, and the DBufInfo messages on two message ports: `Flip` waits for the
  "safe to write" message before drawing goes to the old front bitmap, and for the "on display" message of the previous change before
  the next `ChangeScreenBuffer`. Drawing goes through our own rast port (`InitRastPort`, no layer) on the back bitmap, so `Video` now
  clips rectangles, blits and the template text to the screen itself (the window's layer did that; with one buffer the result is the
  same) and `Fonts.Draw` draws only lines that fit and the characters that fit in width when double buffered. The first wait polls (one
  `Delay(1)` per try, about a second at most) so a system that never sends the messages cannot hang it; after the first message it
  sleeps in `WaitPort`; without messages each `Flip` waits a frame instead. `ChangeScreenBuffer` returning 0 (Intuition busy) is retried
  once a frame for 50 frames. `Copy` (the fallback when screen buffers cannot be had, and what `EnableBackBuffer` asks for) is an
  offscreen bitmap (`AllocBitMap`, a friend of the screen bitmap, so it is in the card's format on RTG) that `Flip` copies to the window
  with one `BltBitMapRastPort` after the vertical blank. Turning `Swap` off while the second bitmap is shown copies it into the screen's
  own bitmap (`BltBitMap`) and shows that again before the buffers are freed. New bindings: intuition `AllocScreenBuffer`,
  `FreeScreenBuffer`, `ChangeScreenBuffer`; graphics `InitRastPort`, `AllocBitMap`, `FreeBitMap`, `BltBitMap`; new measured layout
  items (RastPort size and BitMap, ScreenBuffer, DBufInfo reply ports, `SB_*`, `BMF_*`) for m68k and AROS x86-64 (`tools/BindGen/layouts.sh`).
- **AmigaOS 4 and AROS:** the same calls (the window's place on a larger centred OS4 mode is added to the coordinates in `Swap`, where
  drawing goes to the full screen bitmap). On the OS4 VM the DBufInfo messages come back at once (the QEMU sm501 has no vertical blank),
  so the frame count after a swap goes through the same timer.device padding as `Frame.WaitVBlank` (new internal `Frame.CountFrame`:
  a frame less than half a frame after the previous one is padded to a whole frame); on a classic display that never happens.
- **RTG (cybergraphics):** no own code path: `Swap` where the RTG system gives screen buffers, else the `Copy` fallback with a friend
  bitmap. Neither was run on an RTG system (FS-UAE has no card here; the OS4 VM screen is RTG, see below).
- **SDL:** a second framebuffer in the C runtime (`es_sdl_dbuf_enable`, `es_sdl_flip`, `es_sdl_dbuf_disable`); the window and the
  screenshot show the front one, drawing goes to the back one, and `Flip` swaps them (or copies with `EnableBackBuffer`) and then waits a
  frame, which presents once. `Dos.Delay` and `Frame.WaitVBlank` present the front buffer too.
- **Host fake:** `Video.HostPixels` is where drawing goes (the back buffer when double buffered), new `Video.HostShown` is what is on
  display, `Video.HostFlips` counts flips, and `Video.HostScreenBuffers = false` makes `EnableDoubleBuffer` fall back to `Copy`.

`samples/dbuffer` (30 checks): single-buffered `Flip`, swap or copy, the back buffer starts as a copy, drawing goes to the back buffer,
the older frame after `Flip`, clipping of rectangles and blits over the edges, text, 50 whole-screen frames with one `Flip` each (and
their time printed), turning it off keeps the last frame, then the same for `EnableBackBuffer`, then a picture for the screenshot ("SHOT").

Verified:
- `dotnet test`: 422 passed, 2 skipped, 424 in all (9 new: `DoubleBufferTests`: the Amiga Video code built with the host gcc against a shim of
  screen buffers, bitmaps and message ports that checks the order of buffer changes, which bitmap is on display when buffers are freed,
  the reply ports at the measured DBufInfo offsets and that no `WaitPort` would hang, with and without messages; the sample compiles for
  m68k, os4, aros and sdl with the expected calls; in `HostTargetTests`: the host fake's front and back buffers in both modes and the
  sample on the host with and without screen buffers).
- `esharp test samples/dbuffer --target m68k`, A1200 / Kickstart 3.1 (40.069) in FS-UAE: 30 ok, no FAIL, host and Amiga agree; `Swap`
  (two screen bitmaps). 50 whole-screen frames (a full-screen fill, 9 bars, scaled text) took 2010-2012 ms with `Swap` (the drawing takes a
  bit more than a frame) and 3010-3015 ms with `Copy` (plus the vertical blank wait and the copy). Screenshot (`esharp run --headless
  --screenshot`) looked at: the last frame, complete.
- `esharp test samples/dbuffer --target sdl --docker esharp-sdl`: 30 ok, host and SDL agree (999 ms per 50 frames in both modes);
  screenshot looked at.
- `esharp test samples/dbuffer --target os4` in the AmigaOS 4.1 VM: 30 ok, host and OS4 agree, `Swap`; 1003 ms per 50 frames (850 ms with
  `Copy`, paced by `Frame.WaitVBlank` as before); the screenshot shows the frame centred on the 640x480 mode.
- `--target aros` and `--target morphos` builds: aros builds (its gcc warnings are the existing timer ones, none from this code);
  morphos fails as before on existing code (timer, tag lists, the blit BitMap), none of its errors is in the new code.

Not verified: real hardware, hosted AROS runs (not available on the host now), an RTG card (Picasso96/CyberGraphX: whether they give
screen buffers or the `Copy` fallback is used), MorphOS runs, `ChangeScreenBuffer` failing (Intuition busy) and a system that never
sends the DBufInfo messages (both only against the shim), an NTSC display, the flicker itself by eye (screenshots are single frames),
and the sample is in the hardware test pack (`tools/hwpack`, run on the emulator only).

## Gaps found while porting a game (classes, static initializers, text speed, screen modes, arguments)

A port of a bigger game hit these limits; each is now an engine feature with original tests (`tests/ESharp.Compiler.Tests/ClassFeatureTests.cs`,
compiled with the host gcc and run) and the new `samples/objects` (21 checks), `samples/textspeed` and more checks in `samples/screen`.

- **Arrays as fields of a class:** `public Seat[] Seats = new Seat[4]; public int[] Scores = new int[13]; public byte[] Order = { 3, 1, 2 };` are
  C arrays inside the object (a constant length, as for locals and statics); `Length`, indexing, `foreach` and passing as a span work. Arrays in
  struct fields are still not supported (use `fixed` buffers there).
- **Instance field and auto-property initializers in classes** (were ES0099): each class with initializers gets a `NAME_finit` function that runs in
  C# order: the class's own initializers, then the base constructor (or the base's initializers when it has no constructor), then the body; a
  `this(...)` constructor leaves them to the other one. A class without a constructor runs them in `new`. Also fixed on the way: `: base()` naming
  a base class without an explicit constructor skipped the base's initializers (and its base's constructor).
- **`Vec<T>` holds class references** (the `unmanaged` constraint is gone): `Vec<Player>` is an array of pointers in C. New `IndexOf` and `Remove`
  (the same object for a class, the same bytes for a value). The list does not own the objects: free them before `Destroy`. On the dotnet host a list
  of references keeps them in a managed array (the GC must see them); values still use the fake `Mem`.
- **Struct members on temporaries** (were ES0099): `Make().Prop`, `Make().Method()`, `list[i].Prop`, `readOnlySpan[i].Prop` work on a copy, held in a
  C compound literal (as C# copies too); `span[i].Method()` works on the element itself (a `Span` indexer is a reference, so a mutating method
  changes the element, as in C#). `list.AsSpan().Slice(a, b)` and a call through an interface on a call result (`Pick().Area()`) evaluate the
  receiver once in a statement expression.
- **Nested classes and interfaces** inside classes (were ES0099): `Outer.Inner` is the C type `Es_..._Outer_Inner`.
- **`ref`, `out` and `in` parameters in interface methods** (and in virtual methods through the class table): the slot takes pointers, as an ordinary
  function does.
- **Interface methods with spans of structs** produced C that did not compile (the function-table struct came before the `ES_ROSpan_...` typedef).
  The tables of interfaces and virtual methods are now emitted after the span, tuple and delegate typedefs.
- **Static field initializers that run code** (`static Rng r = Rng.FromSeed(7);`, `new Game(...)`, a lambda, an array whose elements call methods,
  a static auto-property) were pasted into a C file-scope initializer and gcc failed. Initializers that are not C constants now run at start-up,
  before the static constructors, in declaration order except that a field another initializer reads is set first. Constant initializers stay C
  initializers.
- **`Span<T>.Empty`, `ReadOnlySpan<T>.Empty` and `IsEmpty`** (were calls of functions that do not exist).
- **C keywords and predefined macros as names:** a parameter, local, field or property called `auto`, `register`, `signed`, `unsigned`, `inline`,
  `@long`, `amiga`, `mc68000`, `TRUE`, ... is renamed in the C (`es_auto`) after the C# checks; types, methods, statics and enum members already
  have prefixed C names and keep theirs (so an enum member still prints as written).
- **`string.Substring(start[, count])`:** copies into the same ring of 8 static 128-byte buffers as interpolation (valid until 8 more strings are
  made, cut at 127 bytes). Out-of-range arguments are clamped on the Amiga, where .NET throws: do not rely on them (the host run throws). And
  generally: **a call or property of a .NET type that E# has no code for is now ES0099** (it used to pass and fail at link time).
- **`string.IndexOf`, `LastIndexOf`, `Contains`, `StartsWith`, `EndsWith` (issue #72):** with a `char` or `string` value, ordinal and byte by byte,
  on every target (small C helpers `es_str_*`, no buffer). `IndexOf` also takes a `startIndex`; every method takes a trailing constant
  `StringComparison.Ordinal`, also together with the `startIndex` (`IndexOf(value, startIndex, StringComparison.Ordinal)`).
  **Host difference:** the .NET host's string overloads without a `StringComparison` are culture-sensitive (a leading soft hyphen is ignored by
  `"\u00ADabc".StartsWith("abc")`, true on .NET, false from the C helper), so `esharp test` can differ from the Amiga: pass
  `StringComparison.Ordinal` explicitly (no analyzer suggestion yet). Not found is -1; the empty string is found at `startIndex` (`LastIndexOf("")` is the length); null text counts as
  "" and a null value finds nothing. Like `Substring`, nothing throws on the Amiga: a `startIndex` past the end gives -1 and a negative one is
  0, where .NET throws (do not rely on it; the host run throws). Culture and ignore-case comparisons, `IndexOf` with a count and
  `LastIndexOf` with a start are still ES0099. Test (`ClassFeatureTests.String_search_methods_are_ordinal_and_never_throw`): generated C built
  and run with the host gcc, 14 checks (empty strings, not found, at the start and end, start index past the end, startIndex with Ordinal).
- **`is`, `as` and type patterns from an interface value to a class** (were ES0099): the interface value's function table names the class it came
  from; when that is a base class of the target, the object's own type id decides. `switch` patterns, property patterns and bindings work.
  Interface-to-interface tests and struct targets are still ES0099.
- **Text speed:** `Font.Draw` drew one `RectFill` per run of glyph pixels, about a second for a screen of text on the A1200. A line is now one
  graphics.library `BltTemplate` from a one-plane strip in chip RAM that the CPU fills (new bindings `BltTemplate`, `SetDrMd`, `WaitBlit`; `Video.Template` calls `WaitBlit` after each `BltTemplate` so the CPU does not refill the strip while the blitter still reads it; the emulator cannot show that race, so this is not verified on hardware); `DrawChar` and
  `DrawInt` use it too, scales above 4 and text left of or above the screen fall back to rectangles; the host and SDL draw the same pixels as before.
  Measured with `samples/textspeed` on the emulated A1200 (Kickstart 3.1, chip RAM only): 30 lines of 30 characters take 171-173 ms with
  `Font.Draw`, 2737-2896 ms drawn the old way. The pixels are checked: `samples/screen` compares every printable character at scale 1 and five at
  scale 2 with the glyph table pixel for pixel (new `Font.Pixel`), passing on host, A1200 / Kickstart 3.1, SDL and hosted AROS. The
  offscreen bitmap / double buffer for whole-screen redraws is now done: see "Double buffer" above.
- **Screen modes:** `Video.Open` picks the classic mode from the size (m68k only): wider than 400 pixels is hires, wider than 800 super-hires,
  taller than 300 lines interlaced, so `Video.Open(640, 256, 4)` is a hires PAL screen (it used to be a lores screen twice as wide as the display).
  New `Video.IsHires()` (the view port's mode ID on the chipset). Without AGA a depth above 5 now opens an 8-bit RTG screen when there is a card
  (hosted AROS: `Open(320, 256, 6)` works), instead of returning false; `samples/aga`'s fallback check now says so. Checked on A1200 / Kickstart 3.1
  (`samples/screen`: 640 x 256 opens, is hires, pixels and text at the right edge) and on hosted AROS (`aga`: an 8-bit screen opens without AGA).
  Not checked: `samples/asl` opens a 640 x 256 screen and is now hires there, so the click positions found for its requester may have moved.
- **Program arguments:** `Args.Count`, `Args.Get(i)`, `Args.Has("AUTO")` (ASCII case-insensitive), `Args.Value("SEED")` (`SEED 42` or `SEED=42`),
  `Args.Int("SEED", fallback)`; `main` keeps `argc`/`argv` only when a program uses them. A Workbench start reads the program icon's tool types as the arguments (issue #84, see "Workbench icons"; "(NAME)" disabled ones skipped). `esharp run --args "SEED=42 auto"` passes a line to the program in FS-UAE (after the output redirection), on SDL and (issue #72) in the os4
  VM (the line follows the program name in the harness script, so AmigaDOS splits it like a Shell; newlines, `<`, `>`, `;`, `|` and `$` are refused).
  Host (dotnet): `Args` is now the real command line (issue #72, same words as `Main(string[] args)`); `Args.HostSet(...)` overrides it for tests
  (tests call it for repeatability) and `Args.HostReset()` goes back to the command line. Seen on A1200 / Kickstart 3.1 and SDL with `samples/objects`
  (`2 arguments, first SEED=42, SEED 42, AUTO on`). 
- **`Main(string[] args)` (issue #66, second part):** the `[EntryPoint]` method may be `void Main()`, `int Main()`, `void Main(string[] args)` or
  `int Main(string[] args)` (anything else is ES0022). `args` is built at the top of the entry function as a variable-length C array from the same
  argv words `Args` reads (so `args.Length`, indexing, `foreach` and the Span conversion work; no arguments gives a zero-length array), and
  ES0011 (array parameters) lets this one parameter through. An `int` result is the return value of C `main`, so it is the AmigaDOS RC on Amiga
  targets (the C startup code of the toolchain turns it into the process result; not read back, see below) and the process exit code on SDL (seen: code 5). Quoting: the Amiga startup splits at spaces and keeps
  "quoted text" together (quotes removed); `esharp run --args` on SDL now splits the same way (before it split at every space, so quoted
  words were broken up; `SdlRun.SplitCommandLine`, unit-tested). Host (dotnet): the program is an ordinary C# `Main(string[] args)` and gets the
  real command line from the runtime, and `Args` reads the same line (it stayed empty before issue #72). New `samples/mainargs`
  (prints the words and returns `RC=n` as the return code). Unit tests (`MainArgsTests`): generated C built with the host gcc and run with no
  arguments, `one "two words" ""` and `RC` (exit code 7), void and int, plain `Main()` unchanged, `Args` and `args` agreeing, the ES0022
  signatures. Run on A1200 / Kickstart 3.1 in FS-UAE with `--args 'ONE "two words" RC=5'`: 3 arguments, `two words` kept whole, `rc 5`;
  with no `--args`: `no arguments`. SDL (esharp-sdl, headless): the same output, `esharp: the program exited with code 5`. Not verified:
  the numeric RC seen by the Amiga Shell (FS-UAE `run` shows output only), os4/MorphOS/AROS runs, a zero-length VLA on the PowerPC gcc.
- **Tools and the host:** `esharp run --input "rel DX,DY"` spreads the shorter axis over the steps and the steps add up exactly (it sent
  `dx / steps` per step, so `rel 76,-320` did not move sideways at all); unit-tested, not re-run in the emulator. The analyzer no longer reports
  `Heap.Free` (or other generic methods of E#'s own library) as ES0008 in a host project made by `esharp new`, where the library is an assembly.
  The host `Mem` fake is thread-safe (one lock), so xunit tests that use `Vec` in parallel no longer corrupt its block table.
- **Verified:** 406 unit tests pass (2 skipped: OS4 VM and an SDK path). `esharp test` on A1200 / Kickstart 3.1 (40.069) in FS-UAE: `objects` 21 ok
  and `screen` 23 ok, host and Amiga agree; the regression of 29 other samples gives 461 `ok` and no `FAIL` on the Amiga; the samples where host and
  Amiga differ are the known ones (scripted input checks in `cards` and `rummy`, `rtg`'s host card, and `asl`, `iff`, `controls`, `fonts` without
  their libraries in the run directory). SDL (`esharp test --target sdl --docker esharp-sdl`): `objects` 21, `screen` 23, `language` 39, `inherit`,
  `generics` 24, `lambdas` 16, `linq` 37, `cards` 20 ok, host and SDL agree. Hosted AROS x86-64 (nightly 20261106): `objects` 21, `screen` 23,
  `language` 39, `inherit` 24, `lambdas` 16, `linq` 37, `generics` 24 ok, `aga` fallback 3 ok, `cards` 16 ok with a click, no `FAIL`; `textspeed` and
  `cards` screenshots looked right. Built for os4 (`screen`, `objects`), not run in the VM. `--target morphos` fails to compile `screen` with pointer-type errors in the timer code (`es_TimerBase`, `IORequest`), which this change does not touch (not investigated, as before). Not verified: OS4 and MorphOS runs, real hardware, the `--input rel` change
  in an emulator run.

## Binding generator: `bindgen gen` and `--check` (issue #17)

`tools/BindGen gen <fd dir> <lib...> [--include <dir>]` now writes C# bindings in the style of `src/ESharp.Platform`: one `public static unsafe class <Lib>Library` per library (a name the hand-written classes do not use), `[AmigaLib(lib, vector), Since(n)] public static extern ...` for every public vector in vector order, private (`##private`) and reserved slots skipped while still counting their vectors, `Since` from the fd file's version markers, `[LibraryBase]` with the fd file's base name and a `SetBase` for every library except exec, dos, graphics and intuition (which the startup code opens), `--docs` for one-line XML docs (vector, version, argument registers), `--namespace`, `--class`, `--out <file or dir>`. Parameters keep the prototype order, because the emitter calls through the target's proto header, which puts each argument in its register. Types come from `clib/<lib>_protos.h` (the NDK form or the AROS macro form): struct pointers are `void*` (`void**` for a pointer to one), `STRPTR` is `byte*`, `CONST_STRPTR` and other read-only text `string`, `BPTR`/`IPTR` `nuint`, `BOOL` `int`, tag lists `void*`, `ULONG *` and similar stay typed; an unknown typedef or a function without a prototype is written as `nuint /* ... */` under a "check the marked type" line. Varargs stubs (`...Tags`) are not vectors and are left out.

`gen ... --check src/ESharp.Platform` (and `check`, which now does the same) compares every hand-written `[AmigaLib]` declaration with the generated one: name, vector, argument count, `Since` and each type. A difference that changes the call is a problem (exit 1): pointer against integer, a result truncated or invented (`int` for a `VOID` function), a `string` where the library writes, `int` for a `BPTR`, a `Since` that is wrong across the v40 line. A widening, a different signedness or `void*` for a typed pointer is a note.

`bindgen layout <aros> <m68k> [out]` writes Layout.g.cs from the two measured lists (`layouts.sh` now calls it instead of sed, and it refuses lists that measured different items).

Bindings fixed from the check: `Graphics.RectFill`, `Graphics.BltBitMapRastPort` and `Exec.AbortIO` returned `int` but the prototypes say `VOID` (a C# caller using the result would have produced C that does not compile; nothing used it), `Exec.AvailMem` is now `nuint` because AROS x86-64 returns an `IPTR` (`Mem.AvailChip`/`AvailFast` saturate at 4 GB - 1 instead of wrapping), and `DiskFontLib.OpenDiskFont` lost its `Since(34)` (the fd file gives no version: it is in the first diskfont). The generated C of 30 samples (m68k, aros, os4, emit-only) is byte-identical to origin/main except the four that use `Mem.AvailChip` (collections, generics, hwinfo, memory), where only the saturation was added; cards, rummy and shared were not in that comparison (copied out of the repo they lose `../shared`).

Verified:
- `bindgen gen <fd> exec dos graphics intuition gadtools lowlevel keymap utility diskfont iffparse asl timer --check src/ESharp.Platform` with the m68k toolchain's fd files: before the fixes (origin/main) 3 problems with the NDK prototypes (`--include` the image's `ndk-include`, NDK 3.2 headers: AbortIO, RectFill, BltBitMapRastPort) and 3 with the AROS headers (RectFill, BltBitMapRastPort, the `IPTR` result of AvailMem; AROS declares AbortIO `LONG`), after: 93 declarations, 0 problems (21 notes with the NDK, 39 with AROS). `alib` and `cybergraphics` have no fd file and are skipped.
- 374 unit tests pass, 2 skipped (the OS4 VM test and the SDK test below). New: generation from an invented library's fd and prototype text (written for the test, no SDK text), the type map, the check's problem and note cases, Layout.g.cs written back byte for byte from its own numbers (and every structs.txt item present for both targets), a host-gcc run of generated bindings against a C shim with `-Wall -Werror` (argument order and types, results back), and C# errors for using the result of the three `VOID` functions. The SDK test (`ESHARP_SDK=<fd dir>`, optional `ESHARP_SDK_INCLUDE=<include dir>`) passes with the NDK and with the AROS headers: no problems, and the generated classes for the 12 libraries compile through the emitter.
- All generated bindings for the 12 libraries compiled by the target compilers: a throwaway program calling every typed declaration (696 calls with the NDK types, `--target m68k`; 690 with the AROS types, `--target aros`; versions above 40 / 51 left out because ES0101 rejects them, as it should) builds with no errors.
- A1200, Kickstart 3.1 (40.069), FS-UAE: a throwaway program using only generated `ExecLibrary`, `DosLibrary` and `UtilityLibrary` printed 10 ok, no FAIL (AvailMem, FindTask, OpenLibrary, SMult32, UDivMod32, Strnicmp, Stricmp, ToUpper, DateStamp, Delay). Samples after the binding fixes (`esharp run --model A1200 --kickstart`): language 39 ok, screen 17, cards 15, fonts 7 (no LIBS:, as before), controls 9, memory 19, sound 21, no FAIL; iff and asl print "not installed" without LIBS: (as before; their bindings did not change).
- Hosted AROS x86-64 (nightly 20261106): memory 19 ok, screen 17, language 39, fonts 8, iff 10, no FAIL. `memory`, `screen` and `sound` build for os4.
- `layouts.sh` re-run: Layout.g.cs unchanged.

Not verified / not done:
- Typed struct pointers and a `TagItem` type: the generator writes `void*`, as the hand-written bindings do, because E# has no C# declarations of the system structs (their fields come from Layout.g.cs). A pointer to a struct pointer is `void**` in C#, which C compilers accept with an incompatible-pointer warning (an error with gcc 14 and later); that is the same as the existing `GadTools.CreateContext`. Generating struct declarations is a design question for the maintainers.
- The generated classes are not committed and the hand-written ones were not replaced by them; `Since` for AmigaOS 4 and MorphOS, their SDKs, and the `iffparse`/`asl`/`diskfont` samples with LIBS: (the Workbench-disk setup) were not run for this change; SDL was not run (the changed code is under `#if AMIGA`).

## SDL 3 target `sdl` (issue #15)

**The same game builds for the Amiga and for a desktop through SDL 3.** `--target sdl` defines `SDL` only (no `AMIGA`, no CPU or OS
symbol); the compiler is `gcc -O2 -fwrapv` in the `esharp-sdl` image and SDL 3 is linked statically (`pkg-config --static --cflags --libs
sdl3`, run under `sh -c`; `--docker` without a name picks `esharp-sdl` for this target). Platform code is now `#if AMIGA` / `#elif SDL`
/ `#else` (the dotnet host fake); the Amiga and host branches are unchanged.

- **C runtime for non-Amiga targets:** `src/ESharp.Compiler/CRuntime/es_std.h` (stdio/stdlib/time only) and `es_sdl.h` (SDL 3) are
  embedded in the compiler and pasted into the generated C when a `[Native]` extern of `src/ESharp.Platform/Crt.cs` named `es_std_*` or
  `es_sdl_*` is called, so a program that only prints needs neither SDL nor any Amiga header (no library bases are opened).
- **Platform on SDL:** `Dos` (PutStr to stdout, FlushOutput, Delay = SDL_Delay after showing the screen), `Mem`/`Heap`/`Arena`/`Pool`/`Vec`
  on calloc (no chip RAM; each kind counts against a nominal 256 MB, so `AvailChip`/`AvailFast` move with allocations and an impossible
  request returns null as on the Amiga), `Files` (stdio), `Date` (C clock and time zone; Split/TryJoin in code), `Strings` (the host's
  ISO-8859-1 rules), `Clock` (SDL_GetTicksNS, 1 MHz), `Frame` (a steady 50 fps like PAL: each `WaitVBlank` shows the screen and paces with
  SDL_DelayPrecise; vsync is not used), `Video` (a chunky 8-bit framebuffer and 256-entry palette in C, converted to an ARGB8888
  streaming texture on present, drawn integer-scaled (`SDL_LOGICAL_PRESENTATION_INTEGER_SCALE`, nearest) into a resizable window as large
  as fits the desktop, `ESHARP_SCALE=n` to choose; open/close, SetColor/SetColor24 (24 bits only above 5 planes, as on the Amiga),
  palettes, FillRect, GetPixel, planar Blit/BlitRegion/BlitMasked/BlitMaskedScaled, the built-in `Font`), `Input` (mouse in screen pixels,
  left button, keys mapped to the Amiga raw codes of the same US positions with the qualifier bits, closing the window is Esc and a second
  close exits; the `Input.Host*` calls feed the C layer too, so the games' input self-checks run on SDL), `Keys` (the host's US layout),
  `Sound` (four SDL audio streams on the default device, signed 8-bit mono at 3546895 / period, gain = volume / 64, fed from a callback for
  cycles and loops), `Trace` (standard error).
- **Not on SDL (Amiga-only):** (since issue #155 `Joystick` and the new `Requester` exist on SDL too, see "SDL joystick and a portable message box")
  `Gui`/GadTools, `Asl`, `Fonts`/diskfont, `Joystick`/lowlevel and the raw bindings (`Exec`,
  `Intuition`, `Graphics`, `CyberGfx`, `Utility`, `Keymap`, `TimerDevice`, `Layout`) are not compiled for SDL: using one is the C# unknown-name
  error plus **ES0102** "'Gui' is Amiga-only and does not exist on target 'sdl'; put the code in #if AMIGA". `HasAga()` is true (256
  colours always work), `HasRtg`/`OpenRtg`/`IsRtg` are false (no RTG card: programs take their fallback path). `samples/controls`, `gui`,
  `asl`, `fonts` therefore do not build for sdl (`iff` does since the IFF step of #155, "IFF in E#"). Bitmap font assets (`Assets.<Name>.Draw`, see "Bitmap fonts as assets") are the sdl-capable way to draw fonts.
- **CLI:** `esharp run --target sdl [--docker [esharp-sdl]] [--headless]`: headless runs the binary inside the image (or on this machine
  without `--docker`) with `SDL_VIDEODRIVER=offscreen SDL_AUDIODRIVER=dummy`; without `--headless` the static binary runs on this desktop.
  `--input` takes the FS-UAE syntax (`click X,Y;rel DX,DY;press;key N[+M]`, plus `close` on this target: a window close request followed by SDL's quit event, which counts as one Esc, X11 key codes) with X,Y in the game's screen pixels; the CLI
  turns the key codes into Amiga raw keys and passes the script in `ESHARP_INPUT`; the program replays one step per poll (with gaps) after
  it prints SHOT. `--screenshot` saves the program's own frame (its screen size, not the scaled window): the program writes a PPM
  (`ESHARP_SCREENSHOT`) once the script has played (or when the screen closes) and the CLI converts it to PNG with the ESharp.Assets writer.
  `esharp test --target sdl --docker esharp-sdl` runs the host and the SDL build (headless) and compares the ok/FAIL lines like the m68k path.
- **Emitter fix on the way:** `fixed (byte* p = readOnlySpan)` now casts the span's const pointer, which removes the
  `-Wdiscarded-qualifiers` warnings that every build using the blitter had (also on m68k: `samples/cards` now builds without them).

Verified (Linux dev host, esharp-sdl image with SDL 3.4.20):
- `esharp test --target sdl --docker esharp-sdl` (host vs SDL headless in the image), host and SDL agree on every check: phase2 32,
  language 35, collections 20, generics 24, lambdas 16, linq 37, refs 18, inherit 24, operators 20, properties 18, names 12, dates 19,
  keys 8, timing 10, memory 19, aga 6, assets 17, screen 17, sound 21 (voices busy while playing and free after, through the dummy audio
  driver), **cards 20** and **rummy 36** (both including their scripted input checks). `rtg` differs on purpose: the host fake has a card,
  SDL has none, so SDL runs the 5 fallback checks (all ok). `hello` and `trace --trace` print as on the host.
- **Gate (same game on Amiga and SDL):** `esharp run samples/cards --target sdl --docker esharp-sdl --headless --input "click 60,145;key 9"
  --screenshot ...`: the self-checks pass, then `click 60 145`, `guess higher: right`, `quit`; the PNG shows the 320x200 table with the
  history row of four cards, the current card, the deck, both buttons and the streak pips. `samples/rummy` with `--input "click
  128,80;click 92,154"`: `player discarded`, `bot moved`; the PNG shows the bot's seven backs, stock 35, the pile, the player's seven cards,
  "YOUR TURN: DRAW FROM THE STOCK OR THE PILE" and "DEADWOOD 47". `samples/screen` screenshot shows its rectangles, the blitted card and
  the font line.
- **On a desktop (Xvfb on the dev host, outside docker):** the binary built in the image (dynamically linked to glibc only; SDL is inside)
  opened a 960x600 window (scale 3) centred on a 1280x1024 Xvfb screen, captured with `xwd`, showing the game. Driven by real X events
  (XTEST: a click at the Higher button in window pixels, then the Esc key): `click 60 145`, `guess higher: right`, `quit`, so the window
  scaling and mouse mapping are right. `esharp run --target sdl --docker esharp-sdl` without `--headless` (scripted input and screenshot)
  also worked there.
- 281 unit tests pass (new `SdlTargetTests`: target symbols, `#if SDL`, standard-C-only output for a print program, the SDL runtime only
  when Video is used, ES0102, the standard C runtime (memory, files, dates, keys) compiled with `-Wall -Werror` and run with the host gcc,
  collections and inherit on sdl with the dotnet output, the `--input` translation, the PPM reader, the "SDL" label in the comparison,
  and, when the `esharp-sdl` image exists, a program built with static SDL and run headless in it: drawing, a scripted click and Esc, a
  4-voice sound open, and the screenshot's pixels).
- Regression (Amiga branches unchanged): on A1200 / Kickstart 3.1 (40.069) in FS-UAE `cards` 15 ok (input: `click 120 120`, `click 80
  140`, `guess higher: right`, `quit`), `rummy` 28 ok (`click 120 120`, `click 120 80`, `quit`), `screen` 17 ok, `sound` 21 ok, `esharp test
  samples/language --target m68k`: host and Amiga agree (35 + 35); `cards` built with `--target aros` on hosted AROS (nightly 20261106):
  16 ok, a scripted click played a guess, the screenshot shows the high resolution table.

Not verified:
- A real desktop session (a physical X11 or Wayland display, a real sound card): only Xvfb and the dummy audio driver were used, so no
  sound was heard. Keyboard input from a real keyboard (only XTEST's Esc key and the scripted keys).
- Native macOS and Windows builds (no toolchain for them here; the C is plain C99 plus SDL 3, and `--docker` builds a Linux binary only),
  other CPU architectures, a newer or older SDL 3 than 3.4.20.
- The GitHub CI `sdl` job (builds the image, smoke test, then hello, `esharp test` language and cards, and a cards run with input and a
  screenshot): not run on GitHub yet.
- `ES0100` ("slow 64-bit arithmetic on a 68020") is no longer reported when compiling for sdl (the compiler drops it; an IDE analyzer cannot know the target, so the squiggle stays there).

### SDL 3 build image (part 1)

`docker/sdl/Dockerfile` builds the image `esharp-sdl`: Debian bookworm-slim pinned by digest, gcc/cmake/pkg-config, and SDL 3.4.20 built from the pinned release tarball (sha256 checked) as a static library with the X11, Wayland, ALSA, PulseAudio, DRM and GL/EGL backends (dlopened at run time). About 877 MB. `docker/sdl/smoke-test.sh` links a C program statically (`pkg-config --static sdl3`) and runs it with the offscreen video and dummy audio drivers: window, renderer, streaming texture, pixel read-back and a played audio stream all pass on the Linux dev host. CI has an `sdl` job that builds the image and runs the smoke test (the CI job itself not yet run on GitHub).

## Clang-clean C

The generated C builds without warnings under clang `-Wall -Werror` as well as gcc: no doubled parentheses around if/while/for conditions
(`-Wparentheses-equality`; an assignment used as a condition keeps exactly one pair, for `-Wparentheses`), and `x ??= y` as a statement no
longer yields an unused value. The C tests honour `ESHARP_TEST_CC` (default `gcc`). Verified: the whole suite passes with gcc on Linux
(269), with Ubuntu clang 18.1.3 in a container (268, before the assignment test was added), and on macOS 27 / Apple Silicon where `gcc` is
Apple clang 21.0.0 (269, run by the maintainer; this is where the warnings were found); CI repeats the run with clang; samples/language agrees on the
A1200 emulator.

## String equality, null-forgiving `!`, base/derived comparisons (issue #49, part of #12)

- **`==` and `!=` on strings compare the characters**, as in C# (before, the C compared the addresses: a silent miscompile). They call an emitted helper `es_streq` (our own loop, no libc `strcmp`, for the same AROS reason as `es_strlen`): null equals null, null never equals a string (not even `""`). A comparison with the null constant (`s == null`, `s != default`) stays a pointer test. The same applies to `string.Equals(a, b)` and `a.Equals(b)` (a null receiver gives false, not an exception), `switch` statements on strings (each label is matched in order, then a C `switch` on the label's number, so `break` and `default` behave as before; `case null` works), string constant patterns (`s is "x"`, `"a" or "b"`, switch expression arms, property patterns on string fields), `==` inside lambdas and LINQ lambdas, and LINQ `Contains` on string arrays. `Hashing.SameText` (used by `StringMap`/`StringSet`) is now just `a == b`.
- **`x!` emits only `x`** wherever it appears: member access (`_last!.Next`), calls and receivers (also of struct methods), arguments including `ref`/`out`, assignments. An implicit conversion that applies to `x!` or `(x)` (class to interface, array to span, a user-defined `implicit operator` such as `Fix f = n!;`) is applied once (the first version applied it twice there, which gcc rejected).
- **`s is K` with a named constant** (`const string K = "abc"`) is a constant pattern: strings compare by characters (`s is Nothing` with a null constant is a pointer test), numbers, chars, bools and enums of the constant's own type compare with `==`; other subjects give `ES0099`. Before, it took the class type-test path and produced C that gcc rejected.
- **A base-typed and a derived-typed class reference compare as untyped pointers** (`(const void *)a == (const void *)b`), so gcc no longer warns about distinct pointer types. Interface values against class references already compared the object pointers.
- **New on the way:** `a ?? b` on class, string, interface and delegate values (a is evaluated once, b only when a is null; derived classes are cast to the result type) and `x ??= y` on a variable or field of those types. Before, both were copied into the C and failed in gcc.
- **`ES0099` instead of wrong or broken C:** `==` on tuples, records (any `record` declaration; before it crashed the emitter), `string.Equals` with an `object` argument, a string constant pattern on a value not typed `string`, LINQ `Min`/`Max` of strings or structs, LINQ `Contains` on struct elements, `??` and `??=` on nullable value types. A `ReadOnlySpan<string>` now gets a valid C type (it gave `const const char **`, which gcc rejects with `-Werror`).
- Workarounds removed: `samples/gui` compares the gadget texts with `==` (its byte-compare helper is gone), `GtWindow.Add` uses `_last` directly, `samples/language` uses `==` instead of its `Same` helper.
- Verified: 266 unit tests pass (new: host-gcc `-Wall -Werror` compile-and-run tests for string equality with equal contents at different addresses, null cases and literals; `switch`, switch expressions and patterns on strings; `==` in LINQ and delegate lambdas and `Contains`; `!` in member access, receivers, arguments, `ref`/`out`, assignments; base/derived compares, `?:`, `??`, `??=` and interface compares; `ES0099` for the forms above). `samples/language` has 7 new checks (35 in all): host `esharp test` 35 ok; m68k on A1200 / Kickstart 3.1 (40.069) in FS-UAE 35 ok, no `FAIL`, no gcc warnings; `--target aros` on hosted AROS x86-64 (nightly 20261106) 35 ok, no `FAIL`. `samples/gui` on the host: 7 ok. Review fixes: 268 unit tests pass (new compile-and-run tests: `!` and parentheses where a class-to-interface, array-to-span, derived-to-base or `Fix` implicit conversion applies, `Names!.Contains`, `null!` and `(null)` as an interface; `s is K`, `s is not K`, null constant, int and enum named constants), and `esharp test samples/language` on A1200 / Kickstart 3.1 (40.069) in FS-UAE again gave 35 ok, host and Amiga agree (hosted AROS not re-run for the review fixes: they change only which C is emitted, not anything word-size dependent). m68k builds: `samples/gui` went from 2 gcc warnings (distinct pointer types at `e.Source == hello`) to 0; `samples/cards` has the same 4 warnings before and after (const qualifiers, unrelated).
- Not verified: `samples/gui` and `samples/cards` were only built for m68k after the change, not run in FS-UAE; the hardware test pack was not rebuilt; PowerPC; real hardware. String `switch` with `goto case` (not supported by the emitter in general).

## `esharp test` (issue #8)

`esharp test <dir>` builds the project's `.cs` files into a temporary dotnet project (`obj/host`, `HOST` defined, referencing `ESharp.Target.Host`), runs it, and counts output lines starting `ok ` and `FAIL `. A FAIL line, a non-zero exit or no ok/FAIL lines at all fails the run. With `--target m68k --docker <image> [--kickstart <rom>] [--model A1200]` it also builds for m68k, runs headless in FS-UAE (the `run` code) and lists every check that is ok on one side and FAIL or missing on the other. It builds against the host assemblies shipped next to the CLI (`host/`), or the E# source tree named by `ESHARP_ROOT` (`ESHARP_REPO` still works as a deprecated alias); see "NuGet packages". Passing `--docker`, `--kickstart`, `--model` or `--fsuae` without `--target m68k` prints a warning that they are ignored.

`skip NAME` lines (new, issue #57): a program prints one for a check it cannot run on this machine (no working sound hardware, an emulator that is not real time). A skip is neither ok nor FAIL, the summary counts it (`OS4: 13 ok, 0 FAIL, 8 skipped`), and a check that one side skipped is not a difference. `samples/sound`, `samples/assets` and `samples/timing` use it; a FAIL on the other side, or a check missing without a skip line, still is a difference (`TestReportTests`).

Verified:
- 154 unit tests pass, including parsing and comparison (`TestReportTests`).
- `esharp test samples/controls` on the host: 12 ok, 0 FAIL, exit 0.
- `esharp test samples/linq --target m68k` with the m68k image and Kickstart 3.1 (40.069) on A1200: host 37 ok, Amiga 37 ok, no differences, exit 0.

Not verified:
- A failing program through the CLI (exit code 1 on FAIL or a difference): covered by unit tests of the comparison only, not run end to end.
- Other targets (morphos, aros) are not supported by `test` (`--target sdl` and `--target os4` are, see their sections).

## VS Code support (issue #20)

`esharp new <name>` now writes `Program.cs`, `<name>.csproj`, `.gitignore` and `.vscode/{tasks,launch,extensions}.json` (`src/ESharp.Cli/ProjectTemplate.cs`). The csproj references `ESharp.Target.Host` (runtime, platform, host fakes, `HOST` defined) and `ESharp.Analyzers` as an analyzer (`OutputItemType="Analyzer" ReferenceOutputAssembly="false"`), defining `HOST` like `esharp test` does, using an `ESharpRoot` property that `esharp new` fills in from the CLI's location (or `ESHARP_ROOT`; one shared lookup, `SourceTree.Find`, also used by `esharp test`). `esharp new games/demo` creates `games/demo/` with project name `demo`; a name that is not a valid C# identifier (`my-game`, a keyword) is rejected with a suggestion (`my_game`). Tasks call `dotnet <path to esharp.dll> build|run ...` (nothing has to be on PATH; the docker image is a `${input:dockerImage}` prompt defaulting to the pinned m68k image) and `dotnet run --project`. `launch.json` is a coreclr launch of the host build.

- Verified (in a scratch directory, from the shell): `esharp new` output; the JSON files parse; `dotnet build` and `dotnet run` of the new project print `Hello from E#!`; a deliberate violation gives an `ES` error from `dotnet build` (see the PR for the output); the task command lines run. Unit tests check that the files are valid JSON with the expected tasks, the name rules, and `esharp new sub/dir` through the CLI.
- **Verified on macOS (the maintainer, 2026-11-10; macOS 27, Apple Silicon, .NET 10 SDK, VS Code with the C# extension):** `dotnet test` (269 passed after the clang fix), `esharp new mygame` from a checkout, the project loads in VS Code, the analyzer shows ES0001 live while typing (squiggle and hover), the tasks "check subset and emit C" (error in the Problems panel; then `obj/m68k/mygame.c`), "run on the host" (`Hello from E#!`), "build for the host", F5 "debug on the host (.NET)" (breakpoint hit, step over), and "build (m68k)" through Docker Desktop (pulled the pinned m68k image under emulation, `Built .../obj/m68k/mygame`). Clicking a task error in Problems to jump to the line was not reported back.
- Not verified: the editor on Windows and Linux. (A CLI installed away from a checkout now works through the AmigaESharp packages; see "NuGet packages" above.)

## Joystick and clock: lowlevel.library and timer.device (samples/controls)

`Joystick` (lowlevel.library v40) reads a joystick or CD32 pad: `Read(port)` returns direction and button bits (`Up`, `Fire`, `Fire2`, the CD32 colour and transport buttons), `Direction(port)` gives x and y as -1, 0 or 1, `Kind(port)` says what is plugged in, and `Force(port, gamepad)` sets the port type. A mouse port reads 0, because a mouse's low bits are counters. `Clock` (timer.device) reads the E clock: `Ticks`, `Frequency`, `Microseconds(from, to)` and `Milliseconds(from, to)`. On the host both are fakes: `Joystick.HostSet`, and `Clock.HostAdvance` (`Dos.Delay` advances it too).

lowlevel.library is on the Workbench disk, not in ROM. A program that uses it must therefore start without it, so `[LibraryBase]` is new: a class with that attribute calls through a base variable of its own, which `SetBase` fills in. The usual base name (`LowLevelBase`, `TimerBase`) is renamed in the generated C, so neither libnix nor AROS's autoinit tries to open the library. cybergraphics now uses the same mechanism instead of its special case. The joystick bits, timer unit and struct sizes are measured from the toolchain headers (`value` lines in `tools/BindGen/structs.txt`), and the vectors come from the classic fd files.

Verified:
- 147 unit tests pass. They include the base mechanism compiled with host gcc and run, the sample on the host, and the m68k C output (no `LowLevelBase` or `TimerBase` left for the startup code).
- A1200, Kickstart 3.1 (40.069) in FS-UAE, with `LIBS:` assigned to the Workbench 3.1 disk (read-only): 12 ok, no FAIL. The E clock runs at 709379 ticks per second, `Delay(10)` measures about 200 ms, and forcing port 1 to a pad and back to a joystick reads back.
- The same machine without `Libs:`: the program starts, with 9 ok and every joystick read 0.
- Hosted AROS (nightly 20261106): no FAIL. The clock runs at 200 ticks per second there, and AROS's lowlevel refuses a forced port type (`Force` returns false), which the sample reports rather than fails on.
- Regression after the cybergraphics change, on the A1200 / 3.1: rtg 5, aga 6, screen 17 and cards 15 ok. Cards on hosted AROS: 16 ok.

Not verified:
- Real stick or pad input. No buttons were pressed in the emulator: the bits are measured from the headers, but no reading of a pressed button was checked.
- A real CD32 pad, and real hardware in general.
- AmigaOS 4 and MorphOS.

## Frame timing (samples/timing, issue #13, timing part)

`Frame` (src/ESharp.Platform/Frame.cs) is the game-loop timing API. `Frame.WaitVBlank()` is graphics.library `WaitTOF`, so drawing syncs to the display, and counts frames in `Frame.Count` (`ResetCount()`). `Frame.FramesPerSecond` is 50 or 60 (`IsPal`, `FrameMicroseconds`), read once from the PAL or NTSC bit of `GfxBase.DisplayFlags`, falling back to `ExecBase.VBlankFrequency` when neither is set (offsets and flags measured into `Layout.g.cs` for m68k and AROS x86-64). `FrameTimer(stepsPerSecond, maxSteps)` is a fixed-timestep helper over `Clock`: `Begin()`, then `Update()` each frame returns the logic steps owed, capped at `maxSteps` with the backlog dropped so a stall cannot spiral; `ElapsedMicroseconds`/`ElapsedMilliseconds` since `Begin`, and `Fraction` (0..1000) for interpolation. `Video.WaitVBlank()` is a shortcut, and `Video.WaitFrames(n)` is now n `WaitTOF` calls on the Amiga (it was `Dos.Delay(n)`, 50 Hz ticks, which is wrong on NTSC and not synced to the display). Host fake: `WaitVBlank` advances the fake `Clock` by one frame (20000 or 16666 microseconds; `Frame.HostPal` + `Frame.Redetect()` pick the rate), so tests drive game loops deterministically; the host `Video.WaitFrames` used to do nothing and now advances the fake clock too.

**WaitTOF that does not wait (issue #57):** on AmigaOS 4 in QEMU, `WaitTOF` returns at once on the emulated sm501 display ("50 WaitVBlank calls took 0 ms"). `Frame.WaitVBlank` now reads the E clock after `WaitTOF` (its own timer.device request, `UNIT_MICROHZ`, opened on the first call); if it returned less than half a frame after the previous `WaitVBlank`, `WaitTOF` did not wait; and if `WaitTOF` itself took under a tenth of a frame on three calls in a row, the display is marked broken for good (`_tofBroken`, cleared by `[AtExit]`) and every later frame is padded to a whole frame from the previous return, so a game with 0.5 to 1 frame of work per frame still runs at the display rate, and a `TR_ADDREQUEST` (`DoIO`) waits out the rest of the frame. `Frame.PacedFrames` counts those waits (always 0 on a working display, on SDL and on the host). On a working display consecutive returns are a whole frame or more apart, so the check never fires there (hosted AROS's E clock runs at 200 Hz, so a frame is 4 ticks and the half-frame threshold is 2: one tick of jitter does not trigger it). The request and its message port are given back after `Main` returns through a new `[AtExit]` attribute (the emitter calls every `[AtExit]` method of a class the program uses, after the entry point; unit-tested with host gcc, including an `int Main` exit code). New offsets and constants (`TrCommand`, `TrSecs`, `TrMicro`, `TimerAddRequest`) are measured into `Layout.g.cs`.
- Verified: 300 unit tests, including a "stuckwork" mode (as stuck, with 0.7 frame of simulated work between waits: 50 frames take about 1000 ms; fails without the sticky flag) and the shimmed m68k timing test in a new "stuck" mode (WaitTOF does nothing, `DoIO` advances the shim clock): 50 waits take 999 ms, ten frames owe 9 steps, 60 frames paced. AmigaOS 4.1 VM (`esharp test samples/timing --target os4`): before 8 ok, 1 FAIL (`50 WaitVBlank calls took 0 ms`); after 10 ok, 0 FAIL, "50 WaitVBlank calls took 1000 ms", "10 frames owed 9 steps", and the note "the display's WaitTOF did not wait for 64 of the frames, so timer.device paced them"; host and OS4 agree. A1200 / Kickstart 3.1 (40.069) in FS-UAE: 10 ok, 1000 ms, no pacing note (WaitTOF works there). Hosted AROS (nightly 20261106): 10 ok, 1000 ms, no pacing note. SDL headless (`esharp-sdl`): 10 ok, host and SDL agree (SDL keeps its own 50 Hz pacing; the fallback is Amiga only).

Verified:
- 224 unit tests pass (this adds the sample on the host at 50 and 60 Hz, and the generated m68k C for `Frame`/`FrameTimer` compiled and run with host gcc against a shimmed timer and graphics, PAL and NTSC; the shim is a model, not the OS).
- A1200, Kickstart 3.1 (40.069) in FS-UAE headless (PAL): 10 ok, no FAIL. `50 WaitVBlank calls took 1001 ms`, so under Xvfb the emulator ran in real time on this host (the host was shared and not idle). Ten frames owed 9 steps of 1/50 s (the timer's rounding, within the sample's 8..12), a one second stall owed exactly the cap of 5, and the next update owed 0.
- Regression after `Video.WaitFrames` moved to `WaitTOF`, same machine: screen 17 ok, cards 15 ok, rummy 28 ok, no FAIL.
- Hosted AROS x86-64 (nightly 20261106): first run showed 60 (NTSC) with frames at a 50 Hz pace, because hosted AROS sets neither the PAL nor the NTSC bit. Fixed: `Detect` answers 60 only when the NTSC bit is set, and with neither bit it reads `ExecBase.VBlankFrequency` (exec.library base from `OpenLibrary("exec.library")`; offset 1096 on AROS x86-64, 530 on m68k, measured into `Layout.g.cs`). Re-run on hosted AROS: 14 ok, no FAIL, `display runs at 50 frames per second (PAL)`, `50 WaitVBlank calls took 1000 ms`. A1200 / Kickstart 3.1 re-run: 14 ok, no FAIL, PAL, 1001 ms. Unit test covers PAL bit, NTSC bit and neither-bit (50 and 60 via the ExecBase byte) against a shim. Not verified: a hosted AROS configured for 60 Hz, real NTSC hardware.

Not verified:
- Real hardware (the sample is in the hardware pack as `timing`), an NTSC machine (60 is checked only against the host fake and the gcc shim), MorphOS, and AmigaOS 4 on real hardware (only the QEMU VM, where the timer paces the frames). A display whose WaitTOF waits only sometimes was not seen. The sticky flag was re-run on the OS4 VM and Kickstart 3.1 with the timing sample only (10 ok each, 1001 ms / 1000 ms); a busy game loop on the OS4 VM, hosted AROS and SDL were not re-run after the flag (the code is Amiga-only and unchanged for SDL/host).
- The emulator was not run at other speeds, so what the sample does on a slow emulator (it prints the note) was not seen.

## Dates and case-insensitive text: utility.library (samples/dates)

`Date.Now()` reads the system clock (dos.library `DateStamp`) as whole seconds since 1 January 1978, the Amiga epoch, in local time. `Date.Split(seconds)` gives a `DateParts` (year, month, day, hour, minute, second, weekday; utility `Amiga2Date`). `Date.TryJoin(parts, out seconds)` goes back (`Date2Amiga`) and returns false for a date that does not exist. It checks by splitting the result back, not with `CheckDate`: `CheckDate` returns 0 for 1 January 1978 00:00:00, a real date, and hosted AROS's `CheckDate` accepts 29 February 2001. `Strings.CompareIgnoreCase` (with an optional length), `EqualsIgnoreCase`, `ToUpper` and `ToLower` use utility's `Stricmp`, `Strnicmp`, `ToUpper` and `ToLower`. They follow ISO-8859-1, so é and É fold, and the locale's rules when locale.library has set them up. utility is in ROM, but it is opened on first use through its own `[LibraryBase]`; `Date.Close()` closes it. The ClockData and DateStamp layouts and `TICKS_PER_SECOND` are measured. On the host, `Date.HostSetNow` sets the fake clock, `Dos.Delay` moves it on, and the conversions use .NET's calendar.

Verified:
- 152 unit tests pass.
- A1200, Kickstart 3.1 in FS-UAE: 19 ok. This covers fixed dates both ways, weekdays, leap years, invalid dates, the clock moving about 3 s in `Delay(150)` (the emulated A1200 has no clock battery, so it reads 1978-01-01), case-insensitive compare, and Latin-1 folding.
- Hosted AROS (nightly 20261106): 19 ok, no traps, with the real host time read.
- The hardware pack builds with `dates`.

Not verified:
- A different locale (`locale.library` with a non-English language).
- Real hardware, AmigaOS 4 and MorphOS.

## Positional and list patterns (samples/patterns, issue #12)

**Positional patterns.** `(p1, p2)` on a value tuple tests `Item1`, `Item2`, ...; on a struct or class it calls the type's instance `void Deconstruct(out ..)` once, into temporaries (a struct is copied first, as its methods take the receiver by address), then tests each part. They nest with constant, type, relational, `and`/`or`/`not`, `var`, discard, property and list subpatterns, take a type (`Rook(0, var r)` after a class test) and a designation, and `var (a, b)` deconstructs the same way. `switch (x, y) { case (0, _): ... }` makes the tuple once.

**Property patterns** now read properties with a getter as well as fields and auto-properties (the getter runs once per test, into a temporary), the extended form `{ A.B: p }` (A tested for null on the way, as C# does), `Length` of arrays, spans and strings. A reference-typed subject never matches `{ }`, `T { ... }`, `T x` or `T` when it is null (before this change `obj is { }` and `obj is T t` with `obj` already a `T` were always true in the C).

**List patterns** over arrays, `Span`/`ReadOnlySpan`, strings and any type with `Length` or `Count` and an `int` indexer that returns a value (so `Vec<T>`): `[a, b]`, `[first, ..]`, `[.., last]`, `[_, .. var middle, _]`. The length is read once; elements before the slice are indexed from the start, those after it from the end (no bounds check needed: the length test comes first). A slice with a subpattern is a view `{ ptr + before, length - before - after }` on spans only; over an array or a string it would copy, and is `ES0099` (`.. _` and a bare `..` work on all of them).

**`switch` statements with pattern labels** (any `case` with a pattern or `when`, or a type name): the subject goes into a temporary once (an array is used in place), the labels are tried in source order (the default last), and a C `switch` on the number of the label that matched keeps `break` and the sections as they were. Pattern variables of all sections (and of switch expression arms, including their `when` clauses) are declared once per name before the test; the same name with two different types in one switch is `ES0099` (rename one).

**Subjects evaluated once:** an `is` subject is used in place only when it is a local, a parameter, a field or an array/span element; a call, a getter or an indexer goes into a temporary first.

Still `ES0099`: an extension `Deconstruct`, a positional pattern on `ITuple` or an interface, a `Deconstruct` with ref/in parameters, `var (a, b)` on a type with two `Deconstruct` overloads of the same arity, type tests to an interface or a struct type (from an interface value to a class works now), list patterns on interfaces or on types whose indexer takes `Index` or returns by ref, a slice with a subpattern over anything but a span, an extended property pattern through a property with a getter in the middle (`{ Getter.X: 1 }`; write `{ Getter: { X: 1 } }`), and records (all of them).

Verified:
- 312 unit tests (311 pass, 1 skipped: the OS4 VM test, no VM configured in the test run). New in `CEmitterPatternTests`: host-gcc compile-and-run tests for positional patterns (tuples, struct and class `Deconstruct`, nested, `var (a, b)`, subject evaluated once; 10 checks), property patterns (getters read once, extended names, null; 8 checks), list patterns (arrays, spans with a slice, strings, `Vec`; 8 checks), switch statements with pattern labels (5 checks), `samples/patterns` as host-gcc C (23 ok), and `ES0099` for slice captures over an array and a string.
- `esharp test samples/patterns`: host (dotnet) 23 ok; m68k on A1200 / Kickstart 3.1 (40.069) in FS-UAE 23 ok, 0 FAIL, host and Amiga agree; `--target sdl --docker esharp-sdl` 23 ok, host and SDL agree.
- Hosted AROS x86-64 (nightly 20261106), `--target aros` build: `samples/patterns` prints 23 ok, no FAIL, no traps.
- Regression on the A1200 / 3.1 after the change: `samples/language` 35 ok, `samples/inherit` 24 ok, host and Amiga agree.

Not verified: real hardware, AmigaOS 4 (the change is not PPC-specific; not run in the VM) and MorphOS.

## Ref locals, ref returns and foreach over enumerators (samples/refs, issue #12)

**ref locals and ref returns.** `ref T x = ref place;` is a C pointer `T *x = &place;` and every use of `x` reads or writes through it; `x = ref other;` points it somewhere else. The place can be a local, a field, a static, an array or span element, a `ref`/`out`/`in` parameter, another ref local, a ref-returning call or `c ? ref a : ref b`. A method declared `ref T F(...)` or `ref readonly T F(...)` returns `T *`; a call used as a value is `(*F(...))`, so `F(a, i) = 5`, `F(a, i) += 1`, `F().X = 3`, `F().Method()` and `G(ref F())` work. `foreach (ref var x in span)` and `foreach (ref readonly var x in readOnlySpan)` give a pointer to each element. `ref readonly` is C#'s check only; in C it is the same plain pointer. Still `ES0099`: ref returns from properties, indexers, lambdas, delegates, interface methods and virtual, abstract or override methods; ref locals of an array type or declared in a `for` header; ref fields (tested: they give `ES0099`, as do ref-field uses and `h.R = ref x`). `c ? ref a : ref b` also works as a value, an assignment target and an `in` argument (host-gcc tested; `ref (c ? ref a : ref b)` as a ref argument is still `ES0099`).

**foreach over the GetEnumerator pattern.** Besides arrays and spans, `foreach` now works on any struct or class with an instance `GetEnumerator()` returning a struct or class that has `bool MoveNext()` and a `Current` property (an auto-property or one with a getter). It becomes `{ E e = GetEnumerator(&coll); while (MoveNext(&e)) { T x = Current(&e); body } }`: a struct enumerator is a local on the stack, nothing is allocated, and `break`/`continue` are the `while` loop's. A collection that is a call result is copied into a local first. A numeric widening of the element (`foreach (long x in ints)`) is a cast. `Vec<T>` has a `GetEnumerator` (a `VecEnumerator<T>` struct) that walks the items as they were when the loop started: do not add or remove inside the loop. Still `ES0099`: an interface-typed collection or enumerator (that would box), an extension `GetEnumerator`, an enumerator that has `Dispose` (E# would not call it), `foreach` by ref over an enumerator, a ref-returning `Current`, any other element conversion, `await foreach`, and `foreach (var (a, b) in ...)`. The hash collections (`Dictionary`, `HashSet`, `StringMap`, `StringSet`) and `Pool<T>` still have no enumerator.

Verified:
- 190 unit tests pass (new: ref locals and returns compiled with host gcc and run, 14 checks; foreach over a `Vec`, user struct enumerators, a class enumerator, a call result, nested loops with `break`/`continue`, 9 checks; `ES0099` for a ref indexer, an interface collection, a ref `Current` and an abstract ref return; `samples/refs` on dotnet and as host-gcc C with the same output).
- A1200, Kickstart 3.1 (40.069) in FS-UAE, m68k build: `samples/refs` prints 18 ok, no FAIL.
- Hosted AROS x86-64 (nightly 20261106): `samples/refs` prints 18 ok, no FAIL, no traps.
- Regression on the A1200 / 3.1 after the change: collections 20, linq 37, inherit 24 ok, no FAIL. The hardware pack builds with `refs` (22 programs).

Not verified: real hardware, AmigaOS 4 and MorphOS.
## Inline assembly and interrupt servers (samples/interrupts, issue #12)

**`[InlineAsm]`.** A static method with a C# body and `[InlineAsm("68020 code", Ppc = "PowerPC code")]` becomes one GCC extended asm
statement on a target with code for its CPU (m68k: the constructor argument; os4/morphos: `Ppc`), under `#if defined(__mc68000__)` /
`#if defined(__PPC__)` with the C# body in the `#else` branch. Everywhere else (host, sdl, AROS x86-64, PowerPC without `Ppc`) the C#
body is the method, so it is required (an `extern` one is `ES0099`). Operands, kept minimal: the result is `%[result]` (`%0`), an
early-clobber output register; each parameter is `%[name]` (`%1`, ...), an input register the code must not change. Integers up to 32
bits, chars and enums go in data registers (`d` / `r`), pointers in address registers (`a` / `b`). `cc` and `memory` are always
clobbered, the statement is `volatile`; extra registers are named in `Clobbers` (m68k) or `PpcClobbers`. `ES0099` for: instance or
generic methods, ref parameters, 64-bit, float, bool, struct or class operands, a parameter named `result`, `[InlineAsm]` together with
`[Interrupt]`.

**`[Interrupt]`.** A static method `void M(void* data)` (or no parameter, or an `int`/`uint` result) is emitted as usual plus
`M_isr(void *data)`, a C function returning an int32 (0 for a void method). `&M` (a C# function pointer, only allowed for `[Interrupt]`
methods; any other `&Method` is `ES0099`) is the server address: on m68k a small assembly entry at the end of the file that pushes
is_Data from a1, calls `M_isr` and does `tst.l d0` so the Z flag matches d0 (a void server returns 0 and the chain goes on); the C
function keeps d2-d7/a2-a6 as exec wants. On AROS the address is `M_isr` itself (AROS calls servers as C functions with is_Data first).
sdl gives `ES0099` with a message. PowerPC (issue #200, see its section): on MorphOS the address is a 68k-callable gate, on
AmigaOS 4 a native server (until #200 PowerPC gave `ES0099` too). C# `volatile` on a static field is now `volatile` in C.

**`Interrupts` (platform).** `Interrupts.AddVBlank(&M, data)` puts up to 4 servers on exec's INTB_VERTB chain (AddIntServer, nodes of
`struct Interrupt` in one MEMF_PUBLIC|MEMF_CLEAR block, NT_INTERRUPT, priority 0, name "E# VBlank"); `RemoveVBlank(id)` takes one off;
an `[AtExit]` method takes the rest off and frees the block after Main returns (also after an index-out-of-range or out-of-memory exit, which runs the [AtExit] methods first; not after a crash: then the server stays on the
chain pointing at freed code). On the dotnet host each `Frame.WaitVBlank` runs the servers once. Amiga-only on sdl (`ES0102`). The
offsets come from `tools/BindGen/structs.txt` (re-measured with `layouts.sh`: m68k node 22 bytes, AROS 48).

Verified:
- Unit tests: `CEmitterAsmTests` (19): the m68k and PowerPC asm text and constraints, the C# fallback compiled with host gcc and run
  (the asm is under `#if defined(__mc68000__)`, so the host takes the `#else`), no asm on AROS, the `ES0099` cases, the m68k server entry
  text, and the server functions called through their address with host gcc as AROS would (is_Data passed, 0 returned for void).
- A1200, Kickstart 3.1 (40.069) in FS-UAE, `esharp test samples/interrupts --target m68k` (amigadev m68k image): host 14 ok, Amiga 14 ok,
  "Host and Amiga agree on every check"; both servers counted 25 in 25 frames, a removed server stopped, the program exits cleanly with
  the second server removed by `[AtExit]`. The disassembly shows the `swap` and the entry (`move.l a1,-(sp)`, `jsr`, `tst.l d0`, `rts`).
- Hosted AROS x86-64 (nightly 20261106): the same 14 ok (25 and 25), no traps.
- AmigaOS 4.1 in the QEMU VM (`run --target os4`): the 6 inline asm checks pass with the PowerPC code (`rotlwi`, `add`/`stw` seen in the
  disassembly); the interrupt part was compiled out there (`#if !SDL && !PPC`) until issue #200: now 14 ok on AmigaOS 4 and MorphOS in
  their VMs (see the issue #200 section).
- sdl (`run --target sdl --headless`): the 6 checks pass with the C# bodies.

Not verified: real hardware, `[Interrupt]` with other chains than INTB_VERTB (only `&M` and exec's AddIntServer are
needed for them, but nothing was run), the server's stack use on a busy system, and the old-Kickstart rule that a VERTB server must
leave a0 = $dff000 (not needed from Kickstart 3.1; not done).

## C names of E# types (samples/names, issues #39 and #12)

Every E# class, struct, interface and enum, in user code and in the embedded Runtime/Platform sources, is named in C
`Es_` + namespace + type, joined with `_`: `CardsDemo.Board` is `Es_CardsDemo_Board`, `ESharp.Platform.Dos` is
`Es_ESharp_Platform_Dos`, a nested type adds its containing types, a type in the global namespace is `Es_Board`.
Functions, static fields, enum members, constructors (`_new`), class tables (`_vt`, `_cvt`, `_alloc`) and interface
thunks start with that name. Inside longer names (overloads, `ES_Span_`/`ES_Tuple_` typedefs, generic copies such as
`Box__NamesSample_Left_Point`) a type is written with its namespace but without the prefix. No identifier in the
m68k toolchain's NDK/libnix headers or in the AROS SDK headers starts with `Es_` (checked with grep in both images); the
emitter's own helpers keep `es_` (library bases, runtime functions) and `ES_` (spans, tuples, delegates, type ids).
Delegate types were already structural (`ES_Wfn_N`). `[AmigaLib]` and `[Native]` functions keep their system names.

`samples/names` declares classes `Window`, `Gadget`, `Screen`, `Node`, `List`, `Menu`, `Image`, `Task`, `Message`
(with inheritance, a virtual member, an interface and a static field), a struct `Rectangle`, an enum `Border`, a
delegate `Hook`, and `Item`, `Point` and `Tools` twice, in `NamesSample.Left` and `NamesSample.Right` (also through a
generic struct over both `Point`s). It calls intuition's `CurrentTime`, so `proto/intuition.h` is included.

Verified:
- 186 unit tests pass. They include the sample compiled to C with `AMIGA` defined and built with host gcc against a
  stand-in `proto/intuition.h` that declares those structs, the sample on the host, same-named classes in two
  namespaces, and the ES0099 for names that meet.
- `--target m68k` and `--target aros` builds against the real headers. The same C with the old, unprefixed names
  fails in m68k-amigaos-gcc (redefinition of `struct Rectangle`, `struct Node`, `struct List`, `struct Screen`, ...).
- A1200, Kickstart 3.1 (40.069) in FS-UAE: 12 ok, no FAIL.
- Hosted AROS (nightly 20261106): 12 ok, no FAIL, no traps.
- Regression on the A1200 / 3.1: inherit 24 ok, cards 15 ok (with the scripted click, guess and quit).
- The hardware pack builds with `names` (all 22 programs build for m68k with the new names).

Not verified:
- OS4 and MorphOS builds of the sample, real hardware.
- The other samples on the emulator after the rename (only inherit and cards were re-run); they pass as host-gcc and
  dotnet unit tests.

## Keyboard text: keymap.library (samples/keys)

`Keys.Char(rawKey, qualifier)` turns an Amiga raw key code into the character it types with the user's keymap (keymap.library `MapRawKey`), so text follows the keyboard the user has rather than a US layout. Characters are ISO-8859-1 codes; 0 means the key types no single character (cursor and function keys send escape sequences, modifier keys, key releases, a dead key waiting for the next key). `Keys.Find(ch)` goes the other way (`MapANSI`): the raw key and qualifier that type a character. The qualifier bits (`Keys.Shift`, `CapsLock`, `Control`, `Alt`, `LeftAmiga`, `RightAmiga`, `Repeat`) are measured from the headers. `Input` now also gives `LastChar` and `LastQualifier` for the last key pressed in the `Video` window. They are mapped while the IDCMP message is still held, with its previous-keys data, so dead keys can combine. keymap.library is opened on first use through its own `[LibraryBase]`, and closed by `Video.Close` or `Keys.Close`. On the host a fixed US layout is used, and `Input.HostKey(code, qualifier)` feeds a key with modifiers. `esharp run --input` takes `key 50+38` to hold keys (here Shift) while the last one is pressed.

Verified:
- 150 unit tests pass. They include the sample on the host, `LastChar`, `LastQualifier` and `Find` on the host, and the m68k C output (`KeymapBase` renamed, `MapRawKey` and `MapANSI` called).
- A1200, Kickstart 3.1 (40.069) in FS-UAE: all 8 checks pass on the ROM's default (US) keymap: letter, shift, Caps Lock, space, return, escape, backspace, cursor up, key release, and `Find` both ways. A scripted A (`--input "click 400,300;key 38"`) gives raw key 32 and character 97. Shift+A (`key 50+38`) gives qualifier 0x8001 and character 65. Both run through the real IDCMP path.
- Hosted AROS (nightly 20261106): the 8 checks pass, with no traps.
- Regression on the A1200: cards still 15 ok with scripted play (Escape quits). The hardware pack builds with keys in it (20 programs).

Not verified:
- Other keymaps and dead keys. Only the default US keymap was run: no `SetMap` to a German or French keymap, and no dead-key combination.
- Scripted keys on hosted AROS. The XTEST key reached nothing there (the mouse clicks do work for cards); the reason was not looked into.
- Real hardware, AmigaOS 4 and MorphOS.
- The full hardware pack was not re-run.

## Library versions and tag lists (issue #17: `[RequiresLib]` and `TagList`)

**ES0101 now has an opt-in.** A call to an extern binding whose `[Since(n)]` is above the target's library version is error ES0101. The versions come from one table, `ESharp.Analyzers.LibraryVersions`: m68k (AmigaOS 3.x) 40 (Kickstart 3.1), AROS 51 (the highest in its 9.1 headers); os4, morphos and sdl are not checked (their library versions are not verified, or there are no Amiga libraries). To use a newer function on purpose, mark the code `[RequiresLib("graphics", 41)]` (method, class/struct, or `[assembly: RequiresLib(...)]`; `"graphics.library"` also works; may be repeated for several libraries). It silences ES0101 for calls to that library whose Since is at most the stated version. It does not open anything: the program must make the promise true, for example `Exec.OpenLibrary("graphics.library", 41)` and an early return on null (the compiler cannot raise the version that the startup code opens a library with). The check applies to user code only; the platform gates its own calls. A `[RequiresLib]` on a local function does not cover its caller.

**`TagList`** (`ESharp.Platform`, in Tags.cs) is a tag list with its own storage: a struct local with room for 15 tag/value pairs and TAG_DONE, so building one needs no array, no `fixed` and no capacity number: `TagList t = new TagList(); t.Add(Intuition.SA_Width, 320); nuint* list = t.End();` (`End` returns null if more than 15 pairs were added; the pointer is valid while the local lives). `TagWriter` stays for lists in caller-owned memory. Video (screen, window, RTG and mode-id lists), Joystick, `Asl.PickFile`, and the GadTools window and gadget lists in Gui now use `TagList` (behaviour unchanged). The user samples (asl, gui, fonts) build no tag lists themselves: they go through these wrappers. Not done: typed tag names (tags are still `uint` constants, a wrong value type is not caught) and tags for further libraries.

Verified:
- 353 unit tests pass, 1 skipped (the OS4 VM test): new are 8 `[RequiresLib]` cases (method, long library name, higher version, type; local function, too low a version, another library, none: ES0101), assembly-level opt-in, the version table, and a host-gcc run of `TagList` (layout, negative values, 15 pairs fit, the 16th gives null, TAG_DONE after the last pair).
- A1200, Kickstart 3.1 (40.069) in FS-UAE: `esharp run` gui 7 ok (the AGENTS.md input line), fonts 7 ok (no Libs:), screen and cards finished with their last lines ok (only the tail of the output was looked at); with the Workbench 3.1 disk as `LIBS:` (the hand-written config described above): asl 3 ok, with `RAM:asl-open` the scripted mouse gives "result: picked RAM:asl-open" and "result: cancelled" (the file requester is built with `TagList`), fonts with the Fonts disk 10 ok, no FAIL (ruby 12 opens, height 12).
- Hosted AROS x86-64 (nightly 20261106, `--target aros`): gui 7 ok (click Hello, then the close gadget), asl 3 ok, and with `RAM:asl-open` the requester appears on screen with its title and drawer RAM: (64-bit tag slots) and Cancel gives "result: cancelled", screen 17 ok, cards 16 ok, controls ok; no traps.
- `--target os4` builds gui, asl and cards; `--target sdl` runs cards (20 ok) and `esharp test samples/language` (78 ok); host `esharp test samples/gui` 7 ok.

Not verified: os4 in the VM and MorphOS for this change (`--target morphos` fails to compile gui, asl and cards with pointer-type errors, including in code this change does not touch; not investigated), real hardware, `[RequiresLib]` with a binding that really needs a newer library than 3.1 (checked with test bindings only: no shipped binding has Since above 40), and a `TagList` with more than 15 pairs on a target (host-gcc only).

## Fonts, IFF files and the file requester: diskfont, iffparse and asl (samples/fonts, iff, asl; part of issue #17)

All three libraries are on the Workbench disk (`Libs:`), not in ROM, so each wrapper uses its own `[LibraryBase]` and starts cleanly without the library: `Open()` / `DiskFontsAvailable` return false and the sample prints that it is not installed.

- **`Fonts.Open(name, size)`** returns a `FontHandle` (`IsOpen`, `Height`, `Width`, `Baseline`). With diskfont.library available it calls `OpenDiskFont` (memory and ROM first, then `FONTS:`; exact size preferred, else the closest, so check `Height`); graphics `OpenFont` alone returns the closest size in memory, so without the library only an exact size counts (ROM topaz 8 still opens). `Fonts.Draw(font, text, x, y, color)` and `Fonts.TextWidth` use the `Video` window's rastport (`SetFont`, `Move`, `Text`), so a font is usable by drawing code as long as a `Video` screen is open; the built-in `Font` class is unchanged. `Fonts.Close(ref font)` and `Fonts.Close()` (the library). Host (same rule): topaz 8 and 9 plus `Fonts.HostAdd`, `Fonts.HostDiskFonts = false` for the missing-library path; text is drawn with the built-in 5x7 font.
- **`Iff`** (since #155 also E# code, see "IFF in E#"; this section is how the iffparse path was verified) writes and reads one FORM: `Iff.Create(path, Iff.Id("ESHP"))`, then `BeginChunk` / `Write` / `EndChunk` (or `WriteChunk`) and `Finish()`; `Iff.OpenRead(path)` gives `FormType`, and `Next()` steps through the chunks (`ChunkId`, `ChunkSize`) with `Read(buffer, max)`. It uses iffparse in raw-step mode on a dos file (`InitIFFasDOS`), so sizes are patched and pad bytes written by the library. Host: the same file format written and read with plain .NET (a unit test checks the byte layout), `Iff.HostAvailable = false` for the missing-library path. Only a FORM at the top level and flat chunks (no nested FORM/LIST/CAT, no property or collection chunks).
- **`Asl.PickFile(title, drawer)`** shows asl.library's file requester (on the `Video` screen if one is open, else the default public screen) and returns the path (drawer and file joined) or null on Cancel or a missing library; the string is valid until the next call. `Asl.CanAllocate()` allocates and frees a requester. Host: `Asl.HostPick` is the answer, `Asl.HostAvailable = false` for the missing-library path.

The samples print `ok` / `FAIL`. `samples/asl` only opens the requester if `RAM:asl-open` exists (so an unattended run does not wait for a click); `RunAll` in the hardware pack creates it and deletes it afterwards.

Layout and bindings: `TextAttr`, `TextFont`, `IFFHandle.iff_Stream`, `ContextNode`, `FileRequester`, the ASL tags, `ID_FORM`, the IFF constants and error codes are in `tools/BindGen/structs.txt`, measured into Layout.g.cs for m68k and AROS x86-64. `bindgen check <fd dir>`: 35 declarations, 0 problems. See BINDINGS_SPIKE.md.

Verified:
- 189 unit tests pass (host runs of the three samples with the library present and missing, the IFF byte layout, and the m68k C output of each sample with its private library base).
- A1200, Kickstart 3.1 (40.069) in FS-UAE, DH0 holding the program, DF0 the Workbench 3.1 disk (read-only, in place) with `Assign LIBS: DF0:Libs ADD`, `C:` assigned the same way, `ENV:` assigned to a RAM: drawer (asl and diskfont otherwise raise a "Please insert volume ENV" requester), and for disk fonts the Fonts disk (Disk 6 of 6, read-only) in DF1 with `Assign FONTS: DF1: ADD`:
  - `iff` with LIBS:: 10 ok, no FAIL (write, read back, three chunks including an odd-sized one and a chunk written in two pieces). Without LIBS:: "iffparse.library is not installed: nothing to do".
  - `fonts` with LIBS: and the Fonts disk: 10 ok, no FAIL; `ruby 12` opened from FONTS: with height 12, width 11, baseline 8, and the screenshot shows topaz 8 and the ruby text. With LIBS: and no Fonts disk: 8 ok ("no ruby font in FONTS:"). Without LIBS: 7 ok ("diskfont.library is not installed: disk fonts skipped"); topaz 8 still opens.
  - `asl` with LIBS:: 3 ok (library opens, requester allocated and freed twice); without the flag file it stops there. With `RAM:asl-open` and the scripted mouse (`click 400,300;rel -100,-161;press;rel -8,274;press`: pick the listed file, then OK): "result: picked RAM:asl-open". Cancel (`click 400,300;rel 0,130;rel 300,0;press`): "result: cancelled". Screenshots show the requester titled "E# file requester" on the sample's screen, drawer RAM:. Without LIBS:: "asl.library is not installed: nothing to do".
- Hosted AROS x86-64 (nightly 20261106, `--target aros`): `iff` 10 ok (so the 64-bit `IFFHandle` and `ContextNode` offsets are right), `fonts` 8 ok (no disk font in that archive's FONTS:, `diskfont.library` opens), `asl` allocate/free 3 ok; with the flag file created in the startup sequence, a click on Cancel gives "result: cancelled" and a click on the listed file then Ok gives "result: picked RAM:asl-open". No traps.
- The hardware pack builds with fonts, iff and asl in it (24 programs).

Not verified:
- A disk font from a real hard-disk `FONTS:` (the Fonts disk in DF1 was used), other font names or sizes than ruby 12, proportional or outline (`.otag`, bullet) fonts, and the font style flags.
- `RunAll` itself with the three new entries (each sample was run on its own).
- Reading IFF files written by other programs (ILBM, 8SVX), nested FORM, LIST, CAT, `PropChunk` and `StopChunk`, the clipboard, an IFF file larger than a few hundred bytes, and a write to a full disk.
- Other ASL requesters (font, screen mode), the extra tags (patterns, multi-select, save mode), and a requester when no public screen exists and no `Video` screen is open.
- A keyboard or mouse click on a real machine, real hardware, AmigaOS 4 and MorphOS. The XTEST mouse positions above are specific to that FS-UAE window (the relative-move scale was about 0.89 Amiga pixels per unit).
- `esharp run` cannot mount the Workbench disk: the Workbench-disk runs used a hand-written FS-UAE config and startup-sequence (the same way as for `controls`), not the CLI.

## FS-UAE debugger trial (issue #14)

Tried the debugger built into FS-UAE 3.2.35 (A1200, Kickstart 3.1, headless under Xvfb, `samples/hello`); recipe and findings in [DEBUGGING.md](DEBUGGING.md#fs-uae-debugger-trial). Verdict: **adopt as a manual recipe**, no `esharp` integration. Verified: `console_debugger = 1` plus the F12+D hot key (sent with XTEST) enters the debugger, its prompt is on FS-UAE's stdin/stdout (needs a pty), and registers (`r`), memory (`m`), disassembly (`d`), breakpoints (`f <addr>`, `g`) and single-step (`t`) work. A breakpoint at the `_main` address (`nm` offset 0xfe plus the load base 0x1B1B8, found through a breakpoint on dos `PutStr`) hit on the first instruction of the E# program, in two separate runs. Not working: `fp "<name>"`, memory search `s`, `T`. Not verified: `w`/`z`/`fi`, programs other than hello, other ROMs, real hardware, any `esharp run` flag (none was added).

## Serial trace and `esharp addr` (samples/trace, docs/DEBUGGING.md; issue #14)

`Trace.Write/Line/Value` (src/ESharp.Platform/Trace.cs) write to the serial port through exec `RawIOInit`/`RawPutChar` (called by vector, LVO -504/-516: they are in no m68k NDK header; the C prelude has the stubs) and to standard error on the host. They are `[Conditional("TRACE")]`: the emitter drops such call statements, and what only they reach, unless the build has `--trace` or `--debug`. `esharp run --serial <file>` (headless) points FS-UAE's `serial_port` at a file and prints it after the run. `esharp addr <exe|dir> <hunk> <hex offset> --docker <image>` maps a hunk-0 offset to the C# file, line and C function using `<name>.o`, which every m68k build now also writes (the same C with `-g -c`, read with `m68k-amigaos-objdump --dwarf=decodedline`).
Verified: 213 unit tests pass, including the trace sample on the host (stderr text), the C with and without `TRACE` (calls and `Trace` functions gone without it; the sample builds and runs with host gcc both ways), and `esharp addr` on a real m68k build in the docker image (addresses of `Square` and `Main` from the exe's symbols map to lines in those functions, and the first statement of Main to its line). Run in FS-UAE (A1200, Kickstart 3.1 40.069, `--serial`): the nine trace lines arrive in the file in order, and `samples/trace` without `--trace` writes nothing and its exe is 1 KB smaller. Run on hosted AROS (20261106 nightly, x86-64): the nine lines reach the bootstrap output (`aros-hosted.sh trace --log`). A deliberate zero divide on KS 3.1 gives the "Software Failure ... error #80000005" requester with no PC, so no address was taken from a real crash.
Not verified: real hardware (serial cable, baud rate; the vectors are as I know them from the exec autodocs/fd layout, and they work in FS-UAE with the real 3.1 ROM and on AROS), a hunk offset from a real crash (needs SegTracker/Enforcer, not tried), `esharp addr` for optimised code on a statement boundary, MorphOS real hardware (in the VM the trace uses `RawPutChar` and Trace.Where gives hunk and offset, see the issue #213 section; os4 now uses `DebugPrintF`, see "AmigaOS 4.1 VM runs"). The platform/runtime code has no `#line`, so an address in it is reported as runtime code without a source line. (AROS, os4 and any hunk layout: see the issue #126 section.)

## GadTools windows (samples/gui, issue #19, first milestone)

`GtWindow` opens a window on the default public screen (Workbench) with GadTools gadgets, stacked in one column. Gadgets: `GtString { Label, MaxChars, Text }`, `GtButton { Label }`, `GtText { Label, Text }` (copied text: `GTTX_CopyText`, so an interpolated string is fine), all from a `GtGadget` base. `win.Add(gadget)` (up to 16), `win.Open()`, then either a pull loop, `GuiEvent e = win.Wait()` (`e.Kind` is `Close`, `Clicked` for a button or `Changed` for a string gadget accepted with Return; `e.Source` is the gadget), or `win.Run(handler)` with a class implementing `IGuiHandler` (`Clicked(g)`, `Changed(g)`), which loops until the close gadget. `win.Close()` releases in order (CloseWindow, FreeGadgets, FreeVisualInfo, UnlockPubScreen, then the library) and frees the gadget objects that were added; the window object itself is freed by the program (`Heap.Free(ref win)`). Layout follows the screen font: each row is the font height plus 6, the label column is as wide as the longest label times the font's width, and the window's inner height is computed from the row count. Events go through `GT_GetIMsg` / `GT_ReplyIMsg`; refresh messages are handled inside `Wait` (`GT_BeginRefresh` / `GT_EndRefresh`). `GtString.Text` reads the live gadget (`GT_GetGadgetAttrsA`, v39) so it includes what the user typed; the string stays valid until the gadget is edited. Labels and the title are copied into memory the window owns. gadtools.library is opened (v39) by the first window and closed with the last, through its own `[LibraryBase]`.

Host: nothing is shown. `win.HostClick(gadget)` (a button click, or Return in a string gadget), `win.HostType(stringGadget, text)` and `win.HostClose()` queue what a person would do; `Wait()` returns `Close` when the queue is empty so a loop cannot hang; `GtWindow.HostCanOpen = false` makes `Open()` fail. One window at a time.

Not in this milestone, by decision: menus, BOOPSI, MUI, GadTools/Intuition callback hooks, typed tags, keyboard shortcuts (an underscore in a label is shown as is), other gadget kinds, window resizing or a layout other than one column. Gadgets can be added only before `Open()`. Subclassing `GtWindow` came later (issue #42, see "Classes derived from platform classes").

Bindings added: gadtools `CreateGadgetA`, `FreeGadgets`, `GT_SetGadgetAttrsA`, `GT_GetIMsg`, `GT_ReplyIMsg`, `GT_RefreshWindow`, `GT_BeginRefresh`, `GT_EndRefresh`, `CreateContext`, `GetVisualInfoA`, `FreeVisualInfo`, `GT_GetGadgetAttrsA` (v39; in the fd file it sits after six reserved slots, vector -174); intuition `LockPubScreen`, `UnlockPubScreen`; exec `WaitPort`. Vectors are from the fd files (computed from the `##bias` and `##private` lines); `bindgen check` against the AROS include dir did not cover gadtools (that include dir has no gadtools headers, so it checked 39 declarations and only the old `alib.BeginIO` note remains); `bindgen compare ... gadtools` shows only the two v47 functions (`SetDesignFontA`, `ScaleGadgetRectA`) that AROS lacks. `NewGadget`, `Screen` border and font, `Gadget.GadgetID` offsets, the `*_KIND`, `GT*`, `WA_*` and `IDCMP_*` values are in `structs.txt`, measured into Layout.g.cs for m68k and AROS x86-64 (`NewGadget` is packed on m68k: 30 bytes, `ng_Flags` at 18).

`LockPubScreen(NULL)` in the `esharp run` setup (Kickstart 3.1 ROM, no Workbench disk): it returns a screen titled "Workbench Screen", so no Workbench-disk setup is needed.

Verified:
- 211 unit tests pass (6 new): the sample on the host fake, the fake's queue and `IGuiHandler` dispatch, and the m68k and AROS C output (private `GadToolsBase`, `GT_GetIMsg`/`GT_ReplyIMsg`, close order CloseWindow, FreeGadgets, FreeVisualInfo, UnlockPubScreen), and `win.Run(handler)` emitted for m68k and AROS (the sample itself uses the pull loop, so `Run` is checked as generated C, not run on a target).
- A1200, Kickstart 3.1 (40.069) in FS-UAE, no Workbench disk: the window opens on the "Workbench Screen" (screenshots looked at: three rows, Name / Hello / Reply, topaz 8). `--input "click 400,300;rel -96,-100;press;rel -72,-63;rel -42,-20;press"` (Hello, then the close gadget; these moves were recorded before the exact `--input rel` fix in f76a167, which no longer drops the remainder of each step, so today the close gadget needs `rel -28,-10`, see "Classes derived from platform classes") printed `ok` for each step (window opens, default name read back, Hello clicked, "reply: Hello, Amiga!", a click arrived, the reply is Hello, Amiga!, the close gadget arrived, the window is freed) and exited cleanly. A screenshot after the Hello click shows "Hello, Amiga!" in the Reply field.
- Hosted AROS x86-64 (nightly 20261106, `--target aros`): the same output with `click 208,74;click 47,37`, 0 traps, and a screenshot after the click shows the reply. So the 64-bit `NewGadget` offsets are right.

Not verified:
- Typing into the string gadget (keys do not reach hosted AROS; on FS-UAE no key script was run for this sample). The default name is what proves the round trip.
- Real hardware, a Workbench disk setup (other fonts than topaz 8, a taller screen font, a different screen than Workbench), AmigaOS 4 and MorphOS (only the compiler targets exist; the sample was not built for them), several windows at once, a window that is covered and refreshed (`GT_BeginRefresh` path not exercised), `Run(handler)` on a real target (host only).
- Emitter limits seen on the way (string `==` compared addresses, `x!` was copied into the C, base/derived compares warned in gcc) are fixed (issue #49, see its section above); the sample now uses `==` on strings and builds without gcc warnings for m68k. The fixed sample was built for m68k but not re-run in FS-UAE.

## Classes derived from platform classes (samples/guiclass, issue #42)

A class of the program may derive from a platform class that is marked `[Extensible]` (new attribute in `ESharp`, src/ESharp.Runtime/Attributes.cs) and override its virtual members: `public sealed class Greeter : GtWindow { public Greeter() : base() { Title = ...; Add(...); } protected override void OnClicked(GtGadget g) { ... } }`. `GtWindow` is the only class marked so far. Every other library class (`GtGadget`, `GtButton`, `GtString`, `GtText`, and .NET's) is still rejected as a base class with ES0007, whose message now says the class is not `[Extensible]`. The rule is the same in `esharp build`, where the platform is parsed as source together with the program, and in the IDE, where `ESharp.Platform` is a referenced assembly (metadata). The analyzer treats a type as E# library code if it comes from the ESharp.Platform / ESharp.Runtime assemblies or is declared in the `ESharp` / `ESharp.Platform` namespaces, and reads the attribute from source and metadata alike.

`GtWindow` gained hooks and a loop for them, and the existing API is unchanged (`Wait()`, `Run(IGuiHandler)`): `protected virtual void OnClicked(GtGadget)`, `protected virtual void OnChanged(GtGadget)` (both do nothing by default), `protected virtual bool OnCloseRequest()` (true by default; false keeps the window open), `public void Run()` (waits and dispatches until a close request is accepted; it also returns on a window that is not open, and on the host when the fake queue is empty, so a refusing hook cannot hang it), and `public bool Dispatch(GuiEvent e)` (hands one event to the hooks, so a pull loop can use them too; false for an accepted close; the event should come from this window's own `Wait()`, it is not checked). Since `GtWindow` now has virtual members, its objects carry a class-table pointer (one word) like any other polymorphic class. Constructors chain into the platform constructor (`: base()` or implicitly, also through a derived class with no constructor of its own). `is`/`as` work from `GtWindow` to the derived class. Ownership is unchanged: `Close()` releases the system objects and frees the added gadgets; the program frees the window object (`Heap.Free`, also through a `GtWindow` variable). Anything else the derived class owns, it frees itself before that, because `Heap.Free` does not call a destructor.

Emitter fix needed for this: a class constructor's chained constructor (`: base(...)`, `: this(...)` or the implicit parameterless base one) is now marked reachable. Before, library code was emitted only when an expression named it, so the derived constructor called a `GtWindow_new_init` that was never emitted (a link error, never a miscompile).

Verified:
- `dotnet test`: 518 tests, 516 passed, 2 skipped (the SDK-backed BindGen ones), 0 failed. 13 of them are new (tests/ESharp.Compiler.Tests/PlatformSubclassTests.cs). A program with a two-level hierarchy over `GtWindow` (overrides called from platform code through `Dispatch`, `base.` calls, a refused and an accepted close, `is`/`as` across the library boundary, a class with no constructor, freeing through the base type) is compiled to C for the Amiga build of the platform and run with host gcc under ASan/UBSan/LSan. The same source, compiled by dotnet against the host platform assembly, gives the same `all ok`. The sample is built for m68k, AROS and os4 with the overrides in the class table, and runs on the host fake. Analyzer tests cover a library base without `[Extensible]` (ES0007, in the compiler and with ESharp.Platform loaded as metadata the way the IDE does), `GtWindow` as a metadata base (accepted), a .NET base (still ES0007), `class W : GtWindow` on sdl (ES0102), a program declared in the `ESharp` or `ESharp.Platform` namespace with its own hierarchy (accepted and run; library classes are recognised by their source path, `<esharp-lib>/Runtime/` and `<esharp-lib>/Platform/`, which the compiler passes to the analyzer as an option, or by their assembly in the IDE, never by namespace), and an implicit base constructor whose parameters are all optional (ES0099: the emitter would not run it).
- A1200, Kickstart 3.1 (40.069) in FS-UAE: `esharp run samples/guiclass --headless --model A1200 --kickstart <rom> --input "click 400,300;rel -96,-100;press;rel -72,-63;rel -28,-10;press"` printed 8 `ok` lines and no `FAIL`, including "reply: Hello, Amiga!" from the overridden `OnClicked` and the close through `OnCloseRequest`. The close-gadget move documented for samples/gui (`rel -42,-20`) was found by screenshot before f76a167 (2026-11-13), which made `--input rel` move exactly instead of dropping the remainder of each step; since then the same chain lands 23 pixels left of and 9 above the close gadget, so `samples/gui` on main also stopped after the Hello click. Nothing in the GUI code changed. With `rel -28,-10`, found by screenshot, `samples/gui` gives its 7 `ok` lines again; AGENTS.md has the new moves. The cards and rummy moves in AGENTS.md (`rel -80,50`, `rel 16,-80`) were re-run after that fix and still hit: cards clicked (80,145), the Higher button, and made a guess; rummy clicked (128,80), the stock (28 `ok`, no `FAIL`).
- AmigaOS 4.1 in the QEMU VM (`--target os4`, `--input "click 208,101;click 57,45"`, the samples/gui coordinates): the same 8 `ok` lines, no `FAIL`.
- No regressions on the A1200 / 3.1 (`esharp test --target m68k`): inherit 24, objects 21, closures 20 `ok` on both host and Amiga, and they agree.

Hardware pack: rebuilt with this change (`tools/hwpack/build.sh esharp-amiga-toolchain`, 37 programs plus Summary, guiclass not added): `obj/hwtest.adf` 802 KB used, 78 KB free, so it still fits one floppy; `gui` grew from 17200 to 17256 bytes (the class table and the three default hooks).

Not verified: hosted AROS and MorphOS runs of guiclass (AROS only as generated C), real hardware (not added to the hardware pack), sdl (Gui is Amiga-only there), typing into the string gadget on a target (`OnChanged` runs only on the host and in the C test), and `new` hiding of platform members in a derived class.

## BOOPSI core and hooks (samples/boopsi, issue #40 part 1)

The BOOPSI layer under the MUI wrappers (decisions of #19: GadTools, then this core, then MUI; pull loop plus handlers; the owner frees the tree). MUI itself is part 2, see "MUI wrappers".

**Bindings** (facts only: names, vectors from the classic fd files, `bindgen gen ... intuition utility --check src/ESharp.Platform` reports 0 problems): intuition `NewObjectA`, `DisposeObject`, `SetAttrsA`, `GetAttr`, `SetGadgetAttrsA`, `AddGList`, `RemoveGList`, `RefreshGList`, `DrawImage`, `GetScreenDrawInfo`, `FreeScreenDrawInfo`; utility `CallHookPkt`. `DoMethodA` is no library vector, so it is an emitter-defined `[Native]` (`es_domethod`): amiga.lib on m68k, `IDoMethodA` on AmigaOS 4, the SDK macro on MorphOS, and on AROS a call of the class dispatcher whose class pointer is found once at run time (see below). Tag values, method numbers and the `struct Hook` and `Window` border offsets are measured into Layout.g.cs (`tools/BindGen/structs.txt`).

**Typed attributes.** `IntAttr`, `BoolAttr`, `StrAttr`, `PtrAttr`, `ObjAttr`, `HookAttr` (a tag number with its value type) and catalogues `Ga`, `Pga`, `Stringa`, `Ica`, `Ia`, `Om` for the ROM classes, so `obj.Set(Pga.Top, 30)` takes an int and `obj.Set(Ga.Text, "x")` a string; a wrong value type does not compile. `SetRaw`/`TryGetRaw`/`InitRaw` take any tag.

**`BoopsiObject`** (a public class by name): `Init(attr, value)` collects up to 13 starting attributes (strings are copied and owned by the object; a window adds `GA_DrawInfo` and, if missing, `GA_ID`; a refused `Init`, also a hook without memory, makes `Create` fail rather than make the object without it), `Create()` (NewObjectA; false for an unknown class), `Set`/`Get` (SetGadgetAttrsA plus a refresh when the gadget is in an open window, else SetAttrsA; GetAttr), `DoMethod(id, a, b)` / `DoMethodMsg(msg)` (message slots are pointer sized, as AROS x86-64 wants), `Address`, `BoopsiObject.Live` (system objects made and not yet disposed). **Ownership:** one owner per object, recorded in the object (`HasOwner`). A gadget or image given to a `BoopsiWindow` belongs to the window, which disposes and frees it in `Close()`. `Keep(child)` / `Keep(hook)` make an object the owner of another object (the frame image of a button: a gadget does not dispose its `GA_Image`) or a hook, disposed right after it; a second owner (another object or a window) and a cycle (`a.Keep(b)` when `b` owns `a`, also further up) are refused. Everything else: `Dispose()` then `Heap.Free`. `Dispose` of a gadget still in an open window takes it out first, and `Dispose` of a kept object or hook by the program takes it off its owner's list (the program frees it then). A `Set` of a string attribute frees the copies made for that attribute's earlier values only when the attribute reads back (GetAttr) as the new copy or as the object's own memory (strgclass copies its text); a class that ignores the new value or cannot report it keeps every copy until `Dispose` (`StringCopies` shows the count). A refused `Init` of any kind (too many, an object attribute that is not created yet, a string that could not be copied, a hook without memory) makes `Create` fail. A `Notify` event (`Action<BoopsiEvent>`, a heap-closure event from #83) is raised for the object's window events; `Dispose` drops its handlers.

**`BoopsiWindow`** (`[Extensible]`, a sibling of `GtWindow`): `Open()` on the default public screen (WA_NoCareRefresh, smart refresh), `InnerLeft`/`InnerTop` (border sizes for gadget positions), `DrawInfo`, `Add(gadget)` (created on the spot with `GA_DrawInfo` if not yet, then AddGList and RefreshGList; or when the window opens), `AddImage(image)` (DrawImage; images are drawn before gadgets when the window opens, since a frame fills its inside), `Wait()` (IDCMP_GADGETUP by gadget address, IDCMP_IDCMPUPDATE by `GA_ID` with the first changed attribute and its value copied out of the tag list before the reply; a gadget created by the window without a `Ga.Id` gets a free one from 1000 up that no other gadget of the window has or asked for; `Add` refuses a gadget whose id (asked for with `Init`, or of a created gadget) another gadget has or asked for, before anything is created, and the caller still owns a refused gadget; if a gadget cannot be created when the window opens, `Open` fails and nothing stays open; only gadgets that were put into the window are taken out again), `Dispatch(e)` (the gadget's `Notify`, then the virtual `OnGadgetUp`, `OnUpdate`, `OnCloseRequest`), `Run()`, `Close()` (RemoveGList for each gadget, CloseWindow, DisposeObject and Heap.Free of each gadget and image, then FreeScreenDrawInfo and UnlockPubScreen, since gadgets made with `GA_DrawInfo` keep that pointer). `Close()` called from a handler (a Quit button's `Notify`, `OnGadgetUp`) only marks the window; the teardown runs when `Dispatch` returns (false, so `Run` stops), because the gadget whose event is handled is still in use until then. While a close is pending every `Dispatch` returns false, so a `Run` inside a handler stops too. A second `Close()` does nothing. Never free a gadget the window owns from a handler: close the window. Host: `HostRelease`, `HostUpdate`, `HostClose` queue events; the fake object stores what was set (no class behaviour) and knows the 3.1 ROM class names.

**Hooks.** New attribute `[HookEntry]` on a static method `M(void* hook, void* obj, void* msg)` (pointers or nint/nuint; result void, int, uint, nint, nuint or a pointer): `&M` is the h_Entry address. The emitter writes the C function `M_hook(hook, obj, msg)` and per target: m68k an assembly entry at the end of the file (`move.l a1,-(sp); move.l a2,-(sp); move.l a0,-(sp); jsr; lea 12(sp),sp; rts`: the registers become C arguments, d0 is the result, d2-d7/a2-a6 are kept by the C function); MorphOS a `const struct EmulLibEntry` gate (TRAP_LIB) whose function reads REG_A0/A2/A1; AmigaOS 4, AROS x86-64 and the host gcc the C function itself. sdl, wrong parameters or results, instance methods, `[Interrupt]` or `[InlineAsm]` together with it, and no body are `ES0099`. **`Hook`** (platform class) puts a C# delegate behind a `struct Hook`: `new Hook((obj, msg) => ...)` (`HookFunc`, an `[Owned]` parameter, so a capturing lambda becomes a heap closure the hook owns), `Address` for the system, `Call(obj, msg)` (through CallHookPkt, i.e. through the target's entry), `Dispose()` (frees the struct and the closure). One `[HookEntry]` method serves every hook: h_Data holds the Hook object (`Cast.ObjectToPtr` / `Cast.PtrToObject<T>`, new platform-internal emitter intrinsics, plain unchecked casts in C (the host keeps a table and throws on a wrong type); `ES0099` unless the type is a class, not an interface, delegate, array or string). `IsValid` is false for a hook whose struct could not be allocated; `Init`/`Set` refuse such a hook. A small-data m68k build (`-fbaserel`, `-resident`) stops with `#error` in the hook entries, which call C with the caller's a4.

**Rules for code a hook runs** (an edit hook runs on input.device's task: a plain Task with a small stack; the same goes for any `[HookEntry]` method the system calls from another task; written in the `Hook` and `[HookEntry]` docs, nothing checks them yet): no allocation (no `new`, no string interpolation or concatenation, no capturing lambda that becomes a heap closure: the C heap is not safe from two tasks at once, and a failed allocation ends the program on the wrong task); no dos.library (no `Dos.PutStr`, no files: input.device is not a Process); nothing that takes Intuition's locks or waits (no `Set` on a gadget, no refresh, no window or requester); little stack (no LINQ sorts, no big local arrays); nothing that can stop the program (an index out of range, `exit`). Reading and writing fields and captured locals (shared ones `volatile`) and arithmetic are fine; the sample's edit hook only counts keys. On AmigaOS 4 the hook reads the Hook object and its closure frame, which live in the C (newlib) heap, from input.device's task; that works because that memory is shared, and would need a look if the allocator ever moved to MEMF_PRIVATE memory. An analyzer warning for allocation or dos calls inside hook code is a possible follow-up. The design memo of #19 had h_Data point at an interface value "never a closure"; #83 (heap closures with owners) came in between, so the hook owns a delegate instead, as #40 asks.

**Emitter fixes on the way:** an overloaded method with a `string?` parameter had a `?` in its C name (gcc error; now mangled like `string`, also in the monomorphiser); the AROS DoMethod problem: the crosstools AROS SDK reads the class pointer 8 bytes before an object, but the nightly (20261106) aligns `struct _Object` for SMP and keeps it 16 bytes before, so the SDK's `DoMethodA` macro crashed; `es_domethod` now makes one object of a private rootclass subclass at the first call, sees where its known class pointer is (8, 16, 24 or 32 bytes before the object), and calls `CALLHOOKPKT` on the class found there. If the class pointer is in none of those places, DoMethod says so once on the output and returns 0 from then on (it never falls back to the SDK's offset); if the probe could not allocate, it tries again later. The probe runs at the first `BoopsiObject.Create` (on the program's own task), not inside a hook. `esharp run --input` gained `down` and `up` (hold and release the mouse button, for a drag; FS-UAE/XTEST only). `tools/aros-hosted/aros-hosted.sh` gained `--args`.

Second review round: string copies freed only when the object provably no longer points at them, ids checked at `Add` (explicit ids win over automatic ones before `Open`), `Open` fails cleanly, no RemoveGList of a gadget that was never added, nested `Run` stops on a pending close, the last two silent `Init` refusals, the AROS probe moved to `Create`. New test `Set_keeps_string_copies_...`: a fake class that ignores a set of `GA_Text` (the old code freed the copy it still pointed at: a read of freed memory under ASan), strgclass copies freed, `Init(ObjAttr)` with an uncreated object, the reviewer's id probe (both gadgets shown, ids 1001 and 1000, the duplicate refused before Create), a nested `Dispatch` returning false during a pending close.

Review of PR #89 (ownership, Close from a handler, the AROS probe, Cast types, refused starting attributes, string copies, gadget ids, hook rules): fixed as described above; `samples/boopsi` gained a Quit button (closes the window from its own handler), ownership checks (second owner, cycles, dispose down a chain), a refused-attribute check and a string-copy check.

Verified (after the review fixes):
- `dotnet test`: 547 tests, 545 passed, 2 skipped (the SDK-backed BindGen ones), 0 failed (after the second review round too). `BoopsiTests` (29): the m68k entry and MorphOS gate text; the `[HookEntry]` C functions called through their h_Entry addresses as AROS calls them, with void and negative int results; 10 `ES0099` forms; ES0102 on sdl; `string?` overloads; `Cast` with an interface, a delegate or a string (ES0099/ES0014); a `Hook` with a capturing lambda called through CallHookPkt and freed, under ASan/UBSan/LSan; `Keep` with a second owner, a cycle, a window as second owner, a hook with two owners, and kept objects and hooks disposed by the program (each object disposed once, no leak, under the sanitizers); the AROS `es_domethod` probe with host gcc against a shim that keeps the class 8 or 16 bytes before the object (OM_GET answered) and 48 bytes (not found: one message, DoMethod returns 0, no crash); `samples/boopsi` compiled for the Amiga build of the platform and run with host gcc under the sanitizers against a fake intuition.library: all checks ok, no leak, the Quit handler's Close put off until Dispatch returns (no use after free), and the order remove gadgets, close window, dispose every object (a button before its frame), free DrawInfo, unlock screen; the sample on dotnet with the host fake (WAIT); the sample compiles for m68k, AROS, os4, morphos.
- A1200, Kickstart 3.1 (40.069) in FS-UAE: `esharp test samples/boopsi --target m68k` host 37 ok, Amiga 37 ok, they agree (the lambda hook runs through CallHookPkt and the m68k entry; disassembly checked). Interactive, `run --args WAIT --input "click 400,300;rel -140,-115;press;rel 120,46;press;rel -51,0;down;rel -60,0;up;rel 33,44;press;key 65;key 10;key 11;key 19;key 19;key 36;rel -92,-144;press"`: button click, a page of the slider (45 to 54), a knob drag (13 IDCMPUPDATE events down to 24, matching `Get(Pga.Top)`), " 1200" typed and Return (`text accepted: Amiga 1200`), the edit hook saw 6 keys (it runs on input.device's task), the close gadget; 38 ok, no FAIL. `--input "click 400,300;rel -140,-115;press;rel 95,0;press"`: Hello, then Quit closes the window from its handler; every object disposed, no closure left, all ok. Screenshots looked at: framed Hello and Quit buttons, slider, string gadget in a ridge frame, topaz 8.
- Hosted AROS x86-64 (nightly 20261106, in esharp-aros-hosted): 37 ok, 0 traps; with `--args WAIT --input "click 75,57;click 220,84;click 47,37"`: the click, a slider page (45 to 55) and the close, 38 ok; `--input "click 75,57;click 192,57"`: Hello, then Quit, all ok, 0 traps (keys do not reach hosted AROS, so no typing there).
- AmigaOS 4.1 in the QEMU VM: `esharp test samples/boopsi --target os4` 37 ok, agrees with the host; `run --args WAIT --input "click 74,80;click 220,100;click 200,127;key 64;key 1;key 2;key 10;key 10;key 68;click 57,45"`: click, slider page, "Amiga 1200" accepted, the edit hook saw 6 keys (OS4 calls the hook as a PPC C function), 38 ok.
- MorphOS: builds (with the gate); not run. (samples/gui still does not build for MorphOS, a known older problem.)
- No regressions on the A1200 / 3.1 (before the review fixes, which touch only Boopsi.cs, the Cast intrinsics and the hook entries): closures 20 and inherit 24 (`esharp test`, host and Amiga agree), gui 7 and guiclass 8 ok with the AGENTS.md input lines.
- Hardware pack: `boopsi` in `RunAll` (37 ok expected) and the README (with the by-eye WAIT steps); rebuilt: 38 programs plus Summary, `obj/hwtest.adf` 840 KB used, 39 KB free, so it still fits a floppy (`boopsi` is 34412 bytes). The pack as a whole was not re-run.

Not verified / not done: real hardware; MorphOS runs; custom BOOPSI classes (MakeClass with a C# dispatcher: the `[HookEntry]` entry is what a dispatcher needs, but no class is built here); `groupgclass`/`modelclass`/`icclass` interconnection (ICA_TARGET to another object) and ICA_MAP; images other than frameiclass; gadget refresh after the window is covered (smart refresh, no refresh events asked for); more than 13 starting attributes; several windows; hooks called while the program is in the middle of something that is not reentrant (the hook's closure runs on the caller's task: on input.device for an edit hook).

## MUI wrappers (samples/mui, issue #40 part 2)

MUI on the BOOPSI core. MUI is third-party shareware, so all MUI facts here (class names, attribute and method numbers, special values, message layouts) come from the AROS Zune headers (AROS Public License), and the muimaster.library vectors come from the AROS fd file. Nothing is taken from the MUI distribution, and no MUI header is included on any target.

**Library.** `Mui.Open()` opens muimaster.library version 19 (MUI 3.8) or newer as an optional base. It returns false when MUI is missing, so a program says so and stops (the sample prints `skip: MUI not installed` and exits 0). `Mui.Close()` closes the library only when no MUI object is left. `MuiMaster` (`[LibraryBase("muimaster", ...)]`) declares `MUI_NewObjectA` (-30), `MUI_DisposeObject` (-36), `MUI_RequestA` (-42), `MUI_Error` (-66) and `MUI_MakeObjectA` (-120). `bindgen check <AROS fd dir> src/ESharp.Platform muimaster` gives 5 declarations, 0 problems. The emitter does not include `proto/muimaster.h` for these. It writes the calls itself, by vector, per target:
- m68k: `jsr -N(a6)` with the fd registers.
- AmigaOS 4: the 68k jump table through `IExec->EmulateTags` (the OS4 interface layout of MUI is not in the AROS sources, so it is not guessed).
- MorphOS: the emulation registers and `EmulCallDirectOS`.
- AROS: AROS's own `AROS_LC` macros.

`Mui.Request` wraps MUI_RequestA. Custom classes came later (issue #93): see "MUI custom classes".

**Classes.** `MuiObject : BoopsiObject` takes any MUI class by name. `Init`, `Set` and `Get` work as on the core, with the typed catalogue `Muia` (MUIA_* with their value types) and `MuiFrame`. The wrappers are:
- `MuiApplication` (title and base name; commodities and ARexx off) and `MuiWindow` (title, `Content`, `Id`, `Open`/`Close`/`IsOpen`, `OnCloseRequest`).
- `MuiGroup` (`Horizontal`, `Columns`, `Frame`, `Title`, `Add`).
- `MuiText`, `MuiLabel`, `MuiButton` (MUI_MakeObject button, `OnPressed`), `MuiCheckMark` (MUI_MakeObject checkmark, `Selected`, `OnToggled`).
- `MuiString` (`Contents`, `OnChanged`, `OnAcknowledged`), `MuiCycle` (`Active`, `OnActiveChanged`; the entry labels are copies the object keeps), `MuiSlider` (`Value`, `OnValueChanged`).
- `MuiGauge` (`Current`, `InfoText`), `MuiRectangle` (space, or `Gap(n)` through MUI_MakeObject HSpace).
- `MuiListview`: a Listview with a List of strings that MUI copies: `Add`, `Clear`, `Count`, `Active`, `Entry`, `OnActiveChanged`.

The generic notifications are `WhenChanged(attr, handler)` for int, bool and string attributes, and `WhenEquals(attr, value, handler)`.

**Notifications.** Each one is a `MUIM_Notify` on the object itself with `MUIM_CallHook`, a struct Hook of its own and `MUIV_TriggerValue`. The hook entry is a `[HookEntry]` method, so it uses the core's per-target entries. h_Data points at the notification object, which holds the C# delegate (an `[Owned]` parameter, so a capturing lambda becomes a heap closure the notification owns). MUI calls the hooks on the program's own task: inside `MUIM_Application_NewInput` (`Run`, `Step`), or inside the `Set` that changed the attribute. That is how the self-test drives them. So a handler may allocate, print and set other objects. The rules from the core still apply:
- `MuiApplication.Quit()` is the way out of a handler.
- A `Dispose` of a MUI object inside a handler is refused with a one-time message, and the object stays usable. MUI is still inside that object's method when the hook returns.
- A window's close gadget quits the application unless the window has its own `OnCloseRequest` handler.
- `Run` is NewInput plus `Exec.Wait` (new binding, LVO -318) on the returned signals and Ctrl-C.

**Ownership.** Ownership follows MUI:
- An object added to a group (OM_ADDMEMBER; MUIM_Group_InitChange/ExitChange around it only while its window is open) belongs to the group. A window's content (MUIA_Window_RootObject) belongs to the window, a listview's list (MUIA_Listview_List) to the listview, and a window added to the application (OM_ADDMEMBER) to the application.
- `Create()` on the application makes the whole tree: a starting-attribute child first, then the parent, then the members.
- The program disposes only the root: `app.Dispose(); Heap.Free(ref app);` runs one MUI_DisposeObject. MUI disposes the children, then the C# side frees every wrapper, its string copies and its notifications (hooks and closures) without disposing anything a second time.
- An object that is in no tree is disposed by itself, with MUI_DisposeObject.
- A group member or a window that the program disposes is first taken out of its parent (OM_REMMEMBER; a window is closed first).
- A window's content and a listview's list cannot be disposed on their own (refused with a message).
- If a parent cannot be made, the children it was given as starting attributes count as gone. That is a leak at worst, never a second dispose, because whether MUI disposed them is not known.
- `HasOwner`, `Keep` and `BoopsiWindow.Add` see the MUI parent, so an object has one owner.
- `Mui.Live` counts the MUI objects that are made and not yet disposed.

**Core changes.** `BoopsiObject` gained internal virtual steps that the MUI classes override: how the system object is made and disposed, the tree in `Create`, what else the object owns, a refused `Dispose`, and the host's notification. `KeepString` is now internal. The host fake: `Mui.HostAvailable`, `HostPress`, `HostType`, `HostCloseRequest`. Notifications fire on every `Set`, and only the classes the wrappers use are known.

**Negative trigger values.** `WhenEquals(IntAttr, value)` keeps the trigger as a pointer-sized value, sign-extended as `Set` widens an int. It was a 32-bit value, so on 64-bit targets (AROS x86-64, the dotnet host) a notification on -1 or any other negative value never fired. samples/mui checks it with a lone slider from -10 to 10.

**Emitter fixes on the way:**
1. An override in a library class was left out of the class's function table when nothing named it. `BoopsiObject.Create` calls the virtual `CreateAll` that `MuiObject` overrides, so the slot was null, and on AmigaOS 4 the program jumped to address 0. Now the overrides of reached members are reached in every class that is constructed. A BOOPSI-only program still does not pull in MUI.
2. An object initializer can set properties that have a setter body (`new MuiText("x") { Frame = MuiFrame.Text }`), also after constructor arguments. The setters run in order.

Verified:
- `dotnet test`: 559 tests, 557 passed, 2 skipped (the SDK-backed BindGen ones), 0 failed. `MuiTests` has 12:
  - samples/mui as generated C, run with host gcc under ASan/UBSan/LSan against a fake muimaster.library: all ok, 23 objects made and 23 disposed (each once, children before parents, never by intuition's DisposeObject), 4 group changes, no leak, the library closed.
  - The skip line when muimaster.library does not open.
  - samples/mui on dotnet, default and WAIT.
  - The sample compiles for m68k, AROS, os4 and morphos with the per-target calls and no MUI header.
  - The vectors in the C# declarations, the m68k `jsr` offsets, the AROS call numbers and the MorphOS calls agree with the fd bias.
  - ES0102 on sdl.
  - A library override in the function table, and none of MUI in a BOOPSI-only program.
  - Setter properties in object initializers, run with gcc.
- AmigaOS 4.1 in the QEMU VM (MUI 5):
  - `esharp test samples/mui --target os4`: host 32 ok, OS4 32 ok, and they agree on every check (re-run after the negative-trigger fix).
  - `run --screenshot`: the screenshot was looked at. It shows the window with the text, Hello and Quit, the framed "Settings" group with slider (42), string, cycle (Three) and check mark, the gauge at "99 %" and the list with its second line selected.
  - `run --args WAIT --input "click 562,360;click 655,406;click 566,591;click 653,360"`: Hello pressed (handler ran), the slider paged to 43, list line 2 picked, Quit from its handler. 31 ok, no FAIL.
- Hosted AROS x86-64 (Zune, in esharp-aros-hosted):
  - `tools/aros-hosted/aros-hosted.sh mui --docker esharp-aros-hosted --wait 0 --shot shot.png`: 30 ok, 0 traps. After the negative-trigger fix, `--wait 0` again: 32 ok, 0 traps, all ok. The screenshot was looked at and shows the same window in Zune's look. With the default 2 s wait the shot came after the window had closed again.
  - `--args WAIT --input "click 300,163;click 400,189;click 297,298;click 393,163"`: the same events as on OS4 (Hello, slider 43, list line 2, Quit). All ok.
- A1200, Kickstart 3.1 (40.069) in FS-UAE, without MUI: `esharp run samples/mui --model A1200 --kickstart <rom>` prints `skip: MUI not installed` and exits 0. No regressions on the same machine: `esharp test samples/boopsi --target m68k` (37 ok on host and Amiga, they agree), and `samples/gui` with the AGENTS.md input line (7 ok).
- A1200 in FS-UAE with classic MUI (`esharp test samples/mui --target m68k --model A1200 --kickstart <rom> --mui V --workbench <Workbench disk 2 .adf>`, issue #95), re-run after the startup fix below:
  - Kickstart 3.1 (40.069), Workbench 3.1 disk 2, MUI 3.8 (muimaster 19.35): host 32 ok, Amiga 32 ok, they agree on every check.
  - Kickstart 3.1, MUI 5.0-20210831 (muimaster 21.227): host 32 ok, Amiga 32 ok, they agree.
  - Kickstart 3.0 (39.106), Workbench 3.0 disk 2, MUI 3.8: host 32 ok, Amiga 32 ok, they agree.
  - Kickstart 3.0, MUI 5: host 32 ok, Amiga 32 ok, they agree. (Kickstart 3.0 is not in the test matrix; this is what happened, not a support promise.)
  - `run --screenshot` (Kickstart 3.1, MUI 3.8 and MUI 5): the screenshots were looked at. Both show the window on the Workbench screen with the text, Hello and Quit, the "Settings" group (slider 42, string, cycle Three, check mark), the gauge at "99 %" and the list with its second line selected. Under MUI 5 the window came out narrow, with a scroll bar on the right (no MUI settings saved in ENV:).
  - `dotnet test` after the fix: 577 tests, 575 passed, 2 skipped (the SDK-backed BindGen ones), 0 failed (MuiEmulatorTests checks the LIBS: order and the `Stack` line, and reads the stack from a written icon).
  - So the m68k register calls into muimaster.library, the m68k `[HookEntry]` hooks, the 32-bit tag and message layouts and MUIM_Notify/CallHook work against a real MUI. The wrappers needed no change.
  - Cause of the earlier failures, both in the `--mui` startup of the emulator run, not in the wrappers:
    1. MUI 3.8, 9 FAIL (the application could not be made, so "the window opens" and the checks that need the window failed): the boot volume has no Libs drawer, so the boot assigns LIBS: to DH0:, where the program lies, and the startup only added the Workbench disk's and MUI's Libs to it. MUI 3.8 loads its external classes as `LIBS:mui/<class>` (Gauge.mui is one). In samples/mui the program file is named `mui`, so `LIBS:mui/Gauge.mui` met a file in the first LIBS: directory and the search stopped there: the gauge, so the root group, so the window and the application could not be made. The same sample built under another name passed, and so did the same name run from a drawer. Now the startup replaces LIBS: with the Workbench disk's Libs, then adds MUI:Libs.
    2. MUI 5, no end within 120 s: a "MUI warning" requester (seen on a screenshot) said the stack of 4096 bytes is below the recommended 32000 and waited for "Continue nevertheless" or "Exit immediately". The boot shell runs the program with its 4096 bytes. Now the startup sets `Stack` to the stack the program's icon asks for (EsStackSize, default 65536), as a start from Workbench would.
  - Re-run on the other MUI targets after the fix: `esharp test samples/mui --target os4` host 32 ok, OS4 32 ok, they agree; hosted AROS (`aros-hosted.sh mui --wait 0`) 32 ok, 0 traps, all ok.
  - A program started from a shell with the default stack of 4096 bytes would show that MUI 5 requester on a real Amiga too: start MUI programs from their icon or raise the shell's stack.
- A1200, Kickstart 3.1 (40.069) in FS-UAE with Workbench 3.1 disk 2, the interactive run (2026-12-30; the steps of the MorphOS run, issue #182): `esharp run samples/mui --docker <image> --headless --model A1200 --kickstart <rom> --mui 3.8 --workbench <wb> --args WAIT --timeout 60 --input "click 400,300;rel -47,-158;press;rel 120,61;press;rel -8,39;press;key 65;key 10;key 11;key 19;key 19;key 36;rel -96,160;press;rel 92,-258;press"` (the AGENTS.md line; moves found by screenshot: the pointer starts at about 327,286 after `click 400,300`, and a `rel` of N moves it about 0.88 N display pixels). No run of small moves first was needed: the window is up when the input starts.
  - MUI 3.8 (muimaster 19.35): Hello pressed, the slider paged from 42 to 43, " 1200" typed at the end of the name field and Return, list line 2 clicked, Quit. Output: "event: hello", "event: name: E# on MUI 1200", "event: quit", "events: 1 Hello press(es), 2 slider change(s), last 43, 1 Return(s), list entry 1", 33 ok, 0 FAIL, "mui: all ok", the run ends by itself.
  - The same events line as the MorphOS run ("1 Hello press(es), 2 slider change(s), last 43, 1 Return(s), list entry 1"; MorphOS pressed Return without typing, so its name line has the unchanged text). For AmigaOS 4 and hosted AROS this file records the same events without the name field (Hello, slider 43, list line 2, Quit) but not their events line; the AmigaOS 4 run recorded 31 ok (not re-run here; the sample now prints 32 ok lines without WAIT and 33 with it, as on m68k). The two slider changes are the program's own set to 42 and the page to 43.
  - List line 2 is the line the program already selected, so `list entry 1` alone does not show the click arrived: with the list click on line 3 (`rel -96,177;press;rel 92,-275;press` for the last two moves) the line is "... 1 Return(s), list entry 2", 33 ok, all ok.
  - Screenshot before the last press (character map, `shotmap.py --step 1`): the status text reads "Hello, E# on MU", cut at the window's edge (the name handler's "Hello, <name>!"), the slider knob shows 43, the name field shows its text scrolled to the end with "1200", the list's second line is selected, and the pointer is on Quit.
  - MUI 5 (muimaster 21.227), optional, the window has another layout: `--mui 5 --input "click 400,300;rel -47,-143;press;rel 116,77;press;rel -2,42;press;key 65;key 10;key 11;key 19;key 19;key 36;rel -98,190;press;rel 82,-331;press"`: "events: 1 Hello press(es), 2 slider change(s), last 43, 1 Return(s), list entry 1", 33 ok, 0 FAIL, mui: all ok. The narrow window scrolls its contents (about 22 pixels up) once the name field is used, so the list and Quit moves allow for that. The click did not put the cursor at the end of the text: the name line was "E# on M 1200UI" (cursor keys sent through XTEST did not move it). Not a wrapper fault: MUI got the text and the Return.

Not verified:
- Real hardware. samples/mui is not in the hardware pack.
- `Mui.Request` (a requester waits for the user: not in the self-test).
- A button press driven by the program. MUIA_Pressed cannot be set, so buttons were only pressed by scripted clicks.
- Typing into the string on a target other than m68k (`OnAcknowledged` with typed text ran on the host and on m68k with MUI 3.8 and 5 in FS-UAE; MorphOS pressed Return without typing).
- Several windows.
- Disposing a window while the application runs.
- `MuiRectangle()` without `Gap`.
- MUI custom classes: see "MUI custom classes" (issue #93).

## Classic MUI in the emulator (`esharp run|test --mui 3.8|5`, samples/muicheck, issue #40)

MUI is shareware whose licence allows only verbatim copies of the whole archive, so nothing of it is in the repo or the packages. `tools/mui/fetch-mui.sh 3.8|5` downloads the official archive from the MUI project's GitHub releases (`amiga-mui/muidev`: tag `3.8`, `mui38usr.lha`; tag `MUI-5.0-20210831`, `MUI-5.0-20210831-os3.lha`), checks a pinned sha256, and unpacks it with the toolchain image's `lha` (no network) into `${ESHARP_MUI_CACHE:-${XDG_CACHE_HOME:-~/.cache}/esharp/mui}/<version>`. `esharp run` and `esharp test` (m68k, FS-UAE) take `--mui 3.8|5` (or `ESHARP_MUI`) and `--workbench <adf>` (or `ESHARP_WORKBENCH`): the unpacked drawer is mounted read-only as the volume `MUI:`, the user's own Workbench 3.x disk 2 read-only as `DF0:`, and the generated startup assigns `C:`, `T:`, `LIBS:` (Workbench disk, then `MUI:Libs ADD`), `ENV:` (RAM:Env), `LOCALE:` and `IMAGES:` before the program. A bare Kickstart does not work: `muimaster.library` (3.8: v19.35, 5: v21.227) opens asl, commodities, icon, locale, iffparse and others from the Workbench disk, and a bare boot has no `C:Assign`; with MUI's Libs only copied into the boot volume, OpenLibrary failed. `--target os4`, `aros` and `sdl` reject `--mui` (OS4 has MUI 5 installed, AROS has Zune). `samples/muicheck` opens `muimaster.library` and prints its version (offset of `lib_Version` chosen by pointer size). The fetch script ships in the tool package (`mui/` next to `esharp.dll`; the error message prints that path), the MUI archive never does. tools/mui/README.md has the details.

Verified (A1200, FS-UAE 3.2.35, headless; `esharp run samples/muicheck ... --kickstart <rom> --mui V --workbench <disk 2 .adf>`): Kickstart 3.1 (40.069) with Workbench 3.1 (40.42) disk 2: `--mui 3.8` prints `muimaster.library 19.35`, `--mui 5` prints `muimaster.library 21.227`; Kickstart 3.0 (39.106) with Workbench 3.0 (39.29) disk 2: the same two lines. Without `--mui`, or with `--mui` and no Workbench disk, the library is not found. `esharp test samples/phase2 --target m68k --mui 3.8 --workbench <disk>`: 32 ok, host and Amiga agree. 560 unit tests pass (15 new in MuiTests: version parsing, cache lookup, startup lines, FS-UAE config, the pinned hashes).

Also verified: `samples/muicheck` on the AmigaOS 4.1 VM (`--target os4`, MUI 5 installed) prints `muimaster.library 21.210`, and on hosted AROS x86-64 (`--target aros`, Zune, `tools/aros-hosted/aros-hosted.sh muicheck --docker esharp-aros-hosted`) prints `muimaster.library 19.81`. The built tool folder contains `mui/fetch-mui.sh` (checked in a Release build; the packed `.nupkg` was not inspected here, CI's packages job covers the pack).

The startup replaces LIBS: with the Workbench disk's Libs before it adds MUI:Libs (with ADD, the boot's LIBS: on DH0: stayed first, and a program named like a LIBS: drawer, `mui`, hid MUI 3.8's external classes) and ends with `Stack <EsStackSize>` (the boot shell's 4096 bytes made MUI 5 stop on a "raise the stack size" requester). samples/mui opens its window with MUI 3.8 and 5 on Kickstart 3.1 and 3.0, see "MUI wrappers".

Not verified: MUI preferences and patterns (none are saved in ENV:), registered MUI, MUI 4, a Workbench disk other than 3.0/3.1 disk 2, Windows or macOS (the fetch script needs bash, curl, sha256sum and docker). `--mui` with `--input` and screenshots works (the interactive samples/mui run, "MUI wrappers").

## MUI custom classes (samples/muiclass, issue #93)

A program can write a MUI class in C#: a class derived from `MuiArea` (a subclass of Area.mui) or `MuiCustomGroup` (a subclass of Group.mui, with
`MuiGroup`'s `Add`, `Horizontal`, `Frame`, `Title`). Both are `[Extensible]`. The program overrides the members MUI calls, which are protected
virtual members of `MuiObject` (a program cannot derive from any other MUI class, so only these two expose them):
- `OnAskMinMax(ref MuiMinMax size)` (MUIM_AskMinMax): the contents' sizes, added to what the superclass asks for (frame and spacing; a group's
  children). Minimum <= default <= maximum is kept, and `MuiMinMax.Unlimited` (MUI_MAXMAX, 10000) as a maximum lets the object grow.
- `OnDraw(MuiRender r)` (MUIM_Draw with MADF_DRAWOBJECT or MADF_DRAWUPDATE, after the superclass drew frame and background, or a group its
  children). `MuiRender` has the contents box (`Left`, `Top`, `Width`, `Height`), `Update`, `RastPort`, `Pen(MuiPen.X)` (MUI's pens:
  Shine ... Mark, MPEN_*) and `Fill`, `Line` and `Text` with coordinates relative to the contents. `Fill` and `Line` are clipped to the
  object's whole box. `Graphics.Draw` (graphics.library -246) is a new binding for `Line`.
- `OnSetup`/`OnCleanup` (MUIM_Setup/Cleanup; false from `OnSetup` stops the window opening), `OnSet(attr, value)` (OM_SET, and the starting
  attributes at OM_NEW; the superclass sees every attribute too, so MUI's notifications work on the class's own attributes), `OnGet(attr,
  out value)` (OM_GET: true answers it, false lets the superclass answer), `OnMethod(id, msg, out result)` (any other method: the class's own,
  sent with `DoMethod`).
- `Redraw()` (protected) calls MUI_Redraw with MADF_DRAWOBJECT while the object is shown (between MUIM_Show and MUIM_Hide) and does nothing
  otherwise; `IsShown` says which.

**How it works.**
- One MUI class per MUI superclass, not per C# class: `MUI_CreateCustomClass(NULL, "Area.mui" or "Group.mui", NULL, one pointer of
  instance data, dispatcher)` when the first object of it is made. The C# virtual calls choose each class's behaviour, so a second MUI class
  per C# class would add nothing. A class is deleted with `MUI_DeleteCustomClass` once MUI has disposed its last object (after the
  outermost MUI_DisposeObject returns, so never inside its own dispatcher, and again at `Mui.Close`). A later object makes it again.
- New muimaster.library calls, by vector from the AROS fd as before: `MUI_Redraw` (-102), `MUI_CreateCustomClass` (-108),
  `MUI_DeleteCustomClass` (-114), written per target like the others (m68k registers, OS4 through EmulateTags on the 68k jump table,
  MorphOS emulation registers, AROS `AROS_LC`). `bindgen check <AROS fd dir> src/ESharp.Platform muimaster`: 8 declarations, 0 problems.
- The objects are made with `Intuition.NewObjectA(mcc_Class, NULL, tags)`. `mcc_Class` is the seventh pointer of struct MUI_CustomClass
  (Zune header). The dispatcher is one `[HookEntry]` method for both classes, so its entry per target is the existing hook machinery: the
  m68k register entry (a0 class, a2 object, a1 message), the MorphOS gate, plain C on AmigaOS 4 and AROS.
- OM_NEW: the superclass first; then the instance data (one pointer) gets the C# object that is being made, and `OnSet` sees the starting
  attributes. OM_DISPOSE clears it before the superclass runs. A method for an object whose pointer is null goes straight to the superclass.
- Two new emitter natives, `es_dosupermethod` and `es_inst_data` (`BoopsiNative`): DoSuperMethodA is amiga.lib on m68k and MorphOS and
  `IDoSuperMethodA` on AmigaOS 4. On AROS the superclass's dispatcher is called directly through `cl_Super`, so the object layout that
  `es_domethod` probes for is not needed. The instance data is `obj + cl_InstOffset`.
- Message layouts from the Zune headers, all pointer-sized slots (STACKED on AROS): MUIP_AskMinMax (a struct MUI_MinMax of six WORDs),
  MUIP_Draw (flags), MUIP_Setup (the render info), opSet, opGet.
- `MuiRender` reads struct MUI_RenderInfo (pens: the fourth pointer, a UWORD array; rast port: the sixth) and struct MUI_AreaData (font,
  box, addleft/addtop/subwidth/subheight) from the Zune headers. Where MUI_AreaData starts in an object is not fixed: on m68k and OS4 it is
  after the seven fields of MUI_NotifyData (28 bytes), but the AROS headers of 2026 align class instance data (`CLASS_INSTANCE_ALIGN`), so
  the x86-64 header of the toolchain image says 56 while the hosted nightly has it at 64 (seen on a run, see below), and the i386 SDK says
  32 instead of 28. So at the first MUIM_Setup the dispatcher looks for the render info pointer (MUIP_Setup's) in pointer-sized slots 7
  to 16 of the object, the start of MUI_AreaData, and remembers the offset. If it is not found, it says so once and `OnDraw` is not
  called.
- Callbacks run on the program's own task. `Mui.HandlerDepth` counts them, so disposing a MUI object in them is refused, as in a
  notification handler.
- `Mui.CustomClasses` (made and not deleted), `Mui.CustomClassesMade`, `Mui.CustomObjects` (OM_NEW minus OM_DISPOSE as the dispatcher
  saw them) are there for checks.
- Host: the fake runs the same C#. A custom object sees its starting attributes in `OnSet`, `Set` goes to `OnSet` before the
  notifications, `Get` asks `OnGet` first, `DoMethod` asks `OnMethod`. Opening a window runs setup, size, show and draw for each custom
  object in it; closing runs hide and cleanup, and so does disposing one that is shown. `MuiRender` counts its calls (`HostFills`,
  `HostLines`, `HostTexts`). `BoopsiObject` gained three internal host hooks for this (`HostCreated`, `HostGet`, `HostMethod`).
- Input events: see "Input events in custom classes (issue #114)" below. MUIM_HandleInput (the older input method) is not wrapped.

**samples/muiclass.** `BarGraph : MuiArea` (C# `OnAskMinMax` and `OnDraw`: eight bars, a base line and the level as text; its own
attribute `Level` with `OnSet`/`OnGet` and a redraw; its own method `Reset`) and `Panel : MuiCustomGroup` (a horizontal framed group with
both graphs in it; its own attribute `Mark` drawn as a stripe under the children). A slider's notification sets the first graph's level
and the group's mark. The checks (25 with #93, 26 since #114; the same on every system):
- The class is made once for both graphs (2 classes: Area and Group). The dispatcher saw 3 objects made (OM_NEW).
- The starting levels went through OnSet and read back through OnGet.
- Setup reached each object once, AskMinMax asked the graphs, Draw drew the graphs and the group.
- The own attribute's round trip, its redraw, and a MUI notification on it.
- The slider's notification set the level and the mark, and both redrew.
- The own method ran. MUI's attributes still go to the superclass.
- Cleanup reached each object at window close.
- Disposing the application disposed the custom objects (OM_DISPOSE), and both classes were deleted after their last object.
- A lone graph makes the Area class again; nothing is drawn while it is not shown; the class is deleted with it.
- Every MUI object was disposed; no closure is left.
WAIT runs until the window is closed or Quit is pressed and prints the level and the number of draws (since #114: the levels, clicks
and moves; see below).

Verified (#93):
- `dotnet test`: 627 passed, 2 skipped (the SDK-backed BindGen test and the OS4 VM test, which need an SDK or a VM), 0 failed. New in MuiTests:
  - samples/muiclass as generated C, run with host gcc under ASan/UBSan against the fake muimaster.library. The fake grew custom classes:
    MUI_CreateCustomClass/DeleteCustomClass/Redraw, NewObjectA of a private class with OM_NEW through the dispatcher, DoSuperMethodA as
    Area/Group, objects laid out like MUI_NotifyData and MUI_AreaData, a window that opens with setup, size, show and draw for each custom
    object, and graphics calls that refuse an unclipped rectangle. Result: all ok; the Area class made and deleted twice and the Group class
    once, each deletion after the objects; 10 objects made and 10 disposed; nothing drawn while hidden.
  - samples/muiclass on dotnet, default and WAIT.
  - The sample compiles for m68k, aros, aros-i386, os4 and morphos with the per-target DoSuperMethodA and no MUI header.
  - The vector test covers the three new calls.
  - A program class may derive from `MuiArea` and `MuiCustomGroup` but not from `MuiText` (ES0007).
  - The existing samples/mui fake run is unchanged (23 made, 23 disposed, 4 group changes).
- Host: `esharp test samples/muiclass`: 25 ok; with `--args WAIT`: `events: level 90, 4 draw(s)`, 25 ok.
- A1200, Kickstart 3.1 (40.069), Workbench 3.1 disk 2, FS-UAE (`esharp test samples/muiclass --target m68k --docker <m68k image>
  --model A1200 --kickstart <rom> --mui V --workbench <wb>`):
  - MUI 3.8 (muimaster 19.35): host 25 ok, Amiga 25 ok, they agree on every check.
  - MUI 5 (muimaster 21.227): host 25 ok, Amiga 25 ok, they agree.
  - `run --headless --screenshot` with MUI 3.8 and with MUI 5: the screenshots were looked at. Each shows the window "E# MUI custom class"
    on the Workbench screen with the text "Level 70", the framed "Custom group" with the two graphs side by side (bars rising to 70% and
    20%, alternating fill and shadow pens, the level as text in the top left corner, a base line), the slider at 70 and Quit. Under both,
    the group's stripe under the graphs is blue for 70% of its width and black for the rest.
  - No regression: `esharp test samples/mui --target m68k ... --mui 3.8 --workbench <wb>`: host 32 ok, Amiga 32 ok, they agree.
  - All of the above, and the OS4 and hosted AROS x86-64 runs below, were re-run on the final code: same counts, screenshots looked at again.
- AmigaOS 4.1 in the QEMU VM (MUI 5): `esharp test samples/muiclass --target os4`: host 25 ok, OS4 25 ok, they agree. `run --screenshot`: the
  screendump was looked at and shows the same window in the OS4 look (graphs 70% and 20%, level texts, the stripe, slider at 70). So
  MUI_CreateCustomClass through the 68k jump table takes the native PowerPC dispatcher on OS4.
- Hosted AROS x86-64 (Zune, nightly 20261106, esharp-aros-hosted): `tools/aros-hosted/aros-hosted.sh muiclass --docker esharp-aros-hosted
  --wait 0 --shot shot.png`: 25 ok, 0 traps, all ok. The screenshot was looked at and shows the same window in Zune's look. With
  `--args WAIT --input "click 560,341;sleep 1;click 560,341;sleep 1;click 400,360"`: two slider pages by mouse (level 72, the graph redrawn
  from the slider's notification, 8 draws), then Quit; all ok, 0 traps. A debug run printed the area data offset: 64 on this nightly
  (the 2020 header of the toolchain image says 56), and the instance data 448 bytes into an Area object, 640 into a Group object.

Not verified (#93):
- Hosted AROS i386 on this branch: 1 run of 7 passed (the output stopped after `SHOT` and the shell trapped in `GetVar`, or a debug build
  trapped at its first `Create` with `IntuitionBase` overwritten). Fixed since: an AROS bug, see "MUI on hosted AROS: the muiscreen.library
  handler stack (issue #105)"; samples/muiclass now gives 25 ok in 10 of 10 runs on hosted i386.
- MorphOS (the C compiles; not built or run).
- Real hardware.
- `OnSetup` returning false, and `MuiRender.Update` true: MUI_Redraw is always called with MADF_DRAWOBJECT, and no system sent DRAWUPDATE
  in these runs.
- A custom class inside a virtual group or a scrolled area, and several windows.
- MUI preferences other than the defaults. The pens are whatever MUI's defaults gave on each system.

### Input events in custom classes (issue #114)

A class derived from `MuiArea` or `MuiCustomGroup` gets mouse and key input:
- `WantEvents(uint idcmpClasses)` (protected) names the IDCMP classes it wants: `MuiEvent.MouseButtons`, `MuiEvent.MouseMove`,
  `MuiEvent.RawKey` (IDCMP_MOUSEBUTTONS, IDCMP_MOUSEMOVE, IDCMP_RAWKEY), or'ed. Called in the constructor or `OnSetup`, and again at any
  time (also from `OnEvent`, the usual way to ask for mouse moves only while dragging); `WantedEvents` reads it back.
- At MUIM_Setup (after `OnSetup` said yes) the dispatcher allocates one struct MUI_EventHandlerNode per object (`ehn_Object` the object,
  `ehn_Class` the custom class, `ehn_Events` the wanted classes, priority and flags 0) and, if the set is not 0, sends
  MUIM_Window_AddEventHandler to the window object (the first field of the render info). `WantEvents` with another set while the object
  is set up sends MUIM_Window_RemEventHandler (if the node is in the list), changes `ehn_Events` in place and sends
  MUIM_Window_AddEventHandler with the same node (unless the set is 0); this works from inside any object's `OnEvent`. The node is freed
  only at MUIM_Cleanup (before the superclass's, after MUIM_Window_RemEventHandler), so no node is freed while MUI may be going through
  the window's handler list (review of #115: the first version freed and replaced it on every change).
- MUIM_HandleEvent (`{ imsg, muikey }`) with an event of a wanted class calls `OnEvent(MuiEvent e)` while the object is shown (between
  MUIM_Show and MUIM_Hide; hidden, it answers 0). `MuiEvent` has the IntuiMessage's `Class`, `Code`, `Qualifier`, the mouse position
  relative to the contents box (`MouseX = imsg->MouseX - _mleft`, `MouseY = imsg->MouseY - _mtop`, from struct MUI_AreaData as `MuiRender`
  reads it), the contents' `Width`/`Height`, `Inside`, and MUI's key code `MuiKey` (MUIKEY_*, -1 for none). `MuiEvent.SelectDown` /
  `SelectUp` are the left button's codes. `OnEvent` returning true answers MUI_EventHandlerRC_Eat. Events of other classes go to the
  superclass.
- MUI facts from the AROS Zune headers only: MUIM_HandleEvent 0x80426d66, MUIM_Window_AddEventHandler 0x804203b7,
  MUIM_Window_RemEventHandler 0x8042679e, MUI_EventHandlerRC_Eat 1, MUIP_HandleEvent, the node's fields. The node's layout is measured per
  target by `tools/BindGen/layouts.sh`: a new `zune NAME` line in `tools/BindGen/structs.txt` makes `bindgen offsets` copy struct NAME from
  the AROS Zune `libraries/mui.h` (read from the AROS image at measuring time, `--zune`, never stored) into the measuring C file, compiled
  with each target's compiler and its own exec/intuition headers; no target's MUI header is used. Results (`Layout.g.cs`): size 48,
  `ehn_Priority` 17, `ehn_Flags` 18, `ehn_Object` 24, `ehn_Class` 32, `ehn_Events` 40 on AROS x86-64; 24, 9, 10, 12, 16, 20 on AROS i386 and
  m68k. The same spec measured with the os4 and morphos compilers gave the m68k numbers (that run is not stored; the PowerPC targets use the
  m68k layout as before). The IDCMP classes and SELECTDOWN/SELECTUP are measured header constants too (the host fake uses the same numbers).
- Host: `HostEvent(class, code, qualifier, x, y)` (public, host only) sends an event to a shown custom object that wants its class, with x
  and y relative to the contents box; true if `OnEvent` ate it.
- Review nits of #113 fixed: OM_NEW counts an object only when its instance pointer is set, and OM_DISPOSE counts it off only then, so a
  stray OM_DISPOSE cannot take `Mui.CustomObjects` below the objects that live. GUIDE says which `MuiRender` calls clip (`Fill`), clamp
  (`Line`) or neither (`Text`, which also leaves the font and JAM1 set), and that `OnSet` at OM_NEW runs before the wrapper has its object.
- `esharp run --target os4 --input` takes `down` and `up` (hold and release the left button) like FS-UAE, for drags.

samples/muiclass: `BarGraph` wants MouseButtons, and MouseMove only while dragging (`WantEvents` from inside `OnEvent`). The left button
down inside a graph sets its level from the mouse's x (left 0, right 100) and starts a drag; moves while dragging set it again; the
button up ends it; each of these is eaten. The level goes
through `Set` (OM_SET), so the notification on it moves the slider (and the slider's moves the group's mark and the status text); each
side sets the other only when the value differs, so the notifications stop. New check (26 in all): the slider followed a `Set` of the
graph's level. With `WAIT` the window runs until Quit and prints `events: level L, slider S, N click(s), M move(s); other graph L2, N2
click(s)` and checks that the slider follows the graph; `WAIT CLICKS` (scripted runs) also checks that a click reached a graph. On the
host, `WAIT` sends a click at the middle of the first graph, a move to its right edge and the button up (the second graph is sent the
click and the move outside its box and leaves them), then Quit.

Verified (#114):
- `dotnet test`: 638 passed, 2 skipped (the SDK-backed BindGen test and the OS4 VM test), 0 failed (also after the review change of
  `WantEvents`, with the sample asking for moves only while dragging; the muiclass `test` and scripted `WAIT CLICKS` runs below on m68k
  with MUI 3.8 and 5, OS4 and hosted AROS were repeated with it and gave the same lines; the screenshots and the samples/mui run were not
  repeated). New or changed:
  - `Muiclass_sample_takes_clicks_and_drags_through_MUIM_HandleEvent_against_the_fake_muimaster`: samples/muiclass with `WAIT CLICKS` as
    generated C under ASan/UBSan. The fake window object keeps the handler list (MUIM_Window_AddEventHandler/RemEventHandler, refused on any
    other object), defines struct MUI_EventHandlerNode as the Zune header does (compiled by host gcc, so the generated C's Layout offsets
    must agree), and at the first MUIM_Application_NewInput sends MUIM_HandleEvent to each node that wants the class, in order, until one
    eats it: a click in the graphs' contents, a move, the button up, a click and button up outside, a raw key (wanted by none), then quit.
    The fake also notes when an object adds a node other than its first one (a node freed and replaced). Result: 4 adds and 4 removes
    (each graph's at setup and cleanup, and the first graph's node out and back in at the button down and up, from inside `OnEvent`),
    always the same node per object, 8 events sent (the move only to the dragging graph), 3 eaten (all by the first graph),
    `events: level 100, slider 100, 1 click(s), 1 move(s); other graph 20, 0 click(s)`, all ok.
  - samples/muiclass on dotnet with WAIT: the same events line. The os4 input translation test covers `down`/`up`.
- Host: `esharp test samples/muiclass`: 26 ok; with `--args WAIT`: 28 ok and the events line above.
- A1200, Kickstart 3.1 (40.069), Workbench 3.1 disk 2, FS-UAE (m68k image):
  - `esharp test samples/muiclass --target m68k ... --mui 3.8` and `--mui 5`: host 26 ok, Amiga 26 ok, they agree (each).
  - `esharp run samples/muiclass --headless ... --args "WAIT CLICKS" --input "click 400,300;down;rel -40,0;rel -40,0;up;rel 200,0;press;rel
    -52,128;press"` (MUI 3.8; MUI 5 lays the window out taller: last move `rel -40,155`): a click on the first graph, a drag to the left,
    a click on the second graph, Quit. MUI 3.8: `events: level 20, slider 20, 2 click(s), 9 move(s); other graph 17, 1 click(s)`, 28 ok,
    all ok. MUI 5: `events: level 19, slider 19, 2 click(s), 8 move(s); other graph 17, 1 click(s)`, 28 ok, all ok.
  - The same input without the Quit and with `--screenshot`, MUI 3.8 and MUI 5, looked at: the first graph's bars low with "20%" (MUI 5:
    "19%"), the status text "Level 20" (19), the slider's knob at 20 (19) near its left end, the group's stripe short; the second graph at
    "17%", the pointer over it. A single click (`click 400,300` only) showed "Level 62" (MUI 5: 61) with the graph, slider and status agreeing.
  - No regression: `esharp test samples/mui --target m68k ... --mui 3.8`: host 32 ok, Amiga 32 ok, they agree.
- AmigaOS 4.1 in the QEMU VM (MUI 5): `esharp test samples/muiclass --target os4`: host 26 ok, OS4 26 ok, they agree. `run --args "WAIT
  CLICKS" --input "click 590,505;down;rel -50,0;rel -50,0;up;click 740,505;click 640,590"`: `events: level 24, slider 24, 2 click(s), 6
  move(s); other graph 49, 1 click(s)`, 28 ok, all ok. The screendump of the same input without Quit was looked at: "Level 24", the first
  graph at 24%, the slider at 24, the second graph at 49% with the pointer over it.
- Hosted AROS x86-64 (Zune, esharp-aros-hosted): `aros-hosted.sh muiclass --wait 0`: all ok. `--args "WAIT CLICKS" --input "drag 350,295
  230,295;click 500,295;click 400,359"`: `events: level 14, slider 14, 1 click(s), 10 move(s); other graph 49, 1 click(s)`, 28 ok, all ok,
  0 traps. The screenshot without Quit was looked at: "Level 14", the first graph at 14%, the slider at 14, the second graph at 49%.

Not verified (#114):
- `MuiEvent.RawKey` and `Qualifier` on any system (only the fake sent a raw key, to a class that did not want it), `MuiKey` values.
- `WantEvents` called from one object's `OnEvent` for another object (only an object's own change from its `OnEvent` ran on the systems
  above); a custom group (`MuiCustomGroup`) with events.
- Events while the object is set up but hidden (a page group), several windows, MUI_EHF_* flags and node priorities (always 0 here).
- Hosted AROS i386 (see above), MorphOS (the C compiles), Kickstart 3.0, real hardware.

## Hardware test pack (tools/hwpack, samples/hwinfo; issue #7)

`tools/hwpack/build.sh <m68k image>` builds every current sample for the A1200 (68020) plus `samples/hwinfo` and a small counting helper (`tools/hwpack/summary`, built like a sample: AmigaDOS cannot count lines) into one drawer (`obj/hwtest`) that can be copied to a real A1200 or THEA1200 and run with `Execute RunAll`. The build fails if `RunAll` and the sample list drift apart. `RunAll` first runs `hwinfo` (Kickstart, library and Workbench versions, CPU and FPU flags, mains frequency, free chip and fast RAM, AGA), then 35 runs of 34 programs through `RunOne`: hello, phase2, memory, generics, properties, operators, language, collections, inherit, lambdas, linq, refs, patterns, objects (also with the AmigaDOS arguments `SEED=42 auto`), mainargs (with `ONE "two words" RC=3`), names, dates, interrupts, trace (the serial note is in the README), timing, fonts, iff, controls, keys (waits ten seconds without a key), asl (allocation checks, no requester), screen, aga, assets, rtg, sound, dbuffer, textspeed, cards, rummy. `gui` is in the drawer but not in `RunAll` (it waits for clicks); the README lists gui, the asl requester and the keys key press with by-eye steps, what to look at in the picture and sound programs, and what to send back. Per program: `results/NAME.txt` (output), `results/NAME.sum` (ok / FAIL / skip counts, the FAIL lines, and the emulator's count for comparison), `results/PROGRESS.txt` (the program started last, to pin a crash on), a line in `SUMMARY.txt` (which also holds the hwinfo report, start and finish times and the list of programs to look at). A program that returns a failure code is noted and the run continues; after a crash and reset `Execute RunAll RESUME` skips the programs that finished and the one that was running (it is flagged, with the line to run it by hand; marker `results/NAME.run`), and removes its resume marker at the end so `RunOne` by hand works afterwards. `tools/hwpack/run-emulated.sh <pack> --rom <kickstart> --wb <Workbench 3.1 disk>` runs the whole pack in FS-UAE (the Workbench disk is read in place as DF0:, only for the `C:` commands and `LIBS:`).

Stricter profile: `run-emulated.sh` uses FS-UAE's most accurate setting (`accuracy = 1`) with 2 MB chip and no fast RAM (`--profile stock`, the default) or with 8 MB fast RAM (`--profile fast8`). FS-UAE does not model the THEA1200's FPGA, a real display or a real disk, so this is the closest an emulator gets, not a stand-in for the run.

Verified (pack built from this change with `amigadev/crosstools:m68k-amigaos@sha256:32ec76dac03a642203f0f09f0416480d6c25de1092ed7ed472db870304a64859`, run in FS-UAE 3.2.35, A1200, Kickstart 3.1 40.069, Workbench 3.1 40.42 disk read-only as DF0:): `RunAll` (and then `RunAll RESUME`, which skipped all 35) ran to the end with the `stock` profile: hwinfo reported exec 40.10, 68020 and no 68030/040/060, no FPU, PAL 50 Hz, 1.90 MB chip and no fast RAM free, AGA yes, graphics 40.24, intuition 40.85, dos 40.3, workbench 40.5; 32 programs gave exactly the emulator counts this pack lists (574 `ok` lines in all, no `FAIL`, no `skip`), hello, mainargs and trace printed text only (as designed), nothing was flagged; the emulated clock says 173 seconds from start to finish of `RunAll` (09:13:37 to 09:16:30), 225 seconds wall time with boot and the `RESUME` pass. Per program: phase2 32, memory 19, generics 24, properties 18, operators 20, language 39, collections 20, inherit 24, lambdas 16, linq 37, refs 18, patterns 23, objects 21 (21 again with `SEED=42 auto`), names 12, dates 19, interrupts 14, timing 10, fonts 8, iff 10, controls 12, keys 8, asl 3, screen 23, aga 6, assets 17, rtg 5, sound 21, dbuffer 30, textspeed 1, cards 15, rummy 28. The `fast8` profile (8 MB fast RAM, 8.26 MB free) gave the same counts and a clean `SUMMARY.txt`, 159 seconds. Checked by hand in the emulator: a program that returns code 7 is noted and the run continues, a program whose `.sum` exists is skipped under the resume flag, arguments with `=` and quotes arrive intact only when passed as one quoted string to `RunOne` (a bare `SEED=42` argument to `Execute` is split in two by AmigaDOS, which the first version of the script did), a FAIL line and a missing result file are reported by the counting helper. Two emulator-only details: the bare emulated hard disk has no `C:` (hence the Workbench disk), and `fonts` / `asl` raise an "insert volume" requester unless `ENV:` and `FONTS:` are assigned to RAM: (the script does that). One full run in the same session stopped at `generics` (`PROGRESS.txt` named it, no result file) and had to be killed by the script timeout; the same pack, script and options ran through every time after that. The cause was not found, so a hang of that kind is possible and not explained (a sporadic emulator stall is the guess, nothing more).

Not verified: any real hardware (this is the pack for it, issue #7), a different CPU or an accelerator, the pictures and sound by eye (the emulator runs show that the programs finish and their pixel checks pass; the README asks the tester to look), `Protect` being needed after a copy from a PC (written from knowledge of AmigaDOS), `RunAll RESUME` after a real guru (the skip was tried, the crash itself was not), `gui` and the asl requester and a key press (by-eye steps, not run in this pack: they were run earlier by scripted input, see their sections), and the `fast8` profile unless listed above.

### Floppy image for machines without a hard disk (issue #7)

`tools/hwpack/mkadf.py` (python3 standard library only, written for E# from the documented AmigaDOS layout; tests in `tools/hwpack/test_mkadf.py`, 8 pass: FFS and OFS write and read back, nested directories, a 100 KB file with extension blocks, protection bits (decoded against the `dos/dos.h` values: archive 4, pure 5, script 6, hold 7), the bitmap check, hash chains, disk full) writes and reads 880 KB DD images. `build.sh` now also writes `obj/hwtest.adf` (FFS, volume HWTEST, our files only, not bootable): 660 KB used, 220 KB free for results. `build.sh <image> --boot-wb <Workbench disk 2 .adf>` also writes `obj/hwtest-boot.adf` (own use only, never shared; `build.sh` refuses to write it anywhere git does not ignore): the pack plus C:Execute, Date, Delete, Type, Assign, MakeDir, SetPatch and asl, diskfont, iffparse and lowlevel libraries read from the user's own disk, the boot block (taken from the user's own Workbench disk: the repo holds no boot code), C:SetPatch and our own startup-sequence (`tools/hwpack/boot-startup`); 771 KB used, 108 KB free. `run-emulated.sh --floppy obj/hwtest.adf` (DF0 a throwaway copy of the Workbench disk with an added S:User-Startup, DF1 a copy of the pack disk) and `--boot-floppy obj/hwtest-boot.adf` (DF0 alone) run a stock A1200 with Kickstart 3.1, 2 MB chip RAM, no fast RAM and no hard disk, drive speed turbo (`--floppy-speed 100` is real speed), then read the results back from the image.

Run on 2026-11-16 (FS-UAE 3.2.35, accuracy 1, the 3.1 A1200 ROM and Workbench 3.1 disk 2; after the review fixes), all three modes: boot disk alone (`--boot-floppy`, 274 s), Workbench copy in DF0 plus pack disk in DF1 (`--floppy`, 334 s) and the hard-disk mode (207 s): in each, 35 runs, every program printed the emulator's ok count (dates 19) and no FAIL, image checks clean (0 problems, bitmap compared with the referenced blocks). `dates` prints `info: ToUpper(0xF7) = 0xD7` with the Workbench disk booted (locale rule) and `0xF7` in the other two modes. `List DF1:` on the Amiga shows `-s--rwed` for RunAll and RunOne (script bit, not archive). The boot-disk run uses SetPatch from the user's disk. An earlier attempt hung in `fonts` on an "insert volume FONTS:" requester (the Workbench disk has no Fonts drawer); the floppy way now assigns `FONTS:` to `RAM:Fonts` first (README says so).

Not verified: the one-drive Workbench-disk way in the README (Resident commands, libraries copied to RAM:Libs; only the two-drive way and the bootable disk were run), a real A1200 with a floppy drive, writing the image to a disk, a Gotek, the THEA500 Mini (the exact menu and file-name convention are not checked), a real-speed floppy run in FS-UAE (turbo only), a floppy running out of space (it did not here).

### Refresh for the current samples, and an arrival-day checklist (issue #7, 2026-11-21)

The pack had not been rebuilt for a while. `tools/hwpack/build.sh` now also builds `retcode` (one ok, return code 0; `RunOne retcode-rc5 retcode 1 "TARGETRC=5"` by hand shows a return code reaching the script), `muicheck` (the version of `muimaster.library` or "not installed"), `mui` (32 ok) and `muiclass` (26 ok), and puts `guiclass` (8 ok, by hand like `gui`) and `wbstart` (Workbench start by double-click: Arguments 2, SEED 42, AUTO yes, Stack 32768) in the drawer for the by-eye steps; `RunAll` runs 41 times (40 programs). MUI is third-party and never part of the pack: the two MUI samples print `skip: MUI not installed` when the tester has none, and `Summary` then reports "skipped, MUI is not installed (optional)" instead of a count difference; `RunAll` gives them a 64 KB stack first. `RunOne` reports a program that is not in the drawer as "not in this pack ... skipped" and goes on. `run-emulated.sh --mui <3.8|5>` (hard-disk mode only) mounts the MUI you fetched with `tools/mui/fetch-mui.sh` read-only as `MUI:` so the two samples run their checks in the emulator. The pack README starts with an arrival-day checklist (what to run, by-eye steps, what to send back, section 4e for a crash: guru number, `results/PROGRESS.txt`, the "hunk N offset X" line from SegTracker, Enforcer or MuForce, then `esharp addr`, `docs/DEBUGGING.md`); the same list is in `docs/GUIDE.md` under "Real hardware".

**Floppy (`hwtest.adf`).** The whole pack is about 1 MB now (programs grew; it was 802 KB on 2026-11-18), so one 880 KB disk no longer holds it: `build.sh` leaves out `mui`, `muiclass`, `guiclass`, `wbstart`, `rummy` and `cards` (`floppyskip` in the script) from `hwtest.adf` and the bootable image: 761 KB used, 119 KB free (boot image 749 KB, 131 KB). The results need about 105 KB (two files of a header and a data block per program): an earlier try with 97 KB free filled the disk at the last program and the run stalled, which is why `wbstart` and `cards` were dropped as well. `RunAll` reports the six as skipped.

Verified on 2026-11-21 (FS-UAE, A1200, Kickstart 3.1 40.069, Workbench 3.1 disk 2 for `C:` and `LIBS:`, accuracy 1, 2 MB chip, no fast RAM; the m68k pinned image): `python3 -I tools/hwpack/test_mkadf.py` 8 pass; `build.sh <image> --boot-wb <wb>` builds 44 programs plus Summary; `run-emulated.sh obj/hwtest` (hard disk, no MUI) 230 s: 35 programs with a count as the emulator, `hello`, `mainargs`, `trace` and `muicheck` text only, `mui` and `muiclass` "skipped, MUI is not installed", no FAIL, "Every program printed the emulator's ok count"; the same with `--mui 3.8` (muicheck 19.35) and `--mui 5` (21.227) about 240 s each: `mui` 32 ok, `muiclass` 26 ok, 37 programs with ok counts as the emulator, no FAIL; `--floppy obj/hwtest.adf` 390 s and `--boot-floppy obj/hwtest-boot.adf` 285 s: 33 programs with ok counts as the emulator, the six left out reported as skipped, no FAIL, 19 KB of the floppy still free at the end. Two runs started together once hung (one at `keys`, one in floppy mode with too little room); alone and re-run they pass. `guiclass` with the AGENTS.md input line: 8 ok; `wbstart SEED=7` from the shell opens the window (Arguments 1, SEED 7, AUTO no, Stack 4096 from the shell); `muiclass WAIT` with MUI 3.8 shows the bar graph window. Not verified: real hardware; `wbstart` by double-click in the pack (it was checked on the Workbench in issue #84, not through this pack); the one-drive floppy way; MUI on the floppy.

**Floppy run stalled at dbuffer, stale counts (issue #191, 2026-12-26).** A full `--floppy` run stopped at "started dbuffer" until the timeout. Not chip RAM: `hwinfo` just before it reported 1748528 bytes of chip free, and `sound` then `dbuffer`, or `screen aga assets` then `dbuffer`, each passed (30 ok). The pack disk (DF1) was full: the 40 icons (2084 bytes each, six blocks each in FFS) took about 120 KB, the image had 94 KB free and the results need about 105 KB, so after about 40 programs the disk had 0 free blocks (counted from the image bitmap of the stalled run). Why a full disk stalls dbuffer instead of failing its writes was not looked into. Fix: the floppy keeps only the icons of `hwinfo` and `gui` (205 KB free now), and `build.sh` refuses a floppy image with under 130 KB free. `samples/dbuffer` now stops with a FAIL line (and closes the screen and clock) when the screen does not open or neither double-buffer mode can be had, instead of drawing on; new tests: the sample on the host fake with `Video.HostFailBuffers` and the Amiga Video code as C against the screen-buffer shim with both allocations failing (`Amiga_double_buffer_runs_natively_against_a_screen_buffer_shim`, out-of-memory case). Expected counts: `RunAll` in the repo only has `@ok:SAMPLE@` placeholders; `build.sh` fills them from a host run of each sample (`tools/hwpack/counts.sh`, "Host: N ok"), so closures (38), objects (24), iff (34) follow the samples. Four programs give another count on the emulated A1200 than on the host and are listed with a reason in `tools/hwpack/count-overrides.txt` (asl 3 vs 4, rtg 5 vs 7, cards 15 vs 20, rummy 28 vs 36; the causes were not looked into); each override records the host count it was made against and `counts.sh` stops with an error when a host run gives another number, so a sample that gains checks cannot leave a stale override. The bootable image (`--boot-wb`) had only 106 KB free without icons, so it now also leaves out `boopsi` (143 KB free) and `build.sh` refuses it under 130 KB, as for the plain floppy; `HwPackTests` checks that `RunAll` has no hand-written count and every override names a placeholder.

Verified 2026-12-26 (FS-UAE, A1200, Kickstart 3.1 40.069, Workbench 3.1 disk 2, accuracy 1, 2 MB chip, no fast RAM; m68k pinned image): `run-emulated.sh --floppy obj/hwtest.adf`: 360 s, 37 runs (mui, muiclass, cards and rummy reported as skipped: not on the floppy), 0 FAIL, no count differs, "Every program printed the emulator's ok count" (dbuffer 30, closures 38, objects 24, objects-args 24, iff 34, asl 3, rtg 5, boopsi 37, language 39, linq 37, sound 21, screen 23); `run-emulated.sh obj/hwtest` (hard disk, no MUI): 233 s, 0 FAIL, no arrows (the same counts plus cards 15, rummy 28; mui and muiclass skipped, MUI not installed). `dotnet test`: 1054 passed, 3 skipped, 1 failed on the first run (`FontAssetTests` sdl-in-Docker test timed out under host load, exit 124) and passed on its own with the new tests; `python3 -I tools/hwpack/test_mkadf.py` 8 pass. Re-run after review: `run-emulated.sh --boot-floppy obj/hwtest-boot.adf` (boopsi and the other five reported as skipped, no FAIL, "Every program printed the emulator's ok count"), `counts.sh` (asl 3, rtg 5, cards 15, rummy 28; stops with an error when an override's recorded host count differs, tried with a wrong number). Not verified: `--fast8`, Kickstart 3.0, real hardware, a real-speed floppy run.

### Kickstart 3.0 (issue #7)

An original A1200 often has Kickstart 3.0 (39.106) and Workbench 3.0. Run on 2026-11-16 in FS-UAE (stock A1200, accuracy 1) with the A1200 Kickstart 3.0 ROM and Workbench 3.0 (39.29) disk 2, from the hard disk and from the bootable floppy (`--boot-floppy`): every program gives the same ok count as on 3.1, no FAIL, except `controls`, which gives 9 ok instead of 12 because Workbench 3.0 has no `lowlevel.library` (it came with 3.1), so it takes its no-lowlevel path (as with no `LIBS:` on 3.1). Two fixes came from this run: `Keys.Open` asked for keymap.library v39, but the ROM copy on Kickstart 3.0 is older, so `keys` gave 6 FAIL; it now asks for v37 (every call it makes is v36), and `keys` gives 8 ok on 3.0 and 3.1. `tools/hwpack/build.sh --boot-wb` stopped because the Workbench 3.0 disk has no `Libs/lowlevel.library`; a library missing from the user's disk is now left out with a note. Library versions on 3.0: graphics, intuition, utility and gadtools are v39 in the 3.0 ROM, asl, diskfont and iffparse v39 on the Workbench 3.0 disk (the run used those copies). Not verified on 3.0: real hardware, the Workbench-disk two-drive floppy mode, gadtools (`gui` is in the pack but RunAll does not run it), icon.library (opened only on a Workbench start; the pack runs from the Shell; if it fails the tool types are skipped).

## Lambdas that capture, and LINQ over arrays (samples/lambdas, samples/linq)

**Delegates carry an environment.** A delegate (`Func<>`, `Action<>`, `Predicate<>`, a user `delegate` type) is now a C struct of a function pointer and an environment pointer. A static method or a lambda that captures nothing has a null environment. A lambda that uses a local, a parameter or `this` gets an environment struct of pointers to those variables, built on the stack of the method that made it, so it shares the variables with the method (a write inside the lambda is seen outside, and the other way round), as in C#. Lambdas inside lambdas capture through both levels. `d == null`, `d != null` and `null` work on delegates, and `Pick()(x)` (calling a returned delegate) works.

- `long`, `ulong` and enums in interpolated strings: checked by a unit test against host gcc output (an enum member prints its name, an unknown value its number, `D` the number) and by a scratch program on Kickstart 2.04 (A500+) and 3.1 (A1200) (not kept as a sample). 135 unit tests pass.
- **Limit (until issue #41; see "Heap closures and events" below):** a capturing lambda that is only passed as an argument (also down several calls) or is the initializer of a local that is only called and passed on still lives on the stack of the method that created it, as described here. One that is stored, returned or added to an event is now a heap closure. A capturing lambda assigned to a local declared earlier is still `ES0099` unless that local is itself stored or freed. A lambda that captures an array is `ES0099` (pass it as a `Span<T>`). Local functions still may not capture.
- **LINQ** is turned into loops, for arrays and `Enumerable.Range` only. Steps: `Where`, `Select` (also the `(x, i)` index forms), `Take`, `Skip`, `OrderBy`, `OrderByDescending`, `ThenBy`, `ThenByDescending` (also `orderby` in a query). Terminals: `Count`, `Sum`, `Min`, `Max`, `Any`, `All`, `First`, `FirstOrDefault`, `Last`, `LastOrDefault`, `Contains`, `Aggregate` (with and without a seed). A chain, or a query with one `from`, `where`, `let` and `select`, is one loop with no sequence in memory, so it must be consumed on the spot: by a terminal call, or by `foreach`. The lambdas are pasted into the loop, so they use the surrounding locals directly (no closure) and must be expression lambdas, static method groups or delegate variables. **A sort** copies the elements and their keys into stack arrays as large as the source, sorts them with a stable insertion sort (O(n²): fine for hands of cards, slow for thousands) and goes on from the sorted copy, so keep the source small: the stack on a 68000 is only a few KB by default. Keys must be numbers, `char`, `bool` or enums (not strings or structs); a `let` before an `orderby` in a query is `ES0099` (put it after). `ToArray` and `ToList` cannot exist: arrays have a fixed compile-time size and there is no growable list. Everything else (`ToArray`, `ToList`, `Distinct`, `GroupBy`, `Join`, `SelectMany`, `Zip`, `Reverse`, `Average`, joins and ordering in queries, `from` twice, `group`, `into`, a chain stored in a variable, LINQ over a `Span` or `Vec`) is `ES0002` (the analyzer) or `ES0099` (the emitter). `Min`, `Max`, `First` and `Last` on an empty source give 0 or `default` instead of throwing (E# has no exceptions). `Take(n)` stops before it pulls the next element.
- Sorting added afterwards: `samples/linq` is now 37 checks (8 for `OrderBy`/`ThenBy`/`orderby`: two keys, stability, structs, `Range`, with `First`/`Skip`/`Take` after) and gives the same output on dotnet, host gcc and Kickstart 2.04 (A500+) and 3.1 (A1200); 136 unit tests pass. Not verified: PowerPC, speed of the insertion sort on a real 68000, a sort of a large source (stack use).
- Verified (before sorting): `samples/lambdas` (16 checks: capture of one and two locals, writes through a capture, a captured local changed after the lambda was made, a user delegate type, method groups, a lambda in a lambda, closures made inside a loop, `null` delegates, `this`) and `samples/linq` (29 checks: every step and terminal above, index forms, structs, `Enumerable.Range`, `foreach` over a chain, queries with `let`, a chain inside a lambda) match dotnet and host gcc, and run on Kickstart 2.04 (A500+) and 3.1 (A1200) in FS-UAE. 134 unit tests pass. Full regression with both samples added: 17 samples on both Kickstarts, 579 checks ok, no failures.
- Not verified: PowerPC; speed on a real 68000 (a delegate call is two loads and an indirect call; a fused LINQ loop is the loop you would write by hand); the generated C compiled with `--debug`; a delegate as a struct field or a static field initializer (the typedefs may come in the wrong order); a block lambda with more than one statement inside a LINQ chain (`ES0099`: use an expression lambda or a loop).

## Heap closures and events (samples/closures, issue #41)

Capturing lambdas can now be stored and outlive the method that made them, and classes can declare field-like events. There is still no garbage collector: a stored closure has an owner who frees it, as with objects.

- **Two kinds of closure, chosen by the compiler from where the lambda goes.** A *borrowed* closure (the lambda is an argument, or the initializer of a local that is only called and passed on as an argument) is unchanged: an environment of pointers on the creating method's stack, no allocation. A *stored* closure is a lambda that is assigned to a field, a static, an auto-property, a property setter or an array element, added to an event with `+=`, returned (also from an expression-bodied member or as a lambda's result), passed to a parameter marked `[Owned]`, or held in a local that is one of these, is captured by a stored closure, or is freed with `Heap.Free`. The compiler follows a delegate through parentheses, casts, `!`, `?:`, `??`, `??=` and switch expressions. A delegate local used anywhere else that it does not recognise is made a heap closure (safe, at worst never freed), never left on the stack. Only lambdas that capture something are closures; a lambda without captures and a static method group have a null environment and nothing to free.
- **Where the captured variables live.** Each C# scope that declares a variable captured by a stored closure (a method's parameters and top-level locals, or a nested block such as a loop body) gets one heap *frame* (calloc), allocated when the scope is entered, so each loop iteration gets its own variable, as in C#. The method, borrowed closures and stored closures all use the variable in the frame, so writes are shared both ways. A frame holds a reference to the frame of the enclosing scope (and to `this`, kept in a method's outermost frame), so a closure reaches outer variables and closures inside stored closures work. The delegate value stays `{ fn, env }`; `env` is the innermost frame that holds something the lambda captures.
- **Ownership and freeing.** Frames are reference counted. The scope that made a frame holds one reference and drops it when the scope ends (gcc's `cleanup` attribute, so `return`, `break` and `continue` are covered); each stored closure value holds one more. `Heap.Free(ref d)` on a delegate drops its reference and sets it to null (a delegate without a heap environment: just null). Copies of a delegate are aliases, like object references: free once, through one owner. A frame is freed when its last reference goes. `Heap.LiveClosures()` returns the number of closure references not yet freed (0 on the dotnet host, where the GC owns closures), so a program can check for leaks; `samples/closures` ends with that check.
- **`[Owned]` (new attribute in `ESharp`).** Delegate parameters are borrowed by default: the caller's closure may be on its stack, so the callee may call it and pass it on as an argument, but storing it, adding it to an event, returning it, freeing it, putting it in a tuple, returning it from a lambda (also an expression-bodied one, such as `q => q`) or capturing it in a stored lambda is error **ES0012** (analyzer), also when it is first copied into a local (the analyzer follows locals; the emitter has a backstop that gives `ES0099`). Mark the parameter `[Owned] Action a` to keep it; a capturing lambda passed there is then a stored closure owned by the callee. A property setter's `value` counts as owned (the call site is an assignment). **An `[Owned]` parameter or a property setter takes a reference to the value it is given** (issue #110), whatever the callee does with it (stores it, or, since #85, only captures it in a stored lambda whose frame releases it). The caller's reference is handed over, with no new one, only when the caller gives it up: a new lambda, a call that always returns new closures, `null`, a method group, or a local (also an `[Owned]` parameter or a setter's `value` passed on) that owns its closure (only ever given new lambdas, `null` or such calls) and for which this is the last use: nothing reads it after the call (also not later in the same call), the call is not in a loop that does not declare the local, not inside a nested lambda, and the local is not freed, stored, returned, copied, captured by a stored closure or given away anywhere else on a path that reaches the call (a use on another branch of the same `if`/`else`, `?:`, switch statement or switch expression does not count, so `if (x) Heap.Free(ref c); else Keep(c);` hands `c` over; a lambda on the stack, passed as an argument in an earlier statement, may call it). Every other value gets a reference of its own at the call (`es_closure_retain`, as `E += x` does): a field, a static, a property, an array element, a call that may return a kept delegate (with the same `ES0013` warning as for events), and a local that is used again, freed, stored, captured or given away more than once. So every owner frees its own reference: a caller may `Heap.Free` a field or a local after passing it, and a frame that holds a captured local also releases the local's own. When such a local owns a closure that nothing else frees on the call's path (it is only given away more than once, used after the call, given away in a loop, or freed or stored only on another branch; a capture by a lambda on the stack is only a use), the emitter warns with **ES0013** and asks for `Heap.Free(ref x)` after its last use. Not covered: the warning is a check of the source, not of every path, so a `Heap.Free`, store or return that runs on the call's path only under a condition of its own (`Keep(c); c(); if (y) Heap.Free(ref c);`) silences it, and when `y` is false that closure leaks with no ES0013 (`Heap.LiveClosures()` and LeakSanitizer show it). Every case left to the program is a leak, never a double free. Setters means set accessors with a body (also virtual and abstract properties); an auto-property is a field store as before (the field takes the value as it is, like `F = G` between fields: the program frees one of them). Before #110 the caller's reference was always handed over, so passing a field to a setter that only captures `value` and then freeing the field was a use after free since #85, and a storing callee fed a value the caller then freed was one already before.
- **Events.** `public event Action Clicked;` (also `Action<T...>` and user delegate types returning void, static events, events of a base class used through a derived class) is a list of handlers in the object. `+=` of a new value hands its reference to the event: a lambda, or a call to a method of the program (not virtual or an interface member) whose every return is a new lambda, `null` or such a call, or `?:`/`??`/switch of those. Any other call (one that may return a delegate it keeps) is treated as shared, so the event takes its own reference; that is never a use after free, but if the call did make a new closure its reference leaks, and ES0013 warns there. `+=` of a variable, field, property or element makes the event take its own reference, so that owner still frees it. Mixing the two kinds in one `?:` is `ES0099` (split it). `-=` removes the last matching handler (same function and same environment, as C#'s delegate equality) and drops the event's reference. `Clicked?.Invoke(...)`, `Clicked(...)` and `Clicked.Invoke(...)` call every handler in order; arguments are evaluated once. A raise works on a snapshot, as in C#: handlers added during a raise are not called by it, handlers removed during a raise still are, and the removed entries are released once no raise is running (so a handler may remove itself). `Clicked == null` is true when there are no handlers. `Heap.Free(ref Clicked)` inside the class drops every handler; an object that owns events should do that (in its own `Dispose`) before `Heap.Free` of the object, which does not look inside.
- **ES0014 (error).** E#'s own generics (user generic structs and methods, `Vec<T>`, `Pool<T>`, ...) instantiated with a delegate type, such as `Vec<Action>` or `Put<T>(ref T slot, T x)` called with a lambda: the monomorphised copy would store or pass on closures with no tracked owner. Spans and tuples of delegates are `ES0099`. Use an array of delegates or a class with delegate fields.
- **Frames own the delegates they hold (issue #85).** When a stored closure captures a delegate variable, the frame that holds that variable releases the variable's closure when the frame itself is freed, if the variable owns it: an `[Owned]` parameter, a setter's `value`, or a local that is only ever given new lambdas, `null` or calls that always return new closures, and that is otherwise only called, compared, passed to borrowed parameters, removed from or added to an event (the event takes its own reference) or `Heap.Free`d (which nulls it, so the frame then releases nothing). A variable whose value is copied anywhere else (into a field, another local, a return, or handed over to an `[Owned]` parameter or a setter without a reference of its own, see `[Owned]` above) or that starts as an alias (a local copied from a field) is not owned and is never released by the frame: its other owner frees it, as before. A local given a lambda over the variables of its own scope (or over `this` in the same method) would keep its own frame alive; such a value takes no reference to the frame at all and the frame releases nothing for it, so the two are freed together. Not covered (leaks as before, shown by `Heap.LiveClosures()`): an owned delegate that is overwritten (the old closure is not released; free it first), a local given a lambda over a scope nested inside its own (a cycle through the inner frame) unless the program frees it, and an `[Owned]` parameter that is neither stored nor captured (nothing frees it at the end of the method).
- **ES0015 (warning).** `E -= <lambda>` never removes anything: each lambda is a function of its own, so it equals no handler that was added (in C# too). Keep the handler in a variable or field, add that and remove the same variable. A capturing lambda there is also `ES0099`.
- **ES0013 (warning).** The analyzer warns when a field, auto-property, static or event is given a capturing lambda but no `Heap.Free(ref X)` exists anywhere in the program, and when a local holding a capturing lambda is added to an event (the event takes its own reference) and the local is never freed, stored or returned. The emitter also gives it for a local that owns a closure and is given to an `[Owned]` parameter or a setter that takes its own reference (see `[Owned]` above) while nothing frees the local's own.
- **Still `ES0099`:** a stored lambda that captures a `for`/`foreach` variable, a pattern or `out` variable, a `using` or switch-section local (copy it into a local declared in a block), an array, or a borrowed delegate parameter; a stored lambda inside a borrowed lambda that captures the outer method's variables or `this`; a borrowed capturing lambda assigned to a local declared earlier that is not itself stored; events with `add`/`remove` accessors, assigned with `=`, whose delegate returns a value or has `ref`/`out` parameters, events in structs and interfaces; `?.` other than `x?.Invoke(...)`, and `?.Invoke` on a delegate that returns a value. Instance-method groups (`b.Clicked += OnClick;`) are still `ES0099` (wrap them in a lambda).
- **Behaviour that differs from C#.** Raising an event with no handlers with `Clicked()` does nothing (C# throws a NullReferenceException; use `?.Invoke` for code that runs under both). A lambda that captures only `this` gets a frame per call of its method, so `-=` with a new lambda that captures only `this` matches only within the same method call (in C# it matches by object). `Heap.Free(ref obj)` on an object whose events still have handlers leaks those handlers (free the events first, in the object's own `Dispose`), and a handler that frees the object owning the event while that event is being raised is undefined (the raise still touches the event afterwards). Leaks and use after `Heap.Free` are the programmer's to avoid, as with objects.
- **Cost.** A stored closure is one calloc per entered scope that holds captured variables (not per lambda) and a reference count. The frame is allocated every time the scope is entered, even on paths that never make the closure (a getter that returns a closure only sometimes still pays one calloc and free per call); an event is a growable array (calloc, 4 handlers at first, doubling). A borrowed closure costs what it did before (nothing on the heap).
- Lambdas in instance field and auto-property initializers (`public Action F = () => { };`) now compile (their functions were not emitted before). C# does not let such a lambda capture anything, so it has no closure to free.
- The class structs of the generated C now come after the span, tuple and delegate typedefs, so a class can hold delegate fields and events (before, a delegate field in a class did not compile in gcc; not seen in any sample).
- **Verified (2026-11-16):** `dotnet test`: 467 passed, 2 skipped (the OS4 VM and SDK-backed BindGen tests), 0 failed; 28 of them are new in `HeapClosureTests`: `samples/closures` under dotnet and as host-gcc C (same 20 ok lines), the same C under AddressSanitizer, LeakSanitizer and UBSan (no use after free, no leak at exit), host-gcc runs of returned and static closures, `return`/`break`/`continue` out of scopes with frames, nested stored lambdas, events (order, arguments evaluated once, the same handler twice, base-class events), constructors, setters, auto-properties and `this`, `?.Invoke`, a deliberate leak caught by both `Heap.LiveClosures()` and LeakSanitizer, 8 `ES0099` forms, 6 `ES0012` forms and 3 allowed uses, and `ES0013` both ways. `esharp test samples/closures`: host 20 ok; `--target m68k` on A1200 / Kickstart 3.1 (40.069) in FS-UAE 20 ok, no FAIL, no gcc warnings; `--target sdl --docker esharp-sdl` 20 ok; `--target os4` in the AmigaOS 4.1 QEMU VM 20 ok; host and target agree in all three. Regression on m68k (A1200 / Kickstart 3.1): lambdas 16, linq 37, language 39, collections 20, objects 21 ok, no FAIL, host and Amiga agree; every sample builds for m68k (`esharp build --target m68k`). `samples/closures` is in the hardware test pack (`RunAll`, 20 ok expected), but the pack itself was not re-run. **After the review fixes (PR #83):** `dotnet test` 484 passed, 2 skipped, 0 failed (45 in `HeapClosureTests`, now including each review probe: delegate locals kept through `??`, `??=` and a switch expression run clean under ASan/LSan; `+=` of a call result, a conditional of calls or lambdas, and a switch expression leave `Heap.LiveClosures()` at 0; a borrowed parameter copied into a local, a lambda passed as a generic `T`, `Vec<Action>` and tuples holding delegates do not compile (ES0012, ES0014, ES0099)). `samples/closures` on m68k (A1200 / Kickstart 3.1) 20 ok and on sdl 20 ok, host agrees; lambdas 16 and linq 37 ok on m68k; every sample still builds for m68k. The os4 run was not repeated (the maintainer's VM was running). **Second review round:** `dotnet test` 490 passed, 2 skipped, 0 failed (51 in `HeapClosureTests`: a call returning a kept delegate added to an event runs clean under ASan/LSan and gets ES0013, a call that always returns new lambdas hands its reference over with no warning, borrowed delegates returned from expression-bodied lambdas are ES0012, lambdas in instance field and property initializers run). `samples/closures` 20 ok on m68k (A1200 / Kickstart 3.1), sdl and os4 (AmigaOS 4.1 QEMU VM), host agrees on each; every sample builds for m68k with no ES0012/ES0013/ES0014/ES0099. Not verified: hosted AROS and MorphOS, real hardware, speed of a raise or of a frame allocation on a 68020, and programs that keep many closures alive for a long time (fragmentation of the C heap). **Frames owning their delegates (issue #85, 2026-11-19):** `dotnet test` 605 passed, 2 skipped, 0 failed, with 6 new `HeapClosureTests` run as host-gcc C under AddressSanitizer, LeakSanitizer and UBSan: an `[Owned]` parameter captured by a returned and by a stored block lambda (`Heap.LiveClosures()` back to the start, no leak), a setter's `value` captured by a stored lambda, three aliases (a local copied from a field, an owned parameter also stored in a field, a local copied into a field: each freed once, by its other owner, no double free), nested frames (a loop body's local over the method's `[Owned]` parameter, a local over its own scope, a local given a fresh call result), the generated fini, and ES0015 both ways. With the release switched off the four run tests fail (leaks); with every captured delegate released the alias and nested tests fail (double free, cycle). `samples/closures` has two new checks (an `[Owned]` parameter and a setter's value captured by stored lambdas, covered by the final leak check): `esharp test samples/closures` 22 ok on the host, on m68k (A1200 / Kickstart 3.1 (40.069) in FS-UAE, no gcc warnings) and on os4 (AmigaOS 4.1 QEMU VM), host and target agree; `samples/lambdas` 16 ok on m68k, host agrees. **Review of #109:** the hand-over contract for `[Owned]` parameters and setters is documented above, and a new host-gcc test (AddressSanitizer, LeakSanitizer, UBSan) passes a delegate local to an `[Owned]` parameter and a field (then cleared) to a setter that only capture them: each closure is released once, `Heap.LiveClosures()` returns to its start; `dotnet test` 606 passed, 2 skipped, 0 failed (58 in `HeapClosureTests`). Not verified for this change: sdl and hosted AROS runs of the sample, the hardware test pack (now expects closures 22). **Shared values given to `[Owned]` parameters and setters (issue #110, 2026-11-19):** `dotnet test` 625 passed, 2 skipped, 0 failed (65 in `HeapClosureTests`, 7 of them new or rewritten, run as host-gcc C under AddressSanitizer, LeakSanitizer and UBSan): both repros of the issue (a field given to a setter that only captures `value`, then freed; a local given to `Twice([Owned] f)` and also freed) now run with no use after free and no leak; a field given to a storing setter, to an `[Owned]` constructor parameter and to an object-initializer setter, and an array element given to the constructor, all freed by the caller; fresh lambdas, a call that returns a new lambda, a plain local, an `[Owned]` parameter and a setter's `value` passed on, all handed over with no `es_closure_retain` in the C and no leak; a local given twice, given in a loop and called after the call, each freed once by the caller; a captured local also given away, released by its frame; ES0013 for a local given twice and never freed, none when it is freed or given once; `Heap.LiveClosures()` back to its start in each. With the retain switched off the six run tests fail (use after free); with a retain on every value the fresh-value test fails (leak). `samples/closures` has one new check (a local given to a setter, used and freed by the caller): `esharp test samples/closures` 23 ok on the host, on m68k (A1200 / Kickstart 3.1 (40.069) in FS-UAE, no gcc warnings) and on os4 (AmigaOS 4.1 QEMU VM), host and target agree; `samples/lambdas` 16 ok on m68k, host agrees; every sample emits C with no new diagnostics, and no platform code (MUI, BOOPSI hooks) gets a retain. Not verified for this change: sdl and hosted AROS runs of the sample (sdl runs in CI), the hardware test pack (now expects closures 23). **Review of #112:** a local captured only by lambdas on the stack and then given to an `[Owned]` parameter is handed over when the borrowing call ends before (before, it was retained and leaked with no warning), and a `Heap.Free`, store or second hand-over on another branch of the same `if`/`?:`/switch no longer forces a retain; ES0013 now also covers a borrowed capture and a free that is only on another branch. `dotnet test` 628 passed, 2 skipped, 0 failed; 3 new `HeapClosureTests` (host-gcc C under AddressSanitizer, LeakSanitizer and UBSan: the borrowed capture then `Keep(a)`, a stack local still calling a value given to a callee that frees it, `Heap.Free` on one branch and a hand-over on the other in an `if` and a switch, a setter storing `value` on one branch and passing it on on the other, `Heap.LiveClosures()` back to its start; ES0013 for the two new cases, none for a free on both paths) fail without the change. The emitted C of every sample is byte-for-byte the same as before the change, so the m68k and os4 runs above stand; they were not repeated.

## Inheritance, virtual members, `is` / `as` (samples/inherit)

A class can derive from one other plain class of the program: fields, methods and properties are inherited, `abstract` classes and members, `virtual` and `override` methods and properties (get/set bodies required; an automatic property cannot be virtual), `sealed override`, `base.Method()` and `base.Property`, constructors with `: base(...)` and `: this(...)` (a constructor without an initializer runs the nearest explicit parameterless base constructor first), and a derived class used where its base class is expected (assignment, arguments, returns). `x is Derived`, `x is Derived d`, `x is not Derived`, `x is Derived { Field: ... }`, `x as Derived` and `(Derived)x` work between classes of a hierarchy. A class that implements an interface passes that to its derived classes; an interface call reaches the most derived override. How it is built in C: a derived class's struct starts with its base class's struct (`es_base`), so a pointer to the derived object is a pointer to the base object. A hierarchy with virtual members or subclasses has one const table of function pointers per class (`X_cvt`, whose first member is the base's table) and the root object starts with a pointer to its class's table; a virtual call is one load and one indirect call. `is`/`as` compare the class's id (its table's address) along the base chain, so they cost a short loop. Classes outside any hierarchy compile to exactly what they did before. Class constructors are now two functions (`X_new` allocates, `X_new_init` runs the body on an existing object), which also fixes a bare `return;` in a class constructor.

- Verified: `samples/inherit` (24 checks: inherited fields, constructor order through `this(...)` and `base(...)`, two levels, virtual calls through the base type, a base method calling virtual ones, virtual property, base calls, `is`/`as`/pattern forms, downcast, interfaces on derived classes including an interface call that must reach an override, a derived class without a constructor over a base with one, a class outside any hierarchy, `Heap.Free` through a base variable) matches dotnet and host gcc, and runs on Kickstart 2.04 (A500+) and 3.1 (A1200) in FS-UAE, also with `--debug`. 123 unit tests pass. Full regression after the change (constructors of every class were reshaped): 15 samples on both Kickstarts, 497 checks ok, no failures.
- Not verified: PowerPC, speed of virtual calls and type tests on a real 68000, inheritance combined with generics (a generic base class is rejected with ES0007), classes from the library as base classes (rejected unless marked `[Extensible]`; see "Classes derived from platform classes"), `is`/`as` to an interface or a struct type (ES0099; from an interface value to a class works, see the game port section), a cast `(Derived)x` that is wrong is not checked (there are no exceptions: it is a plain pointer cast, as `as` is the safe form), `new` hiding of virtual members.

## RTG: graphics cards (samples/rtg)

`Video.HasRtg(w, h)` says whether a retargetable graphics driver (Picasso96, CyberGraphX, the AmigaOS 4 or MorphOS graphics system: anything that provides `cybergraphics.library` v40) has an 8-bit mode of at least that size. `Video.OpenRtg(w, h, depth)` opens the screen on the card (always 8 bits per pixel; `depth` is the number of colours the program uses, 1..8, so the planar assets and `SetColor24` work unchanged), and `Video.IsRtg()` says which kind of screen is open. `Video.Open` is unchanged and uses the native chipset. The library is opened only while a call needs it and its base is a private variable (`es_CyberBase`, set through the `CyberGfx.SetBase` intrinsic): linking the usual `CyberGfxBase` makes libnix refuse to start the program on a machine without the library, which a first attempt did (it hung behind a "can't open library" requester on the A1200).

- Verified: on Kickstart 2.04 (A500+) and 3.1 (A1200) in FS-UAE, which have no cybergraphics.library, `samples/rtg` starts, reports "no RTG", `OpenRtg` is refused, `IsRtg` is false and the native screen draws (6 checks ok on both). On the host the fake runs the RTG path and the fallback; 121 unit tests pass, including a compile test that the generated C uses the private base. Full regression after the AGA work: 13 samples on both Kickstarts, 439 checks ok, no failures.
- Not verified: any run on an RTG screen (no Picasso96 or CyberGraphX install here to test with), the AmigaOS 4 and MorphOS builds of this code, the speed of planar blits through an RTG driver (each is converted; a chunky blit path is not written yet), mode selection other than "best 8-bit mode of at least this size", windowed or non-8-bit RTG screens.

## AGA: 256 colours, 24-bit palettes (samples/aga)

`Video.Open(w, h, depth)` now takes up to 8 bitplanes (256 colours) on an AGA machine (A1200, A4000; Kickstart 3.0 or newer). `Video.HasAga()` says whether the chipset is there (it asks graphics.library for the best chip set with `SetChipRev`, which a program has to do before the AGA modes work: a bare boot has them off). Without AGA, `Open` refuses more than 5 bitplanes (Kickstart 2.04 would otherwise open such a screen and then misbehave), so a game can try 8 and fall back to 5. `Video.SetColor24` / `SetPalette24` take 0x00RRGGBB (8 bits per channel); on a screen with 5 planes or fewer they round to 4 bits, so the same code runs on OCS. `esharp assets` takes `"aga": true` with up to 256 colours and writes `uint[] NamePalette` (0x00RRGGBB, exact when the image has at most 256 colours, median cut above that; no dithering yet) next to the 8-plane data. The blitter calls (`Blit`, `BlitRegion`, `BlitMasked`, `FillRect`) are the same ones, now with up to 8 planes.

- Verified: `samples/aga` on Kickstart 3.1 (A1200 in FS-UAE, which emulates AGA): 8-plane screen opens, the 256-colour image blits with its exact 24-bit colours (all 256 checked by reading pixels back), pen 255 draws, a 16x16 colour chart screenshot looks right (`docs/images/phase5-aga-a1200.png`). On Kickstart 2.04 (A500+, no AGA) the same program checks the fallback: the 8-plane screen is refused, a 5-plane screen opens and `SetColor24` rounds to 4 bits. Host and unit tests cover the 24-bit asset conversion.
- Not verified: real AGA hardware, hires or interlaced AGA modes (the screen is the default lores mode, 320 wide), HAM8, copper effects, speed of 8-plane blits on a 68020/68030 (the blitter does 8 planes; the CPU does little), AGA fast-memory sprites, PPC.

## Hash collections (samples/collections)

`Dictionary<TKey,TValue>` and `HashSet<T>` (unmanaged keys and values; keys are hashed and compared by their bytes, so use integers, chars, enums or padding-free structs), plus `StringMap<TValue>` and `StringSet` for string keys (compared by characters; the map keeps the key strings it is given and does not copy them, so use literals or other long-lived strings). Open addressing in raw memory (`Mem.AllocFast`), grows at 3/4 full, no exceptions: `Add` returns false on a duplicate or out of memory, a missing key reads as the zero value. `Set`/indexer add or replace, `TryGetValue`, `ContainsKey`, `Remove`, `Clear`, `Destroy`; enumerate with `for (int i = d.First(); i >= 0; i = d.Next(i)) { d.KeyAt(i); d.ValueAt(i); }`. Compound assignment through an indexer with computed arguments (`counts[Word(i)] += 1`) now works.

- Verified: `samples/collections` prints 20 `ok` lines on the host (no leaked blocks), natively through host gcc with the same output, and on Kickstart 2.04 (A500+) and 3.1 (A1200) in FS-UAE, including a free-memory check around a quiet block of add/remove/destroy.
- Not verified: speed on a real 68000 (the byte-wise hash is a simple loop), tables with hundreds of thousands of entries, PPC.
- Limits: values and keys must be unmanaged (so no class or `string` values; store a `Vec<T>` or a plain struct), no `foreach` over a table, no reference-type keys, no custom comparers. The E# names clash with `System.Collections.Generic` when both are imported (the test project removes that implicit import).

## Sound (samples/sound)

`Sound` (in `ESharp.Platform`) plays 8-bit samples through audio.device: up to four voices, one Paula channel each, allocated by `Sound.Open()`. Samples are generated in code (`Square`, `Triangle`, `Noise`; chip RAM, freed with `Sound.Free`) or loaded from sound files: `Sound.Load(path)` reads a WAV (PCM, 8 or 16 bit, mono or stereo, mixed down to 8-bit mono) or an IFF 8SVX (uncompressed or Fibonacci-delta; first octave only, loop points ignored) into chip RAM, and `LoadWav` / `Load8svx` do the same from bytes already in memory (for example an embedded asset). `Sample.Rate` is the file's rate and `Sound.PeriodForRate(rate)` gives the period for natural pitch. A sample is cut off at 131070 bytes (one audio.device write). A failed load gives an empty sample (`Data == null`). The file calls are `Files.ReadAll`, `WriteAll` and `Delete` (whole files; dos.library on the Amiga, `System.IO` on the host). `Play(in sample, period, volume, cycles)` uses a free voice (or the oldest), `Busy`, `Stop`, `Close`, and `PeriodFor(hz, length)` convert a pitch. On the host the calls are recorded (`Sound.HostPlays` etc.) and `Dos.Delay` lets voices finish, so game logic that plays sounds can be tested under dotnet.

- Verified: `samples/sound` prints 21 `ok` lines (9 of them for loading: WAV 8-bit mono, WAV 16-bit stereo, 8SVX, Fibonacci-delta 8SVX built in memory, refusal of other data, a write-then-load round trip through a file, a missing file, delete, period for a rate) on Kickstart 2.04 (A500+) and 3.1 (A1200) in FS-UAE, and on the host. The loading checks use test files the sample makes itself (`RAM:` on the Amiga), not files from real tools. That shows audio.device opens, accepts writes, reports a voice busy and then free, and that Stop and Close work.
- `Sound.Available` (new, issue #57): true when sound is open or a trial `Open` succeeds (closed again); a failed trial is remembered. False where no audio hardware works (AmigaOS 4 in the QEMU VM, see "AmigaOS 4.1 VM runs"); a game should then run silently. `samples/sound` and `samples/assets` then print a note and `skip` lines for the playback checks; on a classic Amiga (`AMIGAOS3`) a failed open is still a FAIL, because Paula and audio.device are always there. Host: `Sound.HostHasAudio = false` makes `Open` fail (unit test: the sound sample with no audio has 0 FAIL, its skips, no leaks, and agrees with the normal host run). Re-run after the change: A1200 / Kickstart 3.1 21 ok (sound) and 17 ok (assets), SDL headless 21 ok (sound), host and target agree.
- **Not verified:** how it sounds (the headless emulator gives no audible output), real hardware, volume and period accuracy, PPC. Not verified: loading a WAV or 8SVX written by a real sound editor (only files this repo's sample builds), 8SVX with several octaves, WAV with extra chunks before `data` beyond the skip logic, a WAV over 128 KB, a PPC run. The gcc build of `Files.WriteAll` warns about a discarded `const` (harmless).
- Full ten-sample regression re-run after string interpolation: no failures on both ROMs.

## Regression after classes and interfaces

All ten samples (hello, phase2, memory, generics, properties, operators, language, screen, cards, rummy) re-run on Kickstart 2.04 (A500+) and 3.1 (A1200) after the class and interface work: 360 checks ok, no failures. `samples/language` also passes with `--debug` (22 ok on both ROMs). After interface values were added the ten samples were run again: 366 ok, no failures, and `samples/language` passes with `--debug` too (26 ok on both ROMs). Not verified: PowerPC, real hardware.

## Rummy sample (samples/rummy)

A two-player rummy against a greedy bot (draw from stock or pile, discard, knock at 10 or less deadwood), written from scratch from the public rules with original code and the shared card sprite sheet. It exercises `Vec<byte>`, `ref`/`out` parameters, tuples, switch expressions, a lambda, the `Font` and the mouse. Verified: 35 checks on the host (including 40 bot-against-bot games with all 52 cards accounted for), and on Kickstart 2.04 (A500+) and 3.1 (A1200) the self-checks (3 bot games there) plus a scripted mouse game (draw, discard, bot reply, second turn on the A1200; the A500+ is slow enough that the script's later clicks arrive while the bot is still thinking) with a screenshot (`docs/images/phase4-rummy-a1200.png`). Not verified: real hardware, how long a bot turn takes on a real 68000 (a few hundred hand analyses; it is noticeable on the emulated A500+), knocking by mouse on the emulator, a full game played to the end on the emulator.

Found while building it: `out var` declared in an `if` condition was scoped to the `if` in the C output but lives on in the enclosing block in C# (fixed, tested). `Input.PressX/PressY` give the pointer position at the moment of the click.

## Bitmap font and strings

`Font` (`src/ESharp.Platform/Font.cs`) is a built-in 5x7 font for printable ASCII (`Draw`, `DrawChar`, `DrawInt`, `Width`, integer `scale`), drawn in one colour on a transparent background (on the Amiga now one `BltTemplate` per line, see the game port section; first it was filled rectangles), so it needs no assets and works at any screen depth. Strings now support `s.Length` (bytes) and `s[i]` (a byte). Verified by 5 pixel-exact checks in `samples/screen` on the host and on Kickstart 2.04 (A500+) and 3.1 (A1200). The previously unrun samples (hello, phase2, memory, generics, properties, operators, language, screen, cards with scripted input) were all re-run on both Kickstarts after the language batch: 296 checks ok, no failures. Not verified: speed of long texts on a 68000 (one `RectFill` per pixel run), non-ASCII text.

## Phase 1: Hello world (emulator gate met; real hardware not yet run)

> Historical record: the runs below on Kickstart 2.04 / A500+ were done before the minimum system became the A1200 (see "Minimum system" at the top). They were true when run and are kept as dated evidence; the current test matrix is Kickstart 3.1 (40.069) on `--model A1200`.


Gate: runs in an emulator and on the host.

| Item | State |
|---|---|
| Repo scaffold (solution, projects, README crediting Amiga E) | Done |
| Roslyn front end + subset analyzer (`ES0001`-`ES0010`, `ES0100`) | Done |
| C emitter: static classes/methods, ints, structs, enums, statics, control flow, `[AmigaLib]` calls, `#line` | Done |
| `[EntryPoint]` -> `main()` | Done |
| `esharp new` / `esharp build` / `esharp run` | Done |
| .NET test host + xUnit | Done (`HostConsole` captures `Dos.PutStr`) |
| Generated C compiled and run natively (host gcc + `proto/dos.h` shim) | Done, in tests |
| Pinned toolchain image (`docker/Dockerfile`): m68k, AmigaOS 4 PPC, MorphOS PPC, AROS x86-64, by digest | Done |
| Hello sample builds with the real compilers for m68k, os4 and morphos (`esharp build --target X --docker`) | Done: m68k yields a valid hunk executable, os4/morphos PPC ELF |
| `esharp run` launches FS-UAE with the output mounted as DH0:; `--headless` captures output | Done: hello prints `Hello from E#!` on an emulated A500 (historical; FS-UAE 3.1.66, built-in AROS ROM replacement) |
| Same run on the Linux dev host (Ubuntu, dotnet 10.0.402, FS-UAE 3.2.35, AROS ROM replacement) | Done: prints `Hello from E#!`, exit 0 |
| Run in FS-UAE with a real Kickstart | Done on the Linux dev host (FS-UAE 3.2.35, headless): Kickstart 2.04 (37.175) on A500+ (historical, no longer in the matrix) and Kickstart 3.1 (40.069) on A1200 both print `Hello from E#!`, exit 0, 5-8 s. Kickstart 1.x was out of scope (historical: the floor was then 2.04; it is now 3.1 on an A1200, see "Minimum system") |
| Run on real hardware | **Not done** |
| Run the PowerPC builds (os4, morphos) | os4: **done in a QEMU pegasos2 VM** (AmigaOS 4.1 FE Update 3; `esharp run/test --target os4`, see "AmigaOS 4.1 VM runs"). MorphOS: **not done**. PowerPC real hardware: **not verified** |

## Phase 2: data types (done on host and both Kickstarts; PPC not run)

> Historical record: the runs below on Kickstart 2.04 / A500+ were done before the minimum system became the A1200 (see "Minimum system" at the top). They were true when run and are kept as dated evidence; the current test matrix is Kickstart 3.1 (40.069) on `--model A1200`.


Gate: logic tests pass on host and Amiga. `samples/phase2` prints one `ok NAME` line per check and
must print the same 32 lines everywhere.

| Item | State |
|---|---|
| Fixed-size arrays: `T[] a = new T[N]`, `= { ... }`, `new[] { ... }` as locals and static fields; `Length`, indexing, `foreach` | Done: emitted as C arrays (`T a[N] = {0}`); `[ChipRam]` works on static arrays |
| `Span<T>` / `ReadOnlySpan<T>`: indexing, `Length`, `Slice`, `foreach`, implicit array -> span and span -> read-only span | Done: emitted as `{ ptr, length }` structs; arrays are passed to methods as spans |
| Inline arrays in structs (`unsafe struct` with `fixed byte X[8]`) | Done: C array member; indexed through a pointer, no span conversion |
| Subset rule `ES0011`: no heap, jagged, multi-dimensional, reassigned or non-constant-length arrays; no array parameters or return types | Done |
| Operators on structs (static `operator` methods, explicit conversions) and static methods in structs | Done: become C functions (`Es_ESharp_Fix_op_Multiply_ESharp_Fix_ESharp_Fix`) |
| Instance methods and constructors with arguments on structs | Done: a method is a C function taking `T *_this` first (`c.Bump(2)` -> `Card_Bump(&c, 2)`); a constructor returns the struct (`new Card(5, 1)` -> `Card_new(5, 1)`), with overloads, early `return`, `this.X` and unqualified calls. The receiver must be a variable, field, array/span element or pointer, not a call result |
| `Fix`: 16.16 fixed point (`+ - * /`, comparisons, `FromInt/FromRaw/ToInt/Frac`) in `ESharp.Runtime` | Done. Multiply is four unsigned 16x16 partial products: checked in the m68k-amigaos-gcc 6.5.0b `-m68000 -O2` assembly, it is four `mulu.w` and no `__mulsi3` call (a first signed version did call it), and it matches a 64-bit reference over about 6000 random and edge pairs. Divide by `Fix` uses a 64-bit intermediate (`__divdi3`), so it is slow on 68000. Cycle counts are **not measured** |
| Generics: generic structs and generic static methods, monomorphised | Done as a source-to-source pass before emission (`Monomorphizer`): each use (`Pair<int>`, `Pick<Fix>(...)`, inferred `Pick(true, 1, 2)`, nested `Pair<Pair<int>>`) is renamed (`Pair__int`) and a copy of the declaration with the type arguments substituted is added next to the original; the pass repeats until nothing generic is left (limit 16 rounds, ES0098). Copies carry `#line` so errors and the C `#line` output point at the generic source. Constraints are accepted and ignored. A library generic (such as `Pool<T>`) needs publicly accessible type arguments, otherwise Roslyn reports CS0122 in the library copy. Generic classes (ES0008), generic methods from outside E# source, generics inside generic types' methods called on other generic methods of a generic type, and generic nested types of generic types are not supported. Tested on host, host gcc and m68k, see `samples/generics` |
| `Pool<T>` (typed fixed-capacity pool, `ESharp.Platform`) | Done: O(1) `Alloc` (zeroed) / `Free` (returns false for foreign, misaligned or double-freed pointers, in every build), `Reset`, `Destroy`; freed slots are filled with 0xDD with `--debug`. `samples/generics` has 24 checks, same output on dotnet (no leaks), host gcc and m68k on Kickstart 2.04 (A500+) and 3.1 (A1200), with and without `--debug` |
| Properties on structs and static classes | Done. Auto-properties (`{ get; set; }`, get-only set in a constructor) are plain fields (instance) or static variables; properties with accessor bodies or `=>` become functions `T_get_X(&v)` / `T_set_X(&v, value)` (static ones take no receiver). Reads, assignment, compound assignment (including user-defined operators such as `Fix +=`) and `++`/`--` work through variables, pointers, array elements, `this`, and inside generic structs. A write to a property with accessor bodies must be a statement (its value is not kept): `x = (s.P = 3)` is `ES0099`, as is compound assignment on a receiver that is not a plain name/member/element chain. Indexers, object initializers that set a property with accessor bodies, and initializers on instance auto-properties are still `ES0099`. `samples/properties`: 18 checks, same output on dotnet, host gcc, and m68k on Kickstart 2.04 (A500+) and 3.1 (A1200), with and without `--debug` |
| Chip RAM budget report (`esharp build --chip-budget 256k`) | Done for constant sizes, 68k only: sums static `[ChipRam]` data, `new Arena(n, true)`, `new Pool<T>(n, true)` and `Mem.AllocChip(n)`, prints each with its source line and the total, and fails with `ES0030` over the budget. Struct sizes use m68k-amigaos-gcc layout (alignment capped at 2), checked against the compiler's `sizeof` for two structs. Each call site counts once, however often it runs; sizes computed at run time are listed as such and not summed; reservations inside generic code that are not instantiated with constants are not seen. PowerPC targets report nothing. Checked against a real run (#148, `samples/chipcheck`, Kickstart 3.1 on an A1200 in FS-UAE): the report's numbers are exact for the sizes asked for; the Amiga's own overheads are on top (see the notes below). Only the pool sum was wrong (it left out the padding of the free list) and is fixed |
| Implicit user-defined conversions and indexers on structs | Done. `operator implicit` is applied wherever C# applies it (initializer, assignment, argument, return, operand) by calling the conversion function; `Fix` now converts implicitly from `int` (`Fix f = 3; f + 2`). Indexers (`this[int i]`, several indices, overloads, expression-bodied, in generic structs) are accessor functions like properties: `g[3]` is `Grid_get_Item(&g, 3)`, writes, `+=` and `++` are statements calling the setter. Same limits as properties (a write used as a value, or compound on a call-result receiver, is `ES0099`). `samples/operators`: 20 checks on dotnet, host gcc, and m68k on Kickstart 2.04 (A500+) and 3.1 (A1200) |
| Host: sample runs under dotnet and as generated C with host gcc (`-Wall -Werror -fwrapv`) | Done, in tests |
| m68k: sample built with m68k-amigaos-gcc 6.5.0b and run in FS-UAE 3.2.35 | Done: 32/32 ok on Kickstart 2.04 (37.175, A500+) and Kickstart 3.1 (40.069, A1200) |
| os4 / morphos builds and runs of the phase 2 sample | os4: 32 ok in the AmigaOS 4.1 VM, same as the host. MorphOS: **not verified** |
| Real hardware | **Not done** |

Notes and limits:
- Bounds checking is off by default: indexing out of range is undefined in a normal build. `esharp build --debug` (or `CompileOptions.BoundsChecks`) checks every array and span index (`ES_IDX`), prints `file(line): index N out of range 0..M` to stderr and exits with 20; `--debug` also defines `DEBUG`, which makes `Arena.Reset` fill with 0xDD. Raw pointer indexing is never checked. Verified: host gcc tests, and the memory and phase2 samples built with `--debug` pass on Kickstart 2.04 (A500+) and 3.1 (A1200). Not verified: where the stderr message appears on a real Amiga (a program started from the Workbench may show nothing), and the cost on a 68000.
- Overflow wraps: all targets now compile with `-fwrapv` to match unchecked C#.
- Arrays have no heap form; a `Span<T>` is the only way to hand one to another method. Spans cannot be stored in fields (C# forbids it for ref structs).
- `Slice`, `foreach` and `Length` on a span or array need a plain name or member access, not a call (a `foreach` over a GetEnumerator collection may use a call result: it is copied first).
- Only `Fix` (16.16) exists; an 8.8 `short` type and a `Fix` square root/trig table are not written.
- Constructor initializers (`: this(...)`), static constructors, calls on temporaries (`Make().Get()`) and a constructor combined with an object initializer are still `ES0099`.

## Memory (step 1 done)

Chip RAM budget report against `AvailMem(MEMF_CHIP)` (#148; `samples/chipcheck`; `esharp test samples/chipcheck --target m68k --model A1200 --kickstart <rom>`: 6 ok on the host, 6 ok on Kickstart 3.1 (40.069) and 6 ok on hosted AROS x86-64 (`--target aros`), no differences; the same sample also runs as host C in `CEmitterTests`):
- Dynamic reservations: `AvailMem` is read before and after each one, with no output in between (on an Amiga the console handler allocates memory while text is written: 208 bytes were lost over six lines, which looks like a leak but is not). Rule on m68k: `AllocVec` asks exec for size + 4 (size longword) and exec rounds up to a multiple of 8, so the drop is exactly `(size + 4 + 7) & ~7` for the size the report gives. Measured: `new Arena(1000, true)` report 1000, drop 1008; `new Pool<Sprite>(3, true)` (8-byte items) report 43, drop 48; `Mem.AllocChip(4096)` report 4096, drop 4104; `Mem.AllocChip(13)` report 13, drop 24. All four freed: free chip RAM is back to the value at the start of `Main` exactly. Elsewhere (host fake, SDL, AROS, PowerPC) the sample only checks that the drop is at least the size (host fake: exactly the size, 1000, 43, 4096, 13; hosted AROS x86-64: 1024, 64, 4224 and 32, so its allocator adds more than the m68k one; these are not asserted exactly). A first version accepted size to size + 16 there and failed on AROS (2 ok, 4 FAIL).
- Report fix: the pool sum was `capacity * (4 + item + 1)`, but `Pool<T>` pads the free list (4 bytes per slot) up to a multiple of 8 so the items are aligned: it is now `((4n + 7) & ~7) + n * item + n` (3 slots of 8 bytes: 43, was 39). Test: `ChipBudgetTests.Pool_size_includes_the_padding_of_the_free_list`. Generated code of every sample is unchanged (only the report's arithmetic changed).
- Static `[ChipRam]` data is loaded with the program before `Main`. Compared with `obj/m68k/chipcheck.map`: report 1000 + 12 = 1012 bytes, map `.bsschip` 0x3e8 (1000) + `.datachip` 0xc (12) = 1012, equal. Cost at load, measured as free chip RAM at the start of `Main` over the same program built without the two arrays: 1048 bytes more than without, 36 over the report. Where the 36 go, from reading the HUNK_HEADER of both executables (the build without the arrays has 3 hunks, 5148 code + 36 data + 56 bss bytes; the build with them has 5: code 5164, data 36 and bss 56 unchanged, plus chip data 12 and chip bss 1000): LoadSeg allocates every hunk as size + 8 (the hunk header: size longword and next-segment pointer) rounded up to a multiple of 8. The chip data hunk, 12 bytes, takes 24 (8 header + 4 rounding = 12 over); the chip bss hunk, 1000 bytes, takes 1008 (8 header, no rounding = 8 over); the code hunk is 16 bytes longer (5148 -> 5164, so 5156 -> 5160 and 5172 -> 5176: 16 more) because of the two statements in `Main` that touch the arrays (`Gfx[0] = 1; Copper[0] = ...`; not disassembled, so which instructions is not shown). 12 + 8 + 16 = 36, and 1012 + 36 = 1048, the measured difference. The 36 is therefore not a constant: it is 8 per static hunk plus rounding of that hunk to 8, plus whatever code the program has because of the arrays. The report is not changed: it counts the reserved sizes, and the header and rounding of a loaded hunk depend on how the linker groups sections, which a source-level report cannot know without the link map. Gfx 1000 -> 2000 bytes lowers free chip RAM by exactly 1000, 1000 -> 1001 by 8 (rounding to 8). So the report is a lower bound for what the program takes: expect each dynamic reservation to cost 4 to 11 bytes more than its size (the 4-byte size word of AllocVec, then rounding to 8: `(size + 4 + 7) & ~7`) and each static hunk 8 bytes of header plus its rounding to 8.
- Not verified: AmigaOS 4 (the sample was not run in the VM; the PowerPC report prints nothing), MorphOS, Kickstart 3.0, `new Vec<T>` initial capacity (listed by the report, not part of this check), real hardware.

| Item | State |
|---|---|
| `Mem.AllocChip/AllocFast/Free/AvailChip/AvailFast`, `Arena` (design in MEMORY.md) | Done: exec `AllocVec`/`FreeVec`/`AvailMem`; host fake with a 512 KB chip budget and leak tracking |
| `sizeof(T)` and `new Span<T>(pointer, length)` in the emitter | Done |
| `samples/memory`: 19 checks | Done: same output on dotnet (no leaks), host gcc, and m68k on Kickstart 2.04 (A500+) and 3.1 (A1200), including a check that chip blocks are below 2 MB |
| AmigaOS 4 / MorphOS allocation calls, fast-RAM paths | **Not verified** |

## Phase 3: screen (gate met on the emulator; real hardware not run)

> Historical record: the runs below on Kickstart 2.04 / A500+ were done before the minimum system became the A1200 (see "Minimum system" at the top). They were true when run and are kept as dated evidence; the current test matrix is Kickstart 3.1 (40.069) on `--model A1200`.


Gate: a PNG shows on an Amiga screen. `samples/screen` converts `card.png` with the asset pipeline,
opens a screen, draws blitter rectangles, blits the card, reads every pixel back and compares it with
the planar data (12 checks), then prints `SHOT` so `esharp run --headless --screenshot out.png` can save the emulator display
(see [images/phase3-screen-a1200.png](images/phase3-screen-a1200.png), Kickstart 3.1 on an A1200).

| Item | State |
|---|---|
| `Video` (`ESharp.Platform`): `Open(w, h, depth)`, `Close`, `SetColor`, `SetPalette`, `FillRect`, `GetPixel`, `Blit`, `WaitFrames` | Done on the Amiga: a quiet custom Intuition screen with a borderless backdrop window (system friendly, no hardware takeover), graphics.library `RectFill`/`BltBitMapRastPort`. 4 bits per channel (OCS) colours, palette-index pixels |
| Host fake of `Video` | Done: software framebuffer (`Video.HostPixels`, `HostPalette`), same planar decoding, so logic and asset tests run under dotnet |
| `intuition.library` / `graphics.library` bindings | Minimal set for the above; LVOs and tag values were read back from the NDK headers with the m68k compiler, not from memory. Struct offsets (Window->RPort 50, Screen->ViewPort 44) are hard-coded the same way |
| Asset pipeline: `assets.json` + PNG -> `Assets.g.cs` (`esharp assets <dir>`) | Done: own PNG reader (no dependencies), rounds to 12-bit colour, exact mapping when it fits the colour budget (2..32) or median cut otherwise, planar chip data (`[ChipRam]`, rows padded to 16 pixels) and `NamePalette`/`NameWidth`/`NameHeight`/`NameDepth`. Transparent pixels become entry 0 (black), and `"mask": true` also writes `NameMask`, a one-plane mask (1 = opaque) for masked blits. **Dithering, ILBM and sound inputs: see "Asset dithering, ILBM and sound assets" below**, and the step is incremental (below): `esharp build`/`run` regenerate `Assets.g.cs` when it is missing or older than `assets.json` or a listed input file (PNG, ILBM, WAV, 8SVX), and you commit it (a test fails if the committed file drifts). **Build step (new):** `AssetBuilder.Sync` compares mtimes (inputs: the manifest and every PNG it lists, including manifests of `esharp.include` directories) against `Assets.g.cs`; when stale it regenerates and rewrites the file only if the text changed, otherwise it just touches it, so a no-op build writes nothing and the working tree stays clean. `esharp assets` uses the same logic (`--force` rebuilds regardless). `dotnet build` of a csproj does not run the sync (an MSBuild target was drafted and dropped untested: it missed PNGs outside the project directory and a newly created file); use `esharp build`, `run`, `test` or `assets`. A malformed `assets.json` is reported as an `esharp:` error, not a crash. An input with a future time (clock skew) costs one regeneration, then builds are no-ops again. `esharp test` runs the same sync as build/run. Unit-tested: fresh file untouched, missing file regenerated byte-identical, touched PNG (same pixels: touched only; changed pixels: rewritten), newer manifest is stale. **Verified through the CLI (host only):** after the full `dotnet test` (160 passed) on the rebased branch, `esharp build samples/screen --emit-only` on a clean tree left the working tree clean; touching `card.png` (or the shared `samples/shared/cards-hd/assets.json`, reached through `samples/cards/esharp.include`) refreshed `Assets.g.cs` without changing its text (tree clean, next build a no-op); a copy of `samples/screen` in a temp directory with one pixel changed in its PNG got a different `Assets.g.cs`; `samples/cards` built for m68k with the docker image. Unit-tested since review: malformed manifests give an error message, a future-dated input settles after one build, `esharp.include` directories and a file argument are synced. Not verified: running the cards binary after this change, a real clock-skewed checkout. The chip budget report already counts the planes |
| `fixed` statement over arrays and spans in the emitter | Done |
| Library code is only emitted when used | Done (`ReachableMethods`): all of the user's own code is still emitted and checked, but library methods and statics only when reachable. Without this a console program would pull in every library header |
| `esharp run --headless --screenshot <png>` | Done: waits for the program to print `SHOT`, captures the Xvfb display with `xwd` and writes a PNG. `Dos.FlushOutput()` is needed because output redirected to a file is buffered until the program ends |
| Host tests | Done: host run of the sample, PNG round trip, quantiser, planar packing, stale `Assets.g.cs` check, generated C contains the library calls and `__chip` data |
| m68k: `samples/screen` in FS-UAE 3.2.35 | Done: 12/12 on Kickstart 2.04 (A500+) and 3.1 (A1200), also built with `--debug`; the screenshot shows the rectangles and the card. All other samples re-run on both ROMs after the library pruning change: unchanged |
| Not verified | Parity of the generated C against host gcc for the screen sample (no graphics shim), PAL/NTSC and screen modes other than the default, closing the program while a window is open, AmigaOS 4 / MorphOS (`OpenScreenTagList` etc. unchanged there but unrun), real hardware |

## Language additions for card games

Found by comparing what a real card game needs (heavy use of collections, tuples, patterns and out-parameters) with what the emitter did. All verified by tests that compile the C and run it with host gcc, and by `samples/language` (15 checks) on host, Kickstart 2.04 (A500+) and 3.1 (A1200), also with `--debug`.

| Item | State |
|---|---|
| `ref`, `out`, `in` parameters (passed as C pointers); `out var x`, `out int x`, `out _`, `in` with a temporary | Done. Arguments must be variables, fields or array elements (not properties). Constructors with ref parameters are still `ES0099` |
| Value tuples: return values, parameters, locals, `Item1`/named elements, `(a, b) = (b, a)`, `var (x, y) = f()`, discards | Done: each tuple type is a C struct (`ES_Tuple_int_int`). A tuple as a struct field, tuple equality and nested deconstruction are not supported |
| Patterns: constant, relational, `and`/`or`/`not`, `var`, declaration, property (fields and properties, `A.B:`), positional, list, `when`; `is`, `switch` expressions and `switch` statements | Done (GNU statement expressions in the C; gcc only, which is all we target). No match in a switch expression traps instead of throwing. Positional and list patterns and pattern `case` labels since issue #12 (see "Positional and list patterns"). Type tests are to classes only, from a class or an interface value (interface or struct targets are `ES0099`) |
| Local functions (no capture) | Done: a local function that uses a local, parameter or `this` of the method around it is `ES0099` |
| Static constructors, `: this(...)` constructor initializers (structs) | Done. **Static constructors run once at start-up in type order**, not lazily like in C#. Before this fix a static constructor was silently ignored |
| `Vec<T>` (`ESharp.Platform`, named so as not to clash with `System.Collections.Generic.List<T>`): growable list of values or class references | Done: `Add`, `Insert`, `RemoveAt`, `SwapRemoveAt`, `IndexOf`, `Remove`, `Clear`, indexer, `Count`, `Capacity`, `AsSpan`, `Destroy`; no exceptions (false / zero value). Counted in the chip budget by its initial capacity only |
| `Dos.PutInt` | Done |
| String interpolation and concatenation (`$"score {n,5:D3}"`, `"a" + n`) | Done: the text is formatted into one of 8 static 128-byte buffers and returned as a `string`, so it is **valid only until 8 more strings have been formatted** (use it at once: draw it, print it; copy it if it must stay) and is cut at 127 bytes. Holes: integers including `long`/`ulong` (the 64-bit ones use software division on a 68000, so they are slow; alignment `,N`/`,-N`, formats `D<n>`, `X<n>`, `x<n>`), `char`, `bool` (`True`/`False` like C#), `string`, enums (the member's name, or the number for a value that is none of them, like `ToString`; `D`/`X` give the number); `{{` and `}}` work; constant strings are folded. Not done (ES0099): floats and fixed-point, `[Flags]` combinations (printed as a number, not `A, B`), other format strings, `string.Format`, `StringBuilder`. Parity with dotnet is checked in `samples/language` |
| Heap classes (non-static `class`) | Done: fields, auto-properties, methods, constructors, static members, `new` (also with an object initializer), `null`, reference equality, arrays of references, `this`. A class variable is a C pointer (`Foo *`), `new` is `calloc` (stops with exit 20 when memory runs out), and objects are freed with `Heap.Free(ref obj)` (frees and sets the variable to null); objects never freed are released when the program ends. There is no garbage collector: keep one owner per object. **Single inheritance with `virtual`/`abstract`/`override` (see the inheritance section above), no generic classes (ES0008); instance field initializers, fixed-size array fields and nested classes work (see the game port section)**. Every E# type gets a prefixed, namespaced C name (`Es_<namespace>_<type>`, see the C names section), so a class may be called `Node`, `List` or `Window` like an NDK struct, and two types with the same name in different namespaces are apart |
| Interfaces | Plain-method interfaces (no properties, events, generic methods or default implementations). Two ways to use them: as generic constraints (`where T : IScorer`, monomorphised, any struct or class, static dispatch), and as **variable types** (`IRules rules = new FlatRules();`, fields, parameters, returns, statics): an interface value is a C struct of the object pointer and a table of functions, so the call is dynamic. Only **classes** can be converted to an interface value (a struct would need boxing: ES0099). `x == null`, `x is null`, `default`, equality (same object) and `Heap.Free(ref x)` (frees the object) work. `ref`/`out`/`in` parameters, and `is`/`as`/type patterns back to a class work. Not done: interface-to-interface conversion and tests, inheritance between interfaces |
| Lambdas, method groups and delegates (`Func<>`, `Action<>`, `Predicate<>`, user `delegate` types) | Done: a delegate is a function pointer plus an environment; lambdas may capture locals, parameters and `this` (by reference: on the stack when only borrowed, in a heap closure when stored, returned or added to an event; see "Heap closures and events"). Calls `f(x)`, `f.Invoke(x)` and `f?.Invoke(x)` (void delegates), `null` and `== null` work; field-like events (`event Action E;`, `+=`, `-=`, raise) on classes. Not done: delegates as struct fields, `delegate { }` anonymous methods, instance-method groups, combining plain delegates (`+=` outside events), local functions that capture |
| LINQ | Over arrays and `Enumerable.Range`, as fused loops: Where, Select, Take, Skip, Count, Sum, Min, Max, Any, All, First, Last, Contains, Aggregate, OrderBy/ThenBy (stack copy, stable insertion sort) and simple queries (see the top of this file). No `ToArray`/`ToList`, no sequences stored in variables |
| Still missing (needed by bigger games) | `OrderBy`/`ToArray`/`ToList`, float values in strings, `is`/`as` to interface types, inheritance from generic or library classes (except `[Extensible]` ones: the platform's `GtWindow`, and package classes) |

## Phase 4: card demo (done on the emulator)

> Historical record: the runs below on Kickstart 2.04 / A500+ were done before the minimum system became the A1200 (see "Minimum system" at the top). They were true when run and are kept as dated evidence; the current test matrix is Kickstart 3.1 (40.069) on `--model A1200`.


`samples/cards` is a playable higher-or-lower game on the Amiga screen. Together with `samples/rummy` it meets the phase 4 gate (a card game playable on an Amiga) on the emulator; real hardware is not verified.
Mouse: Higher/Lower buttons; Esc quits; it also quits after 10 seconds without input (so headless runs end).
Screenshot: [images/phase4-cards-a1200.png](images/phase4-cards-a1200.png) (Kickstart 3.1, A1200, after scripted play).

| Item | State |
|---|---|
| `Video.BlitRegion` (sprite sheet sub-rectangle) and `Video.BlitMasked` (`BltMaskBitMapRastPort`, minterm 0xE0) | Done on the Amiga and the host fake; verified pixel for pixel against the sheet on both Kickstarts |
| `Input` (`ESharp.Platform`): `Poll`, `MouseX/Y`, `LeftDown/LeftPressed/LeftReleased`, `LastKey` (raw key codes), `KeyEscape/KeySpace/KeyReturn` | Done: IDCMP mouse buttons, mouse move and raw keys on the `Video` window (IntuiMessage offsets, tag values and codes read back from the NDK headers). Host fake takes `Input.HostMove/HostPress/HostRelease/HostKey` |
| Asset masks (`"mask": true` in `assets.json`) | Done, with a test that opaque black is distinct from transparency. The quantiser now lets opaque black use palette entry 0 (it used to be mapped to the nearest other colour when the image had transparency; `samples/screen/Assets.g.cs` was regenerated) |
| `tools/CardArt`: draws `samples/cards/cards.png` (52 faces, back, arrows, star, cross; original art) | Done; run it to regenerate the sheet |
| Card library (`src/ESharp.Platform/Cards.cs`): `Rng` (xorshift32, seeded shuffle), `Deck` (suit count is a parameter, 8 suits tested, `Sort`), `Rummy` (`Points`, `IsMeld`, `Deadwood`, `Melds`, `BestDiscard`: sets and runs, ace low, best split by exhaustive search over up to 10 cards) | Done, shared by `samples/cards` and `samples/rummy` |
| `Dos.PutInt` | Done |
| `esharp run --headless --input "click X,Y;rel DX,DY;press;key N"` | Done: XTEST events (libX11 + libXtst) after `SHOT`, before the screenshot. The emulator grabs the mouse on the first click and then reads deltas, hence `rel` (1 Amiga pixel = 2 display pixels at the default window size) |
| Emitter: `null` as a span argument | Fixed: it was emitted as a call to a BCL conversion that does not exist in C (found when the screen sample failed to compile after the library change); implicit conversions are only applied for operators written in E# source |
| m68k: `samples/cards` in FS-UAE 3.2.35 | Done: 15/15 self-checks plus scripted play (3 clicks on Higher/Lower, right answers, Esc quits cleanly back to Workbench) on Kickstart 2.04 (A500+) and 3.1 (A1200, also built with `--debug`). All other samples re-run on both ROMs after the changes: unchanged |
| Host tests | Done: host run with scripted input (19 checks), drift test for the generated sheet, emit shape (`BltMaskBitMapRastPort`, `GetMsg`), null span, mask |
| Not verified | Keyboard other than Esc, mouse moves (`MOUSEMOVE` is read but only the position is used), real mouse hardware, PPC targets, 1.x-style left-handed button swaps, timing/frame counters beyond `Delay`, how samples/sound sounds |

## Next

Open work as of 2026-12-30. The GitHub issues are the live list (the v1 tracker is #6, the v2 epic is #5); this section says what each open item waits for and does not record decisions that the issues do not.

**Waiting on hardware or a person with a machine**
- **Real hardware (#7, #100):** nothing has run on a real Amiga yet. The hardware test pack (`tools/hwpack`) is ready and was run complete in FS-UAE. #7 says the THEA1200 was due on 15 December 2026; no run on it is recorded here or in the issue, so it is still "not verified". #7 also holds the follow-up to take a crash address from a real machine and check that `esharp addr` maps it (samples/crash with `--args CRASH`). #100 asks anyone with an original, accelerated or FPGA A1200 to run the pack and report. PowerPC real hardware (AmigaOS 4, MorphOS) and native AROS PCs are not done either.
- **Windows (#11):** CI has a `windows` job (build, tests with a MinGW gcc, emit-only builds, a package round trip). The issue still waits for a person on a real Windows machine to follow its test steps and try Docker Desktop, FS-UAE for Windows and VS Code. `tools/aros-hosted` is Linux-only. macOS was checked, see "VS Code support".
- **Local toolchains, part 2 (#122):** part 1 is done (configuration, `esharp doctor`, `--toolchain`, a local m68k build in CI; see "Local toolchains, part 1"). The maintainer's decision recorded in #122 (2026-11-21, following [design/TOOLCHAINS.md](design/TOOLCHAINS.md)): Docker stays the default; local m68k on Linux by copying the toolchain out of the pinned image (done); local m68k on macOS and Windows with AmigaPorts `m68k-amigaos-gcc`, documented and then verified by hand on real machines (waits for those machines); os4, morphos, aros and aros-i386 stay Docker-only for now; the NDK 3.2 and OS4 SDK link library terms are to be settled separately.
- **Desktop releases from sdl (#156):** open, nothing built. A Windows `.exe` needs a Windows machine to verify (#11), a macOS `.app` needs a Mac; the Linux archive is close. The command name (`esharp publish ...`) is "to settle" in the issue.

**PowerPC targets**
- **MorphOS (#182):** steps 1 to 4 are done: the VM install, the runner (`esharp run/test --target morphos`, see "MorphOS runner"), the samples ("MorphOS: the remaining samples in the VM"), drawing, text and fonts (#189, #197, #209), sound (#199), `[Interrupt]` servers (#200, also on AmigaOS 4), `Requester.Show` and its text on the Workbench screen (#201, #206), frame pacing (#203) and the `.library` ("MorphOS shared libraries"). The asl file requester, a Workbench start by double-click from Ambient, precompiled package binaries and the boopsi slider drag run since 2026-12-29 ("MorphOS: the last sample runs in the VM"). The issue stays open for what the sections list as not run: `remove-hook`, other tablet stretches, a local `ppc-morphos-gcc`, and real MorphOS hardware. It runs in a QEMU `pegasos2` VM only.
- **MorphOS crashes and trace (#213, done in PR #215):** serial `Trace.Line`/`Value`, `Trace.Where` with a hunk and offset that `esharp addr --target morphos` maps to the C# line, and the MorphOS exception report for `samples/crash` mapped the same way; verified in the MorphOS VM only (see docs/DEBUGGING.md). Open: real MorphOS hardware.
- **AmigaOS 4.1 (VM, wave 7):** runs in the QEMU pegasos2 VM; no open issue. OS4 sound on real hardware is not verified.
- **ARiAOS4 (#212):** a watch item. Its images are not public yet (the project's own claim, not verified by us); nothing to do until they are, then the os4 sample tests on it and a look at an ARM target if an SDK and toolchain appear (an ARM target needs the maintainer's decision).

**Done for now (no open issue): AROS and sdl**
- Hosted AROS x86-64 and i386 run the samples through `esharp test --target aros|aros-i386` and `tools/aros-hosted`; native AROS pc-x86_64 and pc-i386 run them in a QEMU PC VM with `--aros-vm` (#222, "Native AROS in a QEMU PC VM"; open there: `--input`, the GUI samples, real PCs); the `sdl` target runs headless and under Xvfb. Open there: macOS and Windows for sdl (#156, #11).
- **v2 (#5):** RTG on a real card is not tried.

**Small open issues**
- **Emitter gaps reported as ES0099 (#96, #97, #98):** `string.LastIndexOf` with a start index (#96), `==` and `!=` on tuples (#97), `??` and `??=` on nullable value types (#98).
- **Sample (#99):** a small clock window (`samples/clock`).
- **Display design (not implemented):** [design/DISPLAY.md](design/DISPLAY.md) proposes logical coordinates with an integer scale, mode choice that follows the Workbench's monitor family, 256 colours with a shared palette, a gradient pen, window mode and multi-scale art. Nothing in it is built or verified; it waits for the maintainer's approval.
- **Smaller follow-ups:** ReAction bindings (last, if at all); the chip budget report only covers constant sizes ([MEMORY.md](MEMORY.md)); source stepping on the Amiga is not planned (it would need a UAE fork).

Done and no longer "next": the emulator side of the phase 1 gate (AROS replacement and Kickstart 3.1), the NuGet packages (on nuget.org since 0.1.1) and E# library packages (#31, with `esharp new --library`, precompiled binaries and the `.library` for m68k, AROS x86-64 and i386, AmigaOS 4 and MorphOS, #154), the card demo and rummy, BOOPSI, MUI and MUI custom classes (#40, #93), heap closures (#41), classes derived from platform classes (#42), os4 runs in the VM, morphos runs in its VM (#182), the `sdl` target, hosted AROS (x86-64 and i386), double buffering, local toolchains part 1 (#122), optional arguments left out of a call (#88: PR #187 by an outside contributor, verbatim-name follow-up #216; section "Optional arguments left out of a call").

## AmigaOS 4.1 VM runs (wave 7: `esharp run/test --target os4`)

The os4 target now runs unattended in a QEMU Pegasos II VM with AmigaOS 4.1 Final Edition (Updates 1-3 installed; kernel
54.57, exec 54.57, dos 54.136), which the maintainer owns; no AmigaOS file is in the repo. `ESHARP_OS4_VM` names the VM directory
(`bboot`, `Kickstart.zip`, `amiga.img`, optional `qemu-data/`); unset, the CLI says "set ESHARP_OS4_VM to your AmigaOS 4.1
VM dir". Details and the exact hook lines: `tools/os4vm/README.md`.

How it works: the program, a script `autorun` and a helper `estype` (`tools/os4vm/estype.c`, embedded in the CLI and
compiled with `ppc-amigaos-gcc`) go on an ISO labelled `ESTEST` (Rock Ridge mode 755, so the files are executable in OS4).
QEMU boots a new qcow2 overlay of `amiga.img` (so test runs never write the installed disk) with `-append serial` (BBoot
passes it to the kernel, which then sends its debug output to the serial port) and `-display none`. A one-time hook at the
end of `S:User-Startup` executes `ESTEST:autorun` when that volume is present, before `LoadWB`. The script runs
`program | estype`; estype writes each line with `DebugPrintF`, prefixed `ES: `, between start and end markers that carry
a per-run nonce. The host polls `obj/os4/run/serial.log`, takes a `screendump` through the monitor socket after `SHOT`
(PPM -> PNG), and quits QEMU at the end marker or the timeout. Trace output (`--trace`) now uses `DebugPrintF` on
AmigaOS 4 (it was a no-op stub) and goes to the `--serial` file with the other non-program lines.

Measured: boot to the program about 9 s from the QEMU start; a whole `esharp test --target os4` (host run, os4 build,
CD, boot, run) 12-16 s per sample. Booting by hand to the Workbench screen takes about 23 s.

Decisions and things found on the way:
- `SER:` reaches the serial file too, but serial.device dropped characters (a typed script lost parts of most lines);
  `DebugPrintF` output was complete, so the program's output goes through estype.
- The AmigaOS 4.1 shell pipe delivers one empty line before the first command's output (`Echo "a" | estype` shows it; a
  redirect to a file does not): estype drops exactly one leading empty line on standard input (checked: `Echo ""` still
  gives one empty line).
- The hook first used `Run` (asynchronous): Workbench and its WBStartup window then came up over the cards sample's
  screen, so the screenshot showed Workbench. It now executes the script synchronously before `LoadWB`; the GadTools
  sample still opens its window on the Workbench screen (intuition opens it on demand).
- AmigaOS 4 renamed `Flush` and `DeleteFile` (`FFlush`, `Delete`): screen, cards and sound did not link. The generated C now
  includes the SDK's `dos/obsolete.h` after `proto/dos.h` on `__amigaos4__` (no change for other targets).
- Warm reboots do not work in this VM; every run is a fresh boot. Only one VM may run at a time: the CLI refuses while a
  `qemu-system-ppc` uses the VM directory, and esharp runs wait for each other (`/tmp/esharp-os4vm.lock`).
- Cleanup: the QEMU started by a run, and its `/tmp/esharp-os4-<id>` dir, are also removed on SIGTERM/SIGHUP/SIGINT and process
  exit (not only in the normal path); `/tmp/esharp-os4vm.pid` lets the next run reap a qemu orphaned by SIGKILL (unit test with
  a fake qemu). `install-hook`/`remove-hook` now wait 15 s + 15 s for the disk before the power-off `quit`, keep
  `amiga.img.bak-<time>`, and verify with a second boot before reporting success (run 2026-11-11 on a scratch copy of the disk, not the real amiga.img: remove-hook then install-hook, each with backup, commit and a passing check boot; the real disk was not touched. The explicit claim that 30 s is enough for the filesystem to flush is not verified, only that the result survived a reboot).

The hook (installed 2026-11-11 with `python3 -I tools/os4vm/os4vm.py install-hook`, which typed one command through the
monitor's `sendkey`, checked the result on the serial output and then ran `qemu-img commit` of the overlay; the original
file is kept as `S:User-Startup.pre-esharp` and `remove-hook` puts it back; both commands were run once):

```
;BEGIN ESHARP-TEST (E# os4 test harness hook, see tools/os4vm/README.md in the E# repo)
Assign >NIL: ESTEST: EXISTS
If NOT WARN
  If EXISTS ESTEST:autorun
    Execute ESTEST:autorun
  EndIf
EndIf
;END ESHARP-TEST
```

Read-only backup of the disk before any change: `amiga-backup-2026-11-11.img` in the VM directory (not touched).

Verified (`esharp test samples/X --target os4 --docker esharp-amiga-toolchain`, `ESHARP_OS4_VM` set, one VM at a time):

| Sample | Host | OS4 | |
|---|---|---|---|
| hello | prints `Hello from E#!` | same | `test` reports FAIL only because hello has no ok lines (as on m68k) |
| phase2 | 32 ok | 32 ok | agree |
| language | 35 ok | 35 ok | agree |
| collections | 20 ok | 20 ok | agree |
| generics | 24 ok | 23 ok, 1 FAIL | `impossible pool fails cleanly`: `new Pool<Card>(100000000, true)` asks for about 1.3 GB, which the 2 GB VM grants |
| lambdas | 16 ok | 16 ok | agree |
| linq | 37 ok | 37 ok | agree |
| refs | 18 ok | 18 ok | agree |
| inherit | 24 ok | 24 ok | agree |
| operators | 20 ok | 20 ok | agree |
| properties | 18 ok | 18 ok | agree |
| memory | 19 ok | 17 ok, 2 FAIL | `chip block is in the chip address range` (the check `< 0x200000` assumes classic chip RAM; OS4 has none) and `free returns the chip RAM` (OS4's `AvailMem(MEMF_CHIP)` did not grow back by 4096 after the free) |
| dates | 19 ok | 19 ok | agree |

Platform samples never run on OS4 before (`esharp run ... --target os4 --screenshot`):
- screen: 17 ok, screenshot viewed (rectangles, blitted card, font). The 320x200 screen shows in the top-left corner of a
  640x480 display (mode selection on the RTG system; not scaled). Now centred: see "Sound, timing and screen on OS4" below.
- cards: 15 ok, screenshot viewed (table, cards and buttons drawn; it then ends after 10 s without input).
- sound: 12 ok, 1 FAIL: `audio.device opens` (AmigaOS 4's audio.device is AHI's, and the VIA AC97
  driver reports "soft resume timed out" in QEMU; "no audio.device in this install" was wrong, see below). File loading and the sample checks pass.
- timing: 8 ok, 1 FAIL: `ten frames owe about ten steps at the frame rate`; "50 WaitVBlank calls took 0 ms", so `WaitTOF`
  does not wait on the sm501 display in QEMU (the sample's "not real time" note is printed too). The E clock part works.
  Fixed in wave 8 (below).
- trace (`--trace --serial f`): output `trace sample done, sum 14`, and the serial file has every Trace line
  (`trace start` ... `trace end`).
- Also run once: aga 6 ok, asl 3 ok, fonts 10 ok (topaz and a disk font), iff 10 ok, keys 8 ok, names 12 ok, rummy 28 ok,
  gui 2 ok (the window on the Workbench screen in the screenshot; it then waits for a click, so the run ends at the
  timeout: no `--input` for os4), assets 15 ok and 1 FAIL (`audio.device opens` again), controls 10 ok and 2 FAIL
  (lowlevel.library is present, but `port 1 set to a CD32 pad reads as a pad` and `port 1 then reads as a joystick`
  fail: the port reads kind 0), hwinfo prints exec 54.57, 68020 "yes", AGA "yes" and chip = fast free RAM (OS4 answers
  the classic questions that way).
- rtg does not link: `ICyberGfx` is undefined (the cybergraphics interface is not set up for os4).
- Workbench still boots normally without the test CD (screenshot of the Workbench screen after 35 s, via
  `os4vm.py start` on an overlay of the hooked disk), and with a CD labelled ESTEST without `autorun` (the remove-hook boot; checked with the first, `Run` form of the hook only).
- Regression on m68k after the emitter changes: `esharp test samples/language --target m68k` with Kickstart 3.1 on A1200:
  35 ok on both sides; `samples/trace` with `--trace --serial` prints every Trace line as before. 292 unit tests pass
  (`Os4VmTests`: settings, autorun script, serial parsing, QEMU arguments, the embedded estype, the os4 C; plus a VM run
  that is skipped when `ESHARP_OS4_VM` is unset, and passed here with it set).

### Fixes from the first VM runs (wave 8, issue #57)

| Sample | Before (OS4) | After (OS4) | Host, m68k A1200/3.1, hosted AROS, SDL |
|---|---|---|---|
| rtg | did not link (`ICyberGfx`) | 7 ok, 0 FAIL, host agrees | host 7; m68k 5 ok (no card, fallback checks); unchanged |
| memory | 17 ok, 2 FAIL | 19 ok | host 19, m68k 19, hosted AROS 19, SDL 19 |
| generics | 23 ok, 1 FAIL | 24 ok | host 24, m68k 24, hosted AROS 24, SDL 24 |
| controls | 10 ok, 2 FAIL | 12 ok (host 12) | m68k 9 ok (no lowlevel in Libs:), unchanged |
| gui, cards, keys with `--input` | no input | see below | |
| language (smoke) | 35 ok | 35 ok | m68k and AROS not re-run for this |

- rtg: `cybergraphics.library` has no interface in `-lauto`, so `ICyberGfx` was undefined. The emitter now defines it for
  `CyberGfxBase` on `__amigaos4__` only: `CyberGfx.SetBase(lib)` does `GetInterface(lib, "main", 1)` and `SetBase(null)` does
  `DropInterface` (the library is still opened and closed by `Video` around each use, as before; other targets expand the
  macro to the old plain assignment). On OS4 `Video.HasRtg(320,200)` is true (every OS4 screen is on the graphics system), the
  RTG screen opens and draws, and `Video.Open`'s screen reports `IsRtg()` true too, so the sample skips "the native screen is
  not RTG" there (`#if PPC`, prints a note, the check name stays so the counts agree).
- memory: the chip address range check (`< 0x200000`) and "free returns the chip RAM" are skipped on PPC (each prints a `note:` line and then `ok`
  with the same name so the counts agree). Observed on OS4 in the VM: the free chip figure did not come back up by 4096 after
  `FreeMem`; the cause (separate pool or allocator caching) was not determined. MorphOS is not verified (no run). m68k and AROS (`!AROS` already skipped the first) still check the second.
- generics: the 1.3 GB pool succeeded in the 2 GB VM. `Pool` now refuses a capacity whose block does not fit in 32 bits
  (before, `capacity * itemBytes` wrapped to a small block), and the sample asks for 2,000,000,000 items, which fails on every
  target without allocating.
- controls: with no pad or joystick attached, OS4's `ReadJoyPort` answers `JP_TYPE_NOTAVAIL` (kind 0) for port 1 even after
  `SetJoyPortAttrsA` accepted a forced type (it returns true). That is the documented "nothing usable here" value, so on PPC
  the two read-back checks accept it and print a note instead of failing; m68k, AROS and the host still require the forced kind. Whether a
  real pad on real OS4 hardware reads as a pad is not verified (no pad in the VM).
- `--input` for os4 (`Os4Input.cs`): see `tools/os4vm/README.md`. Verified on the OS4 VM: `samples/gui` `--input "click
  208,101"` shows `Hello, Amiga!` in the screenshot and prints `ok Hello clicked`; `"click 208,101;click 57,45"` (Hello,
  then the close gadget) ends the program (`ok a click arrived`, `ok the reply is Hello, Amiga!`, `ok the close gadget arrived`,
  `ok the window is freed`); `samples/cards` `"click 80,145;click 240,145"` prints `guess higher: right`, `guess lower: right`
  (the screenshot shows the new cards and the pointer on the button) and `"click 80,145;key 69"` prints `quit` (Esc);
  `samples/keys` `"click 400,300;key 96+32"` gives `pressed key 32 (qualifier 32769), typed 65` (Shift+A). Clicks land on the
  asked pixel without a scale factor. Keys outside the table (`Os4Input.KeyName`) are rejected with a message.
- Review nits from #56: the serial parser now takes `ES: ` only at the start of a line (stray control characters before it
  are skipped; the kernel lines seen in real logs never carried a prefix in front of it), with a test; the VM unit test is a
  real xunit skip unless `ESHARP_OS4_VM_TESTS=1` (it passed with it set: 13 s); `os4vm.py start/install-hook/remove-hook` take
  the same lock file with `flock` and wait (tested against another `flock` holder; interoperation with the CLI's .NET
  `FileShare.None` lock is not verified by a run, only by .NET's flock use on Unix).
- `dotnet test`: 296 passed, 1 skipped (the VM test, opt-in), 0 failed (was 292 plus the new tests for the parser, the input mapping and the cybergraphics C).

Not verified / not done:
- PowerPC real hardware (Pegasos II, AmigaOne, X5000, ...). MorphOS: still not run.
- The program's return code (the pipe hid it; read since issue #118, see "`esharp test` on hosted AROS, and the target program's return code"), a crash (it should end at the timeout with the Grim Reaper waiting; not
  provoked).
- All os4 findings from issue #57 are addressed: the ones above in this section, and sound, timing and the screen mode in the
  next section (sound in the VM is a QEMU limitation and is skipped cleanly).
- macOS or Windows hosts for the harness (it uses `/proc` and `/tmp`; Linux only so far).

### Sound, timing and screen on OS4 (wave 8, issue #57)

**Sound: a VM limitation; E# now degrades cleanly.** A probe program in the VM (a throwaway, `List`/`Version` through
dos `Execute` and test `OpenDevice` calls) found: `DEVS:audio.device` 53.3 and `DEVS:ahi.device` 6.6 are installed, with the AHI
drivers in `DEVS:AHI` (via-ac97, sb128, emu10kx, Envy24, CMI8738, cs4281, ...), their `DEVS:AudioModes`, `ENV:Sys/ahi.prefs` and
the AHI prefs editor. `OpenDevice("ahi.device", AHI_NO_UNIT)` succeeds (AHI itself loads), but `ahi.device` unit 0 and `audio.device`
both fail (-1, IOERR_OPENFAIL), and at that moment the serial log shows `[VIA-AC97] Error: soft resume timed out!`: the
driver for the Pegasos II's on-board VIA AC97 (QEMU's `via-ac97` function of the emulated VT8231) does not get the codec to
answer, so AHI unit 0 cannot open and audio.device, which plays through it, cannot either. That is the emulated sound
hardware, not E#. Decision: keep the audio.device path on AmigaOS 4 (it is the OS's own AHI-backed audio.device, so programs
need no second code path; an `ahi.device` path would fail the same way here because it uses the same unit 0 driver) and report
unavailability cleanly: `Sound.Available` is false, `samples/sound` and `samples/assets` print a note and `skip` lines.
Not tried: other QEMU sound devices (QEMU has `ES1370`, which AHI's sb128 driver may support, but that needs a QEMU argument in
the harness and AHI prefs for unit 0 on the VM disk; out of scope here). Not verified: sound on real AmigaOS 4 hardware.

**Timing: fixed in `Frame.WaitVBlank`** (timer.device fallback, see "Frame timing").

**Screen: centred in the nearest mode.** A second probe listed the display database: the sm501 board offers
640x480, 800x600, 1024x768, 1280x720, 1280x800, 1280x960 and 1280x1024 (CLUT8 and RGB16), and the classic mode IDs (`PAL:640x480
LowRes` and so on) are aliases of 640x480 board modes; `BestModeIDA` for 320x200 (depth 4, 5 or 8) answers `PAL:640x480 LowRes`.
There is no 320-wide mode, and the OS does not scale a smaller screen, so `Video.Open` on AmigaOS 4 (`#if AMIGAOS4`) now asks
`BestModeIDA` for the nearest mode, reads its nominal size (`GetDisplayInfoData`, `DTAG_DIMS`; offsets measured into `Layout.g.cs`),
opens the screen at that size with `SA_DisplayID`, and puts the backdrop window, which every drawing call and the mouse
coordinates use, in the middle. m68k (PAL lowres, window at 0,0) and AROS are unchanged; a card with a 320x200 or 320x240 mode
would get it and an offset of 0 (not verified: no such card here). Screenshots viewed: screen before (top-left corner) and after
(centred), cards, rummy, aga and assets centred on the 640x480 display.

Verified (AmigaOS 4.1 VM, `ESHARP_OS4_VM` set, `--docker esharp-amiga-toolchain`):

| Sample | Before (wave 7) | After |
|---|---|---|
| sound (`test`) | 12 ok, 1 FAIL | 13 ok, 0 FAIL, 8 skipped; host and OS4 agree |
| assets (`test`) | 15 ok, 1 FAIL | 15 ok, 0 FAIL, 2 skipped; host and OS4 agree; centred |
| timing (`test`) | 8 ok, 1 FAIL | 10 ok, 0 FAIL; 1000 ms for 50 frames, 64 frames paced; host and OS4 agree |
| screen (`test`) | 17 ok (corner) | 17 ok, centred; host and OS4 agree |
| cards (`run`) | 15 ok | 15 ok, centred |
| rummy (`run`) | 28 ok | 28 ok, centred |
| aga (`run`) | 6 ok | 6 ok, centred |

Regression elsewhere: A1200 / Kickstart 3.1 (40.069) in FS-UAE (`esharp test --target m68k`): sound 21 ok, timing 10 ok, screen
17 ok, assets 17 ok, all agreeing with the host; `run samples/screen` screenshot unchanged (top of the PAL display); `run samples/cards`
with the AGENTS.md input: 15 ok, `guess higher: right`. Hosted AROS (nightly 20261106, `--target aros` builds): timing 10 ok
(1000 ms, no pacing), cards 15 ok with a scripted click (`guess lower: wrong`), screenshot unchanged (top-left). SDL headless
(`esharp test --target sdl --docker esharp-sdl`): timing 10 ok, sound 21 ok, agreeing with the host. 299 unit tests pass.

## Known limits of the emitter

Reported as `ES0099` rather than miscompiled: the closure forms listed under "Heap closures and events" (a stored lambda that captures a `for`/`foreach`/pattern/`out` variable, a borrowed delegate parameter, or a variable from outside a borrowed lambda; events with accessors, assigned with `=`, returning a value or in a struct), delegates in struct fields, `is`/`as` to an interface or struct type, ref returns from properties, indexers, delegates and virtual or interface members, `foreach` over anything but arrays, spans and struct/class GetEnumerator types (interface enumerators, `Dispose`, ref `Current`), the pattern forms listed under "Positional and list patterns" (extension `Deconstruct`, `ITuple`, a slice capture that would copy), records, `==` on tuples, `??` on nullable value types; `[InlineAsm]` and `[Interrupt]` (done, see their section) still give it for: operands that are not 32-bit-or-smaller integers or pointers, instance methods, `[Interrupt]` on sdl, and `&Method` of anything but an `[Interrupt]` or `[HookEntry]` method; `[HookEntry]` on sdl or with another signature than three pointer-sized parameters.

Two types whose C names meet after joining with `_` (namespace `A_B` class `C` and namespace `A` class `B_C`) are reported
(ES0099); rename one.

## Targets

CPU and OS are separate axes. `AMIGA` is defined for every Amiga-family target; narrow with `M68K` / `PPC` and `AMIGAOS3` / `AMIGAOS4` / `MORPHOS`.

| `--target` | Compiler | Symbols |
|---|---|---|
| `m68k` (default) | `m68k-amigaos-gcc` 6.5.0b | AMIGA M68K AMIGAOS3 |
| `os4` | `ppc-amigaos-gcc` 11.5.0 | AMIGA PPC AMIGAOS4 |
| `morphos` | `ppc-morphos-gcc` 15.2.0 | AMIGA PPC MORPHOS |
| `aros` | `x86_64-aros-gcc` 9.1.0 | AMIGA X86_64 AROS |
| `aros-i386` | `i386-aros-gcc` 6.5.0 (esharp-aros-i386) | AMIGA I386 AROS |

PowerPC notes: both PPC targets are big-endian, so asset formats need no change. `[ChipRam]` is a no-op on PPC (chip memory is allocated at run time there). `[InlineAsm]` takes PowerPC code in `Ppc`; without it the PPC targets run the method's C# body. `[AmigaLib]` offsets are 68k library vectors; the PPC targets call through the same `proto/*.h` names, so the emitter output is identical. Not yet covered: WarpOS/PowerUP (no prebuilt toolchain found) and AROS.

## Asset dithering, ILBM and sound assets (samples/assets, issue #13)

`assets.json` gained three things; existing manifests produce byte-identical output (the drift tests still pass).
- `"dither": "fs"` (Floyd-Steinberg, left to right) or `"ordered"` (4x4 Bayer) on an image, default none. It works from the full 8-bit source colours when colours are reduced (median cut, the 12-bit OCS rounding even when the rounded colours fit the budget, and AGA). An image whose colours map exactly (each source colour equals its palette entry) is left alone, and transparent pixels neither receive nor give error, so the mask and index 0 are unchanged.
- An image `file` may be an IFF ILBM (`.iff`, `.ilbm`, `.lbm`; detected by content). `Ilbm.Read`: BMHD, CMAP, CAMG (read; HAM and Extra-Half-Brite are rejected with an `esharp:` error naming them), BODY uncompressed or ByteRun1, 1 to 8 planes (24-plane true colour also reads), masking none, mask plane (becomes alpha) or transparent colour; lasso masking and other compressions are rejected. `Sync` treats these files like PNGs (mtime inputs), also the sound files.
- `"samples": [ { "name": "Beep", "file": "beep.wav" } ]` (WAV PCM 8/16 bit mono/stereo, or 8SVX raw/Fibonacci-delta) writes `BeepData` (`[ChipRam]` 8-bit signed mono, padded to an even length of at least 4), `BeepLength` and `BeepRate`. More than 131070 samples are cut with a `warning:` line. To play: build a `Sample` from the array (`fixed`) and `Sound.Play(in s, Sound.PeriodForRate(rate), vol, n)`.

`samples/assets` shows the three gradient versions (Floyd-Steinberg, ordered, flat) and the ILBM badge (a masked 37x24 picture, odd width, ByteRun1) and plays the beep; its input files are made by `tools/AssetSamples` (original, generated in code). It prints 17 `ok` lines. Unit tests (`AssetFormatTests`) cover dithering on gradients, transparency and mask, exact mappings, ILBM (both compressions, odd widths, mask, transparent colour, CAMG, HAM/EHB rejection, truncation, 24 planes), WAV and 8SVX reading, the manifest, the length cap, and Sync with ILBM and sound inputs. The sample is built into `tools/hwpack` (17 ok expected).

Verified:
- A1200, Kickstart 3.1 in FS-UAE: 17 ok, screenshot viewed.
- After the review fixes: 248 unit tests pass, and the A1200 / Kickstart 3.1 run of samples/assets gives 17 ok again (its generated Assets.g.cs did not change). Hosted AROS was not re-run after the fixes (no platform code changed).
- Hosted AROS (nightly 20261106, run on a private copy of the AROS directory): 17 ok, screenshot taken but not viewed.
- The `assets` entry of the hwpack has been run in FS-UAE (A1200, Kickstart 3.1) through `tools/hwpack/run-emulated.sh`: every program gave its expected ok count (PR #79), 17 ok for `assets`. Real hardware: not verified.

Not verified: sound was not audible (no OpenAL device in the emulator; only Busy/Stop was checked), a malformed-ILBM size above 4096x4096 pixels is rejected (unit-tested only), ILBM files written by real paint programs (only files written by our own writer in tests, so odd real-world files such as 4-bit CMAPs are untested), dithered output of photographic images beyond the generated gradient, 8SVX with several octaves, real hardware.

## Emitter and SDL follow-ups (issue #12)

- A constant string compare (`const string K = "x"; static bool B = K == "x";`) is folded to `true`/`false` in C, so it is valid in a static initializer (it emitted an `es_streq` call).
- The `??` ES0099 names the case: "nullable value type" only for `T?`; other left types say what is supported.
- `a.Equals(b)`, `object.Equals(a, b)` and `object.ReferenceEquals(a, b)` on class references are reference equality, in a program where no class declares `Equals(object)`. ES0099 (with the reason) for: `Equals` on a struct or enum (`ValueType.Equals`), a user `Equals(object)` called or declared in the program (E# has no `object` type, so a virtual call of it is not supported), and boxed arguments. Not done: a virtual call of a user override.
- Member-level C name collisions (class `A_B` member `C` against class `A` member `B_C`: static fields, static properties, enum members, methods, constructors) are reported as ES0099 on the later declaration. They are not mangled apart.
- SDL: `es_sdl_blit` gets the data lengths and stops the program with a message when the planar data (depth planes) or the mask is too short, like the host fake's exception; ES0102 also explains CS0117 for a member that exists only in the Amiga build of a class sdl has (`Video.Window`, `Dos.DateStamp`); the key map has the keypad, Help (0x5F), and F11/F12 as 0x4B/0x6F (no classic Amiga keys; the codes USB keyboard drivers use: not checked against hardware).
- Checked: `dotnet test` (unit tests with gcc), `esharp test samples/language` host vs m68k (A1200, Kickstart 3.1) and host vs sdl (37 ok each), `samples/names` host vs m68k (12 ok), `samples/cards` on sdl headless with input. Not verified: the new keypad/F11/F12/Help keys on a real SDL window or with XTEST; the blit-length stop on SDL was only checked in the generated text, not run with a short buffer; hosted AROS and OS4 were not run (no target-specific change).

## Small gaps from a larger game (issue #72)

- **`esharp test --args "<line>"`:** the same argument line goes to the host run (`dotnet eshosttest.dll words...`, split like the Amiga startup:
  spaces separate, "quoted text" stays together) and to the m68k, sdl or os4 run, then the checks are compared as before. Unit tests:
  `MainArgsTests` (host run with a quoted word, option parsing, refused characters), `Os4VmTests` (script line).
- **ES0011** says, in the message, to declare the parameter as `Span<T>` (also for class references) and pass the array.
- **Seen** (`esharp test samples/objects --args "SEED=42 auto"`, 21 ok, 0 FAIL, host agrees with the target): m68k on A1200 / Kickstart 3.1 in
  FS-UAE, sdl (esharp-sdl, headless) and os4 (AmigaOS 4.1 QEMU VM, `--args` in the harness script). The string search methods: a scratch program
  of 7 checks agrees between host and m68k. Not verified: `--args` with quoted words in the os4 VM, os4/MorphOS string search runs, AROS (no hosted AROS available).

## Workbench icons (issue #84)

`esharp build` for an Amiga target (m68k, os4, morphos, aros; not sdl, not `--emit-only`) writes `<out dir>/<name>.info` next to the program: a Tool icon.
Our own writer (`src/ESharp.Assets/Icon.cs`, `IconArt.cs`, written from the file layout, no SDK text or code copied; the layout is described in the
comments of `DiskObject`): the classic DiskObject (78-byte header, gadget, one 2-bitplane image, tool types) that every Amiga OS reads, then the OS 3.5 colour
image as an IFF `FORM ICON` (`FACE`, one `IMAG`, uncompressed, one byte per pixel) after it. Settings come from the project's csproj (read as XML, no MSBuild
evaluation, `src/ESharp.Cli/IconStep.cs`): `EsStackSize` (bytes, default 65536; 4096 to 16 MB), `EsToolTypes` (`SEED=42;AUTO`), `EsIcon` (a PNG up to
256 x 256: the classic image takes the nearest of the four Workbench colours, the colour image up to 64 colours, transparent pixels stay transparent; `none`
writes no icon). Default picture: a blue plate with "E#" (48 x 32, drawn in `IconArt.Default`). The stack default is a round generous number, not measured per
sample. Drawer, disk and project icons with a drawer record are not written (the writer refuses them); no selected-state image (the classic icon highlights by
complement), no RLE, no ARGB chunk.

**Workbench start and `Args`.** A Workbench start has argc 0 and argv pointing at the WBStartup message (every Amiga C startup does this); the emitted C
(only when a program uses `Args` or `Main(string[] args)`) opens icon.library (v39) only then, reads the program's own icon (`GetDiskObject` with the lock and
name from the startup message), copies the tool types into a static 2 KB buffer as the argument words and at once frees the DiskObject, drops the OS4 interface and closes the
library, so nothing stays allocated or open (the first version leaked them; the review found it). Argument 0 is the program name from the startup message. `KEY=VALUE` and `SWITCH` stay as they are;
quotes around a value (`NAME="two words"`) are removed as a Shell does. Skipped: `(NAME)` (switched off in the icon), empty ones and Workbench's own tool types TOOLPRI, STARTPRI,
DONOTWAIT and TOOLWINDOW (case-insensitive; WINDOW is not skipped, a program may use it as its own switch). At most 64 words and 2 KB of text; the rest is dropped without a message. So `Args.Value("SEED")`, `Args.Has("AUTO")` and
`args` work as from a Shell. No C# bindings were added for icon.library: the C uses the toolchain's own `proto/icon.h`, `workbench/startup.h` and `workbench/workbench.h`, so no
vector number or struct offset is written by us (the usual `IconBase` / `IIcon` names are renamed so the C startup does not open the library itself). A Shell start and
`esharp run --args` are unchanged. Host gcc tests: the tool type conversion, and a whole Workbench start against fake icon.library and WBStartup headers that count open libraries
and loaded DiskObjects (both 0 after the run). csproj values are literal only: `$(...)` is refused with a message; `Condition` and Directory.Build.props are not looked at. In a
converted PNG an opaque black pixel keeps its own palette entry (entry 0 is only for transparent pixels). Prefer icon-sized PNGs (32 to 64 pixels).

**Packaging.** The os4 test CD (`esharp run/test --target os4`) now holds `<name>.info` next to the program. `tools/hwpack/build.sh` copies each program's icon into the
pack drawer and the one-disk `hwtest.adf` (38 icons of about 2 KB; `hwtest.adf` is now 801 KB used, 79 KB free with the closures program, was 660 KB / 220 KB). The bootable
`hwtest-boot.adf` (the pack plus the AmigaOS files from the user's disk) has 88 KB free without icons (with the closures program) and the icons need about 120 KB, so it is written from a
copy of the pack without the `.info` files (it boots into RunAll, not Workbench).

`samples/wbstart` (new; `WbStart.csproj` sets `EsStackSize` 32768 and `EsToolTypes` `SEED=42;AUTO`) opens a window that shows the number of arguments, SEED, AUTO and, on
m68k, the stack size read from the task.

Verified:
- `dotnet test`: 452 passed, 0 failed, 2 skipped (454) after the review fixes. `IconTests` (13 + the Workbench-start ones; the filter run gave 13 passed before the WINDOW change): header offsets and endianness, write then read back (fields, tool types, both images),
  sizes of the classic image and the FORM, odd widths, PNG conversion, an opaque black pixel next to a transparent one, csproj properties, `$(` refused, Amiga-only, tool types reaching `Args`
  in generated C built and run with the host gcc, and a whole Workbench start against fake icon.library / WBStartup headers (quotes removed, TOOLPRI / donotwait / (OFF) / empty skipped,
  open libraries and loaded DiskObjects both 0 afterwards).
- A1200, Kickstart 3.1 (40.069) in FS-UAE 3.2.35, Workbench 3.1 disk 2 booted in DF0, the built program and `.info` in a directory hard disk: the volume window shows the
  E# icon (classic image), a double-click starts the program (scripted mouse through XTEST, screenshots looked at), the window shows `arguments 2, SEED 42, AUTO yes`
  and `Stack 32768` (the icon's stack size against the Workbench default). Re-run after the review fixes (static buffer, DiskObject freed, library closed): same result. The hardware pack's `hwtest.adf` as DF1: its window shows the icons
  (aga, asl, assets, cards, collections ... in a scrolled window); a double-click on one of them was not repeated with the final colour format.
- AmigaOS 4.1 (QEMU pegasos2, `ESHARP_OS4_VM`): the program and icon on a CD (`ESTEST`), the Workbench window shows the icon, a double-click starts the program (scripted mouse
  through the QEMU monitor, screendumps looked at) and the window shows `arguments 2, SEED 42, AUTO yes`; re-run after the review fixes with the same result. What the first try taught: OS4's Workbench dropped the whole icon when the colour image was packed at 3 bits per pixel with Depth 3; one byte per pixel with the depth field 8 is accepted (and the FACE palette field is the largest palette in bytes minus 1).
  The stack size on OS4 was not read back (the sample's probe is m68k only).
- Built with the reworked C (static buffer, release code, `.info` written each time): `samples/wbstart` for m68k, os4 and aros; `samples/mainargs` for morphos and aros. `samples/wbstart` for morphos stops at the same gadtools pointer-type errors as `samples/gui` (Gui is not ported to morphos); none of its errors mention the icon or Workbench-start code.
- Not verified: MorphOS and AROS Workbench start (the C compiles; nothing was run there: hosted AROS has no Workbench in the harness; issue #101 below adds Wanderer to the harness), real hardware, Workbench 3.1 showing the
  colour image (it reads the classic one only; GlowIcons/OS 3.5+ were not available), OS 3.5/3.9, a stack size larger than the Workbench default taking effect on OS4, a drawer
  icon for a program folder, how the colour image looks on MorphOS/AROS.

### NewIcons image; the icon on AROS and OS4 (issue #101)

Every E# icon now also carries a **NewIcons** image (NewIcons is a freeware add-on that gives Workbench 3.0/3.1 colour icons): after the
program's own tool types (`EsToolTypes`) come the marker tool type `*** DON'T EDIT THE FOLLOWING LINES!! ***`, the `IM1=` lines (normal image)
and the `IM2=` lines (selected image: the same pixels at two thirds brightness). The classic image and the OS 3.5 `FORM ICON` are written as
before. Our own encoder and decoder (`src/ESharp.Assets/NewIcons.cs`), written from the format facts (described in the class comment), with
AROS's icon.library NewIcons reader as the reference for the exact encoding (no code or comment text taken): a 5-character header (transparency,
width and height + 0x21, colour count as two 6-bit digits), the palette as RGB bytes, then the pixels at just enough bits per pixel, all as 7-bit
groups in printable characters (0x20-0x6F, 0xA1-0xD0) with 0xD1-0xFF as runs of zero groups. A reader drops the bits left at a line end, so each
line holds a whole number of values and its padding is less than one value. E#'s own limits: lines of at most 127 characters, pictures up to
93 x 93 (a larger PNG gets no NewIcons image), at most 32 colours (the default art has 7; a PNG is reduced again with the same colour reduction
and unused entries dropped). The default icon is 3570 bytes with 15 NewIcons lines (was about 2 KB). `EsNewIcons` `false` in the csproj leaves
the lines out; `DiskObject.Read` takes them out of `ToolTypes` again (into `NewIcons` / `NewIconsSelected`).

**Hardware pack floppy:** with the NewIcons lines the pack no longer fitted on one floppy (`mkadf.py: disk full`), so `tools/hwpack/build.sh`
now writes `hwtest.adf` from a copy whose icons went through `tools/hwpack/stripni.py` (removes the marker and the IM lines, standard library
only; the result is byte-identical to the icon written with `EsNewIcons` false, checked by a unit test). The pack drawer keeps the full icons.
Re-run (`--adf-only --boot-wb <wb>`, 38 programs, 39 icons): `hwtest.adf` 865 KB used, 14 KB free; `hwtest-boot.adf` (no icons) 853 KB used,
26 KB free.

**Args on a Workbench start** skips the marker and every `IM1=`/`IM2=` tool type after it (an `IM1=...` before the marker is the program's
own and is kept); AROS's icon.library, which turns a NewIcons-only icon's marker into an empty tool type and removes the IM lines, gives an
empty word, skipped as before. So the program sees only its real tool types on every OS.

**Hosted AROS harness:** `tools/aros-hosted/aros-hosted.sh` has two new options: `--files <dir>` copies a folder into a drawer `SYS:ESTest`
(with a drawer icon taken from the copied AROS tree, so Wanderer shows it), and `--wanderer` starts no program from S:Startup-Sequence:
the program and its `.info` go into `SYS:ESTest`, AROS boots on to Wanderer, and `--input` / `--shot` run after `--wait` seconds (default 25).
`xinput.py` gained `dbl x,y` (double-click) and `sleep s`.

What each system shows (default E# icon, 48 x 32):

| System | Image shown | Tool types the program gets |
|---|---|---|
| Workbench 3.1 (no NewIcons) | classic 4-colour image | `SEED=42`, `AUTO` (NewIcons lines skipped by E#) |
| Workbench 3.x with NewIcons | NewIcons image (expected; not verified) | the same |
| AmigaOS 4.1 | colour image (FORM ICON); NewIcons-only icon: colour image too | `SEED=42`, `AUTO` |
| AROS (Wanderer) | colour image (FORM ICON); NewIcons-only icon: colour image from the NewIcons lines | `SEED=42`, `AUTO` (since issue #107, see below) |

Verified:
- `dotnet test`: 588 passed, 0 failed, 2 skipped (590). New `NewIconsTests` (13, with `stripni.py` run through python3 when it is there): the default icon written by `IconStep` read back by an independent decoder in the test
  (it walks the characters the way icon.library readers do, so a padding that would make an extra value fails) for both images, pixels and
  palette; random pictures (1 x 1 to 93 x 93, 2 to 32 colours, transparent colour 0, 2, 3 or none) round trip; every NewIcons line at most 127
  characters, starting `IM1=`/`IM2=`, with no zero byte and only the allowed characters; the size and colour limits refused; a 64 x 64 PNG
  with more than 32 colours reduced to at most 32 with transparency kept; `EsNewIcons` false and a bad value; Args on a Workbench start
  (generated C built and run with the host gcc): the real lines of the default icon after `SEED=42`, `IM1=mine`, `AUTO` give exactly those 3
  words, and the AROS form (an empty marker) gives `SEED=42` alone.
- A1200, Kickstart 3.1 (40.069), Workbench 3.1 disk 2 in DF0, FS-UAE 3.2.35, `samples/wbstart` (m68k) with its new icon in a directory hard
  disk: the DH0 window shows the E# icon (classic image), a double-click starts it and the window shows `arguments 2, SEED 42, AUTO yes,
  stack 32768` (screenshots looked at; scripted mouse through XTEST).
- AmigaOS 4.1 (QEMU pegasos2): `samples/wbstart` (os4) and its icon on a CD `ESTEST`: the window shows the colour E# icon, a double-click
  starts it, `arguments 2, SEED 42, AUTO yes` (screendumps looked at). A second icon on the same CD written with only the NewIcons image
  (FORM ICON left out) also shows the colour E# plate, and started from it the program gets `arguments 2, SEED 42, AUTO yes`.
- Hosted AROS x86-64 (image `esharp-aros-hosted`, nightly 20261114, icon.library 44.11): a throwaway C probe built with the toolchain's
  `x86_64-aros-gcc` (not committed) calls `GetDiskObject` and `GetIconTagList` and `IconControl` on three icons of `samples/wbstart`:
  (a) as built (FORM ICON and NewIcons): colour image 48 x 32, palette 7, transparent colour 0, selected image present, first colours
  000000, 0E1C46, 3B72DC and a pixel checksum equal to E#'s own picture; the tool types are all 17 (AROS leaves the NewIcons lines in place
  when the icon has a colour image). (b) NewIcons only: the same width, height, palette 7, colours and checksum, decoded by AROS from our
  NewIcons lines, frameless (as AROS marks NewIcons), tool types `SEED=42`, `AUTO`, `` (3). (c) FORM ICON only (`EsNewIcons` false): the same image,
  tool types 2. Both API calls agree.
- Wanderer (`aros-hosted.sh wbstart --docker esharp-aros-hosted --wanderer`, scripted double-clicks on System, the ESTest drawer):
  the drawer shows the colour E# plate for the icon as built and for the NewIcons-only icon (screenshots looked at). AROS's own Calculator
  started from an E# icon (its program renamed next to our `.info`) opens normally.

Not verified / found:
- **A program built with the toolchain image's AROS compiler crashed when Wanderer started it** (exec `RemHead`, address error, in the
  program's task before any E# code matters), while the same program from the Shell worked and AROS's own Calculator started from
  Wanderer worked. Found and fixed in issue #107: see "Wanderer start on AROS" below.
- Workbench 3.x with NewIcons installed (the colour image on 3.1): not verified. NewIcons was not fetched (no per-user fetch script was
  added; its archive terms were not checked).
- A PNG icon's NewIcons image on a real system, MorphOS, OS 3.5/3.9, real hardware.

### Wanderer start on AROS (issue #107)

**Cause.** The x86-64 toolchain's startup code waited for the WBStartup message on the wrong address. AROS's C startup (`startup.o` and
`libautoinit.a` of the toolchain) runs a `PROGRAM_ENTRIES` function, `__startup_fromwb`, before `main`: when the process has no CLI it calls
`WaitPort` and `GetMsg` on the process's own port, `&pr_MsgPort`, at an offset compiled in from the SDK's `struct Process`. The `x86_64-aros`
toolchain (amigadev/crosstools, libraries dated February 2020) has headers without the SMP field at the end of `struct Task`; the hosted
x86-64 nightly is ABIv1 with `__AROSPLATFORM_SMP__` in its `aros/config.h`, and its `struct Task` ends with a `spinlock_t`. So `pr_MsgPort` is
at 0x100 in the toolchain's `fromwb.o` and at 0x130 in the nightly's own (the nightly's `Developer/lib/libautoinit.a`, compared by
disassembly), and the toolchain's startup waited 48 bytes too early inside the Process. A Shell start does not wait, so it was not affected.
The i386 toolchain image (`esharp-aros-i386`, built from AROS source of 2026-11-15) has headers that match the i386 nightly, and its programs
already started from Wanderer before this change (`samples/wbstart`: `arguments 2, SEED 42, AUTO yes`), so the crash was specific to the
prebuilt x86-64 toolchain. Measured with a throwaway probe started from the Shell (not committed): on the x86-64 nightly the port with node
type `NT_MSGPORT`, signal bit `SIGB_DOS` (8) and this process as its task is 48 bytes after the toolchain's compiled offset, and nothing else
in the 128 bytes after that offset matches; on i386 it is at the compiled offset. The same kind of SMP layout change had already been found
for BOOPSI objects (`es_domethod`, above).

**Fix (generated C, every AROS program).** The C of every Amiga target now has, inside `#if defined(__AROS__)` (the m68k, os4 and MorphOS
compilers never see it; sdl's C does not have it), a Workbench start entry of E#'s own. `int __nowbsupport` and `WBenchMsg` are defined in
the program, so the linker no longer takes the toolchain's `fromwb.o` out of `libautoinit.a` (those two symbols are why it was linked;
checked with `nm`: no `__startup_fromwb` in the x86-64 or i386 program any more), and `es_aros_wbstart` joins the `PROGRAM_ENTRIES` set of
`aros/startup.h` at the same priority (-50, before the console-window and command-line entries, which look at `WBenchMsg`). It asks
dos.library's `Cli()` whether this is a Shell start; if not, it finds the process port at run time (the first `MsgPort` from the compiled
`pr_MsgPort` offset up to 128 bytes after it whose node type is `NT_MSGPORT`, whose signal bit is `SIGB_DOS` and whose task is this process),
waits for the message, sets `__argc` to 0 and `__argv` to the message (what `main` and `Args` already expect), and makes a copy of the
icon's directory lock the current directory. After the program and its exit code it restores the old directory, unlocks the copy and
replies to the message under `Forbid()`, as every Amiga C startup does. No toolchain file was changed. For m68k and os4 the C differs only
inside that `#if`: built with and without it, the m68k program is byte-identical and the os4 program differs only in the source file name
in its symbol table (identical after strip).

**Harness.** `tools/aros-hosted/xinput.py` has `drag x1,y1 x2,y2` (press, move in steps, release), used to move the console window that AROS
opens for a Workbench-started program's output off the program's own window.

Verified (hosted AROS images `esharp-aros-hosted`, nightly 20261114, and `esharp-aros-hosted-i386`, nightly 20261116):
- Before the fix, x86-64: `aros-hosted.sh wbstart --docker esharp-aros-hosted --wanderer --log --input "dbl 45,135;sleep 4;dbl 368,150;sleep 4;dbl 90,128;sleep 6"`
  (System, ESTest, the wbstart icon): 1 trap, `Exec_43_RemHead`, `Hardware bus fault/address error`, task `wbstart`. i386 with the same
  input: 0 traps, `arguments 2, SEED 42, AUTO yes`.
- After the fix, x86-64 and i386, the same input plus `;drag 200,42 560,420;sleep 2`: 0 traps; the program's window shows `Arguments 2`,
  `SEED 42`, `AUTO yes` (the icon's 15 NewIcons lines skipped) and the console shows `arguments 2, SEED 42, AUTO yes, stack (not read)`
  (screenshots looked at on both). With `;click 52,42;sleep 4` added (the window's close gadget) the program ends, its windows are gone,
  Wanderer is back, 0 traps and no alert in the log, on both. `samples/gui` (no `Args`) started from Wanderer on x86-64: its window opens,
  `ok the window opens` and `ok the string gadget holds the default name`, 0 traps.
- Shell start unchanged: `aros-hosted.sh wbstart --args "SEED=7 auto"` prints `arguments 2, SEED 7, AUTO yes` on x86-64 and i386.
- Shell regression with the final C (`aros-hosted.sh <sample>`, x86-64 and i386, the same on both): language 39, objects 21, linq 37,
  lambdas 16, inherit 24, generics 24 ok, no FAIL, 0 traps; `mainargs --args 'ONE "two words" RC=5'`: 3 arguments, `two words` whole,
  `rc 5`. An earlier run of the same set gave i386 `generics` 3 traps with all 24 ok, and 3 re-runs 0 traps: the intermittent i386
  Wanderer-task traps described under "AROS i386".
- A1200, Kickstart 3.1 (40.069), Workbench 3.1 disk 2 read-only in DF0, FS-UAE 3.2.35, `samples/wbstart` (m68k) and its icon on a directory
  hard disk, opened by scripted double-clicks: the window shows `arguments 2, SEED 42, AUTO yes, stack 32768` (screenshot looked at).
- `dotnet test`: 603 passed, 0 failed, 2 skipped (605). New `ArosWorkbenchStartTests` (4): the entry is in the AROS branch of the C of
  every Amiga target and not in sdl's; built with the host gcc against stand-in AROS headers in which the process port is 48 bytes after the
  compiled offset and a port of another task sits at the compiled offset: a Workbench start waits on the right port, `main` gets argc 0,
  `Args` are the icon's tool types, the copied directory lock is current during `main` and is restored and unlocked before `Forbid` and
  `ReplyMsg`; a Shell start waits for nothing and keeps the command line; a program without `Args` replies too. With the scan cut down to
  the compiled offset only, the two Workbench tests fail.

Not verified: native AROS (pc-x86_64 or pc-i386 in QEMU or on hardware), nightlies other than these two, a start with project icons as
extra arguments (`sm_NumArgs` above 1: the message is passed on as before, `Args` reads only the program's own icon), clang building the
entry (no clang on this host; CI builds the host test C with clang -Werror).

## AROS i386 (`--target aros-i386`, issue #4)

**Toolchain image `esharp-aros-i386` (`docker/aros-i386`).** Multi-stage: Ubuntu 24.04 by digest, the AROS sources at commit
`656d2825b63dce8e3acca5e139197864169dc209` (2026-11-15, the last commit before the linux-i386 nightly 20261116 was configured; git checks
the sha), AROS's own `configure --target=linux-i386` and `make crosstools` then `make sdk`. The tarballs the crosstools rules would download
(gcc 6.5.0, binutils 2.32, gmp 6.3.0, mpfr 4.2.2, mpc 1.4.1, isl 0.25: the AROS defaults for i386) are fetched first and checked by sha256.
The final stage keeps `/opt/i386-aros` only: `i386-aros-gcc` 6.5.0 and the SDK in `/opt/i386-aros/sdk` (`--sysroot`). Image 1.3 GB. Build time
on this host (32 cores, shared, 16 jobs), `docker build --no-cache`: 817 s in all, of which crosstools 580 s and the SDK 60 s. Too long and
too big for a CI job, so it is built locally and not in CI. The SDK headers were compared with the hosted nightly's `Developer/include`: the
18164 headers the SDK has are all in the nightly, and after dropping the lines with build paths only 3 differ (`proto/cardres.h`,
`proto/ramdrive.h`, `proto/translator.h`: different generated forms); the nightly has 293 more, from contrib (AHI, ReAction classes,
expat, freetype2 and others). E# includes none of these 296, so for the libraries E# uses the two match.
The nightly's own configure line passes `--with-aros-toolchain=yes`, which means a prebuilt toolchain; with it `make crosstools` builds nothing, so the image leaves it out.

**Target.** `aros-i386` defines `AMIGA`, `AROS`, `I386` (not `X86_64`), 32-bit pointers. The struct offsets are measured, not assumed:
`tools/BindGen/layouts.sh` now measures three tables (AROS x86-64, AROS i386, m68k) and `Layout.g.cs` has an `#elif I386` table. 53 of the
229 values differ from m68k (i386 aligns LONGs and pointers to 4 bytes where m68k uses 2: Window, IntuiMessage, IOAudio, timerequest,
InputEvent, TextFont, NewGadget, Interrupt, RastPort, DBufInfo, GfxBase and ExecBase offsets), so the m68k table could not have been reused.
The rest of the AROS platform code already used `sizeof(void *)`, `nuint` and the AROS SDK macros (`AROS_LC` for MUI, plain C hooks, the
BOOPSI class-pointer probe), which are right for i386 as they are. CLI: `--target aros-i386`, `--docker` without a name means
`esharp-aros-i386`, `--mui` refused as for `aros`; the VS Code template's image prompt names it.

**Hosted i386 runtime.** `docker/aros-hosted` takes `--build-arg AROS_ARCH=i386` (tag `esharp-aros-hosted-i386`, 1.32 GB): the
`AROS-20261116-linux-i386-system` nightly (sha256 `ffeb6e7bf6407911631e793399c5f0c6e62ed2c81fcbc20c943116b86a87dcca`), `libc6:i386` and the
i386 X11/ALSA libraries the hosted kernel loads; `--build-context archive=<folder>` as for x86_64. `tools/aros-hosted/aros-hosted.sh --arch
i386` (or an image name with `i386`) runs `obj/aros-i386/<sample>`.

**A fix found on the way (all AROS targets).** Generated C wrote its out-of-memory and index messages to stdio's `stderr`, so every
program with heap objects opened posixc.library. On hosted i386 AROS a program that has posixc.library open and creates a Zune Application
crashes in the C library's exit code (`__stdc_program_end` / `__callexitfuncs`); reproduced in a 20-line C program, so it is an AROS problem
(later found: memory corruption from muiscreen.library's handler stack, issue #105, gives this kind of crash; whether it was this one is not verified),
not E#. On AROS the messages now go through dos.library (`ErrorOutput()`, else `Output()`), so no E# program opens posixc.library; other
targets keep `stderr`. New test `Aros_error_messages_use_dos_library_not_stderr` (runs the helpers with the host gcc).

**Verified (this branch):**
- `docker/aros-i386/smoke-test.sh`: hello builds as `ELF 32-bit LSB relocatable, Intel 80386` and prints `Hello from E#!` on hosted i386
  (0 traps). `docker/aros-hosted/smoke-test.sh esharp-aros-hosted-i386` passes too.
- All 42 samples built with `--target aros-i386 --docker esharp-aros-i386` and run on hosted i386 AROS in `esharp-aros-hosted-i386`, next to
  the same samples built with `--target aros` on hosted x86-64: the ok and FAIL counts are equal for 41 of them (642 ok on i386, 646 on
  x86-64; the only FAIL on both is rtg's known `the native screen is not RTG`): language 39, boopsi 37, linq 37, phase2 32, rummy 31,
  dbuffer 30, generics 24, inherit 24, patterns 23, screen 23, objects 21, sound 21, closures 20, collections 20, operators 20, dates 19,
  memory 19, properties 18, refs 18, assets 17, cards 16, lambdas 16, interrupts 14, names 12, iff 10, timing 10, controls 9, fonts 8,
  keys 8, aga 3, asl 3, textspeed 1, rtg 6 (+1 known FAIL); hello, hwinfo, mainargs, muicheck (`muimaster.library 19.81`) and trace run to
  the end without ok lines; gui, guiclass and wbstart wait for input on both arches (gui 2 ok, guiclass 3 ok before that).
- With input on hosted i386: `gui --input "click 208,74;click 47,37"` 7 ok (Hello, reply, close); `boopsi --args WAIT --input "click
  75,57;click 220,84;click 47,37"` 38 ok (button, slider page to 55, close). `cards --shot --input "click 400,300"`: the screenshot was
  looked at and shows the 640x400 table with the HD cards, the card back and the sprite.
- mui on hosted i386, when this was written: 28 checks up to `SHOT`, then a crash in the program's own task, 3 of 3 runs; with
  `Trace.Line` in every check, or with mungwall, it passed. Found and worked around later: see "MUI on hosted AROS: the muiscreen.library
  handler stack (issue #105)". Now 32 ok in 10 of 10 runs.
- Intermittent traps in the Workbench task (Wanderer) after a program has ended, on hosted i386 only: also with a program that only waits
  5 s (1 of 14 runs), so it is the nightly, not E# (when no program opened MUI before it, Wanderer is the first to open muimaster.library, so
  the muiscreen.library stack overrun of issue #105 may be the cause; not verified); the program's own output and checks are complete in those runs.
- x86-64 unchanged: every sample still builds with `--target aros`; on hosted x86-64 mui 32 ok and boopsi 37 ok; `esharp-aros-hosted`
  rebuilt from the changed Dockerfile (default `AROS_ARCH`) passes its smoke test.
- m68k on Kickstart 3.1 (A1200, real ROM): `esharp test samples/language` 39 ok and `samples/boopsi` 37 ok, host and Amiga agree.
- `dotnet test`: 586 passed, 2 skipped (the SDK-backed BindGen ones), 0 failed; after merging main (#102, NewIcons) 599 passed, 2 skipped, 0 failed, and on hosted i386 hello, language 39, boopsi 37, cards 16 re-run unchanged.

**Not verified:** native pc-i386 (the boot ISO in QEMU), real i386 hardware, CI building the image (it is not in CI).

## MUI on hosted AROS: the muiscreen.library handler stack (issue #105)

**Symptom.** On hosted i386 AROS (nightly 20261116) MUI programs failed now and then, depending on the binary's layout: samples/mui
crashed after 28 checks (bus error, PC outside every module), samples/muiclass passed 1 of 7 runs (output stopped, then the shell
trapped in `GetVar`; debug builds trapped at the first `Create` with `IntuitionBase` read as 0x32). `Trace.Line` in every check or
mungwall made them pass. Hosted x86-64, m68k and OS4 passed.

**Narrowed down** (each step a build of the generated C with changes, run on hosted i386):
- A copy of samples/muiclass whose `Main` only opens and closes muimaster.library: the shell traps in `FindVar`/`GetVar` after the
  program has ended, every run (the link of a local variable's node reads as the text "Pack"). The local variable list is intact when
  the program ends. A trace of exec's `FreeMem`/`FreeVec`/`FreePooled`/`CloseLibrary` from the program showed nothing that explained it.
- With muimaster.library opened once by another, plain C program earlier in `S:Startup-Sequence`, the same binary passes, and the
  unchanged samples/muiclass passes 10 of 10 runs. With only the libraries muimaster.library's init loads opened earlier (coolimages,
  cybergraphics, rexxsyslib, keymap, commodities, diskfont, asl) it still traps; the rest of the list (workbench, gadtools, layers,
  iffparse, datatypes, icon, locale, muiscreen) opened by another program made that program's boot crash in a task named
  "PUBSCREEN handler".
- That task is muiscreen.library's (AROS `workbench/libs/muiscreen/muiscreen_init.c`, opened by muimaster.library's init): it is
  started with `AddTask` on a stack of `AllocMem(4096, MEMF_PUBLIC)` (`MUIS_STACKSIZE`), on the task that opens the library first.
- `tools/aros-hosted/muiscreen-stack.c` (plain C, ours) measures it: it opens muiscreen.library with exec's `AllocMem` patched for its
  own task so that the stack gets 16 KB of a known pattern below it. Result, 3 of 3 runs each, the same every run: on hosted i386 the
  handler writes all 4096 bytes of its stack and **4244 bytes below it**; on hosted x86-64 (nightly 20261114) **3448 bytes below it**.
  Below the stack is the allocator's header of the stack block and then whatever block lies under it, so what breaks depends on the
  memory layout: an AROS bug, not E#. Probably the hosted kernel's task switches put the host's signal frames on the task's stack (the
  writes below the stack come in blocks of about 2 KB, and kernel code addresses are on the stack); not checked in the AROS source, and a
  native AROS was not measured. Both sizes were measured on one host (one CPU) only. If the host's signal frames are the cause, the size
  depends on the host CPU's xsave area (AVX-512 and similar state make the frame larger), so other machines may overrun by more or less
  than these numbers; the guard's 32 KB is far above both, but that is a margin, not a measurement on other hardware.

**Workaround in E# (all AROS targets).** `Mui.Open` calls `es_mui_guard_begin()` before opening muimaster.library and
`es_mui_guard_end()` after. When muiscreen.library is not loaded yet, the guard opens it itself with exec's `AllocMem` patched (`SetFunction`,
removed again right after; the vector holds a 16-byte stub in public memory that jumps through a slot, see below): only for the program's own task, only the request of 4096 bytes `MEMF_PUBLIC` that directly follows a
`MEMF_PUBLIC | MEMF_CLEAR` request of at least `sizeof(struct Task)` (the system's struct may be larger: 304 bytes on the x86-64 nightly,
176 in the x86-64 toolchain's headers). That request gets 32 KB of its own below it, so the overrun lands there. The memory is never
freed (the library never frees the stack either). When the guard is done the stub's slot is set to the system's own AllocMem and the
old vector is put back; if another task patched AllocMem meanwhile (the vector is no longer the stub) that task's patch is put back and
left alone: it calls the stub, which only passes calls on and references nothing of the program's segment, so it stays valid after the
program exits (the stub is never freed, 16 bytes). The stub is x86 machine code (`jmp` through the slot) for hosted AROS x86-64 and
i386; on another CPU `es_muis_stub` says no and the guard is skipped. A test builds the stub with the host compiler in executable memory
and calls it; the another-task-patched race itself was not exercised. Traced on hosted i386, that pair is the only match during the open. When muiscreen.library
is already loaded (Wanderer or another MUI program opened MUI first), nothing is done: its stack was set up then and the overrun hit
whatever was under it, which E# cannot change. Other targets: the guard is an empty function. The choice of the request is plain C
(`es_muis_pad`) and is run by a test with the host compiler.

**Verified:**
- After the stub change (issue #117): samples/muiclass on hosted AROS x86-64 26 ok, 0 traps, and on hosted i386 26 ok, 0 traps; samples/mui 32 ok, 0 traps on both (one run each, `--wait 0`); m68k Kickstart 3.1 with MUI 3.8 `esharp test samples/muiclass` 26 ok on host and Amiga; OS4 VM `esharp test samples/muiclass --target os4` 26 ok. Not verified: the case of another task patching AllocMem during the open.
- Debug build of samples/muiclass printing the handler task after `Mui.Open`: its `tc_SPLower` is the padded block, on hosted i386 and on
  hosted x86-64.
- Hosted i386 (esharp-aros-hosted-i386, `--target aros-i386`): samples/muiclass 25 ok, 0 traps in **10 of 10** runs; samples/mui 32 ok,
  0 traps in **10 of 10** runs (`tools/aros-hosted/aros-hosted.sh <sample> --docker esharp-aros-hosted-i386 --wait 0`). Before the
  workaround, the same command gave samples/muiclass 25 ok in 3 of 5 runs, and 0 of 8 with `Stack 1000000` before the program in the
  startup sequence; with the workaround and that stack setting 5 of 5. Screenshots (`--shot`) looked at: the custom class window (graphs
  at 70% and 20%, "Level 70", the slider at 70) and the samples/mui window (Volume 42, the list with three lines), in Zune's look.
- Hosted x86-64 (esharp-aros-hosted, `--target aros`): samples/muiclass 25 ok and samples/mui 32 ok, 0 traps, 3 of 3 runs each.
- A1200, Kickstart 3.1 (40.069), MUI 3.8, Workbench 3.1 disk 2 (`esharp test samples/<s> --target m68k --docker <m68k image> --model
  A1200 --kickstart <rom> --mui 3.8 --workbench <wb>`): samples/mui host 32 ok, Amiga 32 ok; samples/muiclass host 25 ok, Amiga 25 ok;
  they agree.
- AmigaOS 4.1 VM (MUI 5): `esharp test samples/muiclass --target os4`: host 25 ok, OS4 25 ok, they agree.
- `dotnet test`: 642 passed, 2 skipped (the SDK-backed BindGen test and the OS4 VM test), 0 failed. New: `Mui_open_guards_the_muiscreen_handler_stack_on_aros` (every Amiga target: the guard around the open; the request choice run with the host gcc).

**Not verified:** native AROS (pc-i386, pc-x86_64): whether the handler overruns its stack there; MUI programs started when muiscreen.library
is already loaded (the usual case with Wanderer running) are not protected by the guard, and nothing in this repository can be; reported
upstream on 2026-11-20 as https://github.com/aros-development-team/AROS/issues/2347 (with a suggested fix: an `AROS_STACKSIZE` stack, or `NewCreateTaskA` with `TASKTAG_STACKSIZE`). A future muiscreen.library with a larger stack would not match the guard's request, so the guard would then do nothing.

## Hosted AROS in a Docker image (issue #75)

`docker/aros-hosted` builds `esharp-aros-hosted`: debian bookworm-slim (by digest) with Xvfb, xwd, python3, libx11 and libXtst, and the AROS
x86-64 hosted nightly 20261114 (sha256 checked at build; build args `AROS_DATE` and `AROS_SHA256`; `--build-context archive=<folder>` builds from a
local archive because SourceForge rotates nightlies; the archive is git-ignored). AHI's void audio mode is the only audio mode. `tools/aros-hosted/aros-hosted.sh
<sample> --docker esharp-aros-hosted [--shot] [--input] [--wait] [--log]` mounts the repo read-only and copies the image's pristine AROS tree for each run, so
`S:Startup-Sequence` is never patched in place; the `AROS_HOSTED=<dir>` path still works. `docker/aros-hosted/smoke-test.sh` builds `samples/hello` for aros
and runs it in the image.

- **Verified (main 31c0dd7 plus this change, image built from the local archive):** smoke test passes (hello prints `Hello from E#!`, 0 traps, image tree
  unpatched). Every sample except gui, asl and keys (33 of them) built with `--target aros --docker esharp-amiga-toolchain` and run in the image: 0 traps, no
  FAIL apart from the known rtg `the native screen is not RTG`. ok counts: language 39, linq 37, phase2 32, rummy 31, dbuffer 30, generics 24, inherit 24,
  patterns 23, screen 23, objects 21, sound 21, collections 20, operators 20, dates 19, memory 19, properties 18, refs 18, assets 17, cards 16, lambdas 16,
  interrupts 14, names 12, iff 10, timing 10, controls 9, fonts 8, rtg 6 (+1 known FAIL), aga 3, textspeed 1; hello, hwinfo, mainargs and trace print no ok
  lines and ran to completion. These equal the counts of the stopgap run on the same nightly outside the image. `cards --shot` with `--input "click 400,300"`:
  the screenshot shows the table, cards and sprite.
- **Default build (no `--build-context`, `docker build --no-cache -t ... docker/aros-hosted`):** built from the SourceForge download (about 4.5 minutes,
  the sha256 check printed OK); the smoke test against that image passes (hello prints `Hello from E#!`, 0 traps, image tree unpatched).
- **Not verified:** gui, asl and keys in the image, a different nightly date.

## Internal library members are not reachable from programs (issue #91)

`esharp build` compiles the library and the program as one assembly, so C# let a program call `internal` library members (for example `Cast.ObjectToPtr`),
also from a program class declared in `namespace ESharp.Platform`; the dotnet host build rejected the same code. New analyzer error **ES0103** ("'X' is
internal to E#'s library"): a file that is not a library file (library files are found by the `<esharp-lib>/Runtime/`, `<esharp-lib>/Platform/` path prefixes (a program file whose path starts with that is renamed `./<esharp-lib>/...`) of the
`ESharpLibrarySources` option, never by namespace) refers to a symbol declared in library source that, or whose containing type, is `internal` or
`private protected`. It is active only where the library is source (the compiler); in the IDE and the host build the library is metadata and C# already errors,
so those paths are unchanged. The platform's own internal use is not affected. The existing `Cast` intrinsic tests now compile their source as a library file.

- Tests (`LibraryInternalTests`): a direct call of `Cast.ObjectToPtr`, a call from a class in `namespace ESharp.Platform`, an internal type (`DosLib`, m68k), the
  library's own internal use and the public surface (accepted), a program member with the same name as a library internal (accepted).

## sdl: no unused es_new when an E# library is compiled in (issue #217)

On `--target sdl` a program that compiles in an E# shared library got a static `es_new` (the one that links each object into its opener's list) even when nothing made an object, and `gcc -Wall -Werror` stopped on "defined but not used". The function now carries `__attribute__((unused))`, as the other opener helpers already do (`src/ESharp.Compiler/CEmitter.Openers.cs`).

- Verified: `AmigaLibraryTests.On_sdl_a_library_without_objects_builds_with_no_unused_function_warning` (a library with a static int and one function, opened twice, each opener with its own value, run with host gcc) fails before the fix with the unused-function error and passes after; the verbatim-names test no longer needs its `Bag` allocation. `dotnet test`: 1097 passed, 4 skipped.
- Verified: `build --emit-only` of every sample except samples/packages (and samples/shared, which is a library folder) for m68k, os4, morphos, aros and sdl: 246 generated C files, byte for byte the same as main except `amigalibdemo.sdl.c`, whose only difference is the attribute on `es_new`. Samples that use Amiga-only classes do not build on sdl (ES0102), as before.
- Not verified: Amiga, os4, morphos and aros runs (the generated C for those targets is unchanged).
