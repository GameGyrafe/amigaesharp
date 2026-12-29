# morphosvm: running E# programs in a MorphOS VM

`esharp run --target morphos` and `esharp test --target morphos` boot MorphOS 3.21 in QEMU's Pegasos II machine, run the
program unattended and read its output back. The design is the one of the AmigaOS 4.1 runner ([tools/os4vm](../os4vm/README.md)).
This directory has the pieces that are not in the CLI itself:

- `morphosvm.py` (run with `python3 -I`, standard library only; the installed tool ships it too:
  `esharp morphosvm check|start|install-hook|remove-hook`): `check`, `start` (boot the VM by hand, on a throwaway overlay
  unless `--write`), `install-hook` and `remove-hook` (the one-time change below).
- `estype.c`: a tiny MorphOS command that copies text (or a file that another program is writing) to the debug output,
  which the MorphOS kernel sends to the serial port. The CLI embeds this source and compiles it with `ppc-morphos-gcc -noixemul` (on the host, or in the `--docker` image)
  for each test CD.

No MorphOS file is in this repository. MorphOS is commercial: you supply your own installed VM (it runs unregistered; an
unregistered system slows down after 30 minutes, far longer than a test run).

## Setting up the VM (once)

1. Get the MorphOS 3.21 ISO and copy `boot.img` from the root of the ISO into the VM directory. QEMU's built-in Virtual Open
   Firmware (`vof.bin`, shipped with QEMU) loads it as `-kernel`: no Pegasos firmware ROM is needed.
2. Make a blank raw disk (`qemu-img create -f raw mos.img 4G`) and boot the ISO with the disk attached, as in the command
   below plus `-drive if=none,id=cd,file=<iso>,format=raw,media=cdrom,readonly=on -device ide-cd,drive=cd,bus=ide.1`
   (and `-display vnc=127.0.0.1:2` instead of `none` to see it). Run the installer from the desktop; its automatic layout on a
   blank 4 GB disk makes a 1 GB System partition (DH0) and Work (DH1), and the copy takes about 90 s.
3. Boot from the disk without the CD (the same `boot.img` finds the installed system) and check that Ambient comes up.
4. Keep a read-only copy of the clean installed `mos.img` next to it if you want to be able to start over.
5. Install the test hook: `esharp morphosvm install-hook` (below).

The command line the runner uses (QEMU 10.2 tested):

```
qemu-system-ppc -M pegasos2,audiodev=snd0 -m 1024 -kernel boot.img \
  -drive if=none,id=hd,file=overlay.qcow2,format=qcow2 -device ide-hd,drive=hd,bus=ide.0 \
  -drive if=none,id=cd,file=estest.iso,format=raw,media=cdrom,readonly=on -device ide-cd,drive=cd,bus=ide.1 \
  -device ati-vga,romfile=,guest_hwcursor=true \
  -device pci-ohci,id=ohci -device usb-tablet,bus=ohci.0 -device usb-kbd,bus=ohci.0 \
  -audiodev none,id=snd0 -rtc base=localtime -display none -qmp unix:qmp.sock,server,nowait -serial file:serial.log
```

- `ati-vga` with an empty `romfile` gives MorphOS a Rage 128 Pro; Ambient runs at 1920x1080 in 24 bit. `guest_hwcursor=true`
  draws the pointer into QMP `screendump` output, so a screenshot shows where a click went.
- Input needs the extra PCI OHCI controller: MorphOS cannot use the board's own VIA USB, and with the PS/2 mouse the pointer
  moves but the buttons do nothing. The USB tablet gives absolute positions and the USB keyboard the keys.
- Sound: the board's VIA AC97 (QEMU `via-ac97`) is what MorphOS plays through. It needs a QEMU sound backend that takes its samples:
  without `-audiodev` QEMU picks a default one from the host, and on a host without sound output the card's DMA never moved, so every
  audio.device write stayed busy for ever (issue #199). `-audiodev none` takes the samples in real time and plays nothing;
  `-audiodev wav,id=snd0,path=out.wav` instead writes them to a file (44.1 kHz stereo), which is how the sound was checked.
- The serial port gets the kernel log within about 2 s of the start; from the disk the desktop is up in under 45 s.
- Warm reboots are not relied on: every run is a fresh QEMU start.

## The VM directory (`ESHARP_MORPHOS_VM`)

| file | what |
| --- | --- |
| `boot.img` | the MorphOS boot loader from the root of the ISO (passed as `-kernel`) |
| `mos.img` | raw hard disk image with MorphOS installed (it boots to Ambient) and the test hook below |
| `qemu-data/` | optional extra QEMU data dir (`-L`), e.g. `qemu-data/dtb/pegasos2.dtb` when your QEMU package lacks it |

`ESHARP_QEMU_DATA` can name one more data dir (for example the `qemu-data` of an AmigaOS 4.1 VM, which needs the same
`pegasos2.dtb`); `/usr/share/qemu` comes last (Ubuntu's QEMU package has `vof.bin` there, but not `pegasos2.dtb`).
`esharp doctor` and `esharp morphosvm check` say what is missing.

Every run boots on a new qcow2 overlay of `mos.img` under /tmp, deleted afterwards, so test runs never write `mos.img`.
Only one VM may use the directory at a time: the CLI refuses to start while a `qemu-system-ppc` that uses it is running,
and esharp runs wait for each other (`/tmp/esharp-morphosvm.lock`; the helper script takes the same lock).

## How a run works

1. The program, `estype` and the script `autorun` go on an ISO 9660 CD image labelled `ESTEST`, with Rock Ridge modes 755
   (they become the protection bits; `genisoimage` comes from the host or the `--docker` image). MorphOS mounts it as `CD0:`
   with the volume name `ESTEST:`. E# Amiga libraries the program uses (every `.library` next to it, which `esharp build` puts there) go into
   the CD's `Libs` drawer, and `autorun` runs `Assign LIBS: ESTEST:Libs ADD` before the program.
2. QEMU boots the overlay with the CD, its display off, the serial port written to `obj/morphos/run/serial.log` and QMP on
   a unix socket.
3. The hook in `S:User-Startup` sees the volume `ESTEST:` and executes `ESTEST:autorun`. The MorphOS Startup-Sequence runs
   `S:User-Startup` just before `LoadWB`, so the program runs before Ambient starts (about 9 to 13 s after the QEMU start):

   ```
   ESTEST:estype -t "ESHARP-BEGIN <nonce>"
   CD RAM:
   Echo >RAM:esharp-out NOLINE ""
   Run >NIL: ESTEST:estype -f RAM:esharp-out RAM:esharp-done "ESHARP-END <nonce>"
   ESTEST:<program> >>RAM:esharp-out <args>
   ESTEST:estype -t "ESHARP-RC <nonce> $RC"
   Echo >RAM:esharp-done ""
   ```

   The program's output is appended to a file in `RAM:`, and `estype -f`, started in the background first, follows that file:
   each new line goes out as soon as it is there, and once `RAM:esharp-done` exists it copies the rest and writes the end
   marker. A pipe (`program | estype`, as on os4) does not work for this on MorphOS: the pipe hands the first program's output
   over only when that program ends (seen in the VM: two lines printed four seconds apart arrived together), so `SHOT` from a
   program that then waits for input would never be seen. The return code goes straight to the debug port after the program.
   `estype` writes each line with exec's `RawPutChar`, prefixed `ES: `, with interrupts disabled for the line so that nothing
   else lands in the middle of it. The kernel puts a time stamp in front of every line it sends (`  12.345| `); the host
   removes it, then reads the lines as on os4: only `ES: ` lines between the markers of this run are the program's. Tried on
   the VM: 300 lines of up to 310 characters and a 3000-character line came through complete and in order (first with an
   earlier, piped version of the helper; again with the follower, 300 lines of 306 characters, a 4008-character line and a last
   line without a line feed, with a `--trace` line between every two output lines), and a program's line printed before a
   four-second `Delay` arrived four seconds before the next. A line longer than 4095 characters comes out as two lines.
   `Trace` on MorphOS collects each line and sends it in one piece with interrupts disabled too, so the two never mix; text
   from `Trace.Write` without a line feed waits for the next one, and is sent with a line feed of its own when the program ends.
4. The host polls the serial file. When the program prints `SHOT`, it waits a second, sends the `--input` script and then
   takes the `--screenshot` (QMP `screendump`, saved as a PNG). At the end marker (or the `--timeout`) it quits QEMU through
   QMP; at a timeout it also saves the screen as `obj/morphos/run/timeout.png`. Lines without the prefix (Trace output,
   which uses `RawPutChar` on MorphOS too, and kernel messages) go to the `--serial` file.

`--input` uses the script of the other targets. The pointer is the USB tablet, so `click X,Y` goes straight to pixel X,Y,
`rel DX,DY` moves from there (in steps of 24 pixels, so a held button drags), `press`, `down` and `up` work the left button,
and `key N` takes an Amiga raw key code as on os4 (Esc 69, Return 68, `key 96+32` is Shift+A). MorphOS maps the tablet's whole
range onto the front screen, whatever the display mode: a program's 320x200 screen in the corner of a 640x480 mode gets all of
it. It also stretches positions by about 1.1115 (x) and 1.1117 (y) around the centre of that screen (measured on the 1920x1080
Ambient screen with the default mouse settings, and confirmed on a 320x200 program screen). The runner pulls every position
towards the centre by that factor before it scales it to QEMU's 0..32767 range, so the pointer lands on the pixel asked for.
X,Y are pixels of the display (its size comes from a screendump taken just before the input), which is right for programs on
the Ambient screen; for a program's own smaller screen, start the script with `screen W,H` and give X,Y in that screen's
pixels. Examples: `samples/gui` `--input "click 206,93;click 52,40"` (Hello, then the close gadget); `samples/cards`
`--input "screen 320,200;click 80,140;click 240,140;key 69"` (higher, lower, Esc). VNC clients do not undo the stretch, so
clicking by hand over VNC misses.

Two more steps: `dbl X,Y` double-clicks (two clicks 180 ms apart, for Ambient's icons) and `sleep S` waits S seconds (0 to
600).

### Files in RAM: and a start from Ambient (`--files`, `--desktop`; `esharp run` only)

- `--files <dir>`: the folder goes on the CD as `ESTEST:Files`, and `autorun` runs `Copy ESTEST:Files/#? RAM: ALL QUIET`
  before the program, so the program finds those files in `RAM:`. `samples/asl` opens its file requester only when
  `RAM:asl-open` exists: `--files <a folder with a file asl-open>` gives it one.
- `--desktop`: a Workbench start. `autorun` writes the start marker and a `SHOT` line, and does not run the program; the boot goes
  on to Ambient, which shows the `ESTEST` CD on its desktop with the program and its `.info` (Ambient shows only the files that
  have an icon). The `--input` script is sent after that `SHOT`, before Ambient is up, so it starts with a `sleep` (40 s was
  enough in every run); it then double-clicks the CD's icon and the program's. The run ends after the input and the
  `--screenshot`; nothing is read from the program (a Workbench start has no console). With the maintainer's VM (1920x1080
  Ambient screen, the default icon places) `samples/wbstart`: `--desktop --input "sleep 40;dbl 200,70;sleep 6;dbl 250,220;sleep 8"`
  (the CD's icon is the third on the top row, after MorphOS and Trashcan; the drawer opens with the program's icon at its top left).

The unit test that boots the VM runs only with `ESHARP_MORPHOS_VM_TESTS=1` (and `ESHARP_MORPHOS_VM`); a plain `dotnet test`
skips it.

## The hook (one-time change to `mos.img`)

`esharp morphosvm install-hook` (or `python3 -I tools/morphosvm/morphosvm.py install-hook`) boots the VM on an overlay with a
CD holding a script, waits 60 s for Ambient, opens Ambient's Execute Command requester (Right Amiga+E, sent as QMP key events),
clears its field (Right Amiga+X: the requester offers the last command again), types `Execute >NIL: ESTEST:change`, waits for
the script's confirmation on the serial output, and merges the overlay into `mos.img` with `qemu-img commit`. QMP's `quit` is
a power-off with no shutdown, so the change is made safe in steps: the script waits 15 s before it prints the confirmation,
the host waits another 15 s before `quit`, `mos.img` is copied to `mos.img.bak-<date-time>` next to it (`cp --reflink=auto
--sparse=always`) before the commit, and after the commit a second boot of the new image (a fresh overlay) searches
`S:User-Startup` for the hook; success is reported only if it is there. Delete the backup when you are happy. The script copies
`S:User-Startup` to `S:User-Startup.pre-esharp` and appends these lines:

```
;BEGIN ESHARP-TEST (E# morphos test harness hook, see tools/morphosvm/README.md in the E# repo)
Assign >NIL: ESTEST: EXISTS
If NOT WARN
  If EXISTS ESTEST:autorun
    Execute ESTEST:autorun
  EndIf
EndIf
;END ESHARP-TEST
```

Without a volume `ESTEST:` (or without `autorun` on it) nothing happens and Ambient starts as before. To undo:
`esharp morphosvm remove-hook` (copies `S:User-Startup.pre-esharp` back, with the same backup and check boot), or delete the
lines between `;BEGIN ESHARP-TEST` and `;END ESHARP-TEST` by hand.

## Stopping and stray VMs

`esharp run/test --target morphos` stops its QEMU (QMP `quit`, then a kill of that pid only) and removes `/tmp/esharp-mos-<id>`
when the run ends, and also on SIGTERM, SIGHUP, SIGINT and process exit. As a backstop for a SIGKILL, each run records the
qemu pid and work dir in `/tmp/esharp-morphosvm.pid`; the next run kills that pid if it is still a qemu-system-ppc using that
work dir, then goes on. A qemu you started by hand is never touched (the run refuses to start instead).
