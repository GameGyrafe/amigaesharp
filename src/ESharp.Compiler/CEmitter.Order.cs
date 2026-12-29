using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace ESharp.Compiler;

/// <summary>
/// Issue #181: C# evaluates the arguments of a call, the receiver before them, the operands of a binary operator, the target of an
/// assignment before its value and the elements of an initializer from left to right. C leaves most of these orders unspecified, so
/// <c>M(Next(), Next())</c> gave 21 in C where dotnet gives 12. Where two or more operands of one construct run code of the program, or
/// one runs code and another reads state that code can change, the ones that must come first go into temporaries in C# order (a
/// statement expression, or statements before a declaration), and the construct is then emitted as before with those temporaries in
/// their place. An operand that runs no code and reads nothing the code can change (a constant, a local the code does not name, a field
/// nothing writes outside constructors) keeps the direct form, so most of the generated C does not change.
/// </summary>
internal sealed partial class CEmitter
{
    /// <summary>What evaluating an operand does: nothing that can change (a constant, a local the other operands do not touch), reads
    /// state code can change (a field that is written, an array element), or runs code of the program (a call, an assignment, ...).</summary>
    private enum Ev { Stable, State, Code }

    private enum OperandKind { Value, Argument, ReceiverAddress, Formatted }

    /// <summary>One operand of a construct, in C# evaluation order: a value (Expr), a call argument (Argument, with ref/out as the
    /// address), the address a struct instance method is called on (ReceiverOf), or where an interpolated string or a string
    /// concatenation is formatted (Formatted: its holes are the operands from First up to it; it is never put in a temporary).</summary>
    private sealed record Operand(ExpressionSyntax Expr, OperandKind Kind, ArgumentSyntax? Arg = null, IMethodSymbol? Method = null, SyntaxNode? At = null, string? Name = null, int First = -1);

    /// <summary>The temporaries of one ordered construct: their declarations in order, and the overrides to drop afterwards.</summary>
    private sealed class Spills
    {
        public readonly StringBuilder Pre = new();
        public readonly StringBuilder Post = new();
        public readonly List<Action> Undo = new();
        public void Done() { foreach (var u in Undo) u(); Undo.Clear(); }
    }

    private readonly Dictionary<ExpressionSyntax, string> _exprOverride = new();
    private readonly Dictionary<ExpressionSyntax, string> _recvOverride = new();
    private readonly HashSet<SyntaxNode> _ordered = new();

    private static Ev Max(Ev a, Ev b) => a > b ? a : b;

    private bool IsOverridden(ExpressionSyntax e) =>
        _exprOverride.ContainsKey(e) || _recvOverride.ContainsKey(Strip(e)) || e.Parent is ArgumentSyntax a && _argOverride.ContainsKey(a);

    // ------------------------------------------------------------------ classification

    /// <summary>Whether evaluating <paramref name="e"/> runs code of the program (first pass: no other operands needed).</summary>
    private bool OrderRunsCode(ExpressionSyntax e) => !IsOverridden(e) && Classify(e, null) == Ev.Code;

    private Ev Classify(ExpressionSyntax e, HashSet<ISymbol>? touched)
    {
        if (IsOverridden(e)) return Ev.Stable;
        if (Model(e).GetConversion(e).IsUserDefined) return Ev.Code;
        var s = Strip(e);
        if (!ReferenceEquals(s, e) && Model(s).GetConversion(s).IsUserDefined) return Ev.Code;
        if (Model(s).GetSymbolInfo(s).Symbol is INamespaceOrTypeSymbol) return Ev.Stable;
        if (PointerAccess(s, touched, address: false) is { } pk) return pk;
        var op = Model(s).GetOperation(s);
        return op == null ? Ev.Code : Cls(op, touched);
    }

    /// <summary>p[i] and *p on a pointer (no operation of their own in Roslyn): they read memory; their place is where p points.</summary>
    private Ev? PointerAccess(ExpressionSyntax s, HashSet<ISymbol>? touched, bool address)
    {
        switch (s)
        {
            case ElementAccessExpressionSyntax { ArgumentList.Arguments.Count: 1 } ea when Model(ea.Expression).GetTypeInfo(ea.Expression).Type is IPointerTypeSymbol:
                return Max(address ? Ev.Stable : Ev.State, Max(Classify(ea.Expression, touched), Classify(ea.ArgumentList.Arguments[0].Expression, touched)));
            case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PointerIndirectionExpression } pi:
                return Max(address ? Ev.Stable : Ev.State, Classify(pi.Operand, touched));
        }
        return null;
    }

    private Ev Cls(IOperation op, HashSet<ISymbol>? touched)
    {
        if (op.Syntax is ExpressionSyntax se && IsOverridden(se)) return Ev.Stable;
        switch (op)
        {
            case ILiteralOperation or IDefaultValueOperation or ITypeOfOperation or ISizeOfOperation or IInstanceReferenceOperation or IAnonymousFunctionOperation:
                return Ev.Stable;
            case IMethodReferenceOperation mr:
                return mr.Instance == null ? Ev.Stable : Cls(mr.Instance, touched);
            case IDelegateCreationOperation dc:
                return Cls(dc.Target, touched);
            case ILocalReferenceOperation l:
                return VariableKind(l.Local, l.Local.RefKind, l.Local.Type, touched);
            case IParameterReferenceOperation p:
                return VariableKind(p.Parameter, p.Parameter.RefKind, p.Parameter.Type, touched);
            case IFieldReferenceOperation f:
                if (f.Field.IsConst) return Ev.Stable;
                if (f.Field.IsVolatile) return Max(Ev.State, InstanceKind(f.Instance, f.Syntax, touched));
                return LocalStructMember(f.Instance, touched) ?? Max(InstanceKind(f.Instance, f.Syntax, touched), MemberKind(f.Field, f.Field.Type, false, touched));
            case IPropertyReferenceOperation p when IsAutoProperty(p.Property) && p.Arguments.Length == 0:
                return LocalStructMember(p.Instance, touched) ?? Max(InstanceKind(p.Instance, p.Syntax, touched), MemberKind(p.Property, p.Property.Type, false, touched));
            case IPropertyReferenceOperation { Property.Name: "Length", Instance: { } li } len
                when len.Property.ContainingType.SpecialType == SpecialType.System_String || li.Type is IArrayTypeSymbol || IsSpan(len.Property.ContainingType):
                return Cls(li, touched);   // a string cannot change; an array's length is fixed; a span's is part of its value
            case IInvocationOperation { TargetMethod: { ContainingType.Name: "Cast", Name: "StringToPtr" or "PtrToString" or "ObjectToPtr" or "PtrToObject" } cm } cast
                when cm.ContainingNamespace?.ToDisplayString() == "ESharp.Platform" && cast.Arguments.Length == 1:
                return Cls(cast.Arguments[0].Value, touched);   // a reinterpreting cast in C
            case IAddressOfOperation ao:
                return ClsAddress(ao.Reference, touched);
            case IArrayElementReferenceOperation a:
            {
                var k = Max(Ev.State, Cls(a.ArrayReference, touched));
                foreach (var i in a.Indices) k = Max(k, Cls(i, touched));
                return k;
            }
            case IPropertyReferenceOperation { Property.IsIndexer: true } sp when IsSpan(sp.Property.ContainingType) && sp.Instance != null:
            {
                // span[i] is plain C indexing (sp.ptr[i]): it reads the element.
                var k = Max(Ev.State, Cls(sp.Instance, touched));
                foreach (var i in sp.Arguments) k = Max(k, Cls(i.Value, touched));
                return k;
            }
            case IBinaryOperation b when b.OperatorMethod == null:
                return Max(Cls(b.LeftOperand, touched), Cls(b.RightOperand, touched));
            case IUnaryOperation u when u.OperatorMethod == null:
                return Cls(u.Operand, touched);
            case IConversionOperation c when c.OperatorMethod == null:
                return Cls(c.Operand, touched);
            case IParenthesizedOperation p:
                return Cls(p.Operand, touched);
            case IConditionalOperation c:
                return Max(Cls(c.Condition, touched), Max(Cls(c.WhenTrue, touched), c.WhenFalse == null ? Ev.Stable : Cls(c.WhenFalse, touched)));
            case ICoalesceOperation c:
                return Max(Cls(c.Value, touched), Cls(c.WhenNull, touched));
            case IInterpolatedStringOperation s:
            {
                // Formatting runs no code of the program (it fills a static buffer): it reads its holes.
                var k = Ev.Stable;
                foreach (var part in s.Parts)
                    if (part is IInterpolationOperation i)
                    {
                        k = Max(k, Cls(i.Expression, touched));
                        if (i.Alignment != null) k = Max(k, Cls(i.Alignment, touched));
                    }
                return k;
            }
            default:
                return op.Syntax is ExpressionSyntax ps && PointerAccess(ps, touched, address: false) is { } pk ? pk : Ev.Code;
        }
    }

    /// <summary>The object a field is read from: none (static), this, a value, or the pointer of p->f.</summary>
    private Ev InstanceKind(IOperation? instance, SyntaxNode syntax, HashSet<ISymbol>? touched)
    {
        if (instance == null) return Ev.Stable;
        if (syntax is MemberAccessExpressionSyntax { RawKind: (int)SyntaxKind.PointerMemberAccessExpression } pm)
            return Max(Ev.State, Classify(pm.Expression, touched));   // p->f reads memory p points at
        return Cls(instance, touched);
    }

    /// <summary>A field of a struct held in a local or parameter (by value, through a path of struct fields): only code that writes
    /// that variable can change it, so it is as stable as the variable.</summary>
    private Ev? LocalStructMember(IOperation? instance, HashSet<ISymbol>? touched)
    {
        for (var x = instance; x != null && x.Type is { IsValueType: true }; )
            switch (x)
            {
                case ILocalReferenceOperation or IParameterReferenceOperation:
                    return Cls(x, touched);
                case IFieldReferenceOperation { Field.IsVolatile: false } inner:
                    x = inner.Instance;
                    continue;
                default:
                    return null;
            }
        return null;
    }

    /// <summary>A local or parameter: a ref (the place it points at can change), one a closure captures or whose address is kept, or one
    /// the code-running operands name, reads state; any other cannot change while the other operands run.</summary>
    private Ev VariableKind(ISymbol sym, RefKind refKind, ITypeSymbol type, HashSet<ISymbol>? touched)
    {
        if (type is IArrayTypeSymbol) return Ev.Stable;   // a fixed C array: the variable is its storage
        if (refKind != RefKind.None || touched == null) return Ev.State;
        if (touched.Contains(sym) || CapturedOrAliased(sym)) return Ev.State;
        return Ev.Stable;
    }

    /// <summary>A field or auto-property: state unless nothing writes it outside the constructors of its own object and the
    /// code-running operands do not name it.</summary>
    private Ev MemberKind(ISymbol sym, ITypeSymbol type, bool isVolatile, HashSet<ISymbol>? touched)
    {
        if (type is IArrayTypeSymbol) return Ev.Stable;   // a fixed C array: the field is its storage (its elements are read as state)
        if (isVolatile || touched == null || touched.Contains(sym)) return Ev.State;
        return WrittenMembers().Contains(sym.OriginalDefinition) ? Ev.State : Ev.Stable;
    }

    /// <summary>Where <paramref name="e"/> lives, for a struct receiver or an assignment target: a local, this or a static field is a
    /// fixed place; a field of a struct is where that struct is; a field of an object is where that object reference points.</summary>
    private Ev ClassifyAddress(ExpressionSyntax e, HashSet<ISymbol>? touched)
    {
        if (IsOverridden(e)) return Ev.Stable;
        var s = Strip(e);
        if (s is ThisExpressionSyntax or BaseExpressionSyntax) return Ev.Stable;
        if (PointerAccess(s, touched, address: true) is { } pk) return pk;
        var op = Model(s).GetOperation(s);
        return op == null ? Ev.Code : ClsAddress(op, touched);
    }

    private Ev ClsAddress(IOperation op, HashSet<ISymbol>? touched)
    {
        switch (op)
        {
            case IInstanceReferenceOperation:
                return Ev.Stable;
            case ILocalReferenceOperation or IParameterReferenceOperation:
                return Ev.Stable;   // the variable, or for a ref the place it was bound to (a ref is not rebound inside an expression)
            case IFieldReferenceOperation f:
                if (f.Syntax is MemberAccessExpressionSyntax { RawKind: (int)SyntaxKind.PointerMemberAccessExpression } pm) return Classify(pm.Expression, touched);
                return f.Instance == null ? Ev.Stable : f.Instance.Type is { IsValueType: true } ? ClsAddress(f.Instance, touched) : Cls(f.Instance, touched);
            case IPropertyReferenceOperation p when IsAutoProperty(p.Property) && p.Arguments.Length == 0:
                return p.Instance == null ? Ev.Stable : p.Instance.Type is { IsValueType: true } ? ClsAddress(p.Instance, touched) : Cls(p.Instance, touched);
            case IArrayElementReferenceOperation a:
            {
                // An element is where its array is, at its index (a fixed C array: the variable or field is its storage).
                var k = Cls(a.ArrayReference, touched);
                foreach (var i in a.Indices) k = Max(k, Cls(i, touched));
                return k;
            }
            case IPropertyReferenceOperation { Property.IsIndexer: true } sp when IsSpan(sp.Property.ContainingType) && sp.Instance != null:
            {
                var k = Cls(sp.Instance, touched);   // the span's pointer, at its index
                foreach (var i in sp.Arguments) k = Max(k, Cls(i.Value, touched));
                return k;
            }
            case IParenthesizedOperation p:
                return ClsAddress(p.Operand, touched);
            default:
                return op.Syntax is ExpressionSyntax ps && PointerAccess(ps, touched, address: true) is { } pk ? pk : Cls(op, touched);
        }
    }

    /// <summary>Every local, parameter, field and auto-property the code-running operands write (an assignment, ++/--, a ref or out
    /// argument, a mutating call on a struct): they change it while they run. A local is changed by nothing else (unless captured or
    /// aliased, see <see cref="CapturedOrAliased"/>).</summary>
    private HashSet<ISymbol> Touched(IEnumerable<ExpressionSyntax> code)
    {
        var set = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var c in code)
            foreach (var n in c.DescendantNodesAndSelf().OfType<SimpleNameSyntax>())
                if (Model(n).GetSymbolInfo(n).Symbol is ILocalSymbol or IParameterSymbol or IFieldSymbol or IPropertySymbol && Model(n).GetSymbolInfo(n).Symbol is { } s
                    && WrittenThrough(n))
                {
                    set.Add(s);
                    set.Add(s.OriginalDefinition);
                }
        return set;
    }

    // ------------------------------------------------------------------ what code can change

    private HashSet<ISymbol>? _writtenMembers;

    /// <summary>
    /// The fields and auto-properties some code of the program writes (an assignment, ++/--, a ref or out argument, a ref or an address
    /// taken, a mutating call on a struct field), except a write to the object a constructor is making (this.f in an instance
    /// constructor of the field's type, or a static field in its static constructor, not inside a lambda) and an object initializer.
    /// </summary>
    private HashSet<ISymbol> WrittenMembers()
    {
        if (_writtenMembers != null) return _writtenMembers;
        var set = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var tree in _compilation.SyntaxTrees)
        {
            var model = Model(tree);
            foreach (var n in tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (model.GetSymbolInfo(n).Symbol is not ({ } sym and (IFieldSymbol or IPropertySymbol))) continue;
                if (sym is IPropertySymbol p && !IsAutoProperty(p)) continue;
                ExpressionSyntax place = n.Parent is MemberAccessExpressionSyntax ma && ma.Name == n ? ma : n;
                if (!IsWritePlace(place, model)) continue;
                if (IsConstructorOwnWrite(place, sym, model)) continue;
                set.Add(sym.OriginalDefinition);
                // A write into a struct changes the struct fields it is reached through (s.f.X = 1 changes s.f).
                for (var x = place; x is MemberAccessExpressionSyntax up && model.GetTypeInfo(up.Expression).Type is { IsValueType: true }; x = up.Expression)
                    if (model.GetSymbolInfo(up.Expression).Symbol is IFieldSymbol or IPropertySymbol && model.GetSymbolInfo(up.Expression).Symbol is { } outer)
                        set.Add(outer.OriginalDefinition);
                    else break;
            }
        }
        return _writtenMembers = set;
    }

    private static bool IsWritePlace(ExpressionSyntax place, SemanticModel model)
    {
        var x = place;
        while (x.Parent is ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression })
            x = (ExpressionSyntax)x.Parent;
        switch (x.Parent)
        {
            case AssignmentExpressionSyntax a when a.Left == x:
                return !(a.Parent is InitializerExpressionSyntax { RawKind: (int)SyntaxKind.ObjectInitializerExpression });   // new T { F = 1 }: a new object
            case ArgumentSyntax { Parent: TupleExpressionSyntax }:
                return true;   // (a.f, b) = t, conservatively
            case PrefixUnaryExpressionSyntax pre when pre.Kind() is SyntaxKind.PreIncrementExpression or SyntaxKind.PreDecrementExpression or SyntaxKind.AddressOfExpression:
                return true;
            case PostfixUnaryExpressionSyntax post when post.Kind() is SyntaxKind.PostIncrementExpression or SyntaxKind.PostDecrementExpression:
                return true;
            case ArgumentSyntax arg when arg.RefKindKeyword.IsKind(SyntaxKind.RefKeyword) || arg.RefKindKeyword.IsKind(SyntaxKind.OutKeyword):
                return true;
            case RefExpressionSyntax:
                return true;
            case MemberAccessExpressionSyntax ma when ma.Expression == x && model.GetTypeInfo(x).Type is { IsValueType: true, IsReadOnly: false }
                                                    && ma.Parent is InvocationExpressionSyntax inv && inv.Expression == ma:
                return true;   // s.f.M(): M may change s.f
            case ElementAccessExpressionSyntax ea when ea.Expression == x:
                return false;   // a[i] = v changes an element (read as state), not the array
        }
        return false;
    }

    private static bool IsConstructorOwnWrite(ExpressionSyntax place, ISymbol sym, SemanticModel model)
    {
        if (place is MemberAccessExpressionSyntax ma && ma.Expression is not ThisExpressionSyntax) return false;
        for (SyntaxNode? up = place.Parent; up != null; up = up.Parent)
            switch (up)
            {
                case AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax:
                    return false;
                case ConstructorDeclarationSyntax ctor:
                    return model.GetDeclaredSymbol(ctor) is IMethodSymbol c && c.IsStatic == sym.IsStatic
                        && SymbolEqualityComparer.Default.Equals(c.ContainingType, sym.ContainingType);
                case MemberDeclarationSyntax:
                    return false;
            }
        return false;
    }

    private readonly Dictionary<ISymbol, bool> _aliased = new(SymbolEqualityComparer.Default);

    /// <summary>A local or parameter that a lambda or local function captures, or whose address or ref is kept (ref local, ref return,
    /// &amp;x): code that does not name it can still change it.</summary>
    private bool CapturedOrAliased(ISymbol sym)
    {
        if (_aliased.TryGetValue(sym, out var known)) return known;
        var result = false;
        var decl = sym.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        SyntaxNode? body = decl;
        while (body != null && body is not (MemberDeclarationSyntax or AccessorDeclarationSyntax)) body = body.Parent;
        if (decl == null) result = sym is not IParameterSymbol;   // a setter's implicit value parameter is declared nowhere
        else if (body == null) result = true;
        else
        {
            var home = Owner(decl);
            var model = Model(decl);
            foreach (var n in body.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (n.Identifier.ValueText != sym.Name || !SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(n).Symbol, sym)) continue;
                // Captured: only a write from inside a lambda or local function can change it behind the code's back (a read cannot).
                if (Owner(n) != home) { if (WrittenThrough(n)) { result = true; break; } continue; }
                SyntaxNode x = n;
                while (x.Parent is ParenthesizedExpressionSyntax) x = x.Parent;
                if (x.Parent is RefExpressionSyntax or PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.AddressOfExpression }) { result = true; break; }
                if (x.Parent is ArgumentSyntax { RefKindKeyword.RawKind: not (int)SyntaxKind.None, Parent.Parent: InvocationExpressionSyntax inv }
                    && model.GetSymbolInfo(inv).Symbol is IMethodSymbol { ReturnsByRef: true } or IMethodSymbol { ReturnsByRefReadonly: true }) { result = true; break; }
            }
        }
        _aliased[sym] = result;
        return result;
    }

    /// <summary>The function a node belongs to: the nearest lambda, local function, accessor or member.</summary>
    private static SyntaxNode? Owner(SyntaxNode n)
    {
        for (var up = n is ParameterSyntax { Parent: ParameterListSyntax or BracketedParameterListSyntax } ? n.Parent.Parent : n.Parent; up != null; up = up.Parent)
            if (up is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax or MemberDeclarationSyntax) return up;
        return null;
    }

    // ------------------------------------------------------------------ the plan

    /// <summary>
    /// Which operands go into temporaries, in order: every operand before the last code-running one that runs code or reads state, and
    /// the last code-running one too when a state-reading operand follows it, or a string formatted outside it. Null when the direct
    /// form is already in C# order. The indices are into <paramref name="flat"/>: <paramref name="ops"/> with each interpolated string
    /// and string concatenation replaced by its holes and a Formatted operand (see <see cref="FlattenFormatted"/>).
    /// </summary>
    private List<int>? OrderPlan(IReadOnlyList<Operand?> input, out IReadOnlyList<Operand?> flat)
    {
        var ops = FlattenFormatted(input);
        flat = ops;
        var code = new List<int>();
        for (var i = 0; i < ops.Count; i++)
            if (ops[i] is { } o && Kind0(o) == Ev.Code) code.Add(i);
        if (code.Count == 0) return null;
        var touched = Touched(code.Select(i => ops[i]!.Expr));
        var kinds = new Ev[ops.Count];
        for (var i = 0; i < ops.Count; i++)
            kinds[i] = ops[i] is not { } o ? Ev.Stable : code.Contains(i) ? Ev.Code : KindOf(o, touched);
        var last = code[^1];
        // The holes of one formatted string are evaluated in order where it is formatted, so operands in the same string as the last
        // code-running one need no temporaries unless that one does.
        var strings = Enumerable.Range(0, ops.Count).Where(j => ops[j] is { Kind: OperandKind.Formatted }).Select(j => (First: ops[j]!.First, End: j)).ToList();
        bool SameString(int a, int b) => strings.Any(r => a >= r.First && a < r.End && b >= r.First && b < r.End);
        // The last one goes first too when a state-reading operand outside its string follows it, and when a formatted string does
        // not contain it: the text is one of eight static buffers, and C could run the code after the formatting (code that formats
        // eight more strings reuses the buffer).
        var lastToo = Enumerable.Range(last + 1, ops.Count - last - 1).Any(j => kinds[j] == Ev.State && !SameString(j, last))
            || strings.Any(r => last < r.First || last >= r.End);
        var spill = new List<int>();
        for (var i = 0; i < last; i++)
            if (kinds[i] != Ev.Stable && (lastToo || !SameString(i, last))) spill.Add(i);
        // A returned string put in a temporary is put back into the ring after the last temporary; the last code-running operand
        // would then run after that and could format over it, so it goes into a temporary too.
        if (!lastToo && spill.Any(i => ops[i] is { Kind: not OperandKind.ReceiverAddress } so && !IsRefArgument(so) && Kind0(so) == Ev.Code && ValueType(so.Expr).SpecialType == SpecialType.System_String))
            lastToo = true;
        if (lastToo) spill.Add(last);
        return spill.Count == 0 ? null : spill;
    }

    /// <summary>
    /// The operands with each interpolated string and string concatenation (by value) replaced by its holes, in order (themselves
    /// flattened), and then a Formatted operand for the formatting. The text is formatted into one of eight static buffers that later
    /// formatting reuses, so it is never put in a temporary ahead of code: its holes are, where they must be, and it is formatted in
    /// the construct (issue #181 review).
    /// </summary>
    private List<Operand?> FlattenFormatted(IReadOnlyList<Operand?> ops)
    {
        if (!ops.Any(o => o != null && FormattedString(o) != null)) return ops as List<Operand?> ?? ops.ToList();
        var flat = new List<Operand?>();
        void Add(Operand o)
        {
            if (FormattedString(o) is not { } holes) { flat.Add(o); return; }
            var first = flat.Count;
            foreach (var h in holes) Add(new Operand(h, OperandKind.Value));
            flat.Add(new Operand(o.Expr, OperandKind.Formatted, First: first));
        }
        foreach (var o in ops)
            if (o == null) flat.Add(null);
            else Add(o);
        return flat;
    }

    /// <summary>The holes of an operand that is an interpolated string or a string concatenation formatted at run time, else null.</summary>
    private List<ExpressionSyntax>? FormattedString(Operand o)
    {
        if (o.Kind is not (OperandKind.Value or OperandKind.Argument) || IsRefArgument(o) || IsOverridden(o.Expr)) return null;
        if (Model(o.Expr).GetConversion(o.Expr).IsUserDefined) return null;
        var s = Strip(o.Expr);
        if (!ReferenceEquals(s, o.Expr) && (IsOverridden(s) || Model(s).GetConversion(s).IsUserDefined)) return null;
        if (Model(s).GetConstantValue(s).HasValue) return null;
        switch (s)
        {
            case InterpolatedStringExpressionSyntax interp:
            {
                var holes = new List<ExpressionSyntax>();
                foreach (var c in interp.Contents)
                    if (c is InterpolationSyntax i)
                    {
                        holes.Add(i.Expression);
                        if (i.AlignmentClause != null) holes.Add(i.AlignmentClause.Value);
                    }
                return holes;
            }
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } b when Model(b).GetTypeInfo(b).Type?.SpecialType == SpecialType.System_String
                && Model(b).GetSymbolInfo(b).Symbol is not IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator }:
                return ConcatLeaves(b);
            default:
                return null;
        }
    }

    private Ev Kind0(Operand o) => o.Kind == OperandKind.Formatted ? Ev.Stable : o.Kind == OperandKind.ReceiverAddress || IsRefArgument(o) ? ClassifyAddress(o.Expr, null) is Ev.Code ? Ev.Code : Ev.Stable
        : IsOverridden(o.Expr) ? Ev.Stable : Classify(o.Expr, null) is Ev.Code ? Ev.Code : Ev.Stable;

    private Ev KindOf(Operand o, HashSet<ISymbol> touched) => o.Kind == OperandKind.Formatted ? Ev.Stable :
        o.Kind == OperandKind.ReceiverAddress || IsRefArgument(o) ? ClassifyAddress(o.Expr, touched) : Classify(o.Expr, touched);

    private static bool IsRefArgument(Operand o) => o.Kind == OperandKind.Argument && o.Arg is { } a && !a.RefKindKeyword.IsKind(SyntaxKind.None);

    /// <summary>Puts the planned operands into temporaries, in order, and makes the emitter use the temporaries for them.</summary>
    private Spills Spill(IReadOnlyList<Operand?> ops, List<int> plan, SyntaxNode? whole = null, bool statement = false)
    {
        var s = new Spills();
        foreach (var i in plan)
        {
            var later = ops.Skip(i + 1).Any(x => x != null && Kind0(x) == Ev.Code);
            SpillOne(ops[i]!, s, later);
        }
        s.Pre.Append(s.Post);
        return s;
    }

    /// <summary>
    /// A string that a call returned, held in a temporary while a later operand runs code: when it is text in one of the eight
    /// formatting buffers (at most 128 bytes) that code could format eight more strings over it. Such text is copied into a fixed
    /// array of the construct and, after the last temporary, back into a fresh buffer of the ring, which the temporary then points at
    /// just before the call (a literal or other stable string is passed on as it is, so a callee that keeps it keeps a valid pointer).
    /// </summary>
    private string? StringTemp(string t, string value, Operand o, ITypeSymbol type, Spills s, bool later, SyntaxNode at)
    {
        if (type.SpecialType != SpecialType.System_String || !later || Kind0(o) != Ev.Code) return null;
        _usesStrCopy = true;
        _usesFmt = true;
        s.Post.Append($"if ({t}_r) {t} = es_copy_to(es_fmt_begin(), {t}_b); ");
        return $"const char *{t}_v = {value}; char {t}_b[128]; int {t}_r = es_in_ring({t}_v); if ({t}_r) es_copy_to({t}_b, {t}_v); {Decl(type, t, at)} = {t}_v; ";
    }

    private void SpillOne(Operand o, Spills s, bool later = false)
    {
        var t = $"_q{++_temp}";
        switch (o.Kind)
        {
            case OperandKind.ReceiverAddress:
            {
                var addr = ReceiverOf(o.Expr, o.At ?? o.Expr, o.Name ?? "", "instance method call") ?? "0";
                s.Pre.Append($"__typeof__({addr}) {t} = {addr}; ");
                var key = Strip(o.Expr);
                _recvOverride[key] = t;
                s.Undo.Add(() => _recvOverride.Remove(key));
                return;
            }
            case OperandKind.Argument when o.Arg is { } a && o.Method is { } m:
            {
                var param = ParameterOf(a, m);
                var value = Argument(a, m);
                if (!a.RefKindKeyword.IsKind(SyntaxKind.None) || param is { RefKind: not RefKind.None })
                    s.Pre.Append($"__typeof__({value}) {t} = {value}; ");   // the address of a ref, out or in argument
                else
                {
                    var type = param != null && !param.IsParams ? param.Type : ValueType(a.Expression);
                    if (type is IArrayTypeSymbol) { Unsupported(a, "an array argument next to arguments that run code"); return; }
                    s.Pre.Append(StringTemp(t, value, o, type, s, later, a) ?? $"{Decl(type, t, a)} = {value}; ");
                    if (!IsHandoverParameter(param))
                    {
                        _exprOverride[a.Expression] = t;
                        s.Undo.Add(() => _exprOverride.Remove(a.Expression));
                    }
                }
                _argOverride[a] = t;
                s.Undo.Add(() => _argOverride.Remove(a));
                return;
            }
            default:
            {
                var type = ValueType(o.Expr);
                if (type is IArrayTypeSymbol) { Unsupported(o.Expr, "an array operand next to operands that run code"); return; }
                var value = Expr(o.Expr, top: true);
                s.Pre.Append(StringTemp(t, value, o, type, s, later, o.Expr) ?? $"{Decl(type, t, o.Expr)} = {value}; ");
                var e = o.Expr;
                var stripped = Strip(e);
                _exprOverride[e] = t;
                if (!ReferenceEquals(stripped, e)) _exprOverride[stripped] = t;
                s.Undo.Add(() => { _exprOverride.Remove(e); _exprOverride.Remove(stripped); });
                return;
            }
        }
    }

    private ITypeSymbol ValueType(ExpressionSyntax e)
    {
        var info = Model(e).GetTypeInfo(e);
        // A class compared as object (==, !=): E# has no object type; the value is the class reference itself.
        if (info.ConvertedType is { SpecialType: SpecialType.System_Object } && info.Type != null) return info.Type;
        return info.ConvertedType ?? info.Type ?? _compilation.GetSpecialType(SpecialType.System_Int32);
    }

    private static IParameterSymbol? ParameterOf(ArgumentSyntax a, IMethodSymbol m)
    {
        if (a.NameColon != null) return m.Parameters.FirstOrDefault(p => p.Name == a.NameColon.Name.Identifier.ValueText);
        if (a.Parent is not ArgumentListSyntax and not BracketedArgumentListSyntax) return null;
        var index = a.Parent is ArgumentListSyntax list ? list.Arguments.IndexOf(a) : ((BracketedArgumentListSyntax)a.Parent).Arguments.IndexOf(a);
        return index < m.Parameters.Length ? m.Parameters[index] : m.Parameters.LastOrDefault(p => p.IsParams);
    }

    /// <summary>
    /// Emits <paramref name="node"/> with <paramref name="ops"/> in C# order: null when the direct form already is (the caller emits it as
    /// before), else a statement expression with the temporaries first and the construct, emitted again by <paramref name="emit"/>, last.
    /// </summary>
    private string? InOrder(SyntaxNode node, IReadOnlyList<Operand?> ops, Func<string> emit)
    {
        if (_ordered.Contains(node)) return null;
        var plan = OrderPlan(ops, out var flat);
        if (plan == null) return null;
        var s = Spill(flat, plan, node);
        _ordered.Add(node);
        try { return $"({{ {s.Pre}{emit()}; }})"; }
        finally { _ordered.Remove(node); s.Done(); }
    }

    /// <summary>The same for a statement (a declaration, a constructor initializer): the temporaries are statements before it.</summary>
    private void InOrderStatement(IReadOnlyList<Operand?> ops, Action emit)
    {
        var plan = OrderPlan(ops, out var flat);
        if (plan == null) { emit(); return; }
        var s = Spill(flat, plan, null, statement: true);
        try
        {
            Line(s.Pre.ToString().TrimEnd());
            emit();
        }
        finally { s.Done(); }
    }

    private static List<Operand?> ArgumentOperands(SeparatedSyntaxList<ArgumentSyntax> args, IMethodSymbol m) =>
        args.Select(a => (Operand?)new Operand(a.Expression, OperandKind.Argument, a, m)).ToList();

    // ------------------------------------------------------------------ constructs

    /// <summary>A call: the receiver (or the delegate) first, then the arguments.</summary>
    private string? OrderedInvocation(InvocationExpressionSyntax inv, IMethodSymbol m)
    {
        if (_ordered.Contains(inv)) return null;
        var args = inv.ArgumentList.Arguments;
        var ops = new List<Operand?>();
        if (m.MethodKind == MethodKind.DelegateInvoke)
        {
            var callee = inv.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Invoke" } inva ? inva.Expression : inv.Expression;
            if (Model(callee).GetSymbolInfo(callee).Symbol is IEventSymbol) return null;   // EventRaise: the arguments go into temporaries in order
            if (IsSimple(callee) && (HoldsAroundCall(callee, m) || ArgumentsRunCode(inv.ArgumentList) && HoldsWhenShared(callee)))
            {
                // HeldCall loads the delegate first and puts arguments that run code into temporaries in order; it cannot do that with
                // ref, out or named arguments.
                if (ArgumentsRunCode(inv.ArgumentList)) return null;
                return OrderPlan(ArgumentOperands(args, m), out _) == null ? null
                    : Unsupported(inv, "a call of this delegate with ref, out or named arguments next to arguments that run code (C# order not kept); put those arguments in locals first");
            }
            ops.Add(new Operand(callee, OperandKind.Value));
        }
        else if (!m.IsStatic && inv.Expression is MemberAccessExpressionSyntax ma && Strip(ma.Expression) is not (ThisExpressionSyntax or BaseExpressionSyntax)
                 && Model(ma.Expression).GetSymbolInfo(ma.Expression).Symbol is not INamespaceOrTypeSymbol)
        {
            var structCall = m.ContainingType is { TypeKind: TypeKind.Struct } && !IsSpan(m.ContainingType) && m.MethodKind == MethodKind.Ordinary && m.ReducedFrom == null;
            ops.Add(structCall ? new Operand(ma.Expression, OperandKind.ReceiverAddress, At: inv, Name: m.Name) : new Operand(ma.Expression, OperandKind.Value));
        }
        else ops.Add(null);
        ops.AddRange(ArgumentOperands(args, m));
        return InOrder(inv, ops, () => Invocation(inv));
    }

    /// <summary>A binary operator other than &amp;&amp;, ||, ?? (C orders those) and string + (built piece by piece, in order).</summary>
    private string? OrderedBinary(BinaryExpressionSyntax b, bool top)
    {
        if (b.Kind() is SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression or SyntaxKind.CoalesceExpression
            or SyntaxKind.IsExpression or SyntaxKind.AsExpression) return null;
        if (b.IsKind(SyntaxKind.AddExpression) && Model(b).GetTypeInfo(b).Type?.SpecialType == SpecialType.System_String) return null;
        if (Model(b).GetConstantValue(b).HasValue) return null;
        return InOrder(b, new Operand?[] { new Operand(b.Left, OperandKind.Value), new Operand(b.Right, OperandKind.Value) }, () => Binary(b, top));
    }

    /// <summary>
    /// x = v and x op= v: C# finds the place first (its object, its index), reads it for op=, then evaluates v. Where v runs code and the
    /// place can move, the address goes into a temporary first; for op= the old value too when v may change it.
    /// </summary>
    private string? OrderedAssignment(AssignmentExpressionSyntax a, bool top, Func<string, Func<string>, string> combine)
    {
        if (_ordered.Contains(a) || !OrderRunsCode(a.Right)) return null;
        var touched = Touched(new[] { a.Right });
        var addressMoves = ClassifyAddress(a.Left, touched) != Ev.Stable;
        var compound = !a.IsKind(SyntaxKind.SimpleAssignmentExpression);
        var valueChanges = compound && Classify(a.Left, touched) != Ev.Stable;
        if (!addressMoves && !valueChanges) return null;
        var type = Model(a.Left).GetTypeInfo(a.Left).Type;
        if (type is IArrayTypeSymbol || type == null) return null;
        _ordered.Add(a);
        try
        {
            var place = Expr(a.Left);
            var p = $"_q{++_temp}";
            var sb = new StringBuilder($"({{ __typeof__(&({place})) {p} = &({place}); ");
            if (!compound) sb.Append($"*{p} = {Expr(a.Right, top: true)}; }})");
            else
            {
                var v = $"_q{++_temp}";
                sb.Append($"{Decl(type, v, a)} = *{p}; *{p} = {combine(v, () => Expr(a.Right, top: true))}; }})");
            }
            return sb.ToString();
        }
        finally { _ordered.Remove(a); }
    }

    /// <summary>The arguments of a constructor (new T(...), this(...), base(...)).</summary>
    private string? OrderedCreation(SyntaxNode node, SeparatedSyntaxList<ArgumentSyntax> args, IMethodSymbol ctor, Func<string> emit) =>
        InOrder(node, ArgumentOperands(args, ctor), emit);

    /// <summary>The values of an object, array or tuple initializer, in order.</summary>
    private string? OrderedValues(SyntaxNode node, IEnumerable<ExpressionSyntax> values, Func<string> emit) =>
        InOrder(node, values.Select(v => (Operand?)new Operand(v, OperandKind.Value)).ToList(), emit);

    /// <summary>
    /// a[i], p[i], s[i] and a struct indexer: the object (or array) before the index. The result stays a C lvalue (a pointer to the
    /// element, dereferenced), so it can still be assigned to; an array is not copied: a pointer to its first element is.
    /// </summary>
    private string? OrderedElementAccess(ElementAccessExpressionSyntax ea, ITypeSymbol? recvType)
    {
        if (_ordered.Contains(ea)) return null;
        var args = ea.ArgumentList.Arguments;
        var isIndexer = Model(ea).GetSymbolInfo(ea).Symbol is IPropertySymbol { IsIndexer: true } && recvType is INamedTypeSymbol { TypeKind: TypeKind.Struct } && !IsSpan(recvType);
        var ops = new List<Operand?> { new Operand(ea.Expression, isIndexer ? OperandKind.ReceiverAddress : OperandKind.Value, At: ea, Name: "this[]") };
        ops.AddRange(args.Select(a => (Operand?)new Operand(a.Expression, OperandKind.Value)));
        var plan = OrderPlan(ops, out var flat);
        if (plan == null) return null;
        if (isIndexer) return InOrder(ea, ops, () => ElementAccess(ea));
        if (args.Count != 1) return null;   // refused by ElementAccess
        var s = new Spills();
        string? array = null, basePtr = null;
        _ordered.Add(ea);
        try
        {
            foreach (var i in plan)
            {
                if (i == 0 && recvType is IArrayTypeSymbol)
                {
                    array = Expr(ea.Expression);
                    basePtr = $"_q{++_temp}";
                    s.Pre.Append($"__typeof__(&({array})[0]) {basePtr} = &({array})[0]; ");
                }
                else SpillOne(flat[i]!, s);
            }
            string element;
            if (basePtr != null)
            {
                var index = Expr(args[0].Expression, top: true);
                if (_bounds) { _usesBounds = true; _usesLen = true; element = $"{basePtr}[ES_IDX({index}, ES_LEN({array}))]"; }
                else element = $"{basePtr}[{index}]";
            }
            else element = ElementAccess(ea);
            return recvType?.SpecialType == SpecialType.System_String ? $"({{ {s.Pre}{element}; }})" : $"(*({{ {s.Pre}&({element}); }}))";
        }
        finally { _ordered.Remove(ea); s.Done(); }
    }

    /// <summary>
    /// A LINQ chain: C# evaluates the source (Range's start and count), then each Take / Skip count in chain order, then the terminal
    /// call's argument (the Contains value, the Aggregate seed), and runs the lambdas only while it enumerates. The ones that must come
    /// first go into temporaries before the loop. The start of a range is read for every element, so it also goes into a temporary when
    /// code in the loop can change it, and a count that runs code does when the chain is sorted (the count is read twice there).
    /// </summary>
    private Spills LinqPrelude(LinqSource source, List<LinqStage> stages, IReadOnlyList<ExpressionSyntax> terminalArgs, SyntaxNode? loopBody)
    {
        var ops = new List<Operand?>();
        if (source.Start != null) ops.Add(new Operand(source.Start, OperandKind.Value));
        if (source.Count != null) ops.Add(new Operand(source.Count, OperandKind.Value));
        foreach (var st in stages)
            if (st.Kind is StageKind.Take or StageKind.Skip && st.Fn != null) ops.Add(new Operand(st.Fn, OperandKind.Value));
        foreach (var t in terminalArgs) ops.Add(new Operand(t, OperandKind.Value));
        // Start, count and Take / Skip counts are integers, so flattening (a string Contains value or Aggregate seed, last) keeps their indices.
        var plan = OrderPlan(ops, out var flat) ?? new List<int>();
        if (source.Start != null && !plan.Contains(0))
        {
            var inLoop = new List<SyntaxNode>();
            foreach (var st in stages)
            {
                if (st.Fn != null) inLoop.Add(st.Fn);
                if (st.Keys != null) inLoop.AddRange(st.Keys.Select(k => k.Fn));
            }
            if (loopBody != null) inLoop.Add(loopBody);
            var touched = Touched(inLoop.OfType<ExpressionSyntax>().Concat(inLoop.OfType<StatementSyntax>().SelectMany(b => b.DescendantNodes().OfType<ExpressionSyntax>())));
            if (OrderRunsCode(source.Start) || Classify(source.Start, touched) != Ev.Stable) plan.Insert(0, 0);
        }
        var countAt = source.Start != null ? 1 : 0;
        if (source.Count != null && !plan.Contains(countAt) && OrderRunsCode(source.Count)
            && stages.Any(x => x.Kind is StageKind.OrderBy or StageKind.QueryOrder)) plan.Add(countAt);
        plan.Sort();
        if (source.Array != null && plan.Count > 0)
        {
            var code = ops.Where(o => o != null && OrderRunsCode(o.Expr)).Select(o => o!.Expr).ToList();
            if (ClassifyAddress(source.Array, Touched(code)) != Ev.Stable)
                Unsupported(source.Array, "LINQ over an array reached through an object that a Take / Skip count or the call's argument can change (C# reads the array first); put the count in a local first");
        }
        var s = new Spills();
        foreach (var i in plan) SpillOne(flat[i]!, s);
        if (s.Pre.Length > 0) Line(s.Pre.ToString().TrimEnd());
        return s;
    }

    /// <summary>The name is written where it stands, or through the struct place it is part of (s.X = 1 writes s).</summary>
    private bool WrittenThrough(SimpleNameSyntax n)
    {
        ExpressionSyntax place = n.Parent is MemberAccessExpressionSyntax ma && ma.Name == n ? ma : n;
        var model = Model(n);
        while (true)
        {
            if (IsWritePlace(place, model)) return true;
            // Up through a member access on a struct value: writing s.X writes s.
            if (place.Parent is MemberAccessExpressionSyntax up && up.Expression == place && model.GetTypeInfo(place).Type is { IsValueType: true }) { place = up; continue; }
            if (place.Parent is ParenthesizedExpressionSyntax p) { place = p; continue; }
            return false;
        }
    }

    /// <summary>The arguments in parameter order: a named argument out of position goes where its parameter is (C# evaluates them in
    /// the order written; where that matters they are in temporaries by then).</summary>
    private static IEnumerable<ArgumentSyntax> ByPosition(SeparatedSyntaxList<ArgumentSyntax> args, IMethodSymbol m)
    {
        if (args.All(a => a.NameColon == null)) return args;
        return args.Select((a, i) => (a, k: ParameterIndex(a, i, m))).OrderBy(x => x.k).Select(x => x.a).ToList();
    }

    /// <summary>The index of the parameter argument <paramref name="i"/> (written as <paramref name="a"/>) goes to.</summary>
    private static int ParameterIndex(ArgumentSyntax a, int i, IMethodSymbol m) =>
        a.NameColon == null ? i : m.Parameters.IndexOf(m.Parameters.FirstOrDefault(p => p.Name == a.NameColon.Name.Identifier.ValueText)!);

    /// <summary>The optional parameters of <paramref name="m"/> that <paramref name="args"/> leaves out (not a params array).</summary>
    private static List<IParameterSymbol> OmittedParameters(SeparatedSyntaxList<ArgumentSyntax> args, IMethodSymbol m)
    {
        var bound = new HashSet<int>(args.Select((a, i) => ParameterIndex(a, i, m)));
        return m.Parameters.Where((p, k) => !bound.Contains(k) && p.IsOptional && !p.IsParams).ToList();
    }

    /// <summary>
    /// The C arguments of a call in parameter order (see <see cref="ByPosition"/>). Issue #88: an optional parameter the call leaves out gets
    /// its default value at the call site, as C# passes it (C has no default arguments); a default that cannot be written is ES0099.
    /// </summary>
    private IEnumerable<string> CallArgs(SeparatedSyntaxList<ArgumentSyntax> args, IMethodSymbol m, SyntaxNode at)
    {
        var omitted = OmittedParameters(args, m);
        if (omitted.Count == 0) return ByPosition(args, m).Select(a => Argument(a, m));
        if (m.Parameters.Any(p => p.IsParams))
            return [Unsupported(at, $"a call of '{m.Name}' that leaves out optional arguments before its params array; pass them")];
        var slots = new string?[m.Parameters.Length];
        foreach (var (a, k) in ByPosition(args, m).Select(a => (a, k: ParameterIndex(a, args.IndexOf(a), m))))
            slots[k] = Argument(a, m);
        foreach (var p in omitted) slots[m.Parameters.IndexOf(p)] = DefaultArgument(p, at);   // not p.Ordinal: a reduced extension method counts its receiver there
        return slots.Select((s, k) => s ?? Unsupported(at, $"a call of '{m.Name}' without an argument for '{m.Parameters[k].Name}'"));
    }

    /// <summary>The C value of the default of optional parameter <paramref name="p"/>, passed for an argument a call leaves out (issue #88).</summary>
    private string DefaultArgument(IParameterSymbol p, SyntaxNode at)
    {
        if (!p.HasExplicitDefaultValue)
            return Unsupported(at, $"leaving out the argument of '{p.Name}', an optional parameter without a default value; pass it");
        if (p.GetAttributes().Any(x => x.AttributeClass?.Name is "CallerMemberNameAttribute" or "CallerFilePathAttribute" or "CallerLineNumberAttribute" or "CallerArgumentExpressionAttribute"))
            return Unsupported(at, $"leaving out the argument of '{p.Name}', a caller information parameter; pass it");
        var type = p.Type;
        if (type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T || p.ExplicitDefaultValue is decimal)
            return Unsupported(at, $"leaving out the argument of '{p.Name}' (a default of type {type.ToDisplayString()}); pass it");
        var value = p.ExplicitDefaultValue switch
        {
            // = null or = default: a zero of the parameter's C type (NULL for a class or string).
            null when type.TypeKind == TypeKind.Struct && type.SpecialType == SpecialType.None || IsInterfaceType(type) || type.TypeKind == TypeKind.Delegate
                => $"({CType(type, at)}){{0}}",
            null => type.IsReferenceType ? "NULL" : "0",
            var v when type.TypeKind == TypeKind.Enum => $"(({CType(type, at)}){ConstantLiteral(v, ((INamedTypeSymbol)type).EnumUnderlyingType!)})",
            var v => ConstantLiteral(v, type),
        };
        // An 'in' parameter takes an address: a temporary, as Argument does for an 'in' argument that is not a variable.
        return p.RefKind is RefKind.In or RefKind.RefReadOnlyParameter ? $"&(({CType(type, at)}[1]){{ {value} }})[0]" : value;
    }
}
