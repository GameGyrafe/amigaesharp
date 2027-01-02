using System.Diagnostics;
using ESharp.Cli;
using ESharp.Compiler;
using static ESharp.Compiler.Tests.TestHelpers;

namespace ESharp.Compiler.Tests;

/// <summary>
/// The native AROS run harness (src/ESharp.Cli/ArosVm.cs, tools/arosvm): the cache folder, the QEMU command line, the script on
/// the CD, the serial text of a pc kernel started with debug=serial, the estype helper (run on the host C compiler against
/// stand-ins), the --aros-vm options, and, when ESHARP_AROS_VM_TESTS=1, a program run in the VM.
/// </summary>
public class ArosVmTests
{
    /// <summary>A real xunit skip unless ESHARP_AROS_VM_TESTS=1: a plain dotnet test never boots the VM.</summary>
    public sealed class ArosVmFactAttribute : FactAttribute
    {
        public ArosVmFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("ESHARP_AROS_VM_TESTS") != "1")
                Skip = "boots native AROS in QEMU: set ESHARP_AROS_VM_TESTS=1 (after esharp arosvm fetch x86_64) to run it";
        }
    }

    private static Func<string, string?> Env(params (string Key, string Value)[] vars) =>
        k => vars.FirstOrDefault(v => v.Key == k).Value;

    [Fact]
    public void Cache_folder_is_ESHARP_AROS_VM_else_the_xdg_cache_else_home()
    {
        Assert.Equal(Path.GetFullPath("/c/vm"), ArosVm.Root(Env(("ESHARP_AROS_VM", "/c/vm"), ("HOME", "/h"))));
        Assert.Equal(Path.GetFullPath("/h/vm"), ArosVm.Root(Env(("ESHARP_AROS_VM", "~/vm"), ("HOME", "/h"))));
        Assert.Equal(Path.GetFullPath(Path.Combine("/x", "esharp", "arosvm")), ArosVm.Root(Env(("XDG_CACHE_HOME", "/x"), ("HOME", "/h"))));
        Assert.Equal(Path.GetFullPath(Path.Combine("/h", ".cache", "esharp", "arosvm")), ArosVm.Root(Env(("HOME", "/h"))));
        Assert.Equal(Path.GetFullPath(Path.Combine("/h", ".cache", "esharp", "arosvm")), ArosVm.Root(Env(("ESHARP_AROS_VM", ""), ("HOME", "/h"))));
    }

    [Fact]
    public void Each_target_has_its_own_folder_and_qemu()
    {
        Assert.Equal("x86_64", ArosVm.Arch(Targets.Aros));
        Assert.Equal("i386", ArosVm.Arch(Targets.ArosI386));
        Assert.Equal("qemu-system-x86_64", ArosVm.QemuBinary(Targets.Aros));
        Assert.Equal("qemu-system-i386", ArosVm.QemuBinary(Targets.ArosI386));
    }

    [Fact]
    public void Vm_folder_needs_the_test_iso_that_fetch_aros_makes()
    {
        var root = Path.Combine(Path.GetTempPath(), "esharp-arosvm-" + Guid.NewGuid().ToString("N"));
        var env = Env(("ESHARP_AROS_VM", root));
        try
        {
            Assert.Null(ArosVm.FindVm(env, Targets.Aros, out var error));
            Assert.Contains("no aros-test.iso in " + Path.Combine(root, "x86_64"), error);
            Assert.Contains("fetch-aros.sh x86_64", error);
            Directory.CreateDirectory(Path.Combine(root, "x86_64"));
            File.WriteAllText(Path.Combine(root, "x86_64", "aros-test.iso"), "");
            File.WriteAllText(Path.Combine(root, "x86_64", "pin.txt"), "pc-x86_64 20270101 abc\n");
            Assert.Equal(Path.Combine(Path.GetFullPath(root), "x86_64"), ArosVm.FindVm(env, Targets.Aros, out error));
            Assert.Null(error);
            Assert.Equal("pc-x86_64 20270101 abc", ArosVm.Pin(Path.Combine(root, "x86_64")));
            // the i386 ISO is a folder of its own
            Assert.Null(ArosVm.FindVm(env, Targets.ArosI386, out error));
            Assert.Contains("fetch-aros.sh i386", error);
            Assert.Null(ArosVm.FindVm(env, Targets.M68k, out error));
            Assert.Contains("--aros-vm is for --target aros or aros-i386, not m68k", error);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void Qemu_boots_the_test_iso_with_the_estest_cd_on_the_second_channel()
    {
        var a = ArosVm.QemuArgs("/c/x86_64/aros-test.iso", "/o/estest.iso", "/o/serial.log", "/tmp/w/qmp.sock");
        string After(string opt) => a[a.IndexOf(opt) + 1];
        Assert.Equal("pc", After("-M"));
        Assert.Equal("tcg", After("-accel"));
        Assert.Contains("if=none,id=boot,file=/c/x86_64/aros-test.iso,format=raw,media=cdrom,readonly=on", a);
        Assert.Contains("ide-cd,drive=boot,bus=ide.0,unit=0,bootindex=0", a);
        Assert.Contains("if=none,id=estest,file=/o/estest.iso,format=raw,media=cdrom,readonly=on", a);
        Assert.Contains("ide-cd,drive=estest,bus=ide.1,unit=0", a);
        Assert.Equal("std", After("-vga"));
        Assert.Equal("none", After("-nic"));
        Assert.Equal("none", After("-display"));
        Assert.Equal("file:/o/serial.log", After("-serial"));
        Assert.Equal("unix:/tmp/w/qmp.sock,server,nowait", After("-qmp"));
        // no hard disk at all: nothing of the VM is ever written
        Assert.DoesNotContain(a, x => x.Contains("qcow2", StringComparison.Ordinal) || x.Contains("ide-hd", StringComparison.Ordinal));
        Assert.Equal("kvm", ArosVm.QemuArgs("b", "t", "s", "q", kvm: true)[3]);
        Assert.False(ArosVm.KvmUsable(Env(("ESHARP_AROS_VM_ACCEL", "tcg"))));
    }

    [Fact]
    public void Autorun_sends_the_output_through_a_follower_and_the_return_code_straight()
    {
        var s = ArosVm.Autorun("prog", "n1");
        Assert.Equal(
            "; E# aros run harness (esharp run/test --target aros|aros-i386 --aros-vm)\n" +
            "FailAt 1000000\n" +
            "Stack 1000000\n" +
            "ESTEST:estype TEXT \"ESHARP-BEGIN n1\"\n" +
            "CD RAM:\n" +
            "Echo >RAM:esharp-out NOLINE \"\"\n" +
            "Run >NIL: ESTEST:estype FOLLOW RAM:esharp-out STOP RAM:esharp-done END \"ESHARP-END n1\"\n" +
            "ESTEST:prog >>RAM:esharp-out\n" +
            "ESTEST:estype TEXT \"ESHARP-RC n1 $RC\"\n" +
            "Echo >RAM:esharp-done \"\"\n", s);
        var withArgs = ArosVm.Autorun("prog", "n1", "  SEED=42 auto ", libraries: true);
        Assert.Contains("ESTEST:prog >>RAM:esharp-out SEED=42 auto\n", withArgs);
        Assert.True(withArgs.IndexOf("Assign LIBS: ESTEST:Libs ADD\n", StringComparison.Ordinal) < withArgs.IndexOf("ESTEST:prog", StringComparison.Ordinal));
    }

    /// <summary>The serial text of a run as the pc kernel writes it with debug=serial (seen in the VM): CR LF line ends, kernel lines
    /// with a time stamp, task and CPU in front, estype's lines as they are; the follower's lines come after the return code.</summary>
    private const string Serial =
        "00000000a3911f3e 0x0000000000000000 | 000 | ACPI: RSDT 0x000000003FFE2335\r\n" +
        "000000018603379c 0x000000000203bfc0 | 000 | [XBIDClass] XBIDClass_CreateController: Created new controller structure\r\n" +
        "ESHARP-BEGIN n1\r\n" +
        "ESHARP-RC n1 5\r\n" +
        "ES: ok out declaration\r\n" +
        "0000000334418780 0x00000000030db2f0 | 000 | [Trace] a kernel line in the middle\r\n" +
        "ES: SHOT\r\n" +
        "ES: not ES: at the start\r\n" +
        "ESHARP-END n1\r\n" +
        "ES: after the end\r\n";

    [Fact]
    public void Serial_text_gives_the_program_lines_the_return_code_and_the_rest()
    {
        var st = ArosVm.Parse(Serial, "n1");
        Assert.True(st.Begun);
        Assert.True(st.Ended);
        Assert.True(st.Shot);
        Assert.Equal(5, st.ReturnCode);
        Assert.Equal("ok out declaration\nSHOT\nnot ES: at the start\n", st.Output);
        Assert.Equal("0000000334418780 0x00000000030db2f0 | 000 | [Trace] a kernel line in the middle\n", st.Other);
        // another run's markers are not this run's
        Assert.False(ArosVm.Parse(Serial, "n2").Begun);
        // a line still arriving (no line end yet) waits
        var half = ArosVm.Parse("ESHARP-BEGIN n1\r\nES: one\r\nES: tw", "n1");
        Assert.Equal("one\n", half.Output);
        Assert.False(half.Ended);
    }

    [Fact]
    public void Alerts_in_the_debug_output_count_as_traps()
    {
        // As a crash of the follower looked in the VM (with the usual C startup code, see tools/arosvm/estype.c).
        const string alert =
            "000000033493ea64 0x00000000030db2f0 | 000 | [UserAlert] Program failed\n" +
            "Task : 0x00000000030DB2F0 - ESTEST:estype\n" +
            "Error: 0x80000003 - Illegal address access\n";
        Assert.Equal(1, ArosVm.CountAlerts(alert));
        Assert.Equal(0, ArosVm.CountAlerts("[ATI] No supported cards found\n"));
        Assert.Equal(0, ArosVm.CountAlerts(null));
    }

    [Fact]
    public void Estype_is_built_without_c_startup_code_against_the_targets_sdk()
    {
        Assert.Equal(new[] { "--sysroot=/opt/x86_64-aros", "-O2", "-nostartfiles", "-fno-toplevel-reorder" }, ArosVm.EstypeFlags("/opt/x86_64-aros"));
        Assert.Equal(new[] { "-O2", "-nostartfiles", "-fno-toplevel-reorder" }, ArosVm.EstypeFlags(null));
        Assert.Equal("/opt/i386-aros/sdk", Targets.ArosI386.Sysroot);
    }

    [Fact]
    public void Cd_is_made_in_an_image_that_has_genisoimage()
    {
        Assert.Equal(new[] { "esharp-amiga-toolchain" }, ArosVm.CdImages(Targets.Aros, null));
        Assert.Equal(new[] { "esharp-amiga-toolchain" }, ArosVm.CdImages(Targets.Aros, "esharp-amiga-toolchain"));
        Assert.Equal(new[] { "mine", "esharp-amiga-toolchain" }, ArosVm.CdImages(Targets.Aros, "mine"));
        // the i386 toolchain image has no genisoimage: the Amiga toolchain image comes first
        Assert.Equal(new[] { "esharp-amiga-toolchain", "esharp-aros-i386" }, ArosVm.CdImages(Targets.ArosI386, "esharp-aros-i386"));
    }

    private static string EstypeSource()
    {
        using var s = typeof(ArosVm).Assembly.GetManifestResourceStream("estype-aros.c");
        Assert.NotNull(s);
        return new StreamReader(s!).ReadToEnd().Replace("\r\n", "\n");
    }

    [Fact]
    public void Estype_source_for_aros_is_embedded_and_starts_with_its_entry()
    {
        var text = EstypeSource();
        Assert.Contains("RawPutChar", text);
        Assert.Contains("\"ES: \"", text);
        Assert.Contains("Disable();", text);
        Assert.Contains("ReadArgs((CONST_STRPTR)\"TEXT/K,FOLLOW/K,STOP/K,END/K\"", text);
        // AROS starts a program at the start of its code: the entry must be the first function in the file
        var entry = text.IndexOf("AROS_UFH3(LONG, estype_entry", StringComparison.Ordinal);
        Assert.True(entry > 0);
        Assert.True(entry < text.IndexOf("static void out(", StringComparison.Ordinal));
        Assert.DoesNotContain("int main(", text);
    }

    /// <summary>
    /// Stand-ins for the AROS calls estype uses, so the real estype.c runs on the host C compiler: ReadArgs takes the keywords
    /// from the host program's arguments, the followed file RAM:out grows at each Delay, and RawPutChar writes to standard output
    /// ('|' where interrupts come on again, "[interrupts on]" for a character sent with them on).
    /// </summary>
    private const string EstypeStubs = @"#pragma once
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <stdint.h>
typedef long LONG;
typedef unsigned long ULONG;
typedef intptr_t SIPTR;
typedef unsigned char UBYTE;
typedef long BPTR;
typedef const char *CONST_STRPTR;
struct ExecBase { int x; };
struct DosLibrary { int x; };
struct Library { int x; };
struct RDArgs { int x; };
#define AROS_UFHA(type, name, reg) type name
#define AROS_UFH3(rt, name, a1, a2, a3) rt name(a1, a2, a3)
#define AROS_USERFUNC_INIT
#define AROS_USERFUNC_EXIT
#define MODE_OLDFILE 1005
#define SHARED_LOCK -2
static int es_argc; static char **es_argv;
static int es_off, es_step, es_stop;
static char es_file[8000];
static long es_size, es_pos;
static struct RDArgs es_rda;
static struct DosLibrary es_dos;
static inline struct Library *OpenLibrary(CONST_STRPTR name, ULONG v) { (void)v; return strcmp(name, ""dos.library"") == 0 ? (struct Library *)&es_dos : NULL; }
static inline void CloseLibrary(struct Library *l) { (void)l; }
static inline struct RDArgs *ReadArgs(CONST_STRPTR tmpl, SIPTR *opts, struct RDArgs *r)
{
    static const char *keys[] = { ""TEXT"", ""FOLLOW"", ""STOP"", ""END"" };
    int i, k;
    (void)r;
    if (strcmp(tmpl, ""TEXT/K,FOLLOW/K,STOP/K,END/K"") != 0) return NULL;
    for (i = 1; i < es_argc; i += 2)
    {
        for (k = 0; k < 4 && strcmp(es_argv[i], keys[k]) != 0; k++) { }
        if (k == 4 || i + 1 >= es_argc) return NULL;
        opts[k] = (SIPTR)es_argv[i + 1];
    }
    return &es_rda;
}
static inline void FreeArgs(struct RDArgs *r) { (void)r; }
static inline void Disable(void) { es_off++; }
static inline void Enable(void) { if (--es_off == 0) putchar('|'); }
static inline void RawPutChar(UBYTE c) { if (es_off != 1) fputs(""[interrupts on]"", stdout); putchar(c); }
static inline void es_append(const char *s) { size_t n = strlen(s); memcpy(es_file + es_size, s, n); es_size += (long)n; }
static inline BPTR Open(CONST_STRPTR name, LONG mode) { (void)mode; return strcmp(name, ""RAM:out"") == 0 ? 1 : 0; }
static inline LONG Close(BPTR fh) { (void)fh; return 1; }
static inline LONG Read(BPTR fh, void *buf, LONG n)
{
    long k = es_size - es_pos;
    (void)fh;
    if (k > 300) k = 300;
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
    case 1: es_append(""ok first\n""); break;
    case 2: es_append(""SHOT\nok sec""); break;
    case 3: es_append(""ond\n""); break;
    case 100: fputs(""no stop file seen\n"", stdout); exit(3);
    }
}
static inline BPTR Lock(CONST_STRPTR name, LONG mode)
{
    (void)mode;
    if (strcmp(name, ""RAM:done"") != 0) return 0;
    if (es_step == 3 && !es_stop) { es_append(""last""); es_stop = 1; }
    return es_stop;
}
static inline void UnLock(BPTR lock) { (void)lock; }
struct ExecBase *SysBase;
struct DosLibrary *DOSBase;
LONG estype_entry(char *argstr, ULONG argsize, struct ExecBase *sysbase);
static struct ExecBase es_sys;
int main(int argc, char **argv) { es_argc = argc; es_argv = argv; return (int)estype_entry(NULL, 0, &es_sys); }
";

    private static (int, string) RunEstype(params string[] args)
    {
        var text = EstypeSource();
        const string includes = "#include <aros/asmcall.h>\n#include <exec/execbase.h>\n#include <dos/dosextens.h>\n#include <dos/rdargs.h>\n#include <proto/exec.h>\n#include <proto/dos.h>\n\nstruct ExecBase *SysBase;\nstruct DosLibrary *DOSBase;\n";
        Assert.Contains(includes, text);
        var c = text.Replace(includes, "#include \"estype_stubs.h\"\n");
        return RunWithHostGccFlags(c, "", new System.Collections.Generic.Dictionary<string, string> { ["estype_stubs.h"] = EstypeStubs }, args);
    }

    [Fact]
    public void Estype_writes_a_marker_line_and_follows_a_growing_file_until_the_stop_file()
    {
        if (!HasGcc) return;
        var (rc, said) = RunEstype("TEXT", "ESHARP-BEGIN n1");
        Assert.True(rc == 0, said);
        Assert.Equal("ESHARP-BEGIN n1\n|", said);
        (rc, said) = RunEstype("FOLLOW", "RAM:out", "STOP", "RAM:done", "END", "ESHARP-END n1");
        Assert.True(rc == 0, said);
        // every line in one piece with interrupts off; the piece written just before the stop file comes too, then the end marker
        Assert.Equal("ES: ok first\n|ES: SHOT\n|ES: ok second\n|ES: last\n|ESHARP-END n1\n|", said);
        (rc, said) = RunEstype("FOLLOW", "RAM:nothere", "STOP", "RAM:done");
        Assert.Equal(10, rc);
        Assert.Equal("estype: cannot open RAM:nothere\n|", said);
        (rc, said) = RunEstype("FOLLOW", "RAM:out");
        Assert.Equal(20, rc);
        Assert.Equal("estype: TEXT or FOLLOW with STOP is needed\n|", said);
        (rc, said) = RunEstype("NOPE", "x");
        Assert.Equal(20, rc);
        Assert.StartsWith("estype: bad arguments", said);
    }

    [Fact]
    public void Aros_vm_option_needs_an_aros_target_and_no_hosted_image()
    {
        Assert.Null(ESharp.Cli.Program.ArosVmOptionError(false, null, null));
        Assert.Null(ESharp.Cli.Program.ArosVmOptionError(true, Targets.Aros, null));
        Assert.Null(ESharp.Cli.Program.ArosVmOptionError(true, Targets.ArosI386, null));
        Assert.Contains("--aros-vm is for --target aros or aros-i386", ESharp.Cli.Program.ArosVmOptionError(true, null, null));
        Assert.Contains("do not go together", ESharp.Cli.Program.ArosVmOptionError(true, Targets.Aros, "esharp-aros-hosted"));
        // the CLI refuses these before it builds or boots anything
        Assert.Equal(1, ESharp.Cli.Program.Test(new[] { "--aros-vm", "." }));
        Assert.Equal(1, ESharp.Cli.Program.Test(new[] { "--target", "aros", "--aros-vm", "--aros-image", "x", "." }));
        Assert.Equal(1, ESharp.Cli.Program.Run(new[] { "--aros-vm", "." }));
        Assert.Equal(1, ESharp.Cli.Program.Run(new[] { "--target", "aros", "--aros-vm", "--input", "click 1,1", "." }));
        Assert.Equal(1, ESharp.Cli.Program.Run(new[] { "--target", "aros", "--aros-vm", "--args", "a;b", "." }));
    }

    // ---- in the VM (only when ESHARP_AROS_VM_TESTS=1; needs esharp arosvm fetch x86_64, qemu-system-x86_64 and docker) ----

    [ArosVmFact]
    public void Program_runs_on_native_aros_in_the_vm()
    {
        const string src = @"
public static class P
{
    [EntryPoint]
    public static int Main()
    {
        Dos.PutStr(""ok aros output\n"");
        Trace.Line(""aros trace"");
        Dos.PutStr(""SHOT\n"");
        Dos.FlushOutput();
        Dos.Delay(50);
        Dos.PutStr(""ok after the shot\n"");
        return 5;
    }
}";
        var dir = Path.Combine(Path.GetTempPath(), "esharp-arosvm-test-" + Guid.NewGuid().ToString("N"));
        var obj = Path.Combine(dir, "obj");
        Directory.CreateDirectory(obj);
        try
        {
            File.WriteAllText(Path.Combine(obj, "prog.c"), CompileOk(Prelude + src, Targets.Aros.ToOptions(trace: true)));
            var build = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "run", "--rm", "--user", $"{getuid()}:{getgid()}", "-v", $"{obj}:/work", "-w", "/work",
                         "esharp-amiga-toolchain", "x86_64-aros-gcc", "--sysroot=/opt/x86_64-aros", "-O2", "-fwrapv", "-o", "prog", "prog.c" })
                build.ArgumentList.Add(a);
            using (var b = Process.Start(build)!)
            {
                var err = b.StandardError.ReadToEnd();
                b.WaitForExit();
                Assert.True(b.ExitCode == 0, err);
            }
            var png = Path.Combine(dir, "shot.png");
            var serial = Path.Combine(dir, "trace.txt");
            var run = ArosVm.Run(Path.Combine(obj, "prog"), Targets.Aros, TimeSpan.FromSeconds(180), "esharp-amiga-toolchain", png, serial, echo: false);
            Assert.Equal(0, run.Exit);
            Assert.Equal("ok aros output\nSHOT\nok after the shot\n", run.Output);
            Assert.Equal(5, run.ReturnCode);
            Assert.Equal(0, run.Traps);
            Assert.Contains("aros trace", File.ReadAllText(serial));
            Assert.True(new FileInfo(png).Length > 100);
        }
        finally { Directory.Delete(dir, true); }
    }

    [System.Runtime.InteropServices.DllImport("libc")] private static extern uint getuid();
    [System.Runtime.InteropServices.DllImport("libc")] private static extern uint getgid();
}
