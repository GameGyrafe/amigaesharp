using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using ESharp.Assets;

namespace ESharp.Cli;

/// <summary>
/// Runs a program built for the morphos target in a MorphOS (Pegasos II) QEMU VM, unattended (tools/morphosvm/README.md). The
/// design is the os4 one (<see cref="Os4Vm"/>): the program goes on a CD image labelled ESTEST with the scripts autorun and esrun
/// and the helper estype (tools/morphosvm/estype.c, built with ppc-morphos-gcc). A one-time hook in the VM's S:User-Startup
/// executes ESTEST:autorun at boot, before Ambient; <c>program | estype</c> writes each output line with RawPutChar, which the
/// MorphOS kernel sends to the serial port with a time stamp in front ("12.345| "), and QEMU writes that to a file on the host.
/// The VM boots on a throwaway qcow2 overlay of mos.img. Screenshots, input and quit go through QEMU's QMP socket.
/// </summary>
public static class MorphOsVm
{
    public const string Volume = Os4Vm.Volume;

    /// <summary>The VM directory from ESHARP_MORPHOS_VM, or an error message.</summary>
    public static string? FindVm(string? setting, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(setting))
        {
            error = "set ESHARP_MORPHOS_VM to your MorphOS VM dir (see morphosvm/README.md next to esharp.dll, tools/morphosvm/README.md in the repository)";
            return null;
        }
        var dir = Path.GetFullPath(setting.StartsWith("~")
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + setting[1..]
            : setting);
        var missing = new[] { "boot.img", "mos.img" }.Where(f => !File.Exists(Path.Combine(dir, f))).ToList();
        if (missing.Count > 0)
        {
            error = $"ESHARP_MORPHOS_VM ({dir}) lacks {string.Join(", ", missing)} (see morphosvm/README.md next to esharp.dll, tools/morphosvm/README.md in the repository)";
            return null;
        }
        return dir;
    }

    /// <summary>
    /// ESTEST:autorun, which the hook executes. The MorphOS pipe hands the program's output over only when the program ends, so
    /// the output goes to a file in RAM: instead (appended: the follower can open it at the same time), and <c>estype -f</c>, run
    /// in the background first, sends each new line to the debug port as it comes. The program's return code goes straight there
    /// after it; then the stop file tells the follower to copy the rest and write the end marker. <paramref name="libraries"/>: the CD has
    /// the E# libraries the program uses in ESTEST:Libs, which is added to LIBS: first. <paramref name="files"/>: the CD has a drawer
    /// ESTEST:Files (<c>esharp run --files</c>) whose contents are copied into RAM: before the program starts.
    /// <paramref name="desktop"/> (<c>esharp run --desktop</c>): the program is not started at all; the script only marks the
    /// start and a SHOT line, and the boot goes on to Ambient, where the input script starts the program from its icon on the CD.
    /// </summary>
    public static string Autorun(string program, string nonce, string? programArgs = null, bool libraries = false, bool files = false, bool desktop = false)
    {
        var sb = new StringBuilder();
        sb.Append("; E# morphos run harness (esharp run/test --target morphos)\n");
        sb.Append("FailAt 1000000\n");
        sb.Append("Stack 1000000\n");
        sb.Append($"{Volume}:estype -t \"ESHARP-BEGIN {nonce}\"\n");
        if (!desktop)
        {
            sb.Append("CD RAM:\n");
            sb.Append($"Echo >{OutFile} NOLINE \"\"\n");
            sb.Append($"Run >NIL: {Volume}:estype -f {OutFile} {DoneFile} \"ESHARP-END {nonce}\"\n");
        }
        if (libraries) sb.Append($"Assign LIBS: {Volume}:Libs ADD\n");   // the E# libraries the program uses (issue #182)
        if (files) sb.Append($"Copy {Volume}:Files/#? RAM: ALL QUIET\n");   // esharp run --files
        if (desktop)
        {
            // The host sends the input script (which waits for Ambient, then double-clicks the icons) after this line.
            sb.Append($"{Volume}:estype -t \"{Os4Vm.LinePrefix}SHOT\"\n");
            return sb.ToString();
        }
        sb.Append($"{Volume}:{program} >>{OutFile}{(string.IsNullOrWhiteSpace(programArgs) ? "" : " " + programArgs.Trim())}\n");
        sb.Append($"{Volume}:estype -t \"ESHARP-RC {nonce} $RC\"\n");
        sb.Append($"Echo >{DoneFile} \"\"\n");
        return sb.ToString();
    }

    public const string OutFile = "RAM:esharp-out", DoneFile = "RAM:esharp-done";

    /// <summary>QEMU data directories (-L): the VM's qemu-data, ESHARP_QEMU_DATA, then the system's (vof.bin is there).</summary>
    public static List<string> DataDirs(string vm, string? extra)
    {
        var dirs = new List<string>();
        var own = Path.Combine(vm, "qemu-data");
        if (Directory.Exists(own)) dirs.Add(own);
        if (!string.IsNullOrWhiteSpace(extra) && Directory.Exists(extra)) dirs.Add(Path.GetFullPath(extra));
        dirs.Add("/usr/share/qemu");
        return dirs;
    }

    /// <summary>
    /// The QEMU command line (after qemu-system-ppc): pegasos2 with QEMU's own Virtual Open Firmware loading MorphOS's boot.img,
    /// the overlay as the IDE disk and the CD on the second channel, the ATI card with the pointer drawn into screendumps, and a
    /// PCI OHCI controller for the USB tablet and keyboard (the board's own VIA USB does not work with MorphOS, and the PS/2
    /// mouse buttons do nothing).
    /// </summary>
    public static List<string> QemuArgs(string vm, string overlay, string iso, string serial, string qmp, string? extraData = null)
    {
        var a = new List<string>();
        foreach (var d in DataDirs(vm, extraData)) a.AddRange(new[] { "-L", d });
        // -audiodev none: the board's VIA AC97 needs a sound backend that takes its samples. QEMU's default one (picked from the host)
        // never did on a host without sound output, so audio.device writes in MorphOS never finished (issue #199).
        a.AddRange(new[]
        {
            "-M", "pegasos2,audiodev=snd0", "-m", "1024", "-kernel", Path.Combine(vm, "boot.img"),
            "-drive", $"if=none,id=hd,file={overlay},format=qcow2", "-device", "ide-hd,drive=hd,bus=ide.0",
            "-drive", $"if=none,id=cd,file={iso},format=raw,media=cdrom,readonly=on", "-device", "ide-cd,drive=cd,bus=ide.1",
            "-device", "ati-vga,romfile=,guest_hwcursor=true",
            "-device", "pci-ohci,id=ohci", "-device", "usb-tablet,bus=ohci.0", "-device", "usb-kbd,bus=ohci.0",
            "-audiodev", "none,id=snd0", "-rtc", "base=localtime", "-display", "none",
            "-qmp", "unix:" + qmp + ",server,nowait", "-serial", "file:" + serial,
        });
        return a;
    }

    private static readonly Regex Stamp = new(@"^\s*\d+\.\d+\| ", RegexOptions.Compiled);

    /// <summary>
    /// The serial text without the kernel's time stamps ("  12.345| " at the start of each line) and carriage returns, so that
    /// <see cref="Os4Vm.Parse"/> reads it as it reads the os4 debug output. A last piece without its newline is kept as it is.
    /// </summary>
    public static string StripStamps(string serial)
    {
        var lines = serial.Split('\n');
        var sb = new StringBuilder(serial.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (i < lines.Length - 1) line = line.TrimEnd('\r');
            sb.Append(Stamp.Replace(line, "", 1));
            if (i < lines.Length - 1) sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>What the serial file says so far about one run (see <see cref="Os4Vm.Parse"/>).</summary>
    public static Os4Vm.SerialState Parse(string serial, string nonce) => Os4Vm.Parse(StripStamps(serial), nonce);

    /// <summary>PIDs of running qemu-system-ppc processes that use the VM directory (one VM at a time).</summary>
    public static List<int> RunningVms(string vm) => Os4Vm.RunningVms(vm);

    private static string TmpRoot => Directory.Exists("/tmp") ? "/tmp" : Path.GetTempPath();
    private static string PidFile => Path.Combine(TmpRoot, "esharp-morphosvm.pid");
    private static string LockPath => Path.Combine(TmpRoot, "esharp-morphosvm.lock");
    internal const string WorkPrefix = "esharp-mos-";

    public static (int Exit, string Output) Run(string exe, TimeSpan timeout, string? docker, string? screenshot, string? serialOut = null, bool echo = true, string? input = null, string? programArgs = null, RunInfo? info = null, string? localCc = null, string? files = null, bool desktop = false)
    {
        if (Os4Vm.ProgramArgsError(programArgs) is { } argsError) return Os4Vm.Fail(argsError);
        List<MorphOsInput.Step>? inputSteps = null;
        if (input != null)
        {
            try { inputSteps = MorphOsInput.Parse(input); }
            catch (FormatException e) { return Os4Vm.Fail(e.Message); }
        }
        if (files != null && !Directory.Exists(files)) return Os4Vm.Fail($"--files: no folder {files}");
        if (desktop && inputSteps == null && screenshot == null) return Os4Vm.Fail("--desktop needs --input (to start the program from its icon) or --screenshot");
        var vm = FindVm(Environment.GetEnvironmentVariable("ESHARP_MORPHOS_VM"), out var vmError);
        if (vm == null) return Os4Vm.Fail(vmError!);
        foreach (var tool in new[] { "qemu-system-ppc", "qemu-img" })
            if (Os4Vm.FindOnPath(tool) == null) return Os4Vm.Fail($"{tool} not found on PATH (the morphos harness needs QEMU 10 or later with pegasos2)");

        var name = Path.GetFileName(exe);
        var runDir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(exe))!, "run");
        if (Directory.Exists(runDir)) Directory.Delete(runDir, recursive: true);
        var cd = Path.Combine(runDir, "cd");
        Directory.CreateDirectory(cd);
        File.Copy(exe, Path.Combine(cd, name));
        if (File.Exists(exe + ".info")) File.Copy(exe + ".info", Path.Combine(cd, name + ".info"));
        // E# Amiga libraries the program uses (the build puts them next to it): in ESTEST:Libs, which autorun adds to LIBS:.
        var libraries = FsUae.LibrariesBeside(exe);
        if (libraries.Count > 0)
        {
            Directory.CreateDirectory(Path.Combine(cd, "Libs"));
            foreach (var lib in libraries) File.Copy(lib, Path.Combine(cd, "Libs", Path.GetFileName(lib)));
        }
        // esharp run --files <dir>: the folder goes on the CD as ESTEST:Files, which autorun copies into RAM: before the program.
        if (files != null) CopyTree(files, Path.Combine(cd, "Files"));
        var nonce = Guid.NewGuid().ToString("N")[..12];
        File.WriteAllText(Path.Combine(cd, "autorun"), Autorun(name, nonce, programArgs, libraries.Count > 0, files != null, desktop));
        var image = docker ?? Program.DefaultImage(ESharp.Compiler.Targets.MorphOs);
        if (!Os4Vm.BuildEstype(runDir, cd, docker, localCc, "estype-morphos.c", "ppc-morphos-gcc", new[] { "-noixemul", "-O2" }, ESharp.Compiler.Targets.MorphOs))
            return Os4Vm.Fail("could not build the estype helper (needs ppc-morphos-gcc, --toolchain or --docker)");
        var iso = Path.Combine(runDir, "estest.iso");
        if (!Os4Vm.MakeIso(runDir, cd, iso, image)) return Os4Vm.Fail("could not make the CD image (needs genisoimage, or docker with " + image + ")");

        using var lockFile = Os4Vm.WaitForLock(LockPath, timeout, "morphos");
        if (lockFile == null) return Os4Vm.Fail("another esharp morphos run is still using the VM");
        Os4Vm.ReapStale(PidFile, WorkPrefix);
        var busy = RunningVms(vm);
        if (busy.Count > 0) return Os4Vm.Fail($"the VM is running already (qemu pid {string.Join(", ", busy)}); stop it first (one VM at a time)");

        // The overlay and the QMP socket go to a short path under /tmp: unix socket paths are limited to ~107 bytes.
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
            var overlay = Path.Combine(work, "overlay.qcow2");
            if (Os4Vm.RunTool("qemu-img", "create", "-q", "-f", "qcow2", "-b", Path.Combine(vm, "mos.img"), "-F", "raw", overlay) != 0)
                return Os4Vm.Fail("qemu-img could not create the overlay");
            var psi = new ProcessStartInfo("qemu-system-ppc")
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            foreach (var a in QemuArgs(vm, overlay, iso, serial, qmp, Environment.GetEnvironmentVariable("ESHARP_QEMU_DATA"))) psi.ArgumentList.Add(a);
            qemu = Process.Start(psi)!;
            cleanup = new Os4Vm.Cleanup(qemu, () => { using var q = Qmp.Connect(qmp); q.Execute("quit"); }, work);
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

            var deadline = DateTime.UtcNow + timeout;
            var shotTaken = screenshot == null && inputSteps == null;
            var state = new Os4Vm.SerialState(false, false, "", false);
            var printed = 0;
            while (DateTime.UtcNow < deadline && !qemu.HasExited)
            {
                Thread.Sleep(250);
                state = Parse(Os4Vm.ReadShared(serial), nonce);
                if (echo && state.Output.Length > printed) { Console.Out.Write(state.Output[printed..]); printed = state.Output.Length; }
                if (state.Shot && !shotTaken)
                {
                    shotTaken = true;
                    Thread.Sleep(1000);   // let the program draw its frame
                    AfterShot(qmp, runDir, inputSteps, screenshot);
                    if (desktop) break;   // no end marker comes: the run is the input script and the screenshot
                }
                if (state.Ended) break;
            }
            if (desktop && shotTaken)
            {
                Console.Error.WriteLine("esharp: --desktop: the input script and the screenshot are done; the program's own output is not read in this mode");
                return (0, state.Output);
            }
            if (!shotTaken) Console.Error.WriteLine("esharp: the program never printed SHOT, so no screenshot was taken and no input was sent");
            if (serialOut != null)
            {
                File.WriteAllText(serialOut, state.Other);
                Console.Error.WriteLine($"--- serial output ({serialOut}; the whole log is {serial}) ---");
                Console.Error.Write(state.Other);
            }
            if (qemu.HasExited && !state.Ended)
                return Os4Vm.Fail($"qemu-system-ppc stopped (exit code {qemu.ExitCode}) before the program finished: {qemuErr.ToString().Trim()}", state.Output);
            if (!state.Ended)
            {
                // What the screen shows at the timeout (a requester, a boot that stopped, the desktop) is often the answer.
                var last = Path.Combine(runDir, "timeout.png");
                if (!qemu.HasExited && SaveScreen(qmp, Path.Combine(runDir, "timeout.ppm"), last)) Console.Error.WriteLine($"esharp: the screen at the timeout is {last}");
                var tail = StripStamps(Os4Vm.ReadShared(serial)).Split('\n').TakeLast(30);
                Console.Error.WriteLine($"--- last serial lines ({serial}) ---");
                foreach (var l in tail) Console.Error.WriteLine(l);
                return Os4Vm.Fail(state.Begun
                    ? $"program did not finish within {timeout.TotalSeconds:0}s (a crash leaves a requester waiting; see {serial})"
                    : $"the program never started within {timeout.TotalSeconds:0}s: is the test hook installed (esharp morphosvm install-hook)? See {serial}",
                    state.Output);
            }
            if (info != null) info.ReturnCode = state.ReturnCode;
            else if (state.ReturnCode is { } nonZero and not 0) Console.Error.WriteLine($"esharp: the program returned {nonZero}");
            return (0, state.Output);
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

    /// <summary>Copies a folder with its subfolders (for <c>--files</c>).</summary>
    internal static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(from)) CopyTree(d, Path.Combine(to, Path.GetFileName(d)));
    }

    /// <summary>After SHOT: the input script (positions need the display size, from a first screendump), then the screenshot.</summary>
    private static void AfterShot(string qmpPath, string runDir, List<MorphOsInput.Step>? inputSteps, string? screenshot)
    {
        try
        {
            using var qmp = Qmp.Connect(qmpPath);
            if (inputSteps != null)
            {
                var frame = Screendump(qmp, Path.Combine(runDir, "size.ppm"));
                if (frame == null) Console.Error.WriteLine("esharp: could not read the display size through QMP, so no input was sent");
                else
                {
                    foreach (var step in MorphOsInput.Events(inputSteps, frame.Value.Width, frame.Value.Height))
                    {
                        if (step.Json != null) qmp.Execute("input-send-event", step.Json);
                        Thread.Sleep(step.DelayMs);
                    }
                }
            }
            if (screenshot != null)
            {
                var shot = Screendump(qmp, Path.Combine(runDir, "shot.ppm"));
                if (shot == null) Console.Error.WriteLine("esharp: could not take the screenshot through QMP");
                else
                {
                    File.WriteAllBytes(screenshot, Png.Write(shot.Value.Image));
                    Console.Error.WriteLine($"Saved screenshot {screenshot}");
                }
            }
        }
        catch (Exception e) when (e is SocketException or IOException or JsonException)
        {
            Console.Error.WriteLine($"esharp: QMP failed after SHOT: {e.Message}");
        }
    }

    internal static bool SaveScreen(string qmpPath, string ppm, string png)
    {
        try
        {
            using var qmp = Qmp.Connect(qmpPath);
            if (Screendump(qmp, ppm) is not { } shot) return false;
            File.WriteAllBytes(png, Png.Write(shot.Image));
            return true;
        }
        catch (Exception e) when (e is SocketException or IOException) { return false; }
    }

    internal static (int Width, int Height, RgbaImage Image)? Screendump(Qmp qmp, string ppm)
    {
        if (File.Exists(ppm)) File.Delete(ppm);
        qmp.Execute("screendump", $"{{\"filename\":{JsonSerializer.Serialize(ppm)}}}");
        for (var i = 0; i < 40; i++)
        {
            if (File.Exists(ppm))
            {
                try
                {
                    var image = SdlRun.ReadPpm(File.ReadAllBytes(ppm));
                    return (image.Width, image.Height, image);
                }
                catch (InvalidDataException) { }   // still being written
            }
            Thread.Sleep(250);
        }
        return null;
    }

    /// <summary>A QMP connection (QEMU Machine Protocol, JSON lines over a unix socket): capabilities negotiated, events skipped.</summary>
    internal sealed class Qmp : IDisposable
    {
        private readonly Socket socket;
        private readonly StreamReader reader;
        private readonly StreamWriter writer;

        private Qmp(Socket s)
        {
            socket = s;
            var stream = new NetworkStream(s, ownsSocket: false);
            reader = new StreamReader(stream, Encoding.UTF8);
            writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        }

        public static Qmp Connect(string path)
        {
            var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            s.Connect(new UnixDomainSocketEndPoint(path));
            s.ReceiveTimeout = 10000;
            var q = new Qmp(s);
            q.Reply();   // the greeting
            q.Execute("qmp_capabilities");
            return q;
        }

        /// <summary>Sends a command (arguments as a JSON object text, or null) and returns its reply line.</summary>
        public string Execute(string command, string? arguments = null)
        {
            writer.WriteLine(arguments == null
                ? $"{{\"execute\":\"{command}\"}}"
                : $"{{\"execute\":\"{command}\",\"arguments\":{arguments}}}");
            return Reply();
        }

        private string Reply()
        {
            while (true)
            {
                var line = reader.ReadLine() ?? throw new IOException("QMP closed the connection");
                if (!line.Contains("\"event\"")) return line;
            }
        }

        public void Dispose()
        {
            reader.Dispose();
            writer.Dispose();
            socket.Dispose();
        }
    }
}

/// <summary>
/// Scripted input for morphos runs through QMP's <c>input-send-event</c>, with the script language of the other targets:
/// <c>click X,Y</c>, <c>dbl X,Y</c> (a double-click), <c>rel DX,DY</c>, <c>press</c>, <c>down</c>, <c>up</c>, <c>key N</c> (N an
/// Amiga raw key code, as for os4), <c>sleep S</c> (a pause of S seconds), steps separated by ';'. The pointer is a USB tablet, so positions are absolute: <c>click X,Y</c> goes straight to pixel X,Y and
/// <c>rel</c> moves from the last position (in steps, so that a held button drags). MorphOS maps the tablet's range onto the front
/// screen, whatever the display mode (a 320x200 screen in the corner of a 640x480 mode gets the whole range), and stretches it by
/// about 1.1115 around the screen's centre (measured on the 1920x1080 Ambient screen and on a 320x200 program screen); every
/// position is pulled towards the centre by that factor before it is scaled to QEMU's 0..32767 range. X,Y are pixels of the
/// display unless <c>screen W,H</c> names the size of the front screen first.
/// </summary>
public static class MorphOsInput
{
    public const double StretchX = 1.1115, StretchY = 1.1117;

    /// <summary>Pixels per move event when a <c>rel</c> step is split up.</summary>
    public const int Chunk = 24;

    public enum Kind { Move, Rel, Press, Down, Up, Key, Screen, Double, Sleep }

    public readonly record struct Step(Kind Kind, int X = 0, int Y = 0, string[]? Keys = null);

    /// <summary>One <c>input-send-event</c> (its arguments as JSON, or null for a pause only) and the pause after it.</summary>
    public readonly record struct Event(string? Json, int DelayMs);

    /// <summary>Parses a script. Throws FormatException for a step it does not know.</summary>
    public static List<Step> Parse(string script)
    {
        var steps = new List<Step>();
        foreach (var raw in script.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = raw.Split(' ', 2, StringSplitOptions.TrimEntries);
            try
            {
                if (parts[0] == "click" && parts.Length == 2) { var (x, y) = Pair(parts[1]); steps.Add(new Step(Kind.Move, x, y)); steps.Add(new Step(Kind.Press)); }
                else if (parts[0] == "dbl" && parts.Length == 2) { var (x, y) = Pair(parts[1]); steps.Add(new Step(Kind.Move, x, y)); steps.Add(new Step(Kind.Double)); }
                else if (parts[0] == "sleep" && parts.Length == 2)
                {
                    var seconds = int.Parse(parts[1], CultureInfo.InvariantCulture);
                    if (seconds < 0 || seconds > 600) throw new FormatException("sleep takes 0 to 600 seconds");
                    steps.Add(new Step(Kind.Sleep, seconds));
                }
                else if (parts[0] == "rel" && parts.Length == 2) { var (x, y) = Pair(parts[1]); steps.Add(new Step(Kind.Rel, x, y)); }
                else if (parts[0] == "screen" && parts.Length == 2)
                {
                    var (w, h) = Pair(parts[1]);
                    if (w < 2 || h < 2) throw new FormatException("the screen size must be at least 2,2");
                    steps.Add(new Step(Kind.Screen, w, h));
                }
                else if (parts[0] == "press" && parts.Length == 1) steps.Add(new Step(Kind.Press));
                else if (parts[0] == "down" && parts.Length == 1) steps.Add(new Step(Kind.Down));
                else if (parts[0] == "up" && parts.Length == 1) steps.Add(new Step(Kind.Up));
                else if (parts[0] == "key" && parts.Length == 2)
                    steps.Add(new Step(Kind.Key, Keys: parts[1].Split('+').Select(c =>
                        Os4Input.KeyName(int.Parse(c, CultureInfo.InvariantCulture)) ?? throw new FormatException($"no QEMU key for Amiga raw code {c}")).ToArray()));
                else throw new FormatException("unknown step");
            }
            catch (Exception e) when (e is FormatException or IndexOutOfRangeException or OverflowException)
            {
                throw new FormatException($"bad input step '{raw}' (use 'screen W,H', 'click X,Y', 'dbl X,Y', 'rel DX,DY', 'press', 'down', 'up', 'key N' or 'sleep S'; N is an Amiga raw key code for morphos): {e.Message}");
            }
        }
        return steps;
    }

    /// <summary>The tablet value (0..32767) QEMU must send so that MorphOS puts the pointer on pixel <paramref name="pixel"/>.</summary>
    public static int Absolute(int pixel, int size, double stretch)
    {
        var centre = size / 2.0;
        var corrected = centre + (pixel - centre) / stretch;
        return Math.Clamp((int)Math.Round(corrected * 32767.0 / Math.Max(1, size - 1)), 0, 32767);
    }

    /// <summary>The events for a parsed script on a display of the given size. The pointer starts at the centre.</summary>
    public static List<Event> Events(IEnumerable<Step> steps, int width, int height)
    {
        var events = new List<Event>();
        int px = width / 2, py = height / 2;
        string Move(int x, int y) =>
            "{\"events\":[{\"type\":\"abs\",\"data\":{\"axis\":\"x\",\"value\":" + Absolute(x, width, StretchX).ToString(CultureInfo.InvariantCulture) +
            "}},{\"type\":\"abs\",\"data\":{\"axis\":\"y\",\"value\":" + Absolute(y, height, StretchY).ToString(CultureInfo.InvariantCulture) + "}}]}";
        string Button(bool down) => "{\"events\":[{\"type\":\"btn\",\"data\":{\"down\":" + (down ? "true" : "false") + ",\"button\":\"left\"}}]}";
        string Key(string key, bool down) =>
            "{\"events\":[{\"type\":\"key\",\"data\":{\"down\":" + (down ? "true" : "false") + ",\"key\":{\"type\":\"qcode\",\"data\":\"" + key + "\"}}}]}";
        foreach (var s in steps)
        {
            switch (s.Kind)
            {
                case Kind.Move:
                    px = Math.Clamp(s.X, 0, width - 1); py = Math.Clamp(s.Y, 0, height - 1);
                    events.Add(new Event(Move(px, py), 300));
                    break;
                case Kind.Rel:
                    int tx = Math.Clamp(px + s.X, 0, width - 1), ty = Math.Clamp(py + s.Y, 0, height - 1);
                    var n = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(tx - px), Math.Abs(ty - py)) / (double)Chunk));
                    for (var i = 1; i <= n; i++)
                        events.Add(new Event(Move(px + (tx - px) * i / n, py + (ty - py) * i / n), i == n ? 300 : 20));
                    px = tx; py = ty;
                    break;
                case Kind.Press:
                    events.Add(new Event(Button(true), 120));
                    events.Add(new Event(Button(false), 500));
                    break;
                case Kind.Screen:
                    // the positions that follow are pixels of a W x H screen: MorphOS maps the tablet onto the front screen
                    width = s.X; height = s.Y; px = width / 2; py = height / 2;
                    break;
                case Kind.Double:
                    // two clicks well inside the double-click time (Ambient's icons, a drawer, a program)
                    events.Add(new Event(Button(true), 60));
                    events.Add(new Event(Button(false), 120));
                    events.Add(new Event(Button(true), 60));
                    events.Add(new Event(Button(false), 500));
                    break;
                case Kind.Sleep: events.Add(new Event(null, s.X * 1000)); break;
                case Kind.Down: events.Add(new Event(Button(true), 300)); break;
                case Kind.Up: events.Add(new Event(Button(false), 500)); break;
                case Kind.Key:
                    foreach (var k in s.Keys!) events.Add(new Event(Key(k, true), 30));
                    events.Add(new Event(null, 80));
                    foreach (var k in s.Keys!.Reverse()) events.Add(new Event(Key(k, false), 30));
                    events.Add(new Event(null, 470));
                    break;
            }
        }
        return events;
    }

    private static (int, int) Pair(string s)
    {
        var xy = s.Split(',');
        if (xy.Length != 2) throw new FormatException("expected X,Y");
        return (int.Parse(xy[0], CultureInfo.InvariantCulture), int.Parse(xy[1], CultureInfo.InvariantCulture));
    }
}
