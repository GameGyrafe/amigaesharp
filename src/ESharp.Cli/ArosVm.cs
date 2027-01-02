using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using ESharp.Assets;
using ESharp.Compiler;

namespace ESharp.Cli;

/// <summary>
/// Runs a program built for the aros or aros-i386 target on native AROS in a QEMU PC VM, unattended (tools/arosvm/README.md;
/// <c>esharp run|test --target aros|aros-i386 --aros-vm</c>). The VM boots the test copy of a pinned AROS pc nightly boot ISO
/// (tools/arosvm/fetch-aros.sh makes it in a per-user cache: the ISO with debug=serial on the kernel line, no boot menu wait and
/// a hook in S:User-Startup). The program goes on a second CD labelled ESTEST with the script autorun and the helper estype
/// (tools/arosvm/estype.c); the hook executes ESTEST:autorun before Wanderer starts. The design is the MorphOS one
/// (<see cref="MorphOsVm"/>): the program's output goes to a file in RAM:, which <c>estype FOLLOW</c> copies line by line to the
/// kernel debug output (RawPutChar), which goes to the serial port, which QEMU writes to a file on the host. Nothing is written
/// to any disk: both drives are read-only CDs, so every run is a fresh boot of the same image. Screenshots go through QMP.
/// </summary>
public static class ArosVm
{
    public const string Volume = Os4Vm.Volume;
    public const string EnvVar = "ESHARP_AROS_VM";
    public const string IsoName = "aros-test.iso";
    public const string OutFile = "RAM:esharp-out", DoneFile = "RAM:esharp-done";

    /// <summary>The cache folder: ESHARP_AROS_VM, else ${XDG_CACHE_HOME:-~/.cache}/esharp/arosvm (the folder fetch-aros.sh fills).</summary>
    public static string Root(Func<string, string?> env)
    {
        var home = env("HOME") is { Length: > 0 } h ? h : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string Expand(string p) => p.StartsWith("~", StringComparison.Ordinal) ? home + p[1..] : p;
        if (env(EnvVar) is { Length: > 0 } set) return Path.GetFullPath(Expand(set));
        var cache = env("XDG_CACHE_HOME") is { Length: > 0 } x ? Expand(x) : Path.Combine(home, ".cache");
        return Path.GetFullPath(Path.Combine(cache, "esharp", "arosvm"));
    }

    /// <summary>The AROS pc port a target runs on, which is also the cache's sub-folder: x86_64 (aros) or i386 (aros-i386).</summary>
    public static string Arch(TargetInfo target) => ArosHosted.Arch(target);

    /// <summary>The QEMU system emulator for a target.</summary>
    public static string QemuBinary(TargetInfo target) => target == Targets.ArosI386 ? "qemu-system-i386" : "qemu-system-x86_64";

    /// <summary>The target's folder in the cache (with aros-test.iso), or an error message.</summary>
    public static string? FindVm(Func<string, string?> env, TargetInfo target, out string? error)
    {
        error = null;
        if (target != Targets.Aros && target != Targets.ArosI386)
        {
            error = $"--aros-vm is for --target aros or aros-i386, not {target.Name}";
            return null;
        }
        var dir = Path.Combine(Root(env), Arch(target));
        if (!File.Exists(Path.Combine(dir, IsoName)))
        {
            error = $"no {IsoName} in {dir}: run fetch-aros.sh {Arch(target)} first (arosvm/fetch-aros.sh next to esharp.dll, tools/arosvm/fetch-aros.sh in the repository; " +
                    $"{EnvVar} names another cache folder)";
            return null;
        }
        return dir;
    }

    /// <summary>The pin line fetch-aros.sh wrote ("pc-x86_64 20270101 sha256"), or null.</summary>
    public static string? Pin(string vmDir)
    {
        var f = Path.Combine(vmDir, "pin.txt");
        try { return File.Exists(f) ? File.ReadAllText(f).Trim() : null; }
        catch (IOException) { return null; }
    }

    /// <summary>
    /// ESTEST:autorun, which the hook executes: as on MorphOS (<see cref="MorphOsVm.Autorun"/>), the output goes to a file in RAM:
    /// that <c>estype FOLLOW</c>, started first with Run, sends line by line to the debug port; the return code goes there straight
    /// after the program, then the stop file makes the follower copy the rest and write the end marker. <paramref name="libraries"/>:
    /// the E# libraries the program uses are in ESTEST:Libs, added to LIBS: first.
    /// </summary>
    public static string Autorun(string program, string nonce, string? programArgs = null, bool libraries = false)
    {
        var sb = new StringBuilder();
        sb.Append("; E# aros run harness (esharp run/test --target aros|aros-i386 --aros-vm)\n");
        sb.Append("FailAt 1000000\n");
        sb.Append("Stack 1000000\n");
        sb.Append($"{Volume}:estype TEXT \"ESHARP-BEGIN {nonce}\"\n");
        sb.Append("CD RAM:\n");
        sb.Append($"Echo >{OutFile} NOLINE \"\"\n");
        sb.Append($"Run >NIL: {Volume}:estype FOLLOW {OutFile} STOP {DoneFile} END \"ESHARP-END {nonce}\"\n");
        if (libraries) sb.Append($"Assign LIBS: {Volume}:Libs ADD\n");
        sb.Append($"{Volume}:{program} >>{OutFile}{(string.IsNullOrWhiteSpace(programArgs) ? "" : " " + programArgs.Trim())}\n");
        sb.Append($"{Volume}:estype TEXT \"ESHARP-RC {nonce} $RC\"\n");
        sb.Append($"Echo >{DoneFile} \"\"\n");
        return sb.ToString();
    }

    /// <summary>
    /// The QEMU command line (after qemu-system-x86_64 or qemu-system-i386): the pc machine with the AROS test ISO as the boot CD
    /// on the first IDE channel and the ESTEST CD on the second, standard VGA (AROS drives it with its VESA driver), no network
    /// card, the serial port to a file and QMP on a unix socket. <paramref name="kvm"/>: -accel kvm instead of TCG.
    /// </summary>
    public static List<string> QemuArgs(string bootIso, string testIso, string serial, string qmp, bool kvm = false) => new()
    {
        "-M", "pc", "-accel", kvm ? "kvm" : "tcg", "-m", "1024",
        "-drive", $"if=none,id=boot,file={bootIso},format=raw,media=cdrom,readonly=on", "-device", "ide-cd,drive=boot,bus=ide.0,unit=0,bootindex=0",
        "-drive", $"if=none,id=estest,file={testIso},format=raw,media=cdrom,readonly=on", "-device", "ide-cd,drive=estest,bus=ide.1,unit=0",
        "-vga", "std", "-nic", "none", "-rtc", "base=localtime", "-display", "none",
        "-qmp", "unix:" + qmp + ",server,nowait", "-serial", "file:" + serial,
    };

    /// <summary>Whether /dev/kvm can be opened for reading and writing (QEMU's -accel kvm needs that); ESHARP_AROS_VM_ACCEL=tcg turns it off.</summary>
    public static bool KvmUsable(Func<string, string?> env)
    {
        if (string.Equals(env("ESHARP_AROS_VM_ACCEL"), "tcg", StringComparison.OrdinalIgnoreCase)) return false;
        if (!OperatingSystem.IsLinux() || !File.Exists("/dev/kvm")) return false;
        try { using var f = new FileStream("/dev/kvm", FileMode.Open, FileAccess.ReadWrite); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>What the serial file says so far about one run: read as on os4 (<see cref="Os4Vm.Parse"/>). Kernel lines
    /// ("timestamp task | cpu | text") have no "ES: " prefix and go to Other.</summary>
    public static Os4Vm.SerialState Parse(string serial, string nonce) => Os4Vm.Parse(serial, nonce);

    /// <summary>AROS's alert lines in the debug output ("[UserAlert] Program failed", and the system alerts): crashes during the run.</summary>
    public static int CountAlerts(string? debug) =>
        debug == null ? 0 : debug.Split('\n').Count(l => l.Contains("[UserAlert]", StringComparison.Ordinal) || l.Contains("[SystemAlert]", StringComparison.Ordinal));

    /// <summary>The flags estype is built with: no C startup code and no C library (see tools/arosvm/estype.c), the target's SDK.</summary>
    public static string[] EstypeFlags(string? sysroot) =>
        (sysroot is { Length: > 0 } ? new[] { "--sysroot=" + sysroot } : Array.Empty<string>())
            .Concat(new[] { "-O2", "-nostartfiles", "-fno-toplevel-reorder" }).ToArray();

    /// <summary>
    /// The images that may make the CD when this machine has no genisoimage, in order: the build's image for aros; for aros-i386
    /// the Amiga toolchain image first, because the i386 toolchain image (docker/aros-i386) has no genisoimage.
    /// </summary>
    public static List<string> CdImages(TargetInfo target, string? docker)
    {
        var amiga = Program.DefaultImage(Targets.Aros);
        var build = docker ?? Program.DefaultImage(target);
        return (target == Targets.ArosI386 ? new[] { amiga, build } : new[] { build, amiga }).Distinct().ToList();
    }

    private static string TmpRoot => Directory.Exists("/tmp") ? "/tmp" : Path.GetTempPath();
    private static string PidFile => Path.Combine(TmpRoot, "esharp-arosvm.pid");
    private static string LockPath => Path.Combine(TmpRoot, "esharp-arosvm.lock");
    internal const string WorkPrefix = "esharp-aros-";

    /// <summary>One run. Traps counts AROS alert lines in the debug output of the run.</summary>
    public sealed record Result(int Exit, string Output, int? ReturnCode, int Traps);

    public static Result Run(string exe, TargetInfo target, TimeSpan timeout, string? docker, string? screenshot, string? serialOut = null, bool echo = true,
        string? programArgs = null, string? localCc = null, string? localSysroot = null)
    {
        if (Os4Vm.ProgramArgsError(programArgs) is { } argsError) return Fail(argsError);
        var vm = FindVm(Environment.GetEnvironmentVariable, target, out var vmError);
        if (vm == null) return Fail(vmError!);
        var qemuName = QemuBinary(target);
        if (Os4Vm.FindOnPath(qemuName) == null) return Fail($"{qemuName} not found on PATH (the native AROS harness needs QEMU)");

        var name = Path.GetFileName(exe);
        var runDir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(exe))!, "run");
        if (Directory.Exists(runDir)) Directory.Delete(runDir, recursive: true);
        var cd = Path.Combine(runDir, "cd");
        Directory.CreateDirectory(cd);
        File.Copy(exe, Path.Combine(cd, name));
        if (File.Exists(exe + ".info")) File.Copy(exe + ".info", Path.Combine(cd, name + ".info"));
        var libraries = FsUae.LibrariesBeside(exe);
        if (libraries.Count > 0)
        {
            Directory.CreateDirectory(Path.Combine(cd, "Libs"));
            foreach (var lib in libraries) File.Copy(lib, Path.Combine(cd, "Libs", Path.GetFileName(lib)));
        }
        var nonce = Guid.NewGuid().ToString("N")[..12];
        File.WriteAllText(Path.Combine(cd, "autorun"), Autorun(name, nonce, programArgs, libraries.Count > 0));
        var flags = EstypeFlags(docker == null && localCc != null ? localSysroot ?? target.Sysroot : target.Sysroot);
        if (!Os4Vm.BuildEstype(runDir, cd, docker, localCc, "estype-aros.c", target.Compiler, flags, target))
            return Fail($"could not build the estype helper (needs {target.Compiler}, --toolchain or --docker)");
        var iso = Path.Combine(runDir, "estest.iso");
        var images = CdImages(target, docker);
        if (!images.Any(image => Os4Vm.MakeIso(runDir, cd, iso, image)))
            return Fail("could not make the CD image (needs genisoimage on this machine, or docker with " + string.Join(" or ", images) + ")");

        using var lockFile = Os4Vm.WaitForLock(LockPath, timeout, "native AROS");
        if (lockFile == null) return Fail("another esharp native AROS run is still using the VM");
        var qemuNames = new[] { "qemu-system-x86_64", "qemu-system-i386" };
        Os4Vm.ReapStale(PidFile, WorkPrefix, qemuNames);
        var busy = Os4Vm.RunningVms(vm, qemuNames);
        if (busy.Count > 0) return Fail($"a VM on {Path.Combine(vm, IsoName)} is running already (qemu pid {string.Join(", ", busy)}); stop it first (one VM at a time)");

        // The QMP socket goes to a short path under /tmp: unix socket paths are limited to ~107 bytes.
        var work = Path.Combine(TmpRoot, WorkPrefix + nonce);
        Directory.CreateDirectory(work);
        var serial = Path.Combine(runDir, "serial.log");
        var qmp = Path.Combine(work, "qmp.sock");
        Process? qemu = null;
        Os4Vm.Cleanup? cleanup = null;
        var signals = new List<PosixSignalRegistration>();
        EventHandler? onExit = null;
        try
        {
            var kvm = KvmUsable(Environment.GetEnvironmentVariable);
            var psi = new ProcessStartInfo(qemuName)
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            foreach (var a in QemuArgs(Path.Combine(vm, IsoName), iso, serial, qmp, kvm)) psi.ArgumentList.Add(a);
            var started = DateTime.UtcNow;
            qemu = Process.Start(psi)!;
            cleanup = new Os4Vm.Cleanup(qemu, () => { using var q = MorphOsVm.Qmp.Connect(qmp); q.Execute("quit"); }, work);
            try { File.WriteAllText(PidFile, $"{qemu.Id}\n{work}\n"); } catch (IOException) { }
            var c = cleanup;
            foreach (var sig in new[] { PosixSignal.SIGTERM, PosixSignal.SIGHUP, PosixSignal.SIGINT })
                signals.Add(PosixSignalRegistration.Create(sig, _ => c.Run(TimeSpan.FromSeconds(3))));
            onExit = (_, _) => c.Run(TimeSpan.FromSeconds(3));
            AppDomain.CurrentDomain.ProcessExit += onExit;
            var qemuErr = new StringBuilder();
            qemu.OutputDataReceived += (_, _) => { };
            qemu.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (qemuErr) qemuErr.AppendLine(e.Data); };
            qemu.BeginOutputReadLine();
            qemu.BeginErrorReadLine();
            Console.Error.WriteLine($"esharp: booting native AROS ({Pin(vm) ?? Arch(target)}) in {qemuName} ({(kvm ? "KVM" : "TCG")})");

            var deadline = DateTime.UtcNow + timeout;
            var shotTaken = screenshot == null;
            var state = new Os4Vm.SerialState(false, false, "", false);
            var printed = 0;
            DateTime? begun = null;
            while (DateTime.UtcNow < deadline && !qemu.HasExited)
            {
                Thread.Sleep(250);
                state = Parse(Os4Vm.ReadShared(serial), nonce);
                if (state.Begun && begun == null) begun = DateTime.UtcNow;
                if (echo && state.Output.Length > printed) { Console.Out.Write(state.Output[printed..]); printed = state.Output.Length; }
                if (state.Shot && !shotTaken)
                {
                    shotTaken = true;
                    Thread.Sleep(1000);   // let the program draw its frame
                    if (MorphOsVm.SaveScreen(qmp, Path.Combine(runDir, "shot.ppm"), screenshot!)) Console.Error.WriteLine($"Saved screenshot {screenshot}");
                    else Console.Error.WriteLine("esharp: could not take the screenshot through QMP");
                }
                if (state.Ended) break;
            }
            if (begun != null) Console.Error.WriteLine($"esharp: the program started {(begun.Value - started).TotalSeconds:0} s after the QEMU start");
            if (!shotTaken) Console.Error.WriteLine("esharp: the program never printed SHOT, so no screenshot was taken");
            var traps = CountAlerts(state.Other);
            if (serialOut != null)
            {
                File.WriteAllText(serialOut, state.Other);
                Console.Error.WriteLine($"--- serial output ({serialOut}; the whole log is {serial}) ---");
                Console.Error.Write(state.Other);
            }
            if (qemu.HasExited && !state.Ended)
                return Fail($"{qemuName} stopped (exit code {qemu.ExitCode}) before the program finished: {qemuErr.ToString().Trim()}", state.Output, traps);
            if (!state.Ended)
            {
                var last = Path.Combine(runDir, "timeout.png");
                if (!qemu.HasExited && MorphOsVm.SaveScreen(qmp, Path.Combine(runDir, "timeout.ppm"), last)) Console.Error.WriteLine($"esharp: the screen at the timeout is {last}");
                Console.Error.WriteLine($"--- last serial lines ({serial}) ---");
                foreach (var l in Os4Vm.ReadShared(serial).Split('\n').TakeLast(30)) Console.Error.WriteLine(l.TrimEnd('\r'));
                return Fail(state.Begun
                    ? $"program did not finish within {timeout.TotalSeconds:0}s (a crash leaves an alert requester waiting; see {serial})"
                    : $"the program never started within {timeout.TotalSeconds:0}s: was {IsoName} made by fetch-aros.sh (the hook)? See {serial}",
                    state.Output, traps);
            }
            if (traps > 0) Console.Error.WriteLine($"esharp: AROS reported {traps} alert(s) during the run (see {serial})");
            return new Result(0, state.Output, state.ReturnCode, traps);
        }
        finally
        {
            foreach (var r in signals) r.Dispose();
            if (onExit != null) AppDomain.CurrentDomain.ProcessExit -= onExit;
            cleanup?.Run(TimeSpan.FromSeconds(10));
            try { File.Delete(PidFile); } catch (IOException) { }
            qemu?.Dispose();
            try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); } catch (IOException) { }
        }
    }

    private static Result Fail(string message, string output = "", int traps = 0)
    {
        Console.Error.WriteLine($"esharp: {message}");
        return new Result(1, output, null, traps);
    }
}
