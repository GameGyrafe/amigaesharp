using System.Globalization;
using System.Text;
using ESharp.Target.Host;
using ESharp.Compiler;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static ESharp.Compiler.Tests.TestHelpers;

namespace ESharp.Compiler.Tests;

/// <summary>
/// Issue #184: <c>&gt;&gt;&gt;</c> and <c>&gt;&gt;&gt;=</c>, <c>s += x</c> on a string, shift counts out of range (C# masks them, C does not define them) and
/// a string that a call returned and that an ordering temporary holds while later code formats strings. Each program prints its
/// results on dotnet and as C built with the host compiler (-Wall -Werror, and under the sanitizers when they work); the two outputs
/// must be the same text, and the checks name the expected values, so the wrong code gives a FAIL line or a different output.
/// </summary>
public class OperatorShapeTests
{
    private const string Check = @"static void Check(bool ok, string name) { Dos.PutStr(ok ? ""ok "" : ""FAIL ""); Dos.PutStr(name); Dos.PutStr(""\n""); }";

    /// <summary>The program on dotnet and as C; returns the output of the dotnet run after asserting the C prints the same. Returns the C too.</summary>
    private static (string Output, string C) RunBoth(string members, string body)
    {
        var src = Program(Check + members, body);
        var compilation = CSharpCompilation.Create("shape", new[] { CSharpSyntaxTree.ParseText(src, new CSharpParseOptions(LanguageVersion.Latest)) }, PlatformSubclassTests.HostReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        string expected;
        using (var ms = new MemoryStream())
        {
            var emit = compilation.Emit(ms);
            Assert.True(emit.Success, string.Join("\n", emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
            var asm = System.Reflection.Assembly.Load(ms.ToArray());
            using var console = HostConsole.Capture();
            asm.GetType("P")!.GetMethod("Main")!.Invoke(null, null);
            expected = console.Output;
        }
        Assert.DoesNotContain("FAIL", expected);
        var c = CompileOk(src);
        if (!HasGcc) return (expected, c);
        var (code, output) = HasSanitizers ? RunSanitized(c) : RunWithHostGcc(c);
        Assert.Equal(expected, output);
        Assert.Equal(0, code);
        return (expected, c);
    }

    private static readonly int[] Counts = { 0, 1, 7, 31, 32, 33, 63, 64, 65, 100, -1, -31, -32, -33, -64, int.MinValue, int.MaxValue };

    private const string ShiftMembers = @"
static int Id(int x) { return x; }
static void Line(string s) { Dos.PutStr(s); Dos.PutStr(""\n""); }
";

    [Fact]
    public void Unsigned_right_shift_works_as_in_csharp()
    {
        const string body = @"
int a = Id(-16); Check((a >>> 2) == 1073741820, "">>> on a negative int"");
Check((a >>> 0) == -16, "">>> by 0"");
Check((Id(-1) >>> 31) == 1, "">>> by 31"");
Check((Id(-1) >>> Id(32)) == -1, "">>> by 32 is by 0"");
int c = Id(-16); c >>>= 28; Check(c == 15, "">>>= on an int"");
long l = Id(-16); Check((l >>> 60) == 15L, "">>> on a long"");
Check((l >>> 64) == -16L, "">>> on a long by 64 is by 0"");
long lc = -16L; lc >>>= Id(60); Check(lc == 15L, "">>>= on a long"");
uint u = 0x80000000u; Check((u >>> 31) == 1u, "">>> on a uint"");
u >>>= 4; Check(u == 0x08000000u, "">>>= on a uint"");
ulong ul = 0x8000000000000000UL; Check((ul >>> 63) == 1UL, "">>> on a ulong"");
ul >>>= Id(60); Check(ul == 8UL, "">>>= on a ulong"");
short s = -1; Check((s >>> 28) == 15, "">>> on a short is on its promoted int"");
sbyte sb = -128; Check((sb >>> 24) == 255, "">>> on an sbyte"");
byte by = 200; Check((by >>> 3) == 25, "">>> on a byte"");
char ch = (char)0x8000; Check((ch >>> 3) == 0x1000, "">>> on a char"");
short sc = -1; sc >>>= 4; Check(sc == -1, "">>>= on a short converts back (-1 stays -1)"");
int[] arr = { -1, -2 }; int k = 0; arr[k++] >>>= 1; Check(arr[0] == int.MaxValue && k == 1, "">>>= on an element evaluates the index once"");
";
        var (output, c) = RunBoth(ShiftMembers, body);
        Assert.DoesNotContain(" >>> ", c.Replace("\">>>", ""));
        Assert.Contains("ok >>> on a negative int", output);
    }

    [Fact]
    public void Shift_counts_are_masked_like_csharp()
    {
        // Variable counts and the same counts as constants, for every operator and every type, printed one line per count.
        var vars = new StringBuilder();
        var consts = new StringBuilder();
        vars.Append("int x = Id(-123456789); uint ux = 0x89ABCDEFu; long lx = -1234567890123456789L; ulong ulx = 0xFEDCBA9876543210UL;\n");
        vars.Append("short sh = (short)Id(-1234); byte bt = (byte)Id(201); char cc = (char)Id(0xBEEF);\n");
        foreach (var n in Counts)
        {
            var name = n.ToString(CultureInfo.InvariantCulture);
            vars.Append($"{{ int n = Id({n}); Line($\"n={name} i {{x << n}} {{x >> n}} {{x >>> n}} u {{ux << n}} {{ux >> n}} {{ux >>> n}}\");\n");
            vars.Append($"Line($\"l {{lx << n}} {{lx >> n}} {{lx >>> n}}\"); Line($\"ul {{ulx << n}} {{ulx >> n}} {{ulx >>> n}}\");\n");
            vars.Append($"Line($\"s {{sh << n}} {{sh >> n}} {{sh >>> n}} b {{bt << n}} {{bt >> n}} {{bt >>> n}} c {{cc << n}} {{cc >> n}} {{cc >>> n}}\"); }}\n");
            // The same count as a constant: masked when the code is made.
            var literal = n == int.MinValue ? "int.MinValue" : n < 0 ? $"({n})" : name;
            consts.Append($"Line($\"n={name} i {{x << {literal}}} {{x >> {literal}}} {{x >>> {literal}}} u {{ux << {literal}}} {{ux >> {literal}}} {{ux >>> {literal}}}\");\n");
            consts.Append($"Line($\"l {{lx << {literal}}} {{lx >> {literal}}} {{lx >>> {literal}}}\"); Line($\"ul {{ulx << {literal}}} {{ulx >> {literal}}} {{ulx >>> {literal}}}\");\n");
            consts.Append($"Line($\"s {{sh << {literal}}} {{sh >> {literal}}} {{sh >>> {literal}}} b {{bt << {literal}}} {{bt >> {literal}}} {{bt >>> {literal}}} c {{cc << {literal}}} {{cc >> {literal}}} {{cc >>> {literal}}}\");\n");
        }
        // The compound forms, on copies.
        var compound = new StringBuilder();
        foreach (var n in Counts)
        {
            var literal = n == int.MinValue ? "int.MinValue" : n < 0 ? $"({n})" : n.ToString(CultureInfo.InvariantCulture);
            foreach (var (src, ctype) in new[] { ("x", "int"), ("ux", "uint"), ("lx", "long"), ("ulx", "ulong"), ("sh", "short"), ("bt", "byte"), ("cc", "char") })
                foreach (var op in new[] { "<<=", ">>=", ">>>=" })
                {
                    compound.Append($"{{ {ctype} v = {src}; int n = Id({n}); v {op} n; {ctype} w = {src}; w {op} {literal}; Check(v == w, \"{ctype} {op} {n}\"); Line($\"{ctype} {op} {n} {{(long)v}}\"); }}\n");
                }
        }
        var (output, _) = RunBoth(ShiftMembers, vars.ToString() + consts + compound);
        // The variable and the constant forms print the same lines: the second half of the lines of the first two blocks match.
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith("ok ") && !l.Contains(" <<= ") && !l.Contains(" >>= ") && !l.Contains(" >>>= ")).ToList();
        Assert.NotEmpty(lines);
        Assert.Equal(0, lines.Count % 2);
        Assert.Equal(lines.Take(lines.Count / 2), lines.Skip(lines.Count / 2));
        // A few values worked out by hand (C#: the count is masked, then the shift).
        Assert.Contains("n=32 i -123456789 -123456789", output);   // by 32 is by 0
        Assert.Contains("n=33 i ", output);
        Assert.DoesNotContain("FAIL", output);
    }

    [Fact]
    public void Left_shift_of_signed_values_wraps_like_csharp()
    {
        const string body = @"
int a = Id(1); Check((a << 31) == int.MinValue, ""1 << 31"");
int b = Id(0x40000000); Check((b << 1) == int.MinValue && (b << 2) == 0, ""overflowing left shift wraps"");
int neg = Id(-5); Check((neg << 3) == -40 && (neg << 31) == int.MinValue, ""left shift of a negative int"");
long lb = Id(1); Check((lb << 63) == long.MinValue && (lb << 64) == 1L, ""1L << 63 and << 64"");
long ln = -3L; ln <<= Id(62); Check(ln == 0x4000000000000000L, ""<<= on a negative long wraps"");
int c = Id(-1); c <<= 31; Check(c == int.MinValue, ""<<= on an int"");
short s = (short)Id(0x7FFF); s <<= 4; Check(s == -16, ""<<= on a short converts back"");
byte by = (byte)Id(0xFF); by <<= 4; Check(by == 0xF0, ""<<= on a byte converts back"");
Check((Id(0x7FFF) << 16 << 15) == int.MinValue, ""chained shifts"");
const int K = 1 << 31; Check(K == int.MinValue, ""a constant shift"");
";
        RunBoth(ShiftMembers, body);
    }

    [Fact]
    public void Shift_operands_that_run_code_keep_their_order_and_are_evaluated_once()
    {
        const string members = @"
static int log;
static int T(int tag, int v) { log = log * 10 + tag; return v; }
static int[] arr = new int[4];
";
        const string body = @"
log = 0; int r = T(1, 1) << T(2, 33); Check(r == 2 && log == 12, ""<< with code on both sides: left, then the count"");
log = 0; r = T(1, -1) >>> T(2, 31); Check(r == 1 && log == 12, "">>> with code on both sides"");
arr[2] = 1; log = 0; arr[T(1, 2)] <<= T(2, 32); Check(arr[2] == 1 && log == 12, ""<<= with an element and a count that run code (count masked)"");
arr[2] = -2; log = 0; arr[T(1, 2)] >>>= T(2, 33); Check(arr[2] == int.MaxValue && log == 12, "">>>= with an element and a count that run code"");
";
        RunBoth(members, body);
    }

    [Fact]
    public void String_plus_equals_appends_any_value()
    {
        const string members = @"
static int log;
static string S(int k) { log = log * 10 + k; return k == 1 ? ""a"" : k == 2 ? ""b"" : ""c""; }
static int Next() { log = log * 10 + 7; return log % 10; }
static string F(int k) { return $""<{k}>""; }
static string fld = ""f"";
static string[] arr = new string[3];
static int idx;
static int Idx() { idx++; return idx; }
public class Box { public string Name = ""n""; public string P { get; set; } = ""p""; public string Q = ""q""; }
static Box box = new Box();
static Box Get() { log = log * 10 + 9; return box; }
";
        const string body = @"
string s = ""a""; s += S(2); Check(s == ""ab"", ""a call"");
s += F(5); Check(s == ""ab<5>"", ""a call that formats"");
s += 7; Check(s == ""ab<5>7"", ""an int"");
s += 'c'; Check(s == ""ab<5>7c"", ""a char"");
s += true; Check(s == ""ab<5>7cTrue"", ""a bool"");
s += ""-"" + 3 + F(4); Check(s == ""ab<5>7cTrue-3<4>"", ""a concatenation"");
s += $""[{7}]""; Check(s == ""ab<5>7cTrue-3<4>[7]"", ""an interpolation"");
string t = null; t += ""x""; Check(t == ""x"", ""a null string on the left"");
t += (string)null; Check(t == ""x"", ""a null string on the right"");
string u = ""u""; u += 1 + 2; Check(u == ""u3"", ""an int sum is added as a number"");
fld += S(1); Check(fld == ""fa"", ""a static field"");
arr[0] = ""z""; idx = 0; arr[Idx()] += ""y""; Check(idx == 1 && arr[1] == ""y"", ""an element: the index runs once"");
arr[2] = ""e""; arr[2] += F(2) + S(3); Check(arr[2] == ""e<2>c"", ""an element and a concatenation"");
log = 0; Get().Name += S(1); Check(box.Name == ""na"" && log == 91, ""a field of a call result: the receiver first, once"");
log = 0; Get().P += S(2); Check(box.P == ""pb"" && log == 92, ""a property of a call result"");
box.Q += box.Q; Check(box.Q == ""qq"", ""the same field on both sides"");
string loop = """"; for (int i = 0; i < 20; i++) loop += i % 10; Check(loop == ""01234567890123456789"", ""20 appends in a loop (each one a new buffer)"");
string m = ""m""; string o = (m += ""n""); Check(o == ""mn"" && m == ""mn"", ""the value of the assignment"");
string keep = ""k""; keep += ""1""; string[] more = { $""{1}"", $""{2}"", $""{3}"" }; keep += ""2""; Check(keep == ""k12"" && more[2] == ""3"", ""appends between other formatted strings"");
";
        RunBoth(members, body);
    }

    private static string Nine => string.Concat(Enumerable.Range(1, 9).Select(i => $"string s{i} = $\"z{i}-{{n}}\"; if (s{i}.Length > 0) n++;\n"));

    private const string ReturnedMembers = @"
static string Fmt(int k) { return $""ret{k}""; }
static int Fmt9() { int n = 0; " + "XX" + @" return n; }
static int Take(string a, int b) { return (a == ""ret7"" ? 100 : 0) + b; }
static int Take2(string a, string b, int c) { return (a == ""ret7"" ? 100 : 0) + (b == ""ret8"" ? 10 : 0) + c; }
static string Pick(string a, int b) { return a; }
static int log;
static int T(int k) { log = log * 10 + k; return k; }
";

    [Fact]
    public void A_returned_string_held_in_a_temporary_survives_code_that_formats_nine_strings()
    {
        var members = ReturnedMembers.Replace("XX", Nine);
        const string body = @"
int r = Take(Fmt(7), Fmt9()); Check(r == 109, ""a returned string, then a call that formats 9 strings"");
r = Take2(Fmt(7), Fmt(8), Fmt9()); Check(r == 119, ""two returned strings, then 9 formats"");
r = Take(Fmt(7), T(5)); Check(r == 105, ""a returned string, then a call that formats nothing"");
";
        var (_, c) = RunBoth(members, body);
        Assert.Contains("es_copy_to", c);
    }

    [Fact]
    public void A_returned_string_in_a_construct_whose_value_keeps_it_is_copied_too()
    {
        var members = ReturnedMembers.Replace("XX", Nine);
        const string body = @"
string p = Pick(Fmt(7), Fmt9()); Check(p == ""ret7"", ""a string result"");
string q = Pick(Fmt(7), T(5)); Check(q == ""ret7"", ""a string result, later code formats nothing"");
Foo f = new Foo(Fmt(7), Fmt9()); Check(f.N == ""ret7"", ""a constructor argument""); Heap.Free(ref f);
";
        RunBoth(members + "public class Foo { public string N; public Foo(string n, int c) { N = n; } }\n", body);
    }

    private const string KeepMembers = @"
static string Name() { return ""literal-name""; }
static int Count() { return 3; }
static string stored;
static void Set(string n, int c) { stored = n; }
static int Clobber(int d) { if (d == 0) return 0; int x = Clobber(d - 1); string pad = $""pad{d}{x}""; return pad.Length > 0 ? 1 : 0; }
";

    [Fact]
    public void A_literal_returned_string_that_the_callee_keeps_stays_valid()
    {
        const string body = @"
Set(Name(), Count()); int z = Clobber(5); Check(z == 1 && stored == ""literal-name"", ""a literal kept by the callee"");
";
        RunBoth(KeepMembers, body);
    }

    // ------------------------------------------------------------------ issue #186: holes that format 8 or more strings

    private const string HoleMembers = @"
static string Fmt(int k) { return $""ret{k}""; }
static string Burn(int n) { string last = """"; for (int i = 0; i < n; i++) last = $""b{i}-{n}""; return last; }
static int Count(int n) { string last = """"; for (int i = 0; i < n; i++) last = $""c{i}""; return last.Length > 0 ? n : 0; }
static int log;
static int T(int k) { log = log * 10 + k; return k; }
static void Line(string s) { Dos.PutStr(s); Dos.PutStr(""\n""); }
";

    [Fact]
    public void An_interpolation_whose_hole_formats_eight_or_more_strings_keeps_its_text()
    {
        const string body = @"
string a = $""{Fmt(7)}-{Count(9)}""; Line(a); Check(a == ""ret7-9"", ""text, then a hole that formats 9"");
string b = $""{Fmt(7)}-{Burn(9)}-{Fmt(8)}""; Line(b); Check(b == ""ret7-b8-9-ret8"", ""three holes, the middle one formats 9"");
for (int n = 7; n <= 16; n++) { string c = $""<{Fmt(n)}|{Burn(n)}|{Count(n)}>""; Line(c); Check(c == ""<ret"" + n + ""|b"" + (n - 1) + ""-"" + n + ""|"" + n + "">"", ""formats "" + n); }
string d = $""{Count(16)}{Fmt(1)}{Count(8)}{Fmt(2)}""; Line(d); Check(d == ""16ret18ret2"", ""16 formats, then 8, between holes"");
string e = $""{$""{Fmt(1)}{Count(9)}""}x{$""{Burn(16)}{Fmt(3)}""}""; Line(e); Check(e == ""ret19xb15-16ret3"", ""nested interpolations with holes that format"");
string f = $""{Fmt(7),8}|{Count(9),-4}|{Burn(9),6}|""; Line(f); Check(f == ""    ret7|9   |  b8-9|"", ""alignment and padding"");
log = 0; string g = $""{T(1)}{Fmt(4)}{T(2)}{Count(9)}{T(3)}""; Line(g); Check(g == ""1ret429"" + ""3"" && log == 123, ""order of the holes"");
";
        var (_, c) = RunBoth(HoleMembers, body);
        Assert.Contains("es_in_ring", c);
    }

    [Fact]
    public void A_concatenation_with_a_piece_that_formats_eight_or_more_strings_keeps_its_text()
    {
        const string body = @"
string a = Fmt(7) + Burn(9); Line(a); Check(a == ""ret7b8-9"", ""a returned string, then a piece that formats 9"");
string b = Fmt(7) + ""-"" + Burn(9) + Fmt(8) + Count(16); Line(b); Check(b == ""ret7-b8-9ret816"", ""a chain"");
int n = 9; string c = ""x"" + Fmt(1) + n + Burn(9); Line(c); Check(c == ""xret19b8-9"", ""text, a returned string, an int, then 9 formats"");
string d = Fmt(1) + (Fmt(2) + Burn(16)); Line(d); Check(d == ""ret1ret2b15-16"", ""a nested sum"");
string e = """"; e += Fmt(5) + Burn(9); Line(e); Check(e == ""ret5b8-9"", ""+= with a piece that formats"");
";
        RunBoth(HoleMembers, body);
    }

    [Fact]
    public void Nine_interpolations_in_the_holes_of_one_interpolation_do_not_overwrite_its_buffer()
    {
        var holes = string.Concat(Enumerable.Range(1, 9).Select(i => "{$\"[{n + " + i + "}]\"}"));
        var body = "int n = 10; string a = $\"" + holes + "\"; Line(a); Check(a == \"[11][12][13][14][15][16][17][18][19]\", \"nine nested interpolations\");\n";
        RunBoth(HoleMembers, body);
    }

    [Fact]
    public void Mutually_recursive_methods_that_format_are_seen_as_formatting_wherever_they_are_first_looked_at()
    {
        const string members = HoleMembers + @"
static string Ax(int n) { if (n > 0) Bx(n - 1); return $""a{n}""; }
static int Bx(int n) { Ax(n); return n; }
static string Pa(int n) { return Pb(n); }
static string Pb(int n) { if (n > 0) return Pa(n - 1); string s = $""p{n}""; return s; }
";
        const string body = @"
string w = $""{Ax(2)}""; Check(w == ""a2"", ""look at Ax first, in a hole"");
string a = $""x{Bx(9)}""; Line(a); Check(a == ""x9"", ""after Ax"");
string b = $""{Fmt(7)}-{Bx(9)}""; Line(b); Check(b == ""ret7-9"", ""a returned string, then a mutually recursive call"");
string c = $""{Fmt(7)}-{Pa(3)}-{Fmt(8)}""; Line(c); Check(c == ""ret7-p0-ret8"", ""a recursive string function"");
";
        RunBoth(members, body);
    }

    [Fact]
    public void A_string_a_call_returns_and_a_later_operand_restores_counts_as_a_ring_buffer_of_the_hole()
    {
        const string members = HoleMembers + @"
static string Take(string a, int b) { return a; }
";
        const string body = @"
string p = ""xyz"", q = ""ab"";
string a = $""{p + q}{p + q}{p + q}{p + q}{p + q}{p + q}{Take(p.Substring(1), T(1))}""; Line(a); Check(a == ""xyzabxyzabxyzabxyzabxyzabxyzab"" + ""yz"", ""six formats, then a hole that restores a returned string"");
string b = $""{p + q}{p + q}{p + q}{Take(Fmt(1), T(1))}{p + q}{p + q}{Take(p.Substring(1), T(2))}""; Line(b); Check(b == ""xyzabxyzabxyzabret1xyzabxyzabyz"", ""several restores in one interpolation"");
";
        RunBoth(members, body);
    }
}
