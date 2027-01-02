# arosvm: running E# programs on native AROS in a QEMU PC VM

`esharp run --target aros --aros-vm` and `esharp test --target aros --aros-vm` (and the same with `--target aros-i386`) boot
native AROS, the PC port with its own drivers, in QEMU, run the program unattended and read its output and return code back.
Without `--aros-vm` the `aros` targets are tested on hosted AROS as before (AROS as a Linux program, `docker/aros-hosted`).
The design is the one of the MorphOS runner ([tools/morphosvm](../morphosvm/README.md)). This directory has the pieces that
are not in the CLI itself:

- `fetch-aros.sh` (also `esharp arosvm fetch x86_64|i386`, which runs the copy shipped next to `esharp.dll`): downloads the
  pinned AROS pc nightly boot ISO, checks its sha256 and makes the test copy of it in a per-user cache (below).
- `remaster.sh`: the part of `fetch-aros.sh` that runs in a throwaway container of the pinned Debian image (`xorriso` comes
  from apt there; nothing is installed on the host).
- `estype.c`: a tiny AROS command that copies text to the kernel debug output, which goes to the serial port. The CLI embeds
  this source and compiles it with the target's AROS gcc (`x86_64-aros-gcc` or `i386-aros-gcc`, on the host or in the
  `--docker` image) for each test CD.

No AROS file is in this repository. AROS is open source (AROS Public License); the ISO is fetched from the AROS nightly
builds on SourceForge (the `nightly2` folder that `docker/aros-hosted` uses too) and stays in your cache.

## The cache (`ESHARP_AROS_VM`)

```
tools/arosvm/fetch-aros.sh x86_64      # --target aros
tools/arosvm/fetch-aros.sh i386        # --target aros-i386
esharp arosvm check                    # what is there; esharp doctor says it too
```

The pins: `AROS-20270101-pc-x86_64-boot-iso.zip` (sha256 `a17fa9d80e2fafea45ad6a182da0f5a14896fae92c3361de84f2f73fda6ce6be`)
and `AROS-20270101-pc-i386-boot-iso.zip` (sha256 `a29fe511507252b29641d39175c2161810773dc631f43f511833aae8b2779b58`), from
`https://downloads.sourceforge.net/project/aros/nightly2/20270101/Binaries/`. SourceForge keeps only the last few nightlies
(on 2027-01-02 the 20261114 and 20261116 nightlies of the hosted images were gone, and 20270101 was the only one with the pc
ISOs), so once the pinned one is rotated out, pass a copy you kept: `fetch-aros.sh x86_64 --archive <zip>` (the sha256 must
still match). To move to a newer nightly, change the date and sha256 in `fetch-aros.sh` and run the samples again.

The cache is `ESHARP_AROS_VM` if set, else `${XDG_CACHE_HOME:-~/.cache}/esharp/arosvm`, with one folder per port:

| file | what |
| --- | --- |
| `x86_64/aros-test.iso`, `i386/aros-test.iso` | the test copy of the ISO (below) |
| `<port>/grub.cfg` | its boot menu, for reference |
| `<port>/pin.txt` | the port, nightly date and sha256 it was made from |

The test copy is the ISO with two files changed, made with `xorriso`:

- `/boot/grub/grub.cfg`: only the ISO's first menu entry (native graphics) with `debug=serial` added to the kernel line (the
  kernel's debug output, and so `RawPutChar`, goes to the first serial port) and no menu wait.
- `S:User-Startup` (new; the Startup-Sequence executes it last, just before Wanderer): the hook

  ```
  ;BEGIN ESHARP-TEST (E# aros test harness hook, see tools/arosvm/README.md in the E# repo)
  Assign >NIL: ESTEST: EXISTS
  If NOT WARN
    If EXISTS ESTEST:autorun
      Execute ESTEST:autorun
    EndIf
  EndIf
  ;END ESHARP-TEST
  ```

Only the BIOS El Torito boot entry of the ISO is kept: QEMU's SeaBIOS boots the CD through it. The x86_64 ISO's EFI entry and
its hybrid MBR/GPT/APM are dropped (xorriso refuses to replay them: it finds overlapping GPT partitions). Without a volume
`ESTEST:` the copy boots on to Wanderer as the original does.

## How a run works

1. The program (and its `.info`), `estype` and the script `autorun` go on an ISO 9660 CD image labelled `ESTEST`, with Rock
   Ridge modes 755 (`genisoimage` from the host, else from the `--docker` image or `esharp-amiga-toolchain`; the
   `esharp-aros-i386` image has none). E# Amiga libraries the program uses (every `.library` next to it) go into its `Libs`
   drawer, which `autorun` adds to `LIBS:`.
2. QEMU boots the test copy as the first CD, with the ESTEST CD on the second IDE channel:

   ```
   qemu-system-x86_64 -M pc -accel tcg -m 1024 \
     -drive if=none,id=boot,file=aros-test.iso,format=raw,media=cdrom,readonly=on -device ide-cd,drive=boot,bus=ide.0,unit=0,bootindex=0 \
     -drive if=none,id=estest,file=estest.iso,format=raw,media=cdrom,readonly=on -device ide-cd,drive=estest,bus=ide.1,unit=0 \
     -vga std -nic none -rtc base=localtime -display none -qmp unix:qmp.sock,server,nowait -serial file:serial.log
   ```

   (`qemu-system-i386` for `aros-i386`.) There is no hard disk: both drives are read-only CDs, so every run is a fresh boot
   of the same image and nothing needs an overlay. `-accel kvm` is used instead of TCG when `/dev/kvm` can be opened
   (`ESHARP_AROS_VM_ACCEL=tcg` turns that off); only TCG has been run so far.
3. The hook executes `ESTEST:autorun`:

   ```
   ESTEST:estype TEXT "ESHARP-BEGIN <nonce>"
   CD RAM:
   Echo >RAM:esharp-out NOLINE ""
   Run >NIL: ESTEST:estype FOLLOW RAM:esharp-out STOP RAM:esharp-done END "ESHARP-END <nonce>"
   ESTEST:<program> >>RAM:esharp-out <args>
   ESTEST:estype TEXT "ESHARP-RC <nonce> $RC"
   Echo >RAM:esharp-done ""
   ```

   As on MorphOS, the program's output goes to a file in `RAM:` and `estype FOLLOW`, started in the background first, sends
   each new line out as soon as it is there (so `SHOT` is seen while the program still runs), prefixed `ES: `, with interrupts
   off for the line; once `RAM:esharp-done` exists it copies the rest and writes the end marker. The return code goes straight
   to the debug port after the program, so in the serial file it comes before most of the output. `estype` reads its
   arguments with `ReadArgs` and has no C startup code (`-nostartfiles`): with the usual startup code the background follower
   crashed in one boot out of four (an "Illegal address access" alert in exec's `RemHead` at the start of the `Run` process,
   before it had sent a line); without it that was not seen again.
4. The host polls the serial file. Kernel lines (`<time stamp> <task> | <cpu> | text`) have no prefix; they, Trace output and
   AROS's alerts go to the `--serial` file. When the program prints `SHOT`, the host waits a second and saves a QMP
   `screendump` as the `--screenshot` PNG. At the end marker (or the `--timeout`, when the screen is also saved as
   `obj/<target>/run/timeout.png`) it quits QEMU through QMP. `esharp test` compares the ok/FAIL lines and the return code with
   the host's, and counts an AROS alert (`[UserAlert]`, `[SystemAlert]`) during the run as a failure.

Only one run at a time uses the cache: esharp runs wait for each other (`/tmp/esharp-arosvm.lock`), and a run refuses to start
while a `qemu-system-x86_64` or `qemu-system-i386` that uses the cache is running. Each run records the qemu pid and its work
dir in `/tmp/esharp-arosvm.pid`; the next run kills that pid if it is still such a qemu (after an esharp that was killed),
as the os4 and morphos runners do.

Not there yet: `--input` (the pointer and keys through QMP), a start from Wanderer, `--files`. Real PC hardware: not verified.

The unit test that boots the VM runs only with `ESHARP_AROS_VM_TESTS=1` (after `fetch-aros.sh x86_64`; it builds in the
`esharp-amiga-toolchain` image); a plain `dotnet test` skips it.
