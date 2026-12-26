using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using ESharp.Analyzers;
using Microsoft.CodeAnalysis;

namespace ESharp.Compiler;

/// <summary>
/// The C of an E# Amiga shared library (EsOutputType AmigaLibrary, issue #154), and the program side's [LibraryCall] vector calls.
/// <para>
/// Per-opener data: every variable of the E# data (static fields, properties and events of all classes, the platform's included, and the
/// runtime's state: the text ring, the closure counters, the library bases opened with SetBase, the fatal-error hook) is a member of one
/// block, the opener's data, instead of a C global. Two structs make the block: <c>struct es_rt</c> (the runtime's, defined right after the
/// includes, so the runtime's helpers can use it) and <c>struct es_user</c> (the program's static fields, after the types they use), at
/// <c>ES_RT_SIZE</c> in the block. Each name becomes a macro for its member through <c>es_d</c>, the opener's block, so the rest of the
/// C is the same as a program's. On m68k <c>es_d</c> is a global register variable in a4 (no other code in the file uses a4; AROS i386: esi, AROS x86-64:
/// r15, AmigaOS 4 and MorphOS: r14); each library function's entry saves the caller's register, points it at the data block of the opener whose base
/// (m68k: in a6; MorphOS: in the emulated a6; AmigaOS 4: whose interface) it was called with, and restores it.
/// So two tasks in two openers run at the same time with their own data, and the library never needs a global "current opener".
/// </para>
/// <para>
/// Open copies the library base (its jump table and head) into a new block that also holds the opener's data, zeroed, then runs the static
/// initializers and constructors in it (on the caller's task, under exec's Forbid); the copy is what OpenLibrary returns. Close runs the
/// [AtExit] methods, frees the opener's memory pool (every object the E# code allocated) and the copy, and drops the open count of the base
/// in exec's library list; an expunge that was asked for while the library was open happens then. SysBase and the bases of the ROM
/// libraries the code calls (dos, graphics, intuition) are shared, opened once at the library's init and closed at expunge.
/// </para>
/// </summary>
internal sealed partial class CEmitter
{
    /// <summary>An Amiga library build: the functions to export, in vector order.</summary>
    public AmigaLibraryPlan? AmigaLibrary { get; init; }

    private bool LibMode => AmigaLibrary != null;

    /// <summary>
    /// Which kind of .library the C is for: "aros" (AROS x86-64 and i386: AROS_LH entries, a C Resident), "os4" (AmigaOS 4: a manager and a main
    /// interface, one clone of the main interface per opener), "morphos" (MorphOS: native PowerPC functions that take their arguments from the
    /// emulated 68k registers) or "m68k" (AmigaOS 3.x, and a build for no target: the host tests).
    /// </summary>
    private string LibOs => IsDefined("AROS") ? "aros" : IsDefined("AMIGAOS4") ? "os4" : IsDefined("MORPHOS") ? "morphos" : "m68k";

    /// <summary>Stands for the runtime's per-opener struct until the whole preamble (and so every runtime variable) is known.</summary>
    private const string LibRtMarker = "/* ES_LIB_RT */\n";

    private readonly List<string> _libRt = new();                   // member declarations of struct es_rt
    private readonly List<string> _libUser = new();                 // member declarations of struct es_user
    private readonly List<(string Name, string Template)> _libInit = new();   // a static's initial value: the template that is copied in

    /// <summary>The C function that frees what es_new gave: the opener's pool in a library, else the C library's free.</summary>
    private string FreeName => LibMode ? "es_lib_free" : OpenerHeap ? "es_ol_free" : "free";

    private static readonly Regex FunctionPointerName = new(@"\(\s*\*\s*(\w+)\s*\)", RegexOptions.CultureInvariant);
    private static readonly Regex VariableName = new(@"(\w+)\s*(\[[^\]]*\]\s*)*$", RegexOptions.CultureInvariant);

    /// <summary>The variable a C declaration declares (<c>char es_fmt_buf[8][128]</c>: es_fmt_buf; <c>void (*hook)(void)</c>: hook).</summary>
    internal static string DeclaredName(string declaration)
    {
        var d = declaration.Trim().TrimEnd(';').Trim();
        var eq = d.IndexOf('=');
        if (eq >= 0) d = d[..eq].Trim();
        var fp = FunctionPointerName.Match(d);
        if (fp.Success) return fp.Groups[1].Value;
        var m = VariableName.Match(d);
        return m.Success ? m.Groups[1].Value : d;
    }

    /// <summary>Library mode: a runtime variable goes into the opener's data; nothing is written where it stood.</summary>
    private string LibRt(string declaration)
    {
        _libRt.Add(declaration.Trim().TrimEnd(';'));
        return "";
    }

    /// <summary>The block that replaces <see cref="LibRtMarker"/>: struct es_rt, the opener's data pointer and a macro for each member.</summary>
    private string LibRtBlock()
    {
        var sb = new StringBuilder();
        sb.AppendLine("/* E# .library (issue #154): the data of one opener. Every E# variable is a member of the opener's data block, reached through es_d;");
        sb.AppendLine("   the runtime's part comes first, the program's static fields (struct es_user) at ES_RT_SIZE. */");
        sb.AppendLine("struct es_rt");
        sb.AppendLine("{");
        foreach (var d in _libRt) sb.AppendLine("    " + d + ";");
        sb.AppendLine("    void *es_heap;   /* the opener's memory: everything es_new gave, freed when the opener closes */");
        sb.AppendLine("};");
        sb.AppendLine("#define ES_RT_SIZE ((sizeof(struct es_rt) + 7) & ~(size_t)7)");
        sb.AppendLine("#if defined(__mc68000__)");
        sb.AppendLine("/* a4 holds the opener's data while library code runs: each function's entry sets it from the base in a6, and restores the caller's. */");
        sb.AppendLine("register struct es_rt *es_d __asm__(\"a4\");");
        // AROS (x86-64, i386) and AmigaOS 4: the same with a callee-saved register that the system calls the library makes keep for it.
        if (LibOs == "aros")
        {
            if (IsDefined("I386"))
            {
                sb.AppendLine("#elif defined(__AROS__) && defined(__i386__)");
                sb.AppendLine("/* esi (callee-saved in the i386 ABI; AROS i386 passes a library's base in eax, regparm(1)) holds the opener's data while library code runs: each entry sets it from the base and restores the caller's. */");
                sb.AppendLine("register struct es_rt *es_d __asm__(\"esi\");");
            }
            else
            {
                sb.AppendLine("#elif defined(__AROS__) && defined(__x86_64__)");
                sb.AppendLine("/* r15 (callee-saved in the x86-64 ABI) holds the opener's data while library code runs: each entry sets it from the base and restores the caller's. */");
                sb.AppendLine("register struct es_rt *es_d __asm__(\"r15\");");
            }
        }
        else if (LibOs == "os4")
        {
            sb.AppendLine("#elif defined(__amigaos4__)");
            sb.AppendLine("/* r14 (non-volatile in the PowerPC SysV ABI) holds the opener's data while library code runs: each entry sets it from its interface and restores the caller's. */");
            sb.AppendLine("register struct es_rt *es_d __asm__(\"r14\");");
        }
        else if (LibOs == "morphos")
        {
            sb.AppendLine("#elif defined(__MORPHOS__)");
            sb.AppendLine("/* r14 (non-volatile in the PowerPC SysV ABI; r2 is the 68k emulation's handle, r13 is not used) holds the opener's data while library code runs: each entry sets it from the base in the emulated a6 and restores the caller's. */");
            sb.AppendLine("register struct es_rt *es_d __asm__(\"r14\");");
        }
        sb.AppendLine("#else");
        sb.AppendLine("static struct es_rt *es_d;   /* not m68k (the host tests): the opener whose data the code uses now */");
        sb.AppendLine("#endif");
        foreach (var d in _libRt)
        {
            var name = DeclaredName(d);
            sb.AppendLine($"#define {name} (es_d->{name})");
        }
        sb.AppendLine("static __attribute__((unused)) void *es_lib_alloc(size_t n);");
        sb.AppendLine("static __attribute__((unused)) void es_lib_free(void *p);");
        sb.AppendLine("static __attribute__((unused)) void es_lib_fatal(void);");
        sb.AppendLine("static int es_lib_heap_init(void);");
        sb.AppendLine("static void es_lib_heap_fini(void);");
        sb.AppendLine();
        return sb.ToString();
    }

    /// <summary>Library mode: a static field, property or event of the E# data. Its initial value, a C constant, is copied in when an opener opens.</summary>
    private void LibStatic(string member, string name, string? template)
    {
        _libUser.Add(member);
        if (template != null) _libInit.Add((name, template));
    }

    /// <summary>struct es_user, after the types: the program's static fields, and a macro for each.</summary>
    private void EmitLibraryUserData()
    {
        Line("/* The static fields, properties and events of one opener (in its data block, at ES_RT_SIZE). */");
        Line("struct es_user");
        Line("{");
        foreach (var m in _libUser) Line("    " + m + ";");
        Line("    char es_end;");
        Line("};");
        Line("#define ES_USER ((struct es_user *)((char *)es_d + ES_RT_SIZE))");
        Line("#define ES_LIB_DATA_SIZE (ES_RT_SIZE + sizeof(struct es_user))");
        foreach (var m in _libUser)
        {
            var name = DeclaredName(m);
            Line($"#define {name} (ES_USER->{name})");
        }
        foreach (var (_, template) in _libInit) Line("static " + template + ";");
        Line("");
    }

    /// <summary>What an E# .library cannot hold yet (ES0134); run after the body is emitted.</summary>
    private void CheckLibraryFeatures(IEnumerable<IFieldSymbol> fields)
    {
        void Report(Location at, string what, string why) => _diagnostics.Add(Diagnostic.Create(Descriptors.LibraryUnsupported, at, what, why));
        foreach (var f in fields.Where(f => HasAttribute(f, "ChipRamAttribute")))
            Report(f.Locations.FirstOrDefault() ?? Location.None, $"chip RAM data ([ChipRam] {f.ContainingType.Name}.{f.Name})", "each opener has its own copy of the E# data, and that copy is not in chip RAM");
        foreach (var m in _interrupts)
            Report(m.Locations.FirstOrDefault() ?? Location.None, $"an [Interrupt] server ({m.Name})", "an interrupt does not run with an opener's data");
        foreach (var m in _hookEntries)
            Report(m.Locations.FirstOrDefault() ?? Location.None, $"a [HookEntry] method ({m.Name}; also BOOPSI hooks and MUI dispatchers)", "the system calls a hook without an opener's data");
        if (UsesArgs) Report(Location.None, "Args", "a library has no command line");
        foreach (var h in _headers.Where(h => h.StartsWith("proto/", StringComparison.Ordinal) || h.StartsWith("clib/", StringComparison.Ordinal)))
        {
            var lib = h.StartsWith("clib/", StringComparison.Ordinal) ? "alib" : h["proto/".Length..^".h".Length];
            if (lib is "exec" or "dos" or "graphics" or "intuition" || _baseLibs.ContainsValue(lib)) continue;
            Report(Location.None, lib == "alib" ? "amiga.lib functions (DoMethod, ...)" : $"{lib}.library calls",
                lib == "alib" ? "a .library links no link library but libgcc" : "a .library opens exec, dos, graphics and intuition itself, and others only through a class with [LibraryBase] (SetBase)");
        }
    }

    /// <summary>The ROM libraries a library's code calls through the usual base names: opened at the library's init, shared by every opener.</summary>
    private IEnumerable<(string Base, string Library)> SharedBases()
    {
        if (_headers.Contains("proto/dos.h")) yield return ("DOSBase", "dos.library");
        if (_headers.Contains("proto/graphics.h")) yield return ("GfxBase", "graphics.library");
        if (_headers.Contains("proto/intuition.h")) yield return ("IntuitionBase", "intuition.library");
    }

    /// <summary>The opener's data (set up, torn down), a C entry for each library function, and on m68k the library itself.</summary>
    private void EmitAmigaLibraryGlue()
    {
        var plan = AmigaLibrary!;
        var o = plan.Options;
        Line("/* ---- The opener's data: set up when an opener opens, torn down when it closes. */");
        Line("static __attribute__((unused)) int es_lib_data_init(void *es_data)");
        Line("{");
        _indent++;
        Line("struct es_rt *es_saved = es_d;");
        Line("es_d = (struct es_rt *)es_data;");
        Line("int es_ok = es_lib_heap_init();");
        Line("if (es_ok)");
        Line("{");
        _indent++;
        foreach (var (name, _) in _libInit) Line($"__builtin_memcpy(&{name}, &{name}__init, sizeof {name}__init);");
        // The static initializers that are not C constants, then the static constructors (in a program: at the start of main).
        EmitDeferredStatics();
        foreach (var cctor in _staticConstructors) Line(FuncName(cctor) + "();");
        _indent--;
        Line("}");
        Line("es_d = es_saved;");
        Line("return es_ok;");
        _indent--;
        Line("}");
        Line("");
        Line("static __attribute__((unused)) void es_lib_data_fini(void *es_data)");
        Line("{");
        _indent++;
        Line("struct es_rt *es_saved = es_d;");
        Line("es_d = (struct es_rt *)es_data;");
        // [AtExit] methods: in a program they run after the entry point returns; in a library, when the opener closes.
        foreach (var m in _atExit) Line(FuncName(m) + "();");
        Line("es_lib_heap_fini();");
        Line("es_d = es_saved;");
        _indent--;
        Line("}");
        Line("");
        Line("/* Each library function with the opener's data: called by its vector's entry (m68k) and by the host tests. */");
        foreach (var (m, _, _) in plan.Functions)
        {
            var node = m.DeclaringSyntaxReferences.First().GetSyntax();
            var ret = m.ReturnsVoid ? "void" : CType(m.ReturnType, node);
            var pars = string.Concat(m.Parameters.Select(p => ", " + Decl(p.Type, p.Name, node)));
            var args = string.Join(", ", m.Parameters.Select(p => p.Name));
            Line($"static __attribute__((unused)) {(ret.EndsWith("*") ? ret : ret + " ")}es_lib_call_{m.Name}(void *es_data{pars})");
            Line("{");
            _indent++;
            Line("struct es_rt *es_saved = es_d;");
            Line("es_d = (struct es_rt *)es_data;");
            if (m.ReturnsVoid) Line($"{FuncName(m)}({args});");
            else Line($"{(ret.EndsWith("*") ? ret : ret + " ")}es_result = {FuncName(m)}({args});");
            Line("es_d = es_saved;");
            if (!m.ReturnsVoid) Line("return es_result;");
            _indent--;
            Line("}");
        }
        Line("");

        var bases = SharedBases().ToList();
        switch (LibOs)
        {
            case "aros": EmitArosLibrary(o, bases); break;
            case "os4": EmitOs4Library(o, bases); break;
            case "morphos": EmitMorphOsLibrary(o, bases); break;
            default: EmitM68kLibrary(o, bases); break;
        }
        foreach (var l in HostLibraryLines) Line(l);
    }

    private static string LibCString(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n") + "\"";

    /// <summary>The m68k .library (AmigaOS 3.x): exec's register conventions, a copy of the base per opener with its data after it.</summary>
    private void EmitM68kLibrary(AmigaLibraryOptions o, List<(string Base, string Library)> bases)
    {
        var plan = AmigaLibrary!;
        foreach (var l in new[]
        {
            "#if defined(__mc68000__)",
            "/* ---- The library: RomTag (at the start of the file, below), init, open, close, expunge, the vectors' entries. Our own code: no C startup is linked. */",
            "#include <exec/types.h>",
            "#include <exec/libraries.h>",
            "#include <exec/execbase.h>",
            "#include <exec/memory.h>",
            "#include <proto/exec.h>",
            "struct ExecBase *SysBase;",
        }) Line(l);
        foreach (var (b, _) in bases) Line($"__typeof__({b}) {b};   /* shared by every opener */");
        foreach (var l in new[]
        {
            "/* The library base: exec's struct Library, then ours. An opener's copy has its data block right after it. */",
            "struct es_lib_head { struct Library lib; struct es_lib_head *master; uint32_t seglist; uint32_t size; };   /* size: an opener's allocation (lib_PosSize is a UWORD) */",
            "#define ES_LIB_DATA(b) ((void *)((char *)(b) + sizeof(struct es_lib_head)))",
            $"static const char es_lib_name[] __attribute__((used)) = {LibCString(o.Name)};",
            $"static const char es_lib_id[] __attribute__((used)) = {LibCString(o.IdString + "\r\n")};",
            $"static const char es_lib_version[] __attribute__((used)) = {LibCString("$VER: " + o.IdString)};",
            "static void es_lib_close_bases(void)",
            "{",
        }) Line(l);
        foreach (var (b, _) in bases) Line($"    if ({b} != NULL) {{ CloseLibrary((struct Library *){b}); {b} = NULL; }}");
        Line("}");
        Line("static int es_lib_open_bases(void)");
        Line("{");
        foreach (var (b, lib) in bases)
            Line($"    if (({b} = (__typeof__({b}))OpenLibrary((CONST_STRPTR){LibCString(lib)}, 39)) == NULL) {{ es_lib_close_bases(); return 0; }}");
        Line("    return 1;");
        Line("}");
        foreach (var l in new[]
        {
            "static void es_lib_free_base(struct es_lib_head *b)",
            "{",
            "    FreeMem((char *)b - b->lib.lib_NegSize, b->size != 0 ? b->size : (ULONG)b->lib.lib_NegSize + b->lib.lib_PosSize);",
            "}",
            "/* InitResident (from the RomTag's init table, after MakeLibrary): d0 the new base, a0 the segment list, a6 SysBase. */",
            "static __attribute__((used)) struct Library *es_lib_init(struct es_lib_head *base __asm(\"d0\"), uint32_t seglist __asm(\"a0\"), struct ExecBase *sys __asm(\"a6\"))",
            "{",
            "    SysBase = sys;",
            "    base->lib.lib_Node.ln_Type = NT_LIBRARY;",
            "    base->lib.lib_Node.ln_Name = (char *)es_lib_name;",
            "    base->lib.lib_Flags = LIBF_SUMUSED | LIBF_CHANGED;",
            $"    base->lib.lib_Version = {o.Version};",
            $"    base->lib.lib_Revision = {o.Revision};",
            "    base->lib.lib_IdString = (APTR)es_lib_id;",
            "    base->master = base;",
            "    base->seglist = seglist;",
            "    if (!es_lib_open_bases()) { es_lib_free_base(base); return NULL; }",
            "    return &base->lib;",
            "}",
            "/* Expunge (a6: the base in exec's list): only when nobody has it open; else when the last opener closes. */",
            "static uint32_t es_lib_expunge(struct es_lib_head *base __asm(\"a6\"))",
            "{",
            "    base = base->master;",
            "    if (base->lib.lib_OpenCnt != 0) { base->lib.lib_Flags |= LIBF_DELEXP; return 0; }",
            "    uint32_t seglist = base->seglist;",
            "    Remove(&base->lib.lib_Node);",
            "    es_lib_close_bases();",
            "    es_lib_free_base(base);",
            "    return seglist;",
            "}",
            "/* Open (a6: the base in exec's list, under Forbid): a copy of the base for this opener, with its own data block. */",
            "static struct Library *es_lib_open(struct es_lib_head *base __asm(\"a6\"), uint32_t version __asm(\"d0\"))",
            "{",
            "    (void)version;   /* exec has checked it against lib_Version */",
            "    /* Counted first: AllocMem can run low-memory handlers and a static constructor can break Forbid, and an",
            "       expunge then must see an opener and only mark LIBF_DELEXP, not free the code this runs in. */",
            "    base->lib.lib_OpenCnt++;",
            "    base->lib.lib_Flags &= ~LIBF_DELEXP;",
            "    ULONG neg = base->lib.lib_NegSize, pos = sizeof(struct es_lib_head) + ES_LIB_DATA_SIZE;",
            "    char *mem = (char *)AllocMem(neg + pos, MEMF_PUBLIC | MEMF_CLEAR);",
            "    if (mem == NULL) { base->lib.lib_OpenCnt--; return NULL; }   /* a pending expunge waits for the next try */",
            "    CopyMem((char *)base - neg, mem, neg + sizeof(struct es_lib_head));   /* the jump table and the head */",
            "    CacheClearU();   /* the jump table is code */",
            "    struct es_lib_head *copy = (struct es_lib_head *)(mem + neg);",
            "    copy->lib.lib_PosSize = (UWORD)(pos < 65535 ? pos : 65535);",
            "    copy->size = neg + pos;",
            "    copy->lib.lib_OpenCnt = 1;",
            "    copy->master = base;",
            "    if (!es_lib_data_init(ES_LIB_DATA(copy))) { FreeMem(mem, neg + pos); base->lib.lib_OpenCnt--; return NULL; }   /* no memory pool: nothing else was made */",
            "    return &copy->lib;",
            "}",
            "/* Close (a6: the opener's copy): its data goes, then the copy; the last close does a pending expunge. */",
            "static uint32_t es_lib_close(struct es_lib_head *copy __asm(\"a6\"))",
            "{",
            "    struct es_lib_head *base = copy->master;",
            "    if (copy == base) return 0;   /* not an opener's copy */",
            "    es_lib_data_fini(ES_LIB_DATA(copy));",
            "    es_lib_free_base(copy);",
            "    if (base->lib.lib_OpenCnt > 0) base->lib.lib_OpenCnt--;",
            "    if (base->lib.lib_OpenCnt == 0 && (base->lib.lib_Flags & LIBF_DELEXP)) return es_lib_expunge(base);",
            "    return 0;",
            "}",
            "static uint32_t es_lib_reserved(void) { return 0; }",
        }) Line(l);
        Line("/* The vectors' entries: arguments in the registers of the .fd file, the opener's base in a6. */");
        foreach (var (m, regs, offset) in plan.Functions)
        {
            var node = m.DeclaringSyntaxReferences.First().GetSyntax();
            var pars = string.Concat(m.Parameters.Select((p, i) => $"uintptr_t {p.Name} __asm(\"{regs[i]}\"), "));
            var args = string.Concat(m.Parameters.Select(p => $", ({CType(p.Type, node)}){p.Name}"));
            var call = $"es_lib_call_{m.Name}(ES_LIB_DATA(es_base){args})";
            Line($"static {(m.ReturnsVoid ? "void" : "uintptr_t")} es_lib_entry_{m.Name}({pars}struct es_lib_head *es_base __asm(\"a6\"))   /* {offset.ToString(CultureInfo.InvariantCulture)} */");
            Line(m.ReturnsVoid ? $"{{ {call}; }}" : $"{{ return (uintptr_t){call}; }}");
        }
        Line("static const APTR es_lib_vectors[] =");
        Line("{");
        Line("    (APTR)es_lib_open, (APTR)es_lib_close, (APTR)es_lib_expunge, (APTR)es_lib_reserved,");
        foreach (var (m, _, _) in plan.Functions) Line($"    (APTR)es_lib_entry_{m.Name},");
        Line("    (APTR)-1,");
        Line("};");
        foreach (var l in new[]
        {
            "/* RTF_AUTOINIT: InitResident calls MakeLibrary with the base size, the vectors and no init struct, then es_lib_init. */",
            "static const uint32_t es_lib_inittab[4] __attribute__((used)) = { sizeof(struct es_lib_head), (uint32_t)es_lib_vectors, 0, (uint32_t)es_lib_init };",
            "/* The opener's memory: an exec pool, so closing frees all of it at once. */",
            "static __attribute__((unused)) int es_lib_heap_init(void) { es_d->es_heap = CreatePool(MEMF_PUBLIC | MEMF_CLEAR, 4096, 1024); return es_d->es_heap != NULL; }",
            "static __attribute__((unused)) void es_lib_heap_fini(void) { if (es_d->es_heap != NULL) { DeletePool(es_d->es_heap); es_d->es_heap = NULL; } }",
            "static __attribute__((unused)) void *es_lib_alloc(size_t n)",
            "{",
            "    uint32_t *p = (uint32_t *)AllocPooled(es_d->es_heap, (ULONG)n + 8);",
            "    if (p == NULL) return NULL;",
            "    p[0] = (uint32_t)n + 8;",
            "    __builtin_memset(p + 2, 0, n);",
            "    return p + 2;",
            "}",
            "static __attribute__((unused)) void es_lib_free(void *q)",
            "{",
            "    if (q == NULL) return;",
            "    uint32_t *p = (uint32_t *)q - 2;",
            "    FreePooled(es_d->es_heap, p, p[0]);",
            "}",
            "/* A fatal error of the E# runtime (out of memory, an index out of range with --debug) in library code: there is no program to end, so",
            "   a recoverable alert, then the calling task waits for ever. */",
            "static __attribute__((unused)) void es_lib_fatal(void) { Alert(0x000100E5UL); Wait(0); for (;;) { } }",
            "/* What gcc may call for a struct copy or clear (no C library is linked). */",
            "void *memcpy(void *d, const void *s, size_t n) { char *a = (char *)d; const char *b = (const char *)s; while (n--) *a++ = *b++; return d; }",
            "void *memmove(void *d, const void *s, size_t n)",
            "{",
            "    char *a = (char *)d; const char *b = (const char *)s;",
            "    if (a < b) while (n--) *a++ = *b++; else { a += n; b += n; while (n--) *--a = *--b; }",
            "    return d;",
            "}",
            "void *memset(void *d, int c, size_t n) { char *a = (char *)d; while (n--) *a++ = (char)c; return d; }",
            "int memcmp(const void *x, const void *y, size_t n) { const unsigned char *a = x, *b = y; for (; n--; a++, b++) if (*a != *b) return *a - *b; return 0; }",
        }) Line(l);
    }

    /// <summary>The interface of a shared ROM library on AmigaOS 4 (DOSBase: IDOS), which a library opens itself (it links no libauto).</summary>
    private static string Os4Interface(string libraryBase) => libraryBase switch
    {
        "DOSBase" => "IDOS",
        "GfxBase" => "IGraphics",
        "IntuitionBase" => "IIntuition",
        _ => "I" + libraryBase.Replace("Base", ""),
    };

    /// <summary>es_lib_open_bases and es_lib_close_bases: the ROM libraries the code calls, opened at the library's init (with their main interfaces on AmigaOS 4).</summary>
    private void EmitLibraryBases(List<(string Base, string Library)> bases, bool interfaces)
    {
        Line("static void es_lib_close_bases(void)");
        Line("{");
        foreach (var (b, _) in bases)
        {
            if (interfaces) Line($"    if ({Os4Interface(b)} != NULL) {{ DropInterface((struct Interface *){Os4Interface(b)}); {Os4Interface(b)} = NULL; }}");
            Line($"    if ({b} != NULL) {{ CloseLibrary((struct Library *){b}); {b} = NULL; }}");
        }
        Line("}");
        Line("static int es_lib_open_bases(void)");
        Line("{");
        foreach (var (b, lib) in bases)
        {
            Line($"    if (({b} = (__typeof__({b}))OpenLibrary((CONST_STRPTR){LibCString(lib)}, 39)) == NULL) {{ es_lib_close_bases(); return 0; }}");
            if (interfaces)
                Line($"    if (({Os4Interface(b)} = (__typeof__({Os4Interface(b)}))GetInterface((struct Library *){b}, (CONST_STRPTR)\"main\", 1, NULL)) == NULL) {{ es_lib_close_bases(); return 0; }}");
        }
        Line("    return 1;");
        Line("}");
    }

    /// <summary>
    /// What gcc may call for a struct copy or clear when no C library is linked. AROS and AmigaOS 4 (gcc 9 and 11): the loops must not be
    /// turned back into calls of the very functions they are (-ftree-loop-distribute-patterns, on at -O2 since gcc 10).
    /// </summary>
    private static readonly string[] LibraryMemoryFunctions =
    {
        "/* What gcc may call for a struct copy or clear (no C library is linked); their loops are not turned into calls of themselves. */",
        "#define ES_LIB_NOLOOPCALL __attribute__((optimize(\"no-tree-loop-distribute-patterns\")))",
        "ES_LIB_NOLOOPCALL void *memcpy(void *d, const void *s, size_t n) { char *a = (char *)d; const char *b = (const char *)s; while (n--) *a++ = *b++; return d; }",
        "ES_LIB_NOLOOPCALL void *memmove(void *d, const void *s, size_t n)",
        "{",
        "    char *a = (char *)d; const char *b = (const char *)s;",
        "    if (a < b) while (n--) *a++ = *b++; else { a += n; b += n; while (n--) *--a = *--b; }",
        "    return d;",
        "}",
        "ES_LIB_NOLOOPCALL void *memset(void *d, int c, size_t n) { char *a = (char *)d; while (n--) *a++ = (char)c; return d; }",
        "ES_LIB_NOLOOPCALL int memcmp(const void *x, const void *y, size_t n) { const unsigned char *a = x, *b = y; for (; n--; a++, b++) if (*a != *b) return *a - *b; return 0; }",
    };

    /// <summary>The opener's memory as an exec pool (AROS; AmigaOS 4 makes its pool with AllocSysObject), and the fatal-error stop.</summary>
    private static readonly string[] LibraryPoolAllocation =
    {
        "static __attribute__((unused)) void *es_lib_alloc(size_t n)",
        "{",
        "    uint32_t *p = (uint32_t *)AllocPooled(es_d->es_heap, (ULONG)n + 8);   /* 8 bytes in front: the size, and 8-byte alignment */",
        "    if (p == NULL) return NULL;",
        "    p[0] = (uint32_t)n + 8;",
        "    __builtin_memset(p + 2, 0, n);",
        "    return p + 2;",
        "}",
        "static __attribute__((unused)) void es_lib_free(void *q)",
        "{",
        "    if (q == NULL) return;",
        "    uint32_t *p = (uint32_t *)q - 2;",
        "    FreePooled(es_d->es_heap, p, p[0]);",
        "}",
        "/* A fatal error of the E# runtime (out of memory, an index out of range with --debug) in library code: there is no program to end, so",
        "   a recoverable alert, then the calling task waits for ever. */",
        "static __attribute__((unused)) void es_lib_fatal(void) { Alert(0x000100E5UL); Wait(0); for (;;) { } }",
    };

    /// <summary>
    /// The AROS .library (x86-64 and i386: the same C, the AROS_LH macros of each SDK pass the base as that CPU's AROS ABI does). The loader (LDDemon) finds the C struct Resident anywhere in the loaded file; RTF_AUTOINIT makes the base
    /// from a table of plain function pointers (AROS's jump table holds addresses, LIB_VECTSIZE bytes each, LVO 1 Open, 2 Close, 3 Expunge,
    /// 4 reserved, 5 the first function). Every function is written with the AROS_LH and AROS_UFH macros of aros/libcall.h and aros/asmcall.h,
    /// so the base reaches it as the AROS ABI passes it (on x86-64 an ordinary argument after the others, on i386 in eax: regparm(1)). As on m68k, each opener gets a copy
    /// of the base with its data block after it, and r15 (i386: esi) points at that block while library code runs.
    /// </summary>
    private void EmitArosLibrary(AmigaLibraryOptions o, List<(string Base, string Library)> bases)
    {
        var plan = AmigaLibrary!;
        foreach (var l in new[]
        {
            IsDefined("I386") ? "#if defined(__AROS__) && defined(__i386__)" : "#if defined(__AROS__) && defined(__x86_64__)",
            "/* ---- The library on AROS: its Resident, init, open, close, expunge and the vectors' entries (AROS_LH: the base comes as the AROS ABI",
            "   passes it). Our own code: no C startup is linked. */",
            "#include <exec/types.h>",
            "#include <exec/libraries.h>",
            "#include <exec/execbase.h>",
            "#include <exec/memory.h>",
            "#include <exec/nodes.h>",
            "#include <exec/resident.h>",
            "#include <aros/libcall.h>",
            "#include <aros/asmcall.h>",
            "#include <proto/exec.h>",
            "struct ExecBase *SysBase;",
        }) Line(l);
        foreach (var (b, _) in bases) Line($"__typeof__({b}) {b};   /* shared by every opener */");
        foreach (var l in new[]
        {
            "/* The library base: exec's struct Library, then ours. An opener's copy has its data block after it, at the head's size rounded up to 16.",
            "   The block is aligned as the copy is: AllocMem gives AROS_WORSTALIGN (16) and the copy sits NegSize bytes in, a multiple of",
            "   LIB_VECTSIZE (a pointer: 8 on x86-64, 4 on i386), so only pointer alignment is promised, which is all the data needs. */",
            "struct es_lib_head { struct Library lib; struct es_lib_head *master; BPTR seglist; IPTR size; };   /* size: an opener's allocation (lib_PosSize is a UWORD) */",
            "#define ES_LIB_HEAD_SIZE ((sizeof(struct es_lib_head) + 15) & ~(size_t)15)",
            "#define ES_LIB_DATA(b) ((void *)((char *)(b) + ES_LIB_HEAD_SIZE))",
            $"static const char es_lib_name[] __attribute__((used)) = {LibCString(o.Name)};",
            $"static const char es_lib_id[] __attribute__((used)) = {LibCString(o.IdString + "\r\n")};",
            $"static const char es_lib_version[] __attribute__((used)) = {LibCString("$VER: " + o.IdString)};",
        }) Line(l);
        EmitLibraryBases(bases, interfaces: false);
        foreach (var l in new[]
        {
            "static void es_lib_free_base(struct es_lib_head *b)",
            "{",
            "    FreeMem((char *)b - b->lib.lib_NegSize, b->size != 0 ? b->size : (IPTR)b->lib.lib_NegSize + b->lib.lib_PosSize);",
            "}",
            "/* InitResident (RTF_AUTOINIT, after MakeLibrary): the new base, the segment list and SysBase. */",
            "static AROS_UFH3(struct Library *, es_lib_init, AROS_UFHA(struct es_lib_head *, base, D0), AROS_UFHA(BPTR, seglist, A0), AROS_UFHA(struct ExecBase *, sys, A6))",
            "{",
            "    AROS_USERFUNC_INIT",
            "    SysBase = sys;",
            "    base->lib.lib_Node.ln_Type = NT_LIBRARY;",
            "    base->lib.lib_Node.ln_Name = (char *)es_lib_name;",
            "    base->lib.lib_Flags = LIBF_SUMUSED | LIBF_CHANGED;",
            $"    base->lib.lib_Version = {o.Version};",
            $"    base->lib.lib_Revision = {o.Revision};",
            "    base->lib.lib_IdString = (APTR)es_lib_id;",
            "    base->master = base;",
            "    base->seglist = seglist;",
            "    if (!es_lib_open_bases()) { es_lib_free_base(base); return NULL; }",
            "    return &base->lib;",
            "    AROS_USERFUNC_EXIT",
            "}",
            "/* Only when nobody has it open; else when the last opener closes. The base may be an opener's copy. */",
            "static BPTR es_lib_do_expunge(struct es_lib_head *base)",
            "{",
            "    base = base->master;",
            "    if (base->lib.lib_OpenCnt != 0) { base->lib.lib_Flags |= LIBF_DELEXP; return BNULL; }",
            "    BPTR seglist = base->seglist;",
            "    Remove(&base->lib.lib_Node);",
            "    es_lib_close_bases();",
            "    es_lib_free_base(base);",
            "    return seglist;",
            "}",
            "/* Expunge (LVO 3; its D0 argument is not used). */",
            "static AROS_LH1(BPTR, es_lib_expunge, AROS_LHA(struct Library *, es_extra, D0), struct es_lib_head *, base, 3, EsLib)",
            "{",
            "    AROS_LIBFUNC_INIT",
            "    (void)es_extra;",
            "    return es_lib_do_expunge(base);",
            "    AROS_LIBFUNC_EXIT",
            "}",
            "/* Open (LVO 1; the base in exec's list, under Forbid): a copy of the base for this opener, with its own data block. */",
            "static AROS_LH1(struct Library *, es_lib_open, AROS_LHA(ULONG, version, D0), struct es_lib_head *, base, 1, EsLib)",
            "{",
            "    AROS_LIBFUNC_INIT",
            "    (void)version;   /* exec has checked it against lib_Version */",
            "    /* Counted first: AllocMem can run low-memory handlers and a static constructor can break Forbid, and an",
            "       expunge then must see an opener and only mark LIBF_DELEXP, not free the code this runs in. */",
            "    base->lib.lib_OpenCnt++;",
            "    base->lib.lib_Flags &= ~LIBF_DELEXP;",
            "    IPTR neg = base->lib.lib_NegSize, pos = ES_LIB_HEAD_SIZE + ES_LIB_DATA_SIZE;",
            "    char *mem = (char *)AllocMem(neg + pos, MEMF_PUBLIC | MEMF_CLEAR);",
            "    if (mem == NULL) { base->lib.lib_OpenCnt--; return NULL; }   /* a pending expunge waits for the next try */",
            "    CopyMem((char *)base - neg, mem, neg + sizeof(struct es_lib_head));   /* the jump table (addresses) and the head */",
            "    struct es_lib_head *copy = (struct es_lib_head *)(mem + neg);",
            "    copy->lib.lib_PosSize = (UWORD)(pos < 65535 ? pos : 65535);",
            "    copy->size = neg + pos;",
            "    copy->lib.lib_OpenCnt = 1;",
            "    copy->master = base;",
            "    if (!es_lib_data_init(ES_LIB_DATA(copy))) { FreeMem(mem, neg + pos); base->lib.lib_OpenCnt--; return NULL; }   /* no memory pool: nothing else was made */",
            "    return &copy->lib;",
            "    AROS_LIBFUNC_EXIT",
            "}",
            "/* Close (LVO 2; the opener's copy): its data goes, then the copy; the last close does a pending expunge. */",
            "static AROS_LH0(BPTR, es_lib_close, struct es_lib_head *, copy, 2, EsLib)",
            "{",
            "    AROS_LIBFUNC_INIT",
            "    struct es_lib_head *base = copy->master;",
            "    if (copy == base) return BNULL;   /* not an opener's copy */",
            "    es_lib_data_fini(ES_LIB_DATA(copy));",
            "    es_lib_free_base(copy);",
            "    if (base->lib.lib_OpenCnt > 0) base->lib.lib_OpenCnt--;",
            "    if (base->lib.lib_OpenCnt == 0 && (base->lib.lib_Flags & LIBF_DELEXP)) return es_lib_do_expunge(base);",
            "    return BNULL;",
            "    AROS_LIBFUNC_EXIT",
            "}",
            "static AROS_LH0(IPTR, es_lib_reserved, struct es_lib_head *, base, 4, EsLib)",
            "{",
            "    AROS_LIBFUNC_INIT",
            "    (void)base;",
            "    return 0;",
            "    AROS_LIBFUNC_EXIT",
            "}",
        }) Line(l);
        Line("/* The vectors' entries (LVO 5 on): the arguments and the opener's base as AROS_LH receives them (the registers are those of the .fd file). */");
        var lvo = 5;
        foreach (var (m, regs, _) in plan.Functions)
        {
            var node = m.DeclaringSyntaxReferences.First().GetSyntax();
            var pars = string.Concat(m.Parameters.Select((p, i) => $"AROS_LHA(uintptr_t, {p.Name}, {regs[i].ToUpperInvariant()}), "));
            var args = string.Concat(m.Parameters.Select(p => $", ({CType(p.Type, node)}){p.Name}"));
            var call = $"es_lib_call_{m.Name}(ES_LIB_DATA(es_base){args})";
            Line($"static AROS_LH{m.Parameters.Length}({(m.ReturnsVoid ? "void" : "uintptr_t")}, es_lib_entry_{m.Name}, {pars}struct es_lib_head *, es_base, {lvo++}, EsLib)");
            Line("{");
            Line("    AROS_LIBFUNC_INIT");
            Line(m.ReturnsVoid ? $"    {call};" : $"    return (uintptr_t){call};");
            Line("    AROS_LIBFUNC_EXIT");
            Line("}");
        }
        Line("static const APTR es_lib_vectors[] =");
        Line("{");
        Line("    (APTR)AROS_SLIB_ENTRY(es_lib_open, EsLib, 1), (APTR)AROS_SLIB_ENTRY(es_lib_close, EsLib, 2), (APTR)AROS_SLIB_ENTRY(es_lib_expunge, EsLib, 3),");
        Line("    (APTR)AROS_SLIB_ENTRY(es_lib_reserved, EsLib, 4),");
        lvo = 5;
        foreach (var (m, _, _) in plan.Functions) Line($"    (APTR)AROS_SLIB_ENTRY(es_lib_entry_{m.Name}, EsLib, {lvo++}),");
        Line("    (APTR)-1,");
        Line("};");
        foreach (var l in new[]
        {
            "/* RTF_AUTOINIT: InitResident calls MakeLibrary with the base size, the vectors and no init struct, then es_lib_init. */",
            "static const IPTR es_lib_inittab[4] = { sizeof(struct es_lib_head), (IPTR)es_lib_vectors, 0, (IPTR)es_lib_init };",
            "static const struct Resident es_lib_romtag __attribute__((used)) =",
            "{",
            $"    RTC_MATCHWORD, &es_lib_romtag, (APTR)(&es_lib_romtag + 1), RTF_AUTOINIT, {o.Version}, NT_LIBRARY, 0,",
            "    (CONST_STRPTR)es_lib_name, (CONST_STRPTR)es_lib_id, (APTR)es_lib_inittab,",
            "};",
            "/* The opener's memory: an exec pool, so closing frees all of it at once. */",
            "static __attribute__((unused)) int es_lib_heap_init(void) { es_d->es_heap = CreatePool(MEMF_PUBLIC | MEMF_CLEAR, 4096, 1024); return es_d->es_heap != NULL; }",
            "static __attribute__((unused)) void es_lib_heap_fini(void) { if (es_d->es_heap != NULL) { DeletePool(es_d->es_heap); es_d->es_heap = NULL; } }",
        }) Line(l);
        foreach (var l in LibraryPoolAllocation) Line(l);
        foreach (var l in LibraryMemoryFunctions) Line(l);
    }

    /// <summary>
    /// The AmigaOS 4 .library: a struct Resident with RTF_NATIVE | RTF_AUTOINIT, whose CreateLibrary tags give the base size, the init
    /// function and two interfaces: the manager "__library" (Open, Close, Expunge) and "main", which holds the library functions after
    /// Obtain, Release, Expunge and Clone. "main" is private (IFLF_PRIVATE): each opener's GetInterface gets its own clone, made by Clone,
    /// with the opener's data in the clone's data area (MIT_DataSize, before the interface); DropInterface of the last reference expunges
    /// the clone (IFLF_CLONE_EXPUNGE), which frees the data. Every function gets the interface it was called through as Self, and r14 points
    /// at that opener's data while library code runs.
    /// </summary>
    private void EmitOs4Library(AmigaLibraryOptions o, List<(string Base, string Library)> bases)
    {
        var plan = AmigaLibrary!;
        foreach (var l in new[]
        {
            "#if defined(__amigaos4__)",
            "/* ---- The library on AmigaOS 4: its Resident, init, the manager interface (open, close, expunge) and the main interface, cloned per opener.",
            "   Our own code: no C startup and no libauto are linked. */",
            "#include <exec/types.h>",
            "#include <exec/libraries.h>",
            "#include <exec/interfaces.h>",
            "#include <exec/resident.h>",
            "#include <exec/exectags.h>",
            "#include <exec/execbase.h>",
            "#include <exec/memory.h>",
            "#include <exec/nodes.h>",
            "#include <proto/exec.h>",
            "struct ExecIFace *IExec;",
        }) Line(l);
        foreach (var (b, _) in bases)
        {
            Line($"__typeof__({b}) {b};   /* shared by every opener */");
            Line($"__typeof__({Os4Interface(b)}) {Os4Interface(b)};");
        }
        foreach (var l in new[]
        {
            "/* Run as a command: it is not one. */",
            "int32_t _start(void) { return -1; }",
            "/* The library base: exec's struct Library, then ours. */",
            "struct es_lib_head { struct Library lib; APTR seglist; };",
            "/* An opener's data: the data area of its clone of the main interface (MIT_DataSize bytes before the interface). */",
            "#define ES_IFACE_DATA(i) ((void *)((char *)(i) - ((struct Interface *)(i))->Data.NegativeSize))",
            $"static const char es_lib_name[] __attribute__((used)) = {LibCString(o.Name)};",
            $"static const char es_lib_id[] __attribute__((used)) = {LibCString(o.IdString + "\r\n")};",
            $"static const char es_lib_version[] __attribute__((used)) = {LibCString("$VER: " + o.IdString)};",
        }) Line(l);
        EmitLibraryBases(bases, interfaces: true);
        foreach (var l in new[]
        {
            "/* CreateLibrary (from the Resident's tags): the new base, the segment list and exec's interface. */",
            "static struct Library *es_lib_init(struct Library *lib, APTR seglist, struct Interface *exec)",
            "{",
            "    struct es_lib_head *base = (struct es_lib_head *)lib;",
            "    IExec = (struct ExecIFace *)exec;",
            "    (IExec->Obtain)();   /* interface methods take their interface (Self) implicitly */",
            "    lib->lib_Node.ln_Type = NT_LIBRARY;",
            "    lib->lib_Node.ln_Pri = 0;",
            "    lib->lib_Node.ln_Name = (char *)es_lib_name;",
            "    lib->lib_Flags = LIBF_SUMUSED | LIBF_CHANGED;",
            $"    lib->lib_Version = {o.Version};",
            $"    lib->lib_Revision = {o.Revision};",
            "    lib->lib_IdString = (APTR)es_lib_id;",
            "    base->seglist = seglist;",
            "    if (!es_lib_open_bases()) { (IExec->Release)(); return NULL; }",
            "    return lib;",
            "}",
            "static uint32 es_lib_obtain(struct Interface *self) { return ++self->Data.RefCount; }",
            "static uint32 es_lib_release(struct Interface *self) { return --self->Data.RefCount; }",
            "/* Only when nobody has it open; else when the last opener closes. */",
            "static APTR es_lib_do_expunge(struct es_lib_head *base)",
            "{",
            "    if (base->lib.lib_OpenCnt != 0) { base->lib.lib_Flags |= LIBF_DELEXP; return NULL; }",
            "    APTR seglist = base->seglist;",
            "    struct ExecIFace *exec = IExec;",
            "    Remove(&base->lib.lib_Node);",
            "    es_lib_close_bases();",
            "    DeleteLibrary(&base->lib);",
            "    (exec->Release)();",
            "    return seglist;",
            "}",
            "/* The manager interface: Open and Close count the openers (under Forbid: two tasks may open and close at the same time); each",
            "   opener's data comes with its clone of the main interface. */",
            "static struct Library *es_lib_open(struct LibraryManagerInterface *self, uint32 version)",
            "{",
            "    struct es_lib_head *base = (struct es_lib_head *)self->Data.LibBase;",
            "    (void)version;   /* exec has checked it against lib_Version */",
            "    Forbid();",
            "    base->lib.lib_OpenCnt++;",
            "    base->lib.lib_Flags &= ~LIBF_DELEXP;",
            "    Permit();",
            "    return &base->lib;",
            "}",
            "static APTR es_lib_close(struct LibraryManagerInterface *self)",
            "{",
            "    struct es_lib_head *base = (struct es_lib_head *)self->Data.LibBase;",
            "    APTR seglist = NULL;",
            "    Forbid();",
            "    if (base->lib.lib_OpenCnt > 0) base->lib.lib_OpenCnt--;",
            "    if (base->lib.lib_OpenCnt == 0 && (base->lib.lib_Flags & LIBF_DELEXP)) seglist = es_lib_do_expunge(base);",
            "    Permit();",
            "    return seglist;",
            "}",
            "static APTR es_lib_expunge(struct LibraryManagerInterface *self)",
            "{",
            "    Forbid();",
            "    APTR seglist = es_lib_do_expunge((struct es_lib_head *)self->Data.LibBase);",
            "    Permit();",
            "    return seglist;",
            "}",
            "static const APTR es_lib_manager_vectors[] =",
            "{",
            "    (APTR)es_lib_obtain, (APTR)es_lib_release, NULL, NULL, (APTR)es_lib_open, (APTR)es_lib_close, (APTR)es_lib_expunge, NULL, (APTR)-1,",
            "};",
            "static const struct TagItem es_lib_manager_tags[] =",
            "{",
            "    { MIT_Name, (Tag)\"__library\" }, { MIT_VectorTable, (Tag)es_lib_manager_vectors }, { MIT_Version, 1 }, { TAG_DONE, 0 },",
            "};",
            "static struct Interface *es_lib_clone(struct Interface *self);",
            "static APTR es_lib_iface_expunge(struct Interface *self);",
        }) Line(l);
        Line("/* The library functions: the interface they were called through (an opener's clone), then the arguments. */");
        foreach (var (m, _, offset) in plan.Functions)
        {
            var node = m.DeclaringSyntaxReferences.First().GetSyntax();
            var pars = string.Concat(m.Parameters.Select(p => $", uintptr_t {p.Name}"));
            var args = string.Concat(m.Parameters.Select(p => $", ({CType(p.Type, node)}){p.Name}"));
            var call = $"es_lib_call_{m.Name}(ES_IFACE_DATA(es_self){args})";
            Line($"static {(m.ReturnsVoid ? "void" : "uintptr_t")} es_lib_entry_{m.Name}(struct Interface *es_self{pars})   /* slot {Os4Slot(offset).ToString(CultureInfo.InvariantCulture)} */");
            Line(m.ReturnsVoid ? $"{{ {call}; }}" : $"{{ return (uintptr_t){call}; }}");
        }
        Line("static const APTR es_lib_main_vectors[] =");
        Line("{");
        Line("    (APTR)es_lib_obtain, (APTR)es_lib_release, (APTR)es_lib_iface_expunge, (APTR)es_lib_clone,");
        foreach (var (m, _, _) in plan.Functions) Line($"    (APTR)es_lib_entry_{m.Name},");
        Line("    (APTR)-1,");
        Line("};");
        foreach (var l in new[]
        {
            "static const struct TagItem es_lib_main_tags[] =",
            "{",
            "    { MIT_Name, (Tag)\"main\" }, { MIT_VectorTable, (Tag)es_lib_main_vectors }, { MIT_Version, 1 }, { MIT_Flags, IFLF_PRIVATE },",
            "    { MIT_DataSize, ES_LIB_DATA_SIZE }, { TAG_DONE, 0 },",
            "};",
            "static const struct TagItem es_lib_clone_tags[] =",
            "{",
            "    { MIT_Name, (Tag)\"main\" }, { MIT_VectorTable, (Tag)es_lib_main_vectors }, { MIT_Version, 1 }, { MIT_DataSize, ES_LIB_DATA_SIZE },",
            "    { TAG_DONE, 0 },",
            "};",
            "static const CONST_APTR es_lib_interfaces[] = { es_lib_manager_tags, es_lib_main_tags, NULL };",
            "static const struct TagItem es_lib_create_tags[] =",
            "{",
            "    { CLT_DataSize, sizeof(struct es_lib_head) }, { CLT_InitFunc, (Tag)es_lib_init }, { CLT_Interfaces, (Tag)es_lib_interfaces }, { TAG_DONE, 0 },",
            "};",
            "static const struct Resident es_lib_romtag __attribute__((used)) =",
            "{",
            $"    RTC_MATCHWORD, (struct Resident *)&es_lib_romtag, (APTR)(&es_lib_romtag + 1), RTF_NATIVE | RTF_AUTOINIT, {o.Version}, NT_LIBRARY, 0,",
            "    (CONST_STRPTR)es_lib_name, (CONST_STRPTR)es_lib_id, (APTR)es_lib_create_tags,",
            "};",
            "/* The main interface: an opener's clone, with its data; the clone goes (with the data) when its last reference is dropped.",
            "   IFLF_CLONED and IFLF_CLONE_EXPUNGE only once the data is set up: until then DeleteInterface (which calls Expunge) must not tear",
            "   down data that was never made, and our Expunge must not delete the clone a second time. */",
            "static struct Interface *es_lib_clone(struct Interface *self)",
            "{",
            "    struct Interface *c = MakeInterface(self->Data.LibBase, es_lib_clone_tags);",
            "    if (c == NULL) return NULL;",
            "    c->Data.Flags &= ~(uint32)(IFLF_CLONED | IFLF_CLONE_EXPUNGE);",
            "    if (c->Data.NegativeSize < ES_LIB_DATA_SIZE) { DeleteInterface(c); return NULL; }",
            "    __builtin_memset(ES_IFACE_DATA(c), 0, ES_LIB_DATA_SIZE);",
            "    if (!es_lib_data_init(ES_IFACE_DATA(c))) { DeleteInterface(c); return NULL; }",
            "    c->Data.Flags |= IFLF_CLONED | IFLF_CLONE_EXPUNGE;",
            "    return c;",
            "}",
            "static APTR es_lib_iface_expunge(struct Interface *self)",
            "{",
            "    if ((self->Data.Flags & IFLF_CLONED) == 0) return NULL;   /* the library's own main interface goes with the library */",
            "    self->Data.Flags &= ~(uint32)(IFLF_CLONED | IFLF_CLONE_EXPUNGE);   /* once: DeleteInterface calls Expunge too */",
            "    es_lib_data_fini(ES_IFACE_DATA(self));",
            "    DeleteInterface(self);",
            "    return NULL;",
            "}",
            "/* The opener's memory: an exec pool, so closing frees all of it at once. */",
            "static __attribute__((unused)) int es_lib_heap_init(void)",
            "{",
            "    es_d->es_heap = AllocSysObjectTags(ASOT_MEMPOOL, ASOPOOL_MFlags, MEMF_SHARED | MEMF_CLEAR, ASOPOOL_Puddle, 4096, ASOPOOL_Threshold, 1024, TAG_DONE);",
            "    return es_d->es_heap != NULL;",
            "}",
            "static __attribute__((unused)) void es_lib_heap_fini(void) { if (es_d->es_heap != NULL) { FreeSysObject(ASOT_MEMPOOL, es_d->es_heap); es_d->es_heap = NULL; } }",
        }) Line(l);
        foreach (var l in LibraryPoolAllocation) Line(l);
        foreach (var l in LibraryMemoryFunctions) Line(l);
    }

    /// <summary>
    /// The MorphOS .library. MorphOS runs 68k code in its emulation, and a library's jump table is shared by 68k and PowerPC callers: each
    /// 6-byte vector jumps to an entry that tells the emulation the function is native PowerPC code. The functions here are of the plain
    /// native kind that the SDK's own library code uses (the vector table starts with FUNCARRAY_32BIT_NATIVE; exec makes a TRAP_LIB entry for
    /// each): ordinary PowerPC functions with no C parameters, which read their arguments from the 68k register frame of the caller's
    /// emulation handle (REG_D0 ... REG_A6, the base in REG_A6) and return their result in r3, which goes to D0. So the .fd file's registers
    /// are the real interface, a 68k program can call the library too, and a PowerPC program calls it as the SDK's inline macros call any
    /// library (EmulCallDirectOS with the registers set). The Resident is a C struct with RTF_PPC (its init is a PowerPC function that gets
    /// the segment list and SysBase as arguments) and RTF_EXTENDED (the revision); the init makes the base with MakeLibrary and adds it. As on
    /// m68k, each opener gets a copy of the base (the jump table and the head) with its data block after it, and r14 points at that block
    /// while library code runs. Unlike m68k, the last Close does not do a pending expunge (see es_lib_close): the next memory flush does.
    /// </summary>
    private void EmitMorphOsLibrary(AmigaLibraryOptions o, List<(string Base, string Library)> bases)
    {
        var plan = AmigaLibrary!;
        foreach (var l in new[]
        {
            "#if defined(__MORPHOS__)",
            "/* ---- The library on MorphOS: its Resident, init, open, close, expunge and the vectors' entries, native PowerPC functions that take their",
            "   arguments from the caller's emulated 68k registers (REG_D0 ... REG_A6). Our own code: no C startup is linked. */",
            "#include <exec/types.h>",
            "#include <exec/libraries.h>",
            "#include <exec/execbase.h>",
            "#include <exec/memory.h>",
            "#include <exec/nodes.h>",
            "#include <exec/resident.h>",
            "#include <emul/emulregs.h>",
            "#include <proto/exec.h>",
            "struct ExecBase *SysBase;",
        }) Line(l);
        foreach (var (b, _) in bases) Line($"__typeof__({b}) {b};   /* shared by every opener */");
        foreach (var l in new[]
        {
            "/* Run as a command: it is not one (the link's entry symbol). */",
            "__attribute__((used)) int32_t __start(void) { return -1; }",
            "/* The library base: exec's struct Library, then ours. An opener's copy has its data block after it, at the head's size rounded up to 8,",
            "   and the copy is placed in its allocation so that the block is 8-byte aligned (mem: the allocation; NULL for the base MakeLibrary made). */",
            "struct es_lib_head { struct Library lib; struct es_lib_head *master; BPTR seglist; ULONG size; APTR mem; };",
            "#define ES_LIB_HEAD_SIZE ((sizeof(struct es_lib_head) + 7) & ~(size_t)7)",
            "#define ES_LIB_DATA(b) ((void *)((char *)(b) + ES_LIB_HEAD_SIZE))",
            $"static const char es_lib_name[] __attribute__((used)) = {LibCString(o.Name)};",
            $"static const char es_lib_id[] __attribute__((used)) = {LibCString(o.IdString + "\r\n")};",
            $"static const char es_lib_version[] __attribute__((used)) = {LibCString("$VER: " + o.IdString)};",
        }) Line(l);
        EmitLibraryBases(bases, interfaces: false);
        foreach (var l in new[]
        {
            "static void es_lib_free_base(struct es_lib_head *b)",
            "{",
            "    if (b->mem != NULL) FreeMem(b->mem, b->size);",
            "    else FreeMem((char *)b - b->lib.lib_NegSize, (ULONG)b->lib.lib_NegSize + b->lib.lib_PosSize);",
            "}",
            "/* Only when nobody has it open; else it is marked (LIBF_DELEXP) and goes at a later flush. The base may be an opener's copy. */",
            "static BPTR es_lib_do_expunge(struct es_lib_head *base)",
            "{",
            "    base = base->master;",
            "    if (base->lib.lib_OpenCnt != 0) { base->lib.lib_Flags |= LIBF_DELEXP; return 0; }",
            "    BPTR seglist = base->seglist;",
            "    Remove(&base->lib.lib_Node);",
            "    es_lib_close_bases();",
            "    es_lib_free_base(base);",
            "    return seglist;",
            "}",
            "/* Each function reads the base (REG_A6) and its arguments first: a system call it makes sets the same emulated registers. */",
            "/* Expunge (vector -18; the base in exec's list in REG_A6). */",
            "static BPTR es_lib_expunge(void)",
            "{",
            "    return es_lib_do_expunge((struct es_lib_head *)REG_A6);",
            "}",
            "/* Open (vector -6; the base in exec's list in REG_A6, under Forbid): a copy of the base for this opener, with its own data block. */",
            "static struct Library *es_lib_open(void)",
            "{",
            "    struct es_lib_head *base = (struct es_lib_head *)REG_A6;   /* REG_D0, the version, exec has checked against lib_Version */",
            "    /* Counted first: AllocMem can run low-memory handlers and a static constructor can break Forbid, and an",
            "       expunge then must see an opener and only mark LIBF_DELEXP, not free the code this runs in. */",
            "    base->lib.lib_OpenCnt++;",
            "    base->lib.lib_Flags &= ~LIBF_DELEXP;",
            "    ULONG neg = base->lib.lib_NegSize, pad = (8 - (neg & 7)) & 7, pos = ES_LIB_HEAD_SIZE + ES_LIB_DATA_SIZE;",
            "    char *mem = (char *)AllocMem(pad + neg + pos, MEMF_PUBLIC | MEMF_CLEAR);",
            "    if (mem == NULL) { base->lib.lib_OpenCnt--; return NULL; }   /* a pending expunge waits for the next try */",
            "    CopyMem((char *)base - neg, mem + pad, neg + sizeof(struct es_lib_head));   /* the jump table and the head */",
            "    CacheClearE(mem + pad, neg, CACRF_ClearI | CACRF_ClearD);   /* the jump table is 68k code to the emulation */",
            "    struct es_lib_head *copy = (struct es_lib_head *)(mem + pad + neg);",
            "    copy->lib.lib_PosSize = (UWORD)(pos < 65535 ? pos : 65535);",
            "    copy->size = pad + neg + pos;",
            "    copy->mem = mem;",
            "    copy->lib.lib_OpenCnt = 1;",
            "    copy->master = base;",
            "    if (!es_lib_data_init(ES_LIB_DATA(copy))) { FreeMem(mem, pad + neg + pos); base->lib.lib_OpenCnt--; return NULL; }   /* no memory pool: nothing else was made */",
            "    return &copy->lib;",
            "}",
            "/* Close (vector -12; the opener's copy in REG_A6): its data goes, then the copy. A pending expunge (LIBF_DELEXP) is not done here:",
            "   a base that Close removed from exec's list (Remove) and freed was still found by name afterwards on MorphOS 3.21 (found by running",
            "   it; CloseLibrary was given the opener's copy, not the base), and the next OpenLibrary crashed. The library stays, marked, until",
            "   exec's next memory flush calls Expunge on the base: that path frees it and leaves nothing behind. */",
            "static BPTR es_lib_close(void)",
            "{",
            "    struct es_lib_head *copy = (struct es_lib_head *)REG_A6;",
            "    struct es_lib_head *base = copy->master;",
            "    if (copy == base) return 0;   /* not an opener's copy */",
            "    es_lib_data_fini(ES_LIB_DATA(copy));",
            "    es_lib_free_base(copy);",
            "    if (base->lib.lib_OpenCnt > 0) base->lib.lib_OpenCnt--;",
            "    return 0;",
            "}",
            "static ULONG es_lib_reserved(void) { return 0; }",
        }) Line(l);
        Line("/* The vectors' entries: the opener's base in REG_A6 and the arguments in the registers of the .fd file, read before anything else. */");
        foreach (var (m, regs, offset) in plan.Functions)
        {
            var node = m.DeclaringSyntaxReferences.First().GetSyntax();
            var args = string.Concat(m.Parameters.Select(p => $", ({CType(p.Type, node)}){p.Name}"));
            var call = $"es_lib_call_{m.Name}(ES_LIB_DATA(es_base){args})";
            Line($"static {(m.ReturnsVoid ? "void" : "uintptr_t")} es_lib_entry_{m.Name}(void)   /* {offset.ToString(CultureInfo.InvariantCulture)} */");
            Line("{");
            Line("    struct es_lib_head *es_base = (struct es_lib_head *)REG_A6;");
            for (var i = 0; i < m.Parameters.Length; i++) Line($"    uintptr_t {m.Parameters[i].Name} = REG_{regs[i].ToUpperInvariant()};");
            Line(m.ReturnsVoid ? $"    {call};" : $"    return (uintptr_t){call};");
            Line("}");
        }
        Line("/* Native PowerPC functions (exec makes a TRAP_LIB entry for each): Open, Close, Expunge, the reserved vector, then the library's. */");
        Line("static const APTR es_lib_vectors[] =");
        Line("{");
        Line("    (APTR)FUNCARRAY_32BIT_NATIVE,");
        Line("    (APTR)es_lib_open, (APTR)es_lib_close, (APTR)es_lib_expunge, (APTR)es_lib_reserved,");
        foreach (var (m, _, _) in plan.Functions) Line($"    (APTR)es_lib_entry_{m.Name},");
        Line("    (APTR)-1,");
        Line("};");
        foreach (var l in new[]
        {
            "/* InitResident (RTF_PPC: a PowerPC function, called with the segment list and SysBase; no RTF_AUTOINIT): the base, added to exec's list. */",
            "static struct Library *es_lib_init(struct Library *es_unused, BPTR seglist, struct ExecBase *sys)",
            "{",
            "    (void)es_unused;",
            "    SysBase = sys;",
            "    struct es_lib_head *base = (struct es_lib_head *)MakeLibrary((APTR)es_lib_vectors, NULL, NULL, sizeof(struct es_lib_head), 0);",
            "    if (base == NULL) return NULL;",
            "    base->lib.lib_Node.ln_Type = NT_LIBRARY;",
            "    base->lib.lib_Node.ln_Name = (char *)es_lib_name;",
            "    base->lib.lib_Flags = LIBF_SUMUSED | LIBF_CHANGED;",
            $"    base->lib.lib_Version = {o.Version};",
            $"    base->lib.lib_Revision = {o.Revision};",
            "    base->lib.lib_IdString = (APTR)es_lib_id;",
            "    base->master = base;",
            "    base->seglist = seglist;",
            "    base->size = 0;",
            "    base->mem = NULL;",
            "    if (!es_lib_open_bases()) { es_lib_free_base(base); return NULL; }",
            "    AddLibrary(&base->lib);",
            "    return &base->lib;",
            "}",
            "static struct Resident es_lib_romtag __attribute__((used)) =",
            "{",
            $"    RTC_MATCHWORD, &es_lib_romtag, &es_lib_romtag + 1, RTF_PPC | RTF_EXTENDED, {o.Version}, NT_LIBRARY, 0,",
            $"    (char *)es_lib_name, (char *)es_lib_id, (APTR)es_lib_init, {o.Revision}, NULL,",
            "};",
            "/* The opener's memory: an exec pool, so closing frees all of it at once. */",
            "static __attribute__((unused)) int es_lib_heap_init(void) { es_d->es_heap = CreatePool(MEMF_PUBLIC | MEMF_CLEAR, 4096, 1024); return es_d->es_heap != NULL; }",
            "static __attribute__((unused)) void es_lib_heap_fini(void) { if (es_d->es_heap != NULL) { DeletePool(es_d->es_heap); es_d->es_heap = NULL; } }",
        }) Line(l);
        foreach (var l in LibraryPoolAllocation) Line(l);
        foreach (var l in LibraryMemoryFunctions) Line(l);
    }

    /// <summary>The slot of a library function in an AmigaOS 4 main interface: after Obtain, Release, Expunge and Clone (vector -30: slot 4).</summary>
    internal static int Os4Slot(int offset) => 4 + (AmigaLibraries.FirstOffset - offset) / 6;

    /// <summary>The AROS LVO of a library function (vector -30: LVO 5).</summary>
    internal static int ArosLvo(int offset) => -offset / 6;

    /// <summary>The host tests' part of a library's C: the opener's memory as calloc blocks.</summary>
    private static readonly string[] HostLibraryLines =
    {
            "#else",
            "/* Not m68k (the host tests): the opener's memory is a list of calloc blocks, freed when the opener closes. */",
            "#include <stdlib.h>",
            "struct es_lib_block { struct es_lib_block *next, *prev; uint64_t align; };",
            "static __attribute__((unused)) int es_lib_heap_init(void) { es_d->es_heap = NULL; return 1; }",
            "static __attribute__((unused)) void *es_lib_alloc(size_t n)",
            "{",
            "    struct es_lib_block *b = (struct es_lib_block *)calloc(1, sizeof *b + n);",
            "    if (b == NULL) return NULL;",
            "    b->next = (struct es_lib_block *)es_d->es_heap;",
            "    if (b->next != NULL) b->next->prev = b;",
            "    es_d->es_heap = b;",
            "    return b + 1;",
            "}",
            "static __attribute__((unused)) void es_lib_free(void *q)",
            "{",
            "    if (q == NULL) return;",
            "    struct es_lib_block *b = (struct es_lib_block *)q - 1;",
            "    if (b->prev != NULL) b->prev->next = b->next; else es_d->es_heap = b->next;",
            "    if (b->next != NULL) b->next->prev = b->prev;",
            "    free(b);",
            "}",
            "static __attribute__((unused)) void es_lib_heap_fini(void)",
            "{",
            "    struct es_lib_block *b = (struct es_lib_block *)es_d->es_heap;",
            "    while (b != NULL) { struct es_lib_block *n = b->next; free(b); b = n; }",
            "    es_d->es_heap = NULL;",
            "}",
            "static __attribute__((unused)) void es_lib_fatal(void) { abort(); }",
            "#endif",
    };

    /// <summary>The start of a library's C: on m68k the first code of the file returns -1 (a library run as a command), and the RomTag follows at once.</summary>
    private string LibraryRomTag()
    {
        if (LibOs != "m68k") return "";   // AROS and AmigaOS 4: a C struct Resident, which their loaders find anywhere in the file
        var o = AmigaLibrary!.Options;
        // ramlib (Kickstart 3.1) found no RomTag 470 bytes into the hunk, but finds one right after the first two instructions; top-level asm comes
        // before the functions in gcc's output, and this file is the first object of the link (no C startup), so the hunk starts with it.
        return string.Join("\n",
            "#if defined(__mc68000__)",
            "__asm__(\".text\\n\"",
            "        \"\\t.globl _es_lib_start\\n\"",
            "        \"_es_lib_start:\\n\"",
            "        \"\\tmoveq #-1,d0\\n\"",
            "        \"\\trts\\n\"",
            "        \"_es_lib_romtag:\\n\"",
            "        \"\\t.word 0x4afc\\n\"                 /* RTC_MATCHWORD */",
            "        \"\\t.long _es_lib_romtag\\n\"         /* rt_MatchTag */",
            "        \"\\t.long _es_lib_romtag_end\\n\"     /* rt_EndSkip */",
            $"        \"\\t.byte 0x80,{o.Version},9,0\\n\"   /* RTF_AUTOINIT, rt_Version, NT_LIBRARY, rt_Pri */",
            "        \"\\t.long _es_lib_name\\n\"",
            "        \"\\t.long _es_lib_id\\n\"",
            "        \"\\t.long _es_lib_inittab\\n\"",
            "        \"_es_lib_romtag_end:\\n\");",
            "#endif",
            "");
    }

    /// <summary>
    /// A [LibraryCall] on AROS (x86-64, i386) and AmigaOS 4. AROS: through the jump table with AROS_LC (LVO 5 for vector -30), the base as the
    /// AROS ABI passes it. AmigaOS 4: the first argument is the opener's main interface; the call goes through its function table (slot 4
    /// for vector -30, after Obtain, Release, Expunge and Clone) with the interface as Self. Every argument and the result travel as a
    /// uintptr_t, as the library's entries take and give them.
    /// </summary>
    private void EmitLibraryCallThroughTable(IMethodSymbol m, string[] regs, int offset, SyntaxNode node)
    {
        var self = m.Parameters[0].Name;
        var args = m.Parameters.Skip(1).ToList();
        string Cast(string call) => m.ReturnsVoid ? call + ";" : $"return ({CType(m.ReturnType, node)}){call};";
        Line(Prototype(m));
        Line("{");
        _indent++;
        if (LibOs == "aros")
        {
            _headers.Add("aros/libcall.h");
            var lca = string.Concat(args.Select((p, i) => $"AROS_LCA(uintptr_t, (uintptr_t)({p.Name}), {regs[i].ToUpperInvariant()}), "));
            Line(Cast($"AROS_LC{args.Count}({(m.ReturnsVoid ? "void" : "uintptr_t")}, es_lib_vector, {lca}void *, {self}, {ArosLvo(offset).ToString(CultureInfo.InvariantCulture)}, EsLib)"));
        }
        else
        {
            _headers.Add("exec/interfaces.h");
            Line($"typedef {(m.ReturnsVoid ? "void" : "uintptr_t")} (*es_fn)(void *{string.Concat(args.Select(_ => ", uintptr_t"))});");
            Line($"void **es_v = (void **)((char *){self} + sizeof(struct InterfaceData));   /* the function table after the interface's data */");
            Line(Cast($"((es_fn)es_v[{Os4Slot(offset).ToString(CultureInfo.InvariantCulture)}])({self}{string.Concat(args.Select(p => $", (uintptr_t)({p.Name})"))})"));
        }
        _indent--;
        Line("}");
        Line("");
    }

    /// <summary>
    /// A [LibraryCall] on MorphOS, as the SDK's inline macros call any library from PowerPC code: the arguments go into the emulated 68k
    /// registers of the .fd file and the base into a6 (the caller's emulation handle, REG_D0 ... REG_A6), then EmulCallDirectOS with the
    /// vector offset runs the function the vector leads to (native PowerPC in an E# .library), whose result comes back from D0.
    /// </summary>
    private void EmitMorphOsLibraryCall(IMethodSymbol m, string[] regs, int offset, SyntaxNode node)
    {
        _headers.Add("emul/emulregs.h");
        Line(Prototype(m));
        Line("{");
        _indent++;
        for (var i = 0; i < regs.Length; i++) Line($"REG_{regs[i].ToUpperInvariant()} = (ULONG)(uintptr_t)({m.Parameters[i + 1].Name});");
        Line($"REG_A6 = (ULONG)(uintptr_t){m.Parameters[0].Name};");
        var call = $"(*MyEmulHandle->EmulCallDirectOS)({offset.ToString(CultureInfo.InvariantCulture)})";
        Line(m.ReturnsVoid ? $"(void){call};" : $"return ({CType(m.ReturnType, node)}){call};");
        _indent--;
        Line("}");
        Line("");
    }

    // ------------------------------------------------------------------ program side: [LibraryCall]

    /// <summary>A [LibraryCall] extern (the bindings of an E# .library): a C function that calls the vector with the base from its first argument.</summary>
    private void EmitLibraryCall(IMethodSymbol m)
    {
        var node = m.DeclaringSyntaxReferences.First().GetSyntax();
        var a = GetAttribute(m, "LibraryCallAttribute")!;
        var display = m.ContainingType.Name + "." + m.Name;
        void Bad(string why) => _diagnostics.Add(Diagnostic.Create(Descriptors.LibraryCallForm, m.Locations[0], display, why));
        if (a.ConstructorArguments.Length != 2 || a.ConstructorArguments[0].Value is not int offset || a.ConstructorArguments[1].Value is not string regText)
        {
            Bad("the attribute needs a vector offset and a register list");
            return;
        }
        if (!m.IsStatic || !m.IsExtern) { Bad("it must be static extern (the call is its body)"); return; }
        if (offset > AmigaLibraries.FirstOffset || offset % 6 != 0) { Bad($"the vector offset {offset} must be -30 or less, in steps of 6"); return; }
        if (m.Parameters.Length == 0 || m.Parameters[0].Type is not IPointerTypeSymbol || m.Parameters.Any(p => p.RefKind != RefKind.None))
        {
            Bad("its first parameter must be the library base (a pointer), and no parameter may be ref, out or in");
            return;
        }
        var regs = regText.Length == 0 ? Array.Empty<string>() : regText.Split(',').Select(r => r.Trim().ToLowerInvariant()).ToArray();
        if (regs.Length != m.Parameters.Length - 1) { Bad($"it names {regs.Length} registers for {m.Parameters.Length - 1} arguments after the base"); return; }
        var valid = new HashSet<string>(Enumerable.Range(0, 8).Select(i => "d" + i).Concat(Enumerable.Range(0, 6).Select(i => "a" + i)));
        if (regs.FirstOrDefault(r => !valid.Contains(r)) is { } badReg) { Bad($"'{badReg}' is not an argument register (d0-d7, a0-a5)"); return; }
        if (regs.Distinct().Count() != regs.Length) { Bad("a register is named twice"); return; }
        foreach (var p in m.Parameters.Skip(1).Append(null))
        {
            var t = p?.Type ?? (m.ReturnsVoid ? null : m.ReturnType);
            if (t == null) continue;
            if (!(t is IPointerTypeSymbol || t.SpecialType is SpecialType.System_String or SpecialType.System_Boolean or SpecialType.System_SByte or SpecialType.System_Byte
                    or SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_IntPtr
                    or SpecialType.System_UIntPtr or SpecialType.System_Char))
            {
                Bad($"{(p == null ? "the result" : "parameter '" + p.Name + "'")} has type '{t.ToDisplayString()}'; a register holds numbers up to 32 bits, bool, string and pointers");
                return;
            }
        }
        if (LibOs == "aros" || LibOs == "os4")
        {
            EmitLibraryCallThroughTable(m, regs, offset, node);
            return;
        }
        if (LibOs == "morphos")
        {
            EmitMorphOsLibraryCall(m, regs, offset, node);
            return;
        }
        if (!IsDefined("M68K"))
        {
            Unsupported(node, $"[LibraryCall] '{display}' on this target (an E# .library is called on m68k, AROS, AmigaOS 4 and MorphOS)");
            return;
        }
        Line(Prototype(m));
        Line("{");
        _indent++;
        Line($"register void *es_a6 __asm(\"a6\") = (void *){m.Parameters[0].Name};");
        var scratch = new[] { "d0", "d1", "a0", "a1" };
        for (var i = 0; i < regs.Length; i++) Line($"register uintptr_t es_{regs[i]} __asm(\"{regs[i]}\") = (uintptr_t)({m.Parameters[i + 1].Name});");
        foreach (var s in scratch.Where(s => !regs.Contains(s))) Line($"register uintptr_t es_{s} __asm(\"{s}\");");
        var outputs = scratch.Select(s => (regs.Contains(s) ? "\"+r\"" : "\"=r\"") + $"(es_{s})");
        var inputs = regs.Where(r => !scratch.Contains(r)).Select(r => $"\"r\"(es_{r})").Prepend("\"r\"(es_a6)");
        Line($"__asm volatile(\"jsr {offset.ToString(CultureInfo.InvariantCulture)}(%%a6)\" : {string.Join(", ", outputs)} : {string.Join(", ", inputs)} : \"memory\", \"cc\");");
        if (!m.ReturnsVoid) Line($"return ({CType(m.ReturnType, node)})es_d0;");
        else Line("(void)es_d0;");
        _indent--;
        Line("}");
        Line("");
    }
}
