using ESharp.Compiler;
using Microsoft.CodeAnalysis;
using static ESharp.Compiler.Tests.TestHelpers;

namespace ESharp.Compiler.Tests;

/// <summary>Issue #88: a call that leaves out optional arguments gets their default values, as C# passes them (C has no default arguments).</summary>
public class OptionalArgumentTests
{
    private static string Messages(CompileResult r, string id) =>
        string.Join("\n", r.Diagnostics.Where(d => d.Id == id).Select(d => d.GetMessage()));

    private static void AssertRuns(string source, string expected)
    {
        var c = CompileOk(source);
        if (!HasGcc) return;
        var (code, output) = RunWithHostGcc(c);
        Assert.Equal(0, code);
        Assert.Equal(expected, output);
    }

    #region Calls

    [Fact]
    public void A_method_call_without_its_optional_arguments_passes_the_defaults()
    {
        const string members = @"
static int F(int n = 5) { return n; }
static int Sum(int a, int b = 20, int c = 300) { return a + b + c; }";
        const string body = @"Dos.PutStr($""{F()} {F(7)} {Sum(1)} {Sum(1, 2)} {Sum(1, 2, 3)}\n"");";
        AssertRuns(Program(members, body), "5 7 321 303 6\n");
    }

    [Fact]
    public void Named_arguments_that_skip_optional_parameters_get_the_defaults_in_their_places()
    {
        const string members = @"static int G(int a = 1, int b = 2, int c = 3) { return a * 100 + b * 10 + c; }";
        const string body = @"Dos.PutStr($""{G(c: 9)} {G(b: 8)} {G(c: 7, a: 6)} {G(4, c: 5)}\n"");";
        AssertRuns(Program(members, body), "129 183 627 425\n");
    }

    [Fact]
    public void Defaults_of_every_constant_kind_are_written_as_their_C_values()
    {
        const string members = @"
enum Color { Red, Green = 4, Blue }
class Box { public int V; }
struct Pair { public int X; public int Y; }
static string S(string s = ""hi"") { return s; }
static int B(bool b = true) { return b ? 1 : 0; }
static int Ch(char ch = 'A') { return ch; }
static long L(long l = 5000000000L) { return l / 1000000000L; }
static int E(Color c = Color.Blue) { return (int)c; }
static int N(Box box = null) { return box == null ? 1 : 0; }
static int Z(Pair p = default) { return p.X + p.Y; }
static int I(in int x = 42) { return x; }";
        const string body = @"Dos.PutStr($""{S()} {B()} {Ch()} {L()} {E()} {N()} {Z()} {I()}\n"");";
        AssertRuns(Program(members, body), "hi 1 65 5 5 1 0 42\n");
    }

    [Fact]
    public void Floating_point_defaults_are_written_as_their_C_values_where_floats_are_allowed()
    {
        const string members = @"
static int D(double d = 2.5) { return (int)(d * 2); }
static int Fl(float f = 1.5f) { return (int)(f * 2); }
static int W(float f = 2, double d = 3) { return (int)(f / 4 * 10 + d / 2 * 100); }";
        // Whole-number defaults and literals are written with a fraction ("2.0f"): "2f" is not a C number, and "3" would be an int.
        var c = CompileOk(Program(members, @"float lit = 2f; Dos.PutStr($""{D()} {Fl()} {W()} {(int)(lit / 4 * 10)}\n"");"), new CompileOptions { AllowFloat = true });
        if (!HasGcc) return;
        var (code, output) = RunWithHostGcc(c);
        Assert.Equal(0, code);
        Assert.Equal("5 3 155 5\n", output);
    }

    [Fact]
    public void Instance_and_interface_calls_pass_the_defaults_after_the_receiver()
    {
        const string members = @"
interface IScale { int Scale(int x, int by = 3); }
class Scaler : IScale
{
    public int Base = 1;
    public int Add(int x = 10) { return Base + x; }
    public int Scale(int x, int by = 3) { return x * by; }
}";
        const string body = @"
var s = new Scaler();
IScale i = s;
Dos.PutStr($""{s.Add()} {s.Scale(2)} {i.Scale(5)} {i.Scale(5, 2)}\n"");
Heap.Free(ref s);";
        AssertRuns(Program(members, body), "11 6 15 10\n");
    }

    [Fact]
    public void A_delegate_call_without_its_optional_argument_passes_the_default()
    {
        const string members = @"
delegate int Op(int x = 7);
static int Twice(int x) { return x * 2; }";
        const string body = @"Op op = Twice; Dos.PutStr($""{op()} {op(4)}\n"");";
        AssertRuns(Program(members, body), "14 8\n");
    }

    [Fact]
    public void Raising_an_event_with_named_arguments_puts_each_where_its_parameter_is_and_runs_them_in_source_order()
    {
        const string members = @"
public delegate void H(int a = 1, int b = 2, int c = 3);
public class Src
{
    public event H Ev;
    public void Raise() { Ev(c: 8); }
    public void RaiseOpt() { Ev?.Invoke(c: 9); }
    public void Skip() { Ev(b: 5); }
    public void Swap() { Ev(b: 2, a: 1); }
    public void Order() { Ev(c: P.Next(7), a: P.Next(4)); }
    public void All() { Ev(); }
}
static int Log;
static int Seq;
public static int Next(int v) { Seq = Seq * 10 + v; return v; }";
        const string body = @"
Src s = new Src();
s.Ev += (a, b, c) => { Log = Log * 1000 + a * 100 + b * 10 + c; };
s.Raise(); Dos.PutStr($""{Log} ""); Log = 0;
s.RaiseOpt(); Dos.PutStr($""{Log} ""); Log = 0;
s.Skip(); Dos.PutStr($""{Log} ""); Log = 0;
s.Swap(); Dos.PutStr($""{Log} ""); Log = 0;
s.Order(); Dos.PutStr($""{Log} {Seq} ""); Log = 0;
s.All(); Dos.PutStr($""{Log}\n"");";
        AssertRuns(Program(members, body), "128 129 153 123 427 74 123\n");
    }

    [Fact]
    public void Named_arguments_with_verbatim_names_find_their_parameters()
    {
        // "@class: 1" names the parameter "class": the lookup goes by the identifier's value, not its text with the "@".
        const string members = @"
public delegate void HV(int a, int @class);
public class SrcV
{
    public event HV Ev;
    public void Raise() { Ev(@class: 9, a: 1); }
}
static int Log;
static int F3(int @class = 5, int b = 6) { return @class * 10 + b; }";
        const string body = @"
SrcV s = new SrcV();
s.Ev += (a, c) => { Log = a * 10 + c; };
s.Raise();
Dos.PutStr($""{F3(@class: 1)} {F3(b: 2, @class: 3)} {Log}\n"");";
        AssertRuns(Program(members, body), "16 32 19\n");
    }

    [Fact]
    public void Verbatim_and_escaped_names_reach_the_C_by_value()
    {
        // Object initializer fields, a unicode-escaped local, out and pattern designations and a foreach variable, each named by value in the C.
        const string members = @"
class Box { public int @class; public int b\u0065e; }
static bool Get(out int v) { v = 7; return true; }";
        const string body = @"
var box = new Box { @class = 4, bee = 1 };
int \u0061bc = 3; abc++;
Get(out var @do);
int o = 6;
int pat = o is var @class && @class > 5 ? @class : 0;
int[] xs = { 1, 2, 3 };
int sum = 0;
foreach (var @int in xs) sum += @int * 2;
Dos.PutStr($""{box.@class} {box.bee} {abc} {@do} {pat} {sum}\n"");
Heap.Free(ref box);";
        AssertRuns(Program(members, body), "4 1 4 7 6 12\n");
    }

    #endregion

    #region Constructors

    [Fact]
    public void New_without_the_optional_constructor_arguments_passes_the_defaults()
    {
        const string members = @"class Base { public int N; public int M; public Base(int n = 5, int m = 6) { N = n; M = m; } }";
        const string body = @"
var a = new Base(); var b = new Base(1); var c = new Base(m: 2);
Dos.PutStr($""{a.N}{a.M} {b.N}{b.M} {c.N}{c.M}\n"");
Heap.Free(ref a); Heap.Free(ref b); Heap.Free(ref c);";
        AssertRuns(Program(members, body), "56 16 52\n");
    }

    [Fact]
    public void An_explicit_base_call_without_arguments_passes_the_defaults()
    {
        const string members = @"
class Base { public int N; public Base(int n = 5) { N = n; } }
class D : Base { public D() : base() { N += 1; } }";
        const string body = @"var d = new D(); Dos.PutStr($""{d.N}\n""); Heap.Free(ref d);";
        AssertRuns(Program(members, body), "6\n");
    }

    [Fact]
    public void An_implicit_base_call_to_a_constructor_with_only_optional_parameters_runs_it_with_the_defaults()
    {
        // C# binds the implicit base() of D() and of E (no constructor of its own) to Base(int n = 5, string s = "b").
        const string members = @"
class Base { public int N; public string S; public Base(int n = 5, string s = ""b"") { N = n; S = s; } }
class D : Base { public D() { N += 1; } }
class E : Base { }";
        const string body = @"
var d = new D(); var e = new E();
Dos.PutStr($""{d.N}{d.S} {e.N}{e.S}\n"");
Heap.Free(ref d); Heap.Free(ref e);";
        AssertRuns(Program(members, body), "6b 5b\n");
    }

    #endregion

    #region Diagnostics

    [Fact]
    public void Leaving_out_an_optional_argument_without_a_default_value_is_ES0099()
    {
        // [Optional] without a default: C# passes default(T) (or Missing for object); E# asks for the argument instead of guessing.
        var r = Compile(Program("static int F([System.Runtime.InteropServices.Optional] int a) { return a; }", "F();"));
        Assert.Contains("without a default value", Messages(r, "ES0099"));
    }

    [Fact]
    public void Leaving_out_a_caller_information_argument_is_ES0099()
    {
        var r = Compile(Program("static int F([System.Runtime.CompilerServices.CallerLineNumber] int line = 0) { return line; }", "F();"));
        Assert.Contains("caller information", Messages(r, "ES0099"));
    }

    [Fact]
    public void An_implicit_base_call_that_cannot_be_made_is_ES0099_at_the_class_name_without_nested_quotes()
    {
        // Base's only constructor has an [Optional] parameter without a default: C# binds the implicit base() to it, E# cannot fill it in.
        // The message must point at E (a class without a constructor), not at column 1 of its declaration.
        var r = Compile(Program("class Base { public int N; public Base([System.Runtime.InteropServices.Optional] int n) { N = n; } }\nclass E : Base { }", "var e = new E(); Heap.Free(ref e);"));
        var d = Assert.Single(r.Diagnostics, x => x.Id == "ES0099");
        Assert.Contains("implicit base() call", d.GetMessage());
        Assert.DoesNotContain("'Base'", d.GetMessage());
        Assert.Equal("E", d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan));
    }

    #endregion
}
