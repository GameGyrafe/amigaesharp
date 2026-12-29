using System.Diagnostics;
using ESharp.Cli;
using ESharp.Compiler;
using static ESharp.Compiler.Tests.TestHelpers;

namespace ESharp.Compiler.Tests;

/// <summary>
/// The morphos run harness (src/ESharp.Cli/MorphOsVm.cs, tools/morphosvm): the VM setting, the QEMU command line, the kernel's
/// time stamps on the serial lines, the scripts on the CD, the tablet input (MorphOS's stretch around the screen centre), the
/// MorphOS trace output, and, when ESHARP_MORPHOS_VM names a VM with the test hook installed, a program run in it.
/// </summary>
public class MorphOsVmTests
{
    /// <summary>A real xunit skip unless ESHARP_MORPHOS_VM_TESTS=1 and ESHARP_MORPHOS_VM name a VM: a plain dotnet test never boots it.</summary>
    public sealed class MorphOsVmFactAttribute : FactAttribute
    {
        public MorphOsVmFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("ESHARP_MORPHOS_VM_TESTS") != "1")
                Skip = "boots the MorphOS VM: set ESHARP_MORPHOS_VM_TESTS=1 and ESHARP_MORPHOS_VM to run it";
            else if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ESHARP_MORPHOS_VM")))
                Skip = "ESHARP_MORPHOS_VM_TESTS=1 but ESHARP_MORPHOS_VM is not set";
        }
    }

    [Fact]
    public void Unset_vm_setting_gives_the_clear_error()
    {
        Assert.Null(MorphOsVm.FindVm(null, out var error));
        Assert.StartsWith("set ESHARP_MORPHOS_VM to your MorphOS VM dir", error);
        Assert.Null(MorphOsVm.FindVm(" ", out error));
        Assert.StartsWith("set ESHARP_MORPHOS_VM", error);
    }

    [Fact]
    public void Vm_dir_must_hold_the_boot_loader_and_the_disk()
    {
        var dir = Path.Combine(Path.GetTempPath(), "esharp-mosvm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Assert.Null(MorphOsVm.FindVm(dir, out var error));
            Assert.Contains("lacks boot.img, mos.img", error);
            File.WriteAllText(Path.Combine(dir, "boot.img"), "");
            Assert.Null(MorphOsVm.FindVm(dir, out error));
            Assert.Contains("lacks mos.img", error);
            File.WriteAllText(Path.Combine(dir, "mos.img"), "");
            Assert.Equal(Path.GetFullPath(dir), MorphOsVm.FindVm(dir, out error));
            Assert.Null(error);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Qemu_boots_pegasos2_with_vof_the_overlay_the_cd_and_an_ohci_tablet()
    {
        var a = MorphOsVm.QemuArgs("/vm", "/tmp/x/overlay.qcow2", "/o/estest.iso", "/o/serial.log", "/tmp/x/qmp.sock");
        string After(string opt) => a[a.IndexOf(opt) + 1];
        Assert.Equal("pegasos2,audiodev=snd0", After("-M"));
        // the board's VIA AC97 needs a backend that takes its samples: without -audiodev QEMU's default one (on a host with no
        // sound output) never did, so MorphOS's audio.device writes never finished (issue #199); "none" takes them in real time
        Assert.Equal("none,id=snd0", After("-audiodev"));
        Assert.Equal("/vm/boot.img", After("-kernel").Replace('\\', '/'));
        Assert.DoesNotContain("-bios", a);                                   // QEMU's own Virtual Open Firmware
        Assert.DoesNotContain("-initrd", a);
        Assert.Equal("none", After("-display"));
        Assert.Equal("file:/o/serial.log", After("-serial"));
        Assert.Equal("unix:/tmp/x/qmp.sock,server,nowait", After("-qmp"));
        Assert.Contains("if=none,id=hd,file=/tmp/x/overlay.qcow2,format=qcow2", a);
        Assert.Contains("ide-hd,drive=hd,bus=ide.0", a);
        Assert.Contains("if=none,id=cd,file=/o/estest.iso,format=raw,media=cdrom,readonly=on", a);
        Assert.Contains("ide-cd,drive=cd,bus=ide.1", a);
        Assert.Contains("ati-vga,romfile=,guest_hwcursor=true", a);           // the pointer is drawn into screendumps
        var ohci = a.IndexOf("pci-ohci,id=ohci");
        Assert.True(ohci > 0 && a.IndexOf("usb-tablet,bus=ohci.0") > ohci && a.IndexOf("usb-kbd,bus=ohci.0") > ohci);
        Assert.DoesNotContain(a, x => x.Contains("mos.img"));                 // test runs never open the installed disk itself
        Assert.Equal("/usr/share/qemu", a[a.LastIndexOf("-L") + 1]);
    }

    [Fact]
    public void Qemu_data_dirs_put_the_vm_own_and_ESHARP_QEMU_DATA_before_the_system_one()
    {
        var vm = Path.Combine(Path.GetTempPath(), "esharp-mosvm-" + Guid.NewGuid().ToString("N"));
        var extra = Path.Combine(vm, "extra");
        Directory.CreateDirectory(Path.Combine(vm, "qemu-data"));
        Directory.CreateDirectory(extra);
        try
        {
            Assert.Equal(new[] { Path.Combine(vm, "qemu-data"), extra, "/usr/share/qemu" }, MorphOsVm.DataDirs(vm, extra));
            Assert.Equal(new[] { Path.Combine(vm, "qemu-data"), "/usr/share/qemu" }, MorphOsVm.DataDirs(vm, Path.Combine(vm, "missing")));
            Directory.Delete(Path.Combine(vm, "qemu-data"));
            Assert.Equal(new[] { "/usr/share/qemu" }, MorphOsVm.DataDirs(vm, null));
        }
        finally { Directory.Delete(vm, true); }
    }

    // As the MorphOS kernel writes it (from a run of samples/hello): a time stamp in front of every line, CR CR LF endings, and
    // the return code marker before the piped output.
    private const string Serial =
        "  0.349| Memory used before SYS_Init: 9MB\r\n" +
        "  1.317| ide.device@2:  CDRom <CD001>,<LINUX   > found, mount\r\n" +
        "11.845| ESHARP-BEGIN abc\r\r\n" +
        "11.903| ESHARP-RC abc 5\r\r\n" +
        "11.905| ES: ok first\r\r\n" +
        "11.906| a driver line ES: not ours\r\r\n" +
        "11.907| ES: 12.000| text that looks like a stamp\r\r\n" +
        "11.908| ES: SHOT\r\r\n" +
        "11.953| ESHARP-END abc\r\r\n";

    [Fact]
    public void Kernel_time_stamps_are_removed_before_the_parse()
    {
        Assert.Equal("Memory used before SYS_Init: 9MB\nES: ok\nno stamp\nES: still arriv", MorphOsVm.StripStamps(
            "  0.349| Memory used before SYS_Init: 9MB\r\n123.456| ES: ok\r\r\nno stamp\r\n7.1| ES: still arriv"));
        var st = MorphOsVm.Parse(Serial, "abc");
        Assert.True(st.Begun && st.Ended && st.Shot);
        Assert.Equal("ok first\n12.000| text that looks like a stamp\nSHOT\n", st.Output);   // only the kernel's stamp goes
        Assert.Equal("a driver line ES: not ours\n", st.Other);
        Assert.Equal(5, st.ReturnCode);
        Assert.False(MorphOsVm.Parse(Serial, "other").Begun);
        Assert.False(MorphOsVm.Parse(Serial[..Serial.IndexOf("ESHARP-END", StringComparison.Ordinal)] + "ESHARP-END abc", "abc").Ended);
    }

    [Fact]
    public void Autorun_appends_the_output_to_a_file_that_a_background_estype_follows()
    {
        var lines = MorphOsVm.Autorun("cards", "n0nce", "SEED=42 \"two words\"").Split('\n');
        int At(string l) { var k = Array.IndexOf(lines, l); Assert.True(k >= 0, l + "\n" + string.Join("\n", lines)); return k; }
        var begin = At("ESTEST:estype -t \"ESHARP-BEGIN n0nce\"");
        var create = At("Echo >RAM:esharp-out NOLINE \"\"");
        var follow = At("Run >NIL: ESTEST:estype -f RAM:esharp-out RAM:esharp-done \"ESHARP-END n0nce\"");
        var run = At("ESTEST:cards >>RAM:esharp-out SEED=42 \"two words\"");   // redirection right after the command name
        var rc = At("ESTEST:estype -t \"ESHARP-RC n0nce $RC\"");
        var done = At("Echo >RAM:esharp-done \"\"");
        Assert.True(begin < create && create < follow && follow < run && rc == run + 1 && done == rc + 1);
        Assert.True(At("FailAt 1000000") < run);   // a FAIL return code must not stop the script before the stop file
        Assert.True(At("CD RAM:") < run);
        Assert.Contains("ESTEST:cards >>RAM:esharp-out", MorphOsVm.Autorun("cards", "n0nce", "  ").Split('\n'));
        Assert.DoesNotContain(lines, l => l.Contains('|'));   // the MorphOS pipe hands output over only at the end
    }

    [Fact]
    public void Autorun_adds_the_CDs_Libs_to_LIBS_when_the_program_uses_E_sharp_libraries()
    {
        var lines = MorphOsVm.Autorun("amigalibdemo", "n0nce", null, libraries: true).Split('\n');
        var assign = Array.IndexOf(lines, "Assign LIBS: ESTEST:Libs ADD");
        Assert.True(assign >= 0 && assign < Array.IndexOf(lines, "ESTEST:amigalibdemo >>RAM:esharp-out"), string.Join("\n", lines));
        Assert.DoesNotContain("Assign LIBS:", MorphOsVm.Autorun("amigalibdemo", "n0nce"));
    }

    /// <summary>
    /// A stand-in for the MorphOS calls estype uses, so the real estype.c runs on the host C compiler. The followed file grows at
    /// each Delay as <c>es_grow</c> says; Read hands it over at most 700 bytes at a time. RawPutChar writes to standard output and
    /// marks a character sent with interrupts on; Enable writes '|' where other debug output could come in.
    /// </summary>
    private const string EstypeStubs = @"#pragma once
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
typedef long LONG;
typedef unsigned char UBYTE;
typedef long BPTR;
typedef const char *CONST_STRPTR;
typedef char *STRPTR;
#define MODE_OLDFILE 1005
#define SHARED_LOCK -2
static int es_off, es_step, es_stop;
static char es_file[20000];
static long es_size, es_pos;
static inline void Disable(void) { es_off++; }
static inline void Enable(void) { if (--es_off == 0) putchar('|'); }
static inline void RawPutChar(UBYTE c) { if (es_off != 1) fputs(""[interrupts on]"", stdout); putchar(c); }
static inline void es_append(const char *s) { size_t n = strlen(s); memcpy(es_file + es_size, s, n); es_size += (long)n; }
static inline void es_appendn(char c, int n) { while (n-- > 0) es_file[es_size++] = c; }
static inline BPTR Open(CONST_STRPTR name, LONG mode) { (void)mode; return strcmp(name, ""RAM:out"") == 0 ? 1 : 0; }
static inline LONG Close(BPTR fh) { (void)fh; return 1; }
static inline LONG Read(BPTR fh, void *buf, LONG n)
{
    long k = es_size - es_pos;
    (void)fh;
    if (k > 700) k = 700;
    if (k > n) k = n;
    memcpy(buf, es_file + es_pos, (size_t)k);
    es_pos += k;
    return k;
}
static inline void Delay(LONG ticks)
{
    (void)ticks;
    switch (++es_step)
    {
    case 1: es_append(""first\n""); break;
    case 2: es_appendn('a', 5000); es_append(""\n""); break;
    case 3: es_append(""par""); break;
    case 4: es_append(""tial\n""); break;
    case 100: fputs(""no stop file seen\n"", stdout); exit(3);
    }
}
/* After the fourth Delay the program writes its last piece (no line feed) and the run script makes the stop file, both between
   the follower's last empty Read and its look for the stop file: the follower must still read that piece. */
static inline BPTR Lock(CONST_STRPTR name, LONG mode)
{
    (void)mode;
    if (strcmp(name, ""RAM:done"") != 0) return 0;
    if (es_step == 4 && !es_stop) { es_append(""last, no line feed""); es_stop = 1; }
    return es_stop;
}
static inline void UnLock(BPTR lock) { (void)lock; }
static inline BPTR Input(void) { return 0; }
static inline STRPTR FGets(BPTR fh, STRPTR buf, unsigned long n) { (void)fh; (void)buf; (void)n; return NULL; }
";

    [Fact]
    public void Estype_follows_a_growing_file_until_the_stop_file()
    {
        using var s = typeof(MorphOsVm).Assembly.GetManifestResourceStream("estype-morphos.c");
        var text = new StreamReader(s!).ReadToEnd();
        Assert.Contains("strcmp(argv[1], \"-f\") == 0) return follow(argv[2], argv[3], argc > 4 ? argv[4] : NULL);", text);
        if (!HasGcc) return;
        const string protos = "#include <proto/exec.h>\n#include <proto/dos.h>\n";
        Assert.Contains(protos, text.Replace("\r\n", "\n"));
        var c = text.Replace("\r\n", "\n").Replace(protos, "#include \"estype_stubs.h\"\n");
        var (exit, output) = RunWithHostGccFlags(c, "", new System.Collections.Generic.Dictionary<string, string> { ["estype_stubs.h"] = EstypeStubs },
                                                 ["-f", "RAM:out", "RAM:done", "ESHARP-END x"]);
        Assert.True(exit == 0, output);
        // Each line in one piece with interrupts off; a line over 4095 characters goes out in two; the piece the program wrote just
        // before the stop file comes too, without its line feed; then the end marker without the prefix.
        Assert.Equal("ES: first\n|ES: " + new string('a', 4095) + "\n|ES: " + new string('a', 905) + "\n|ES: partial\n|" +
                     "ES: last, no line feed\n|ESHARP-END x\n|", output);
        var (missing, said) = RunWithHostGccFlags(c, "", new System.Collections.Generic.Dictionary<string, string> { ["estype_stubs.h"] = EstypeStubs },
                                                  ["-f", "RAM:nothere", "RAM:done"]);
        Assert.Equal(10, missing);
        Assert.Equal("estype: cannot open RAM:nothere\n|", said);
    }

    [Fact]
    public void Tablet_positions_undo_the_morphos_stretch_around_the_centre()
    {
        // The centre stays, the rest is pulled towards it by 1.1115 (x) and 1.1117 (y), then scaled to 0..32767.
        Assert.Equal(16392, MorphOsInput.Absolute(960, 1920, MorphOsInput.StretchX));
        Assert.Equal(3181, MorphOsInput.Absolute(100, 1920, MorphOsInput.StretchX));   // 960 + (100 - 960) / 1.1115 = 186.27 px
        Assert.Equal(29603, MorphOsInput.Absolute(1820, 1920, MorphOsInput.StretchX));
        Assert.Equal(16399, MorphOsInput.Absolute(540, 1080, MorphOsInput.StretchY));
        Assert.Equal(1648, MorphOsInput.Absolute(0, 1080, MorphOsInput.StretchY));       // the top edge needs a value above 0
        Assert.Equal(0, MorphOsInput.Absolute(-5000, 1920, MorphOsInput.StretchX));      // clamped
        Assert.Equal(32767, MorphOsInput.Absolute(50000, 1920, MorphOsInput.StretchX));
    }

    [Fact]
    public void Input_script_becomes_tablet_button_and_key_events()
    {
        var events = MorphOsInput.Events(MorphOsInput.Parse("click 100,1080;rel 50,0;press;key 69;key 96+32"), 1920, 1080);
        var json = events.Select(e => e.Json).ToList();
        Assert.Equal("{\"events\":[{\"type\":\"abs\",\"data\":{\"axis\":\"x\",\"value\":3181}},{\"type\":\"abs\",\"data\":{\"axis\":\"y\",\"value\":31122}}]}", json[0]);
        Assert.Equal("{\"events\":[{\"type\":\"btn\",\"data\":{\"down\":true,\"button\":\"left\"}}]}", json[1]);
        Assert.Equal("{\"events\":[{\"type\":\"btn\",\"data\":{\"down\":false,\"button\":\"left\"}}]}", json[2]);
        // rel 50,0 from x 100 in steps of at most 24 pixels: 117, 133, 150 (y clamped to the last row)
        var moves = json.Skip(3).TakeWhile(j => j!.Contains("\"abs\"")).ToList();
        Assert.Equal(3, moves.Count);
        Assert.Contains($"\"value\":{MorphOsInput.Absolute(150, 1920, MorphOsInput.StretchX)}}}", moves[^1]);
        Assert.Contains($"\"value\":{MorphOsInput.Absolute(1079, 1080, MorphOsInput.StretchY)}}}", moves[^1]);
        var keys = json.Where(j => j != null && j.Contains("\"key\"")).ToList();
        Assert.Equal(new[] { "esc:true", "esc:false", "shift:true", "a:true", "a:false", "shift:false" },
            keys.Select(k => k!.Split("\"data\":\"")[1].Split('"')[0] + ":" + (k.Contains("\"down\":true") ? "true" : "false")));
        Assert.All(events, e => Assert.InRange(e.DelayMs, 1, 1000));
    }

    [Fact]
    public void Screen_step_makes_the_positions_pixels_of_the_front_screen()
    {
        // MorphOS maps the tablet onto the front screen: a 320x200 screen on a 640x480 display gets the whole range.
        var events = MorphOsInput.Events(MorphOsInput.Parse("screen 320,200;click 80,140"), 640, 480);
        Assert.Equal("{\"events\":[{\"type\":\"abs\",\"data\":{\"axis\":\"x\",\"value\":" + MorphOsInput.Absolute(80, 320, MorphOsInput.StretchX) +
                     "}},{\"type\":\"abs\",\"data\":{\"axis\":\"y\",\"value\":" + MorphOsInput.Absolute(140, 200, MorphOsInput.StretchY) + "}}]}", events[0].Json);
        Assert.Throws<FormatException>(() => MorphOsInput.Parse("screen 1,200"));
        Assert.Throws<FormatException>(() => MorphOsInput.Parse("screen 320"));
    }

    [Fact]
    public void Autorun_without_options_is_the_script_runs_always_had()
    {
        Assert.Equal(
            "; E# morphos run harness (esharp run/test --target morphos)\nFailAt 1000000\nStack 1000000\n" +
            "ESTEST:estype -t \"ESHARP-BEGIN n0nce\"\nCD RAM:\nEcho >RAM:esharp-out NOLINE \"\"\n" +
            "Run >NIL: ESTEST:estype -f RAM:esharp-out RAM:esharp-done \"ESHARP-END n0nce\"\n" +
            "Assign LIBS: ESTEST:Libs ADD\n" +
            "ESTEST:demo >>RAM:esharp-out A=1\nESTEST:estype -t \"ESHARP-RC n0nce $RC\"\nEcho >RAM:esharp-done \"\"\n",
            MorphOsVm.Autorun("demo", "n0nce", "A=1", libraries: true));
    }

    [Fact]
    public void Files_are_copied_into_RAM_before_the_program_starts()
    {
        var lines = MorphOsVm.Autorun("asl", "n0nce", null, files: true).Split('\n');
        var copy = Array.IndexOf(lines, "Copy ESTEST:Files/#? RAM: ALL QUIET");
        var follow = Array.IndexOf(lines, "Run >NIL: ESTEST:estype -f RAM:esharp-out RAM:esharp-done \"ESHARP-END n0nce\"");
        Assert.True(copy > follow && copy < Array.IndexOf(lines, "ESTEST:asl >>RAM:esharp-out"), string.Join("\n", lines));
        Assert.DoesNotContain("Copy ESTEST:Files", MorphOsVm.Autorun("asl", "n0nce"));

        var dir = Path.Combine(Path.GetTempPath(), "esharp-files-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "from", "sub"));
            File.WriteAllText(Path.Combine(dir, "from", "asl-open"), "x");
            File.WriteAllText(Path.Combine(dir, "from", "sub", "deeper"), "y");
            MorphOsVm.CopyTree(Path.Combine(dir, "from"), Path.Combine(dir, "cd", "Files"));
            Assert.Equal("x", File.ReadAllText(Path.Combine(dir, "cd", "Files", "asl-open")));
            Assert.Equal("y", File.ReadAllText(Path.Combine(dir, "cd", "Files", "sub", "deeper")));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Desktop_mode_marks_the_start_and_SHOT_and_does_not_run_the_program()
    {
        var script = MorphOsVm.Autorun("wbstart", "n0nce", "SEED=7", libraries: true, desktop: true);
        var lines = script.TrimEnd('\n').Split('\n');
        Assert.Equal("ESTEST:estype -t \"ESHARP-BEGIN n0nce\"", lines[3]);
        Assert.Equal("Assign LIBS: ESTEST:Libs ADD", lines[4]);
        Assert.Equal("ESTEST:estype -t \"ES: SHOT\"", lines[^1]);   // the host parses it as the program's SHOT line
        Assert.DoesNotContain("ESTEST:wbstart", script);   // Ambient starts it, from its icon
        Assert.DoesNotContain("esharp-out", script);
        var state = Os4Vm.Parse("ESHARP-BEGIN n0nce\nES: SHOT\n", "n0nce");
        Assert.True(state.Begun && state.Shot && !state.Ended);
    }

    [Fact]
    public void Double_click_and_sleep_steps()
    {
        var events = MorphOsInput.Events(MorphOsInput.Parse("dbl 200,70;sleep 3"), 1920, 1080);
        Assert.Equal(6, events.Count);
        Assert.Contains($"\"value\":{MorphOsInput.Absolute(200, 1920, MorphOsInput.StretchX)}}}", events[0].Json);
        Assert.Equal(new[] { "\"down\":true", "\"down\":false", "\"down\":true", "\"down\":false" },
            events.Skip(1).Take(4).Select(e => e.Json!.Contains("\"down\":true") ? "\"down\":true" : "\"down\":false"));
        Assert.True(events.Skip(1).Take(3).Sum(e => e.DelayMs) < 500);   // well inside a double-click time
        Assert.Null(events[5].Json);
        Assert.Equal(3000, events[5].DelayMs);
        Assert.Throws<FormatException>(() => MorphOsInput.Parse("sleep"));
        Assert.Throws<FormatException>(() => MorphOsInput.Parse("sleep -1"));
        Assert.Throws<FormatException>(() => MorphOsInput.Parse("sleep 601"));
        Assert.Throws<FormatException>(() => MorphOsInput.Parse("dbl 5"));
    }

    [Fact]
    public void Files_and_desktop_options_are_for_morphos_runs_only()
    {
        var err = Console.Error;
        var text = new StringWriter();
        Console.SetError(text);
        try
        {
            Assert.Equal(1, ESharp.Cli.Program.Run(new[] { ".", "--files", "." }));
            Assert.Equal(1, ESharp.Cli.Program.Run(new[] { ".", "--target", "os4", "--desktop" }));
        }
        finally { Console.SetError(err); }
        Assert.Contains("--files is for --target morphos only", text.ToString());
        Assert.Contains("--desktop is for --target morphos only", text.ToString());
    }

    [Fact]
    public void Drag_holds_the_button_over_the_moves_and_bad_steps_are_refused()
    {
        var json = MorphOsInput.Events(MorphOsInput.Parse("down;rel 10,0;up"), 640, 480).Select(e => e.Json!).ToList();
        Assert.Equal(3, json.Count);
        Assert.Contains("\"down\":true", json[0]);
        Assert.Contains("\"abs\"", json[1]);
        Assert.Contains("\"down\":false", json[2]);
        Assert.Throws<FormatException>(() => MorphOsInput.Parse("wiggle 1,2"));
        Assert.Throws<FormatException>(() => MorphOsInput.Parse("key 255"));
        Assert.Throws<FormatException>(() => MorphOsInput.Parse("click 5"));
        Assert.Throws<FormatException>(() => MorphOsInput.Parse("click 1,2,3"));
        Assert.Contains("Amiga raw key code for morphos", Assert.Throws<FormatException>(() => MorphOsInput.Parse("press 3")).Message);
    }

    [Fact]
    public void Estype_source_for_morphos_is_embedded_in_esharp()
    {
        using var s = typeof(MorphOsVm).Assembly.GetManifestResourceStream("estype-morphos.c");
        Assert.NotNull(s);
        var text = new StreamReader(s!).ReadToEnd();
        Assert.Contains("RawPutChar", text);
        Assert.Contains("\"ES: \"", text);
        Assert.Contains("Disable();", text);
    }

    [Fact]
    public void Morphos_trace_goes_to_RawPutChar_and_the_block_still_builds_elsewhere()
    {
        var c = CompileOk(Program("", "Trace.Line(\"x\");"), Targets.MorphOs.ToOptions(trace: true));
        var start = c.IndexOf("#elif defined(__MORPHOS__)", StringComparison.Ordinal);
        Assert.True(start > 0, "MorphOS branch");
        Assert.Contains("RawPutChar((UBYTE)es_rawline[i]);", c[start..c.IndexOf("#elif defined(__mc68000__)", start, StringComparison.Ordinal)]);
        if (!HasGcc) return;
        // On the host C compiler the same block takes the no-op branch, and a program that traces still runs.
        var blockStart = c.IndexOf("#if defined(__AROS__)", StringComparison.Ordinal);
        var end = c.IndexOf("#endif", c.IndexOf("no serial trace on this target yet", StringComparison.Ordinal), StringComparison.Ordinal);
        var (exit, output) = RunWithHostGcc("#include <stdint.h>\n" + c[blockStart..(end + "#endif".Length)] +
                                            "\nint main(void) { es_rawioinit(); es_rawputchar('a'); return 7; }\n");
        Assert.True(exit == 7, output);
    }

    [Fact]
    public void Morphos_trace_sends_each_line_in_one_piece_with_interrupts_off()
    {
        // The run harness's follower (estype -f, another process) writes whole lines under Disable(). A Trace line sent one character
        // at a time could get one of them in its middle ("trace texES: ok foo"), and the ok line would be lost to the parse.
        var c = CompileOk(Program("", "Trace.Write(\"ab\"); Trace.Line(\"cd\"); Trace.Value(\"n\", -12);"), Targets.MorphOs.ToOptions(trace: true));
        Assert.Contains("atexit(es_rawflush);", c);   // text left without a line feed goes out when the program ends
        if (!HasGcc) return;
        var start = c.IndexOf("#elif defined(__MORPHOS__)", StringComparison.Ordinal);
        var block = c[(c.IndexOf('\n', start) + 1)..c.IndexOf("#elif defined(__mc68000__)", start, StringComparison.Ordinal)].Replace("\r\n", "\n");
        // A stand-in exec: '|' wherever interrupts come back on, that is where other debug output could come in.
        const string exec = "#include <stdio.h>\ntypedef unsigned char UBYTE;\nstatic int es_off;\n" +
                            "static inline void Disable(void) { es_off++; }\nstatic inline void Enable(void) { if (--es_off == 0) putchar('|'); }\n" +
                            "static inline void RawPutChar(UBYTE c) { if (es_off != 1) fputs(\"[interrupts on]\", stdout); putchar(c); }\n";
        Assert.Contains("#include <proto/exec.h>\n", block);
        var (exit, output) = RunWithHostGcc("#include <stdint.h>\n" + block.Replace("#include <proto/exec.h>\n", exec) + @"
static void put(const char *s) { while (*s) es_rawputchar((unsigned char)*s++); }
int main(void)
{
    int i;
    es_rawioinit();
    put(""ab"");                         /* Trace.Write: waits for the line feed */
    put(""cd\n"");                       /* Trace.Line: the whole line in one go */
    for (i = 0; i < 600; i++) es_rawputchar('x');   /* a line longer than the buffer: two pieces */
    put(""\n"");
    put(""zz"");                         /* no line feed: sent when the program ends, with one */
    return 0;
}
");
        Assert.True(exit == 0, output);
        Assert.Equal("||||abcd\n|" + new string('|', 511) + new string('x', 512) + "|" + new string('|', 88) + new string('x', 88) + "\n|||zz\n|", output);
    }

    private const string TypedPointerCall = @"
public static unsafe class Lib
{
    [AmigaLib(""dos"", -192)] public static extern void DateStamp(void* ds);
    [AmigaLib(""dos"", -198)] public static extern void Delay(int ticks);
}
public static unsafe class P
{
    [EntryPoint]
    public static void Main()
    {
        int[] ds = new int[3];
        fixed (int* p = ds)
        {
            Lib.DateStamp(p);
            Lib.Delay(50);
        }
    }
}";

    [Fact]
    public void Morphos_library_calls_pass_pointer_arguments_through_void_pointer()
    {
        // gcc 15 (the morphos compiler) rejects int32_t * where the proto macro assigns it to struct DateStamp *.
        var mos = CompileOk(Prelude + TypedPointerCall, Targets.MorphOs.ToOptions());
        var call = mos.Split('\n').Select(l => l.Trim()).Single(l => l.StartsWith("DateStamp(", StringComparison.Ordinal));
        Assert.Equal("DateStamp(((void *)(p)));", call);
        Assert.Contains("Delay(50);", mos);                               // not a pointer: as it was
        foreach (var t in new[] { Targets.M68k, Targets.Os4, Targets.Aros })
            Assert.Contains("DateStamp(p);", CompileOk(Prelude + TypedPointerCall, t.ToOptions()));   // the other targets unchanged
        if (!HasGcc) return;
        // The call line against a macro shaped like MorphOS's ppcinline ones, with that error turned on: the cast builds and runs,
        // the plain call does not build.
        string Shim(string line) =>
            "#include <stdint.h>\nstruct DateStamp { int32_t days, minute, tick; };\n" +
            "#define DateStamp(ds) ({ struct DateStamp *_ds = (ds); _ds->days = 7; (void)0; })\n" +
            "int main(void) { int32_t ds[3] = {0}; int32_t *p = ds; " + line + " return ds[0]; }\n";
        var (exit, output) = RunWithHostGccFlags(Shim(call), "-Werror=incompatible-pointer-types", null);
        Assert.True(exit == 7, output);
        // without the cast the same shim does not compile, as on MorphOS with gcc 15
        var plain = Assert.ThrowsAny<Exception>(() => RunWithHostGccFlags(Shim("DateStamp(p);"), "-Werror=incompatible-pointer-types", null));
        Assert.Contains("incompatible-pointer-types", plain.Message);
    }

    [Fact]
    public void Morphos_declares_the_timer_base_as_its_proto_header_does()
    {
        var src = Program("", "Clock.Open(); Clock.Close();");
        Assert.Contains("extern struct Library *es_TimerBase;", CompileOk(src, Targets.MorphOs.ToOptions()));
        Assert.Contains("extern struct Device *es_TimerBase;", CompileOk(src, Targets.M68k.ToOptions()));
        Assert.Contains("extern struct Device *es_TimerBase;", CompileOk(src, Targets.Os4.ToOptions()));
    }

    [Fact]
    public void Stale_pid_file_of_a_morphos_run_is_matched_by_its_own_work_prefix()
    {
        var root = Path.Combine(Path.GetTempPath(), "esharp-mosvm-" + Guid.NewGuid().ToString("N"));
        var work = Path.Combine(root, MorphOsVm.WorkPrefix + "x");
        Directory.CreateDirectory(work);
        var pidFile = Path.Combine(root, "pid");
        try
        {
            // a pid that is no qemu: nothing is killed, the work dir and the pid file go
            File.WriteAllText(pidFile, $"{Environment.ProcessId}\n{work}\n");
            Assert.False(Os4Vm.ReapStale(pidFile, MorphOsVm.WorkPrefix));
            Assert.False(Directory.Exists(work));
            Assert.False(File.Exists(pidFile));
            // an os4 work dir is not a morphos one: left alone
            var os4Work = Path.Combine(root, "esharp-os4-y");
            Directory.CreateDirectory(os4Work);
            File.WriteAllText(pidFile, $"{Environment.ProcessId}\n{os4Work}\n");
            Os4Vm.ReapStale(pidFile, MorphOsVm.WorkPrefix);
            Assert.True(Directory.Exists(os4Work));
        }
        finally { Directory.Delete(root, true); }
    }

    // ---- in the VM (only when ESHARP_MORPHOS_VM_TESTS=1 and ESHARP_MORPHOS_VM are set; boots MorphOS for about 15 s) ----

    [MorphOsVmFact]
    public void Program_runs_in_the_morphos_vm_when_one_is_configured()
    {
        const string src = @"
public static class P
{
    [EntryPoint]
    public static int Main()
    {
        Dos.PutStr(""ok morphos output\n"");
        Trace.Line(""morphos trace"");
        Dos.PutStr(""SHOT\n"");
        Dos.FlushOutput();
        return 5;
    }
}";
        var dir = Path.Combine(Path.GetTempPath(), "esharp-mos-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "prog.c"), CompileOk(Prelude + src, Targets.MorphOs.ToOptions(trace: true)));
            var build = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "run", "--rm", "--user", $"{getuid()}:{getgid()}", "-v", $"{dir}:/work", "-w", "/work",
                         "esharp-amiga-toolchain", "ppc-morphos-gcc", "-noixemul", "-O2", "-fwrapv", "-o", "prog", "prog.c" })
                build.ArgumentList.Add(a);
            using (var b = Process.Start(build)!)
            {
                var err = b.StandardError.ReadToEnd();
                b.WaitForExit();
                Assert.True(b.ExitCode == 0, err);
            }
            var png = Path.Combine(dir, "shot.png");
            var serial = Path.Combine(dir, "trace.txt");
            var info = new RunInfo();
            var (exit, output) = MorphOsVm.Run(Path.Combine(dir, "prog"), TimeSpan.FromSeconds(150), null, png, serial, echo: false, info: info);
            Assert.Equal(0, exit);
            Assert.Equal("ok morphos output\nSHOT\n", output);
            Assert.Equal(5, info.ReturnCode);
            Assert.Contains("morphos trace", File.ReadAllText(serial));
            Assert.True(new FileInfo(png).Length > 100);
        }
        finally { Directory.Delete(dir, true); }
    }

    [System.Runtime.InteropServices.DllImport("libc")] private static extern uint getuid();
    [System.Runtime.InteropServices.DllImport("libc")] private static extern uint getgid();
}
