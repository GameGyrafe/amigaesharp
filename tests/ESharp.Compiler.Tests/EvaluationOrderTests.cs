using ESharp.Target.Host;
using ESharp.Compiler;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static ESharp.Compiler.Tests.TestHelpers;

namespace ESharp.Compiler.Tests;

/// <summary>
/// Issue #181: C leaves the order of function arguments and of most operands unspecified; C# evaluates them left to right. Each
/// program logs the order its operands run in (T(k) appends the digit k) and checks it, on dotnet and as C built with the host
/// compiler (-Wall -Werror, and under the sanitizers when they work), so a wrong order prints FAIL lines and the outputs differ.
/// </summary>
public class EvaluationOrderTests
{
    private const string Check = @"static void Check(bool ok, string name) { Dos.PutStr(ok ? ""ok "" : ""FAIL ""); Dos.PutStr(name); Dos.PutStr(""\n""); }";

    private const string Common = @"
static int log;
static int T(int k) { log = log * 10 + k; return k; }
static string S(int k) { log = log * 10 + k; return k == 1 ? ""a"" : k == 2 ? ""b"" : ""c""; }
static int M2(int a, int b) { return a * 10 + b; }
static int M3(int a, int b, int c) { return a * 100 + b * 10 + c; }
";

    /// <summary>The program on dotnet and as C: the same ok lines on both. Returns the C.</summary>
    private static string RunBoth(string members, string body, params string[] names)
    {
        var expected = string.Concat(names.Select(n => "ok " + n + "\n"));
        var src = "using System.Linq;\n" + Program(Common + members + Check, body);
        var compilation = CSharpCompilation.Create("order", new[] { CSharpSyntaxTree.ParseText(src) }, PlatformSubclassTests.HostReferences().Append(MetadataReference.CreateFromFile(typeof(Enumerable).Assembly.Location)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using (var ms = new MemoryStream())
        {
            var emit = compilation.Emit(ms);
            Assert.True(emit.Success, string.Join("\n", emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
            var asm = System.Reflection.Assembly.Load(ms.ToArray());
            using var console = HostConsole.Capture();
            asm.GetType("P")!.GetMethod("Main")!.Invoke(null, null);
            Assert.Equal(expected, console.Output);
        }
        var c = CompileOk(src);
        if (!HasGcc) return c;
        var (code, output) = HasSanitizers ? RunSanitized(c) : RunWithHostGcc(c);
        Assert.Equal(expected, output);
        Assert.Equal(0, code);
        return c;
    }

    [Fact]
    public void Arguments_of_static_and_instance_calls_run_left_to_right()
    {
        const string members = @"
static int n;
static int Next() { return ++n; }
static int fld;
static int SetFld(int v) { fld = v; return v; }
static void Out2(int a, out int x, int b) { x = a * 10 + b; }
static void Ref2(ref int x, int b) { x = x * 10 + b; }
public class Acc
{
    public int V;
    public int Add(int a, int b) { V = V * 100 + a * 10 + b; return V; }
}
static Acc Obj(int k) { log = log * 10 + k; return acc; }
static Acc acc = new Acc();
public struct Pt { public int X; public void Shift(int d) { X = X * 10 + d; } }
static Pt[] pts = new Pt[3];
";
        const string body = @"
log = 0; n = 0; var r = M2(Next(), Next()); Check(r == 12, ""M2(Next(), Next())"");
log = 0; r = M3(T(1), T(2), T(3)); Check(r == 123 && log == 123, ""three arguments that run code"");
log = 0; r = M3(1, T(2), T(3)); Check(r == 123 && log == 23, ""a constant, then two calls"");
fld = 1; r = M2(fld, SetFld(2)); Check(r == 12, ""a field read before a call that changes it"");
fld = 1; r = M2(SetFld(2), fld); Check(r == 22, ""a field read after a call that changes it"");
int loc = 1; r = M2(loc, loc = 2); Check(r == 12, ""a local read before an assignment to it"");
log = 0; r = Obj(1).Add(T(2), T(3)); Check(r == 23 && log == 123, ""a receiver that runs code, then the arguments"");
log = 0; int x; Out2(T(1), out x, T(2)); Check(x == 12 && log == 12, ""an out argument between two calls"");
int[] arr = { 1, 2, 3 };
log = 0; Ref2(ref arr[T(1)], T(3)); Check(arr[1] == 23 && log == 13, ""a ref to an element whose index runs code, then a call"");
log = 0; r = M2(b: T(1), a: T(2)); Check(r == 21 && log == 12, ""named arguments out of position"");
log = 0; pts[T(1)].Shift(T(4)); Check(pts[1].X == 4 && log == 14, ""a struct element receiver with a code index, then the argument"");
";
        RunBoth(members, body, "M2(Next(), Next())", "three arguments that run code", "a constant, then two calls", "a field read before a call that changes it",
            "a field read after a call that changes it", "a local read before an assignment to it", "a receiver that runs code, then the arguments",
            "an out argument between two calls", "a ref to an element whose index runs code, then a call", "named arguments out of position", "a struct element receiver with a code index, then the argument");
    }

    [Fact]
    public void Constructor_arguments_and_initializers_run_left_to_right()
    {
        const string members = @"
public class Box
{
    public int A, B, C;
    public Box(int a, int b) { A = a; B = b; }
}
public class Derived : Box
{
    public Derived(int a, int b) : base(T(a), T(b)) { }
}
public struct V
{
    public int X, Y;
    public V(int x, int y) { X = x; Y = y; }
    public V(int x) : this(T(x), T(x + 1)) { }
}
public struct W { public int X, Y, Z; }
";
        const string body = @"
log = 0; var b = new Box(T(1), T(2)); Check(b.A == 1 && b.B == 2 && log == 12, ""class constructor arguments"");
log = 0; var b2 = new Box(T(1), T(2)) { C = T(3) }; Check(b2.C == 3 && log == 123, ""class constructor, then the initializer"");
log = 0; var v = new V(T(1), T(2)); Check(v.X == 1 && v.Y == 2 && log == 12, ""struct constructor arguments"");
log = 0; var w = new W { X = T(1), Y = T(2), Z = T(3) }; Check(w.X == 1 && w.Z == 3 && log == 123, ""struct initializer values"");
log = 0; var d = new Derived(1, 2); Check(d.A == 1 && log == 12, ""base(...) arguments"");
log = 0; var v2 = new V(4); Check(v2.Y == 5 && log == 45, ""this(...) arguments"");
log = 0; var t = (T(1), T(2), T(3)); Check(t.Item1 == 1 && t.Item3 == 3 && log == 123, ""tuple elements"");
log = 0; int[] arr = { T(1), T(2), T(3) }; Check(arr[2] == 3 && log == 123, ""array initializer elements"");
Heap.Free(ref b); Heap.Free(ref b2); Heap.Free(ref d);
";
        RunBoth(members, body, "class constructor arguments", "class constructor, then the initializer", "struct constructor arguments", "struct initializer values",
            "base(...) arguments", "this(...) arguments", "tuple elements", "array initializer elements");
    }

    [Fact]
    public void Operands_of_binary_operators_and_assignments_run_left_to_right()
    {
        const string members = @"
static int fld;
static int Bump() { fld = 100; return 5; }
static int[] arr = new int[4];
public class Cell { public int V; }
static Cell cell = new Cell();
static Cell GetCell(int k) { log = log * 10 + k; return cell; }
public struct Money { public int C; public static Money operator +(Money a, Money b) { Money m; m.C = a.C * 10 + b.C; return m; } }
static Money Mo(int k) { log = log * 10 + k; Money m; m.C = k; return m; }
static Money total;
static Money BumpTotal() { total.C = 50; Money m; m.C = 7; return m; }
";
        const string body = @"
log = 0; var r = T(1) - T(2); Check(r == -1 && log == 12, ""T(1) - T(2)"");
log = 0; r = T(3) * 10 + T(4); Check(r == 34 && log == 34, ""T(3) * 10 + T(4)"");
log = 0; var lt = T(1) < T(2); Check(lt && log == 12, ""T(1) < T(2)"");
log = 0; var eq = S(1) == S(2); Check(!eq && log == 12, ""string == with both sides running code"");
log = 0; var cat = S(1) + S(2) + S(3); Check(cat == ""abc"" && log == 123, ""string concatenation"");
log = 0; var bits = (T(1) | T(2)) ^ T(4); Check(bits == 7 && log == 124, ""bitwise operators"");
log = 0; var m = Mo(1) + Mo(2); Check(m.C == 12 && log == 12, ""a user-defined operator"");
fld = 1; fld += Bump(); Check(fld == 6, ""a field += a call that changes it: the old value is added"");
fld = 1; fld = fld + Bump(); Check(fld == 6, ""fld = fld + call"");
total.C = 1; total += BumpTotal(); Check(total.C == 17, ""a user operator += a call that changes the target"");
log = 0; arr[T(1)] += T(2); Check(arr[1] == 2 && log == 12, ""a[I()] += J()"");
log = 0; arr[T(2)] = T(3); Check(arr[2] == 3 && log == 23, ""a[I()] = J()"");
log = 0; GetCell(1).V = T(2); Check(cell.V == 2 && log == 12, ""Get().f = J()"");
log = 0; GetCell(1).V += T(3); Check(cell.V == 5 && log == 13, ""Get().f += J()"");
log = 0; int q; (arr[T(3)], q) = (T(4), T(5)); Check(arr[3] == 4 && q == 5 && log == 345, ""a deconstruction target's index before the right side"");
";
        RunBoth(members, body, "T(1) - T(2)", "T(3) * 10 + T(4)", "T(1) < T(2)", "string == with both sides running code", "string concatenation",
            "bitwise operators", "a user-defined operator", "a field += a call that changes it: the old value is added", "fld = fld + call",
            "a user operator += a call that changes the target", "a[I()] += J()", "a[I()] = J()", "Get().f = J()", "Get().f += J()",
            "a deconstruction target's index before the right side");
    }

    [Fact]
    public void Delegates_properties_holes_and_LINQ_arguments_run_left_to_right()
    {
        const string members = @"
static System.Func<int, int, int> Pair = (a, b) => a * 10 + b;
static System.Func<int, int, int> Pick(int k) { log = log * 10 + k; return Pair; }
static System.Action<int, int> Sink;
static int sunk;
static System.Action Fld;
static void M3a(System.Action a, int b, int c) { a(); sunk = b * 10 + c; }
static void Grown() { }
static void Grow() { Fld += Grown; }
public class Holder
{
    int v;
    public int P { get { log = log * 10 + 8; return v; } set { log = log * 10 + 9; v = value; } }
}
static Holder holder = new Holder();
static Holder GetH(int k) { log = log * 10 + k; return holder; }
static int[] data = { 1, 2, 3, 4, 5 };
static int start;
static int Start(int k) { log = log * 10 + k; start++; return k; }
";
        const string body = @"
log = 0; var r = Pair(T(1), T(2)); Check(r == 12 && log == 12, ""delegate arguments"");
log = 0; r = Pick(1)(T(2), T(3)); Check(r == 23 && log == 123, ""a delegate that runs code, then its arguments"");
Sink = (a, b) => sunk = a * 10 + b;
log = 0; Sink?.Invoke(T(1), T(2)); Check(sunk == 12 && log == 12, ""?.Invoke arguments"");
Fld = () => { };
log = 0; M3a(Fld, T(2), T(3)); Check(sunk == 23 && log == 23, ""a held delegate argument, then two calls"");
log = 0; GetH(1).P = T(2); Check(log == 129, ""a setter on a receiver that runs code"");
log = 0; GetH(1).P += T(3); Check(log == 1839, ""a getter, then the value, then the setter"");
log = 0; var s = $""{T(1)}{T(2)}{S(3)}""; Check(s == ""12c"" && log == 123, ""interpolated holes"");
log = 0; var c = data.Take(T(3)).Contains(T(2)); Check(c && log == 32, ""Take count before the Contains value"");
log = 0; var sum = Enumerable.Range(T(1), T(3)).Sum(); Check(sum == 6 && log == 13, ""Range start once, then the count"");
start = 0; log = 0; var sum2 = Enumerable.Range(Start(2), 3).Sum(); Check(sum2 == 9 && start == 1, ""a Range start that runs code runs once"");
log = 0; var agg = data.Skip(T(1)).Take(T(2)).Aggregate(T(3), (a, b) => a + b); Check(agg == 8 && log == 123, ""Skip, Take, then the seed"");
log = 0; var ord = data.OrderBy(x => -x).Take(T(2)).Sum(); Check(ord == 9 && log == 2, ""a sorted chain with a Take count"");
";
        RunBoth(members, body, "delegate arguments", "a delegate that runs code, then its arguments", "?.Invoke arguments", "a held delegate argument, then two calls",
            "a setter on a receiver that runs code", "a getter, then the value, then the setter", "interpolated holes", "Take count before the Contains value",
            "Range start once, then the count", "a Range start that runs code runs once", "Skip, Take, then the seed", "a sorted chain with a Take count");
    }

    [Fact]
    public void Formatted_strings_are_not_kept_in_a_buffer_that_later_operands_reuse()
    {
        // Interpolated and concatenated text lives in one of eight static buffers. Code that formats nine strings between the
        // formatting and the call reuses that buffer, so the string must be formatted after such code (its holes read first, in order).
        const string members = @"
static int v = 3;
static string w = ""x"";
static int Fmt9() { int n = 0; for (int i = 0; i < 9; i++) { var t = $""zz{i}zz""; n += t.Length; } v = 7; w = ""y""; return n > 0 ? 1 : 0; }
static int Len2(string s, int k) { return s.Length * 10 + k; }
static bool Is(string s, int k, string want) { return s == want && k == 1; }
static bool Isr(int k, string s, string want) { return s == want && k == 1; }
static int fv;
static int Bump(int k) { log = log * 10 + k; fv++; return k; }
static bool Is3(string s, int f, string want, int wantF) { return s == want && f == wantF; }
";
        const string body = @"
v = 3; var r = Len2($""abc{v}"", Fmt9()); Check(r == 41, ""an interpolation of a written field, then code that formats nine strings"");
v = 3; Check(Is($""abc{v}"", Fmt9(), ""abc3""), ""its text is the one before the code ran"");
int a = 5; Check(Is($""abc{a}"", Fmt9(), ""abc5""), ""an interpolation of a local, then the code"");
w = ""x""; Check(Is(""ab"" + w, Fmt9(), ""abx""), ""a concatenation of a written field, then the code"");
log = 0; Check(Is($""{T(1)}{S(2)}"", Fmt9(), ""1b"") && log == 12, ""holes that run code, then the code"");
v = 3; Check(Isr(Fmt9(), $""abc{v}"", ""abc7""), ""the code, then an interpolation of what it wrote"");
a = 4; Check(Isr(Fmt9(), $""abc{a}"", ""abc4""), ""the code, then an interpolation of a local"");
log = 0; Check(Is($""p{T(1)}"" + $""q{S(2)}"", Fmt9(), ""p1qb"") && log == 12, ""a concatenation of interpolations, then the code"");
fv = 0; log = 0; Check(Is3($""{T(1)}{Bump(2)}"", fv, ""12"", 1) && log == 12, ""holes in order, then a field the last hole wrote"");
log = 0; Check(Is($""{T(1)}{S(2)}"", 1, ""1b"") && log == 12, ""holes that run code, alone"");
";
        RunBoth(members, body, "an interpolation of a written field, then code that formats nine strings", "its text is the one before the code ran",
            "an interpolation of a local, then the code", "a concatenation of a written field, then the code", "holes that run code, then the code",
            "the code, then an interpolation of what it wrote", "the code, then an interpolation of a local", "a concatenation of interpolations, then the code",
            "holes in order, then a field the last hole wrote", "holes that run code, alone");
    }

    [Fact]
    public void Operands_that_run_no_code_keep_the_direct_form()
    {
        const string members = @"
static int fixedField = 7;
static int Twice(int a, int b) { return a + b; }
";
        // Locals the calls do not name, constants and a field nothing writes stay in place; only one operand runs code.
        var c = RunBoth(members, @"int a = 3; var r = Twice(a, T(1)); Check(r == 4, ""local and call""); r = Twice(T(2), fixedField); Check(r == 9, ""call and unwritten field"");",
            "local and call", "call and unwritten field");
        Assert.DoesNotContain("_q", c.Substring(c.IndexOf("P_Main", StringComparison.Ordinal)));
    }

    [Fact]
    public void Shapes_that_cannot_be_ordered_are_ES0099()
    {
        const string members = @"
public delegate int Two(int a, int b);
static Two Tw;
static int Add(int a, int b) { return a + b; }
static void Grow() { Heap.Free(ref Tw); Tw = Add; }
";
        // A delegate that += can change is loaded and held first (HeldCall), which does not take named arguments: C# order not kept.
        var r = Compile(Program(Common + members, "Grow(); var x = Tw(b: T(1), a: T(2));"));
        Assert.Contains("ES0099", ErrorIds(r));
        Assert.Contains(r.Diagnostics, d => d.GetMessage().Contains("ref, out or named arguments next to arguments that run code"));
    }
}
