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
/// Heap closures and events (issue #41). A delegate value is always { fn, env }. A capturing lambda that is only borrowed (passed
/// as an argument, or held in a local that is only called and passed on) keeps the old, cheap form: env points at a struct of
/// pointers on the stack of the method that made it. A capturing lambda that is kept (stored in a field, a static, an array
/// element or a property, added to an event, returned, passed to an [Owned] parameter, or held in a local that is kept or freed)
/// is a heap closure: the variables it captures live in reference-counted frames (one per C# scope that declares such
/// variables, allocated when the scope is entered, so a loop body gets a fresh frame per iteration, as in C#), and env points
/// at the innermost frame the lambda uses. A frame holds a reference to its enclosing frame. The scope that made a frame holds
/// one reference, dropped when the scope ends (gcc's cleanup attribute, so return, break and continue are covered); each heap
/// closure holds one more, dropped by Heap.Free(ref d). An event is a list of { fn, env } pairs that owns one reference per
/// handler: += of a new lambda hands it over, += of any other delegate value takes a new reference, -= drops one, and
/// Heap.Free(ref E) drops them all. An [Owned] parameter or a setter given a value the caller keeps takes a new reference at the
/// call, as += does (issue #110); a new lambda or a local given away for good hands its reference over.
/// </summary>
internal sealed partial class CEmitter
{
    private bool _usesClosures;

    /// <summary>A heap frame: the captured variables of one scope (a block, or a function's parameters and top-level locals).</summary>
    private sealed class Frame
    {
        public string Struct = "";
        public string Var = "";
        public SyntaxNode Scope = null!;
        public SyntaxNode Function = null!;
        public readonly List<ISymbol> Vars = new();
        public INamedTypeSymbol? SelfType;   // set when the frame also holds 'this' (a method's body frame)
        public Frame? Up;                     // the enclosing frame in the same function
    }

    private readonly Dictionary<SyntaxNode, Dictionary<SyntaxNode, Frame>> _framePlans = new();
    private readonly Dictionary<LambdaExpressionSyntax, bool> _heapLambdas = new();
    private readonly HashSet<SyntaxNode> _heapBusy = new();
    private readonly Dictionary<ISymbol, bool> _escapes = new(SymbolEqualityComparer.Default);
    private readonly HashSet<ISymbol> _escapeBusy = new(SymbolEqualityComparer.Default);

    /// <summary>The function being emitted (method, accessor, constructor, local function or lambda node), and for a heap lambda the frames its env reaches.</summary>
    private SyntaxNode? _fnNode;
    private List<Frame> _outerFrames = new();

    private static bool IsFunctionNode(SyntaxNode n) =>
        n is LambdaExpressionSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax or BaseMethodDeclarationSyntax
        || n is ArrowExpressionClauseSyntax { Parent: PropertyDeclarationSyntax or IndexerDeclarationSyntax };

    private static SyntaxNode? FunctionOf(SyntaxNode n)
    {
        for (var p = n.Parent; p != null; p = p.Parent)
            if (IsFunctionNode(p)) return p;
        return null;
    }

    private static BlockSyntax? BodyBlock(SyntaxNode fn) => fn switch
    {
        LambdaExpressionSyntax l => l.Block,
        _ => BodyOf(fn).Block,
    };

    /// <summary>The scope whose frame holds <paramref name="v"/> (the function node for parameters and the body's own locals), or null if it cannot be framed.</summary>
    private static SyntaxNode? FrameScopeOf(ISymbol v, out SyntaxNode? fn)
    {
        fn = null;
        // A setter's implicit 'value' has no syntax of its own: it belongs to the accessor.
        if (v is IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.PropertySet } setter } && v.DeclaringSyntaxReferences.IsEmpty)
        {
            fn = setter.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
            return fn != null && IsFunctionNode(fn) ? fn : null;
        }
        var syntax = v.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        if (syntax == null) return null;
        fn = FunctionOf(syntax);
        if (fn == null) return null;
        if (v is IParameterSymbol) return fn;
        if (syntax is VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Parent: LocalDeclarationStatementSyntax { Parent: BlockSyntax b } } })
            return b == BodyBlock(fn) ? fn : b;
        return null;
    }

    private static string TreeHash(SyntaxTree tree)
    {
        uint h = 17;
        foreach (var ch in tree.FilePath) h = h * 31 + ch;
        return h.ToString("x");
    }

    private static string FrameField(ISymbol v) => "v_" + v.Name;

    // ------------------------------------------------------------------ which lambdas are kept

    /// <summary>A capturing lambda whose value is kept beyond the statement that makes it: it gets a heap closure.</summary>
    private bool IsHeapLambda(LambdaExpressionSyntax lam)
    {
        if (_heapLambdas.TryGetValue(lam, out var known)) return known;
        if (IsInlinedLinqLambda(lam)) return _heapLambdas[lam] = false;
        var (locals, usesThis) = FindCaptures(lam);
        if (locals.Count == 0 && !usesThis) return _heapLambdas[lam] = false;
        // Asked again while deciding (a lambda that reaches itself through locals): answer "kept", which is always memory-safe
        // (at worst a closure that is never freed), so a cycle can never leave a stack closure behind.
        if (!_heapBusy.Add(lam)) return true;
        var site = Classify(lam);
        var kept = site.Kind switch
        {
            SiteKind.Kept => true,
            SiteKind.Local => Escapes(site.Local!),
            _ => false,   // Borrowed: the stack form; Unknown and Reject: the stack path reports ES0099 unless it is an argument or a local's initializer
        };
        if (site.Kind == SiteKind.Reject) ReportOnce(lam, site.Reason!);
        _heapBusy.Remove(lam);
        return _heapLambdas[lam] = kept;
    }

    /// <summary>
    /// The expression whose value <paramref name="node"/> becomes: through parentheses, casts, <c>!</c>, the branches of <c>?:</c>,
    /// both operands of <c>??</c> and the arms of a switch expression (all of these pass the delegate on unchanged).
    /// </summary>
    private static SyntaxNode ValueSite(SyntaxNode node, out SyntaxNode? parent)
    {
        parent = node.Parent;
        while (true)
        {
            var through = parent is ParenthesizedExpressionSyntax or CastExpressionSyntax
                || parent is PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression }
                || parent is ConditionalExpressionSyntax c && c.Condition != node
                || parent is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression }
                || parent is SwitchExpressionArmSyntax arm && arm.Expression == node
                || parent is SwitchExpressionSyntax sw && sw.GoverningExpression != node;
            if (!through) return node;
            node = parent!;
            parent = parent!.Parent;
        }
    }

    private IParameterSymbol? ParameterOf(ArgumentSyntax a)
    {
        if (a.Parent is not BaseArgumentListSyntax { Parent: { } call } list) return null;
        if (Model(a).GetSymbolInfo(call).Symbol is not IMethodSymbol m) return null;
        if (a.NameColon != null) return m.Parameters.FirstOrDefault(p => p.Name == a.NameColon.Name.Identifier.ValueText);
        var index = list.Arguments.IndexOf(a);
        return index < m.Parameters.Length ? m.Parameters[index] : m.Parameters.LastOrDefault(p => p.IsParams);
    }

    private static bool IsOwned(IParameterSymbol? p) => p != null && HasAttribute(p, "OwnedAttribute");

    private bool IsHeapFreeArgument(ArgumentSyntax a) =>
        a.RefKindKeyword.IsKind(SyntaxKind.RefKeyword) && a.Parent?.Parent is InvocationExpressionSyntax inv &&
        Model(inv).GetSymbolInfo(inv).Symbol is IMethodSymbol { Name: "Free", ContainingType.Name: "Heap" } hf &&
        hf.ContainingNamespace?.ToDisplayString() == "ESharp.Platform";

    private enum SiteKind { Borrowed, Kept, Local, Unknown, Reject }

    private readonly record struct Site(SiteKind Kind, ISymbol? Local = null, string? Reason = null);

    private readonly HashSet<SyntaxNode> _reported = new();

    private void ReportOnce(SyntaxNode at, string what)
    {
        if (_reported.Add(at)) Unsupported(at, what);
    }

    /// <summary>
    /// Where a delegate value goes. Borrowed: called, compared, removed from an event, or passed to a non-generic delegate parameter
    /// (the callee may not keep it, ES0012). Kept: stored, returned, added to an event, freed, or given to an [Owned] parameter.
    /// Local: copied into a local (kept if that local is). Reject: a place E# cannot track (ES0099). Unknown: anything else, which
    /// callers treat as kept for a delegate local (heap: safe) and as ES0099 for a capturing lambda; never as the stack.
    /// </summary>
    private Site Classify(SyntaxNode e)
    {
        var node = ValueSite(e, out var p);
        switch (p)
        {
            case InvocationExpressionSyntax inv when inv.Expression == node:
            case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Invoke", Parent: InvocationExpressionSyntax } ma when ma.Expression == node:
            case ConditionalAccessExpressionSyntax ca when ca.Expression == node:
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.EqualsExpression or (int)SyntaxKind.NotEqualsExpression }:
                return new Site(SiteKind.Borrowed);
            case ArgumentSyntax { Parent: TupleExpressionSyntax }:
                return new Site(SiteKind.Reject, Reason: "a capturing delegate in a tuple");
            case ArgumentSyntax arg:
            {
                if (IsHeapFreeArgument(arg)) return new Site(SiteKind.Kept);
                var prm = ParameterOf(arg);
                if (IsOwned(prm)) return new Site(SiteKind.Kept);
                if (prm == null) return new Site(SiteKind.Unknown);
                if (prm.OriginalDefinition.Type is ITypeParameterSymbol)
                    return new Site(SiteKind.Reject, Reason: "a capturing delegate passed as a generic argument (T); the callee could keep it, so pass it to a delegate-typed parameter, or mark the parameter [Owned]");
                if (arg.RefKindKeyword.IsKind(SyntaxKind.RefKeyword) || arg.RefKindKeyword.IsKind(SyntaxKind.OutKeyword)) return new Site(SiteKind.Kept);
                return new Site(SiteKind.Borrowed);
            }
            case EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Parent: LocalDeclarationStatementSyntax } } vd }:
                return Model(vd).GetDeclaredSymbol(vd) is ILocalSymbol local ? new Site(SiteKind.Local, local) : new Site(SiteKind.Unknown);
            case EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent.Parent: FieldDeclarationSyntax or EventFieldDeclarationSyntax } }:
            case EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax }:
                return new Site(SiteKind.Kept);
            case AssignmentExpressionSyntax a when a.Left == node:
                // d += x and d -= x on a delegate that is not an event rebuild d (multicast): it owns its closures, so it is a heap value.
                if ((a.IsKind(SyntaxKind.AddAssignmentExpression) || a.IsKind(SyntaxKind.SubtractAssignmentExpression))
                    && Model(a).GetSymbolInfo(a.Left).Symbol is not IEventSymbol)
                    return new Site(SiteKind.Kept);
                return new Site(SiteKind.Borrowed);   // written, not read
            case AssignmentExpressionSyntax a when a.Right == node:
                if (a.IsKind(SyntaxKind.SimpleAssignmentExpression) || a.IsKind(SyntaxKind.CoalesceAssignmentExpression))
                    return Model(a).GetSymbolInfo(a.Left).Symbol switch
                    {
                        ILocalSymbol { RefKind: RefKind.None } l => new Site(SiteKind.Local, l),
                        IParameterSymbol { RefKind: RefKind.None } prm => new Site(SiteKind.Local, prm),
                        _ => new Site(SiteKind.Kept),
                    };
                if (Model(a).GetSymbolInfo(a.Left).Symbol is IEventSymbol)
                {
                    if (a.IsKind(SyntaxKind.AddAssignmentExpression)) return new Site(SiteKind.Kept);
                    if (a.IsKind(SyntaxKind.SubtractAssignmentExpression)) return new Site(SiteKind.Borrowed);   // only compared
                }
                else if (a.IsKind(SyntaxKind.AddAssignmentExpression)) return new Site(SiteKind.Kept);   // d += x: d takes a reference to x
                else if (a.IsKind(SyntaxKind.SubtractAssignmentExpression)) return new Site(SiteKind.Borrowed);   // only compared
                return new Site(SiteKind.Unknown);
            case ReturnStatementSyntax or ArrowExpressionClauseSyntax or LambdaExpressionSyntax or InitializerExpressionSyntax:
                return new Site(SiteKind.Kept);
            default:
                return new Site(SiteKind.Unknown);
        }
    }

    /// <summary>True when the value of <paramref name="e"/> is kept (stored, added to an event, returned, freed, given to an [Owned] parameter).</summary>
    private bool KeptAt(SyntaxNode e)
    {
        var site = Classify(e);
        return site.Kind == SiteKind.Kept || site.Kind == SiteKind.Local && Escapes(site.Local!);
    }

    /// <summary>
    /// A delegate local (or value parameter) escapes when its value is kept somewhere, freed, captured by a heap closure, or used
    /// anywhere E# does not recognise (then it is made a heap closure, which is safe). A use E# cannot track reports ES0099.
    /// </summary>
    private bool Escapes(ISymbol v)
    {
        var type = v switch { ILocalSymbol l => l.Type, IParameterSymbol p => p.Type, _ => null };
        if (type?.TypeKind != TypeKind.Delegate) return false;
        if (_escapes.TryGetValue(v, out var known)) return known;
        if (!_escapeBusy.Add(v)) return true;   // a cycle: assume kept (memory-safe), see IsHeapLambda
        var result = false;
        var syntax = v.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        var fn = syntax == null ? null : FunctionOf(syntax);
        if (fn != null)
            foreach (var id in fn.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (id.Identifier.ValueText != v.Name || !SymbolEqualityComparer.Default.Equals(Model(id).GetSymbolInfo(id).Symbol, v)) continue;
                for (var anc = id.Parent; anc != null && anc != fn; anc = anc.Parent)
                    if (anc is LambdaExpressionSyntax inner && IsHeapLambda(inner)) { result = true; break; }
                if (result) break;
                var site = Classify(id);
                switch (site.Kind)
                {
                    case SiteKind.Kept or SiteKind.Unknown:
                        result = true;
                        break;
                    case SiteKind.Local:
                        result = !SymbolEqualityComparer.Default.Equals(site.Local, v) && Escapes(site.Local!);
                        break;
                    case SiteKind.Reject:
                        ReportOnce(id, site.Reason!);
                        result = true;
                        break;
                }
                if (result) break;
            }
        _escapeBusy.Remove(v);
        return _escapes[v] = result;
    }

    /// <summary>A borrowed delegate parameter (not [Owned], not a setter's value).</summary>
    private static bool IsBorrowedParameter(ISymbol? s) =>
        s is IParameterSymbol { RefKind: RefKind.None, Type.TypeKind: TypeKind.Delegate } p && !IsOwned(p)
        && p.ContainingSymbol is not IMethodSymbol { MethodKind: MethodKind.PropertySet };

    /// <summary>Backstop for ES0012: a local that is kept must not hold a borrowed delegate parameter (it may point at the caller's stack).</summary>
    private void CheckBorrowedCopy(ISymbol local, ExpressionSyntax value, SyntaxNode at)
    {
        var v = Strip(value);
        if (v is IdentifierNameSyntax id && IsBorrowedParameter(Model(id).GetSymbolInfo(id).Symbol) && Escapes(local))
            ReportOnce(at, $"keeping the borrowed delegate parameter '{id.Identifier.ValueText}' through the local '{local.Name}' (the caller's closure may live on its stack); mark the parameter [Owned]");
    }

    /// <summary>
    /// A call whose result is a reference the caller owns: a method of the program (not virtual, abstract, an interface member, extern
    /// or a delegate call) whose every return value is a new lambda, null, or a call that is fresh by the same rule (followed through
    /// ?:, ?? and switch expressions). Anything else (a method returning a field, a parameter or a local) is not: the conservative
    /// answer, because handing over a reference the call did not give is a use after free, while taking an extra one is at worst a leak.
    /// </summary>
    private bool IsFreshCall(InvocationExpressionSyntax inv, HashSet<IMethodSymbol> seen)
    {
        if (Model(inv).GetSymbolInfo(inv).Symbol is not IMethodSymbol m) return false;
        if (m.MethodKind is not (MethodKind.Ordinary or MethodKind.LocalFunction) || m.IsVirtual || m.IsAbstract || m.IsOverride || m.IsExtern
            || IsInterfaceType(m.ContainingType) || !seen.Add(m.OriginalDefinition)) return false;
        var decl = m.OriginalDefinition.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        if (decl == null) return false;
        var (block, arrow) = BodyOf(decl);
        var values = new List<ExpressionSyntax>();
        if (arrow != null) values.Add(arrow.Expression);
        else if (block != null)
        {
            foreach (var r in block.DescendantNodes().OfType<ReturnStatementSyntax>())
            {
                if (FunctionOf(r) != decl) continue;   // a return inside a nested lambda or local function
                if (r.Expression == null) return false;
                values.Add(r.Expression);
            }
        }
        if (values.Count == 0) return false;
        return values.All(v => FreshValue(v, seen));
    }

    private bool FreshValue(ExpressionSyntax v, HashSet<IMethodSymbol> seen)
    {
        v = Strip(v);
        return v switch
        {
            LambdaExpressionSyntax => true,
            _ when IsNullConstant(v) => true,
            InvocationExpressionSyntax inv => IsFreshCall(inv, seen),
            CastExpressionSyntax c => FreshValue(c.Expression, seen),
            ConditionalExpressionSyntax c => FreshValue(c.WhenTrue, seen) && FreshValue(c.WhenFalse, seen),
            BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } b => FreshValue(b.Left, seen) && FreshValue(b.Right, seen),
            SwitchExpressionSyntax sw => sw.Arms.All(a => FreshValue(a.Expression, seen)),
            _ => false,
        };
    }

    /// <summary>
    /// Whether an event's += gets a reference of its own to hand over (a new lambda, a call's result) or must take one (a variable,
    /// field, property or element that keeps its own). Null (after ES0099) when the branches of ?: or ?? differ.
    /// </summary>
    private bool? IsFreshDelegate(ExpressionSyntax e)
    {
        e = Strip(e);
        switch (e)
        {
            case LambdaExpressionSyntax:
                return true;
            case InvocationExpressionSyntax inv:
                if (IsFreshCall(inv, new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default))) return true;
                // The event takes a reference of its own; if the call made a new closure, the caller's one leaks.
                _diagnostics.Add(Diagnostic.Create(ESharp.Analyzers.Descriptors.ClosureNeverFreed, inv.GetLocation(),
                    $"The event takes its own reference to the delegate '{inv}' returns, because that method does not always return a new lambda; if it made a new closure, that reference is never freed (store the result in a variable, add it, and Heap.Free the variable)"));
                return false;
            case CastExpressionSyntax cast:
                return IsFreshDelegate(cast.Expression);
            case ConditionalExpressionSyntax c:
                return Merge(new[] { c.WhenTrue, c.WhenFalse }, e);
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } b:
                return Merge(new[] { b.Left, b.Right }, e);
            case SwitchExpressionSyntax sw:
                return Merge(sw.Arms.Select(arm => arm.Expression).ToArray(), e);
            default:
                return false;
        }

        bool? Merge(ExpressionSyntax[] parts, SyntaxNode at)
        {
            bool? result = null;
            foreach (var part in parts)
            {
                if (IsNullConstant(part)) continue;   // null holds nothing either way
                var f = IsFreshDelegate(part);
                if (f == null) return null;
                if (result != null && result != f)
                {
                    ReportOnce(at, "+= of a value that is a new delegate on one branch and an existing one on another; split it into separate statements");
                    return null;
                }
                result = f;
            }
            return result ?? false;
        }
    }

    // ------------------------------------------------------------------ values handed to [Owned] parameters and setters (issue #110)

    /// <summary>A property whose setter is a call that takes the value's reference (a set accessor with a body), not an auto-property's field store.</summary>
    private static bool IsHandoverSetter(IPropertySymbol? p) =>
        p is { SetMethod: not null, Type.TypeKind: TypeKind.Delegate } && !IsAutoProperty(p);

    /// <summary>An [Owned] delegate parameter taken by value: the callee takes a reference.</summary>
    private static bool IsHandoverParameter(IParameterSymbol? p) =>
        p is { RefKind: RefKind.None, Type.TypeKind: TypeKind.Delegate } && IsOwned(p);

    /// <summary>True when the value at <paramref name="node"/> (a value site, see <see cref="ValueSite"/>) is given to an [Owned] parameter or a setter.</summary>
    private bool IsHandoverSite(SyntaxNode node, SyntaxNode? parent) => parent switch
    {
        ArgumentSyntax arg => arg.Expression == node && arg.RefKindKeyword.IsKind(SyntaxKind.None) && IsHandoverParameter(ParameterOf(arg)),
        AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } a =>
            a.Right == node && IsHandoverSetter(Model(a).GetSymbolInfo(a.Left).Symbol as IPropertySymbol),
        _ => false,
    };

    /// <summary>
    /// The C value given to an [Owned] parameter or a setter. The callee takes a reference, so a value whose reference the caller
    /// does not give up (a field, a property, an element, a call that may return a kept delegate, or a variable that is used again,
    /// freed, stored, captured or handed over more than once) gets a reference of its own first, as <c>E += x</c> does: then every
    /// owner frees its own. A new lambda, a call that always returns new closures, null, a method group and a variable handed
    /// over for good (see <see cref="MovesAt"/>) are handed over as they are.
    /// </summary>
    private string HandOver(ExpressionSyntax e, string value, ITypeSymbol type, string to)
    {
        if (type.TypeKind != TypeKind.Delegate || HandsOver(e, to, report: true) != false) return value;
        _usesClosures = true;
        var t = $"_ho{++_temp}";
        return $"({{ {CType(type, e)} {t} = {value}; es_closure_retain({t}.env); {t}; }})";
    }

    /// <summary>True: the value's reference goes to the callee. False: the callee needs one of its own. Null: reported (mixed branches).</summary>
    private bool? HandsOver(ExpressionSyntax e, string to, bool report)
    {
        e = Strip(e);
        switch (e)
        {
            case LambdaExpressionSyntax:
                return true;
            case IdentifierNameSyntax id when Model(id).GetSymbolInfo(id).Symbol is ILocalSymbol { RefKind: RefKind.None } or IParameterSymbol { RefKind: RefKind.None }:
            {
                var v = Model(id).GetSymbolInfo(id).Symbol!;
                if (MovesAt(v, id)) return true;
                if (report) WarnUnfreedOriginal(v, id, to);
                return false;
            }
            case InvocationExpressionSyntax inv:
                if (IsFreshCall(inv, new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default))) return true;
                if (report && _reported.Add(inv))
                    _diagnostics.Add(Diagnostic.Create(ESharp.Analyzers.Descriptors.ClosureNeverFreed, inv.GetLocation(),
                        $"{to} takes its own reference to the delegate '{inv}' returns, because that method does not always return a new lambda; if it made a new closure, that reference is never freed (store the result in a variable, pass that, and Heap.Free the variable)"));
                return false;
            case CastExpressionSyntax cast:
                return HandsOver(cast.Expression, to, report);
            case ConditionalExpressionSyntax c:
                return Merge(new[] { c.WhenTrue, c.WhenFalse });
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } b:
                return Merge(new[] { b.Left, b.Right });
            case SwitchExpressionSyntax sw:
                return Merge(sw.Arms.Select(arm => arm.Expression).ToArray());
            default:
                if (IsNullConstant(e) || Model(e).GetSymbolInfo(e).Symbol is IMethodSymbol) return true;   // nothing to hold: no closure
                return false;   // a field, a property, an element: they keep theirs
        }

        bool? Merge(ExpressionSyntax[] parts)
        {
            bool? result = null;
            foreach (var part in parts)
            {
                if (IsNullConstant(part)) continue;
                var f = HandsOver(part, to, report);
                if (f == null) return null;
                if (result != null && result != f)
                {
                    if (report) ReportOnce(e, $"a value given to {to} that hands over its reference on one branch and is shared on another; split it into separate statements");
                    return null;
                }
                result = f;
            }
            return result ?? true;
        }
    }

    /// <summary>
    /// True when the variable <paramref name="v"/> gives its reference up at <paramref name="at"/> (an [Owned] argument or a setter's
    /// value): it owns a reference (a local only ever given new lambdas, null or fresh calls; an [Owned] parameter; a setter's value),
    /// and <paramref name="at"/> is its last use: no use after it (also not in the same call), not in a loop that does not declare it,
    /// not inside a nested lambda or local function, and no other use that keeps or frees it (a store, a return, a copy, a second
    /// hand-over, Heap.Free, a capture by a stored closure) on a path that reaches it: uses on another branch of the same if, ?: or
    /// switch do not count, and a lambda on the stack (an argument) may call it in a statement that ends before. Every other case
    /// takes a new reference at the call, which can only leak (see <see cref="WarnUnfreedOriginal"/>), never free twice.
    /// </summary>
    private bool MovesAt(ISymbol v, IdentifierNameSyntax at)
    {
        if (v is IParameterSymbol p && !IsOwned(p) && p.ContainingSymbol is not IMethodSymbol { MethodKind: MethodKind.PropertySet }) return false;
        if (v is not (ILocalSymbol or IParameterSymbol)) return false;
        FrameScopeOf(v, out var fn);
        if (fn == null) return false;
        var decl = v is ILocalSymbol ? v.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() : null;
        if (v is ILocalSymbol && decl is not VariableDeclaratorSyntax) return false;
        if (fn.DescendantNodes().Any(n => n is GotoStatementSyntax or LabeledStatementSyntax)) return false;
        for (var anc = at.Parent; anc != null && anc != fn; anc = anc.Parent)
        {
            if (IsFunctionNode(anc)) return false;   // a nested lambda or local function may run it more than once
            var loopBody = anc switch
            {
                WhileStatementSyntax w => w.Statement,
                DoStatementSyntax d => d.Statement,
                ForStatementSyntax f => f.Statement,
                CommonForEachStatementSyntax fe => fe.Statement,
                _ => null,
            };
            if (loopBody != null && (decl == null || !loopBody.Span.Contains(decl.Span))) return false;
        }
        if (decl is VariableDeclaratorSyntax { Initializer: { } init } && !OwnedValue(v, init.Value)) return false;
        foreach (var u in fn.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (u == at || u.Identifier.ValueText != v.Name || !SymbolEqualityComparer.Default.Equals(Model(u).GetSymbolInfo(u).Symbol, v)) continue;
            var other = OnOtherBranch(u, at);
            var capture = CaptureOf(u, fn);
            if (capture == CaptureKind.Kept) return false;   // captured by a stored closure or a local function: it may use it later
            if (capture == CaptureKind.Borrowed && !other && !BorrowedCaptureEndsBefore(u, fn, at)) return false;
            var node = ValueSite(u, out var parent);
            if (parent is AssignmentExpressionSyntax set && set.Left == node)
            {
                if (set.IsKind(SyntaxKind.SimpleAssignmentExpression) && OwnedValue(v, set.Right)) continue;
                // d += x / d -= x on a variable that owns its list (it rebuilds it, still owned), before the hand-over: the list moves.
                if (IsOwnedCompound(set, v) && (other || u.SpanStart < at.SpanStart)) continue;
                return false;   // an alias, a compound assignment that does not own, one after the hand-over, or ??= (which also reads it)
            }
            if (other) continue;   // another branch of the same if, ?: or switch: it never runs together with the hand-over
            if (u.SpanStart > at.SpanStart) return false;   // read after the hand-over: the callee may have freed it by then
            if (parent is ArgumentSyntax arg && arg.Expression == node && IsHeapFreeArgument(arg)) return false;
            var site = Classify(u);
            if (site.Kind == SiteKind.Borrowed) continue;
            if (site.Kind == SiteKind.Kept && parent is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.AddAssignmentExpression } add && add.Right == node
                && Model(add).GetSymbolInfo(add.Left).Symbol is IEventSymbol) continue;   // the event took its own reference
            return false;
        }
        return true;
    }

    /// <summary>
    /// A value <paramref name="v"/> owns once given it: new (FreshValue), or, for a multicast target (a variable with an owned += or
    /// -=), also a method group or anything else <see cref="NewOrEmptyValue"/> accepts, as the += check does.
    /// </summary>
    private bool OwnedValue(ISymbol v, ExpressionSyntax value) =>
        FreshValue(value, new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default)) || IsCompoundTarget(v) && NewOrEmptyValue(value);

    /// <summary>True when <paramref name="set"/> is d += x or d -= x on the delegate variable <paramref name="v"/> (not an event) and v owns every value it holds (the check of <see cref="CheckCompoundTarget"/>).</summary>
    private bool IsOwnedCompound(AssignmentExpressionSyntax set, ISymbol v) =>
        (set.IsKind(SyntaxKind.AddAssignmentExpression) || set.IsKind(SyntaxKind.SubtractAssignmentExpression))
        && Model(set).GetSymbolInfo(set.Left).Symbol is not IEventSymbol && OwnsAllValues(v);

    private bool IsCompoundTarget(ISymbol v)
    {
        var fn = v.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        var scope = fn == null ? null : FunctionOf(fn) ?? fn;
        return scope != null && scope.DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(a =>
            (a.IsKind(SyntaxKind.AddAssignmentExpression) || a.IsKind(SyntaxKind.SubtractAssignmentExpression))
            && SymbolEqualityComparer.Default.Equals(Model(a).GetSymbolInfo(a.Left).Symbol, v)) && OwnsAllValues(v);
    }

    private bool OwnsAllValues(ISymbol v)
    {
        var type = v switch { ILocalSymbol l => l.Type, IParameterSymbol p => p.Type, _ => null };
        if (type?.TypeKind != TypeKind.Delegate || IsBorrowedParameter(v)) return false;
        if (!_ownsValues.TryGetValue(v, out var owns)) _ownsValues[v] = owns = AllValuesFresh(v);
        return owns;
    }

    private enum CaptureKind { None, Borrowed, Kept }

    /// <summary>
    /// How the use <paramref name="u"/> sits in <paramref name="fn"/>: directly (None), only inside lambdas on the stack (Borrowed:
    /// no frame holds the variable, the lambdas only borrow it), or inside a stored closure or a local function (Kept).
    /// </summary>
    private CaptureKind CaptureOf(SyntaxNode u, SyntaxNode fn)
    {
        var kind = CaptureKind.None;
        for (var anc = u.Parent; anc != null && anc != fn; anc = anc.Parent)
        {
            if (!IsFunctionNode(anc)) continue;
            if (anc is not LambdaExpressionSyntax lam || IsHeapLambda(lam)) return CaptureKind.Kept;
            kind = CaptureKind.Borrowed;
        }
        return kind;
    }

    /// <summary>
    /// True when the stack lambdas around <paramref name="u"/> are done before <paramref name="at"/>: the outermost one is an argument
    /// (so it lives only for that call) in a statement that ends before <paramref name="at"/>.
    /// </summary>
    private bool BorrowedCaptureEndsBefore(SyntaxNode u, SyntaxNode fn, SyntaxNode at)
    {
        LambdaExpressionSyntax? outer = null;
        for (var anc = u.Parent; anc != null && anc != fn; anc = anc.Parent)
            if (anc is LambdaExpressionSyntax lam) outer = lam;
        if (outer == null || Classify(outer).Kind != SiteKind.Borrowed) return false;
        var stmt = outer.Ancestors().OfType<StatementSyntax>().FirstOrDefault();
        return stmt != null && stmt.Span.End <= at.SpanStart;
    }

    /// <summary>
    /// True when <paramref name="a"/> and <paramref name="b"/> are on different branches of the same <c>if</c>/<c>else</c>, <c>?:</c>,
    /// switch statement or switch expression, so at most one of them runs (a loop around both is handled by the caller). A condition,
    /// a switch expression's pattern or when clause and a switch section's when guard (see <see cref="SectionsExclusive"/>) run before
    /// the branches they pick from, so they are not a branch.
    /// </summary>
    private static bool OnOtherBranch(SyntaxNode a, SyntaxNode b)
    {
        var common = a.Parent;
        while (common != null && !common.Span.Contains(b.Span)) common = common.Parent;
        static bool In(SyntaxNode? part, SyntaxNode n) => part != null && part.Span.Contains(n.Span);
        return common switch
        {
            IfStatementSyntax i => In(i.Statement, a) && In(i.Else, b) || In(i.Else, a) && In(i.Statement, b),
            ConditionalExpressionSyntax c => In(c.WhenTrue, a) && In(c.WhenFalse, b) || In(c.WhenFalse, a) && In(c.WhenTrue, b),
            SwitchStatementSyntax sw => sw.Sections.FirstOrDefault(x => In(x, a)) is { } sa && sw.Sections.FirstOrDefault(x => In(x, b)) is { } sb && sa != sb
                && !sa.DescendantNodes().OfType<GotoStatementSyntax>().Any() && !sb.DescendantNodes().OfType<GotoStatementSyntax>().Any()
                && SectionsExclusive(sw, sa, InLabels(sa, a), sb, InLabels(sb, b)),
            SwitchExpressionSyntax se => se.Arms.FirstOrDefault(x => In(x, a)) is { } ea && se.Arms.FirstOrDefault(x => In(x, b)) is { } eb && ea != eb
                && !In(ea.WhenClause, a) && !In(eb.WhenClause, b) && !In(ea.Pattern, a) && !In(eb.Pattern, b),
            _ => false,
        };
    }

    private static bool InLabels(SwitchSectionSyntax s, SyntaxNode n) => s.Labels.Any(l => l.Span.Contains(n.Span));

    /// <summary>
    /// Issue #173: the bodies of two switch sections never both run, but a label's <c>when</c> guard runs before every later section
    /// is matched (and before the default section, wherever it is written), and when it fails control goes on to them. So code in a
    /// guard and code in another section are exclusive only when that other section is an earlier one without a default label (its
    /// body ran instead of the guard), and two guards in different sections never are.
    /// </summary>
    private static bool SectionsExclusive(SwitchStatementSyntax sw, SwitchSectionSyntax sa, bool aInGuard, SwitchSectionSyntax sb, bool bInGuard)
    {
        if (!aInGuard && !bInGuard) return true;
        if (aInGuard && bInGuard) return false;
        var (guard, body) = aInGuard ? (sa, sb) : (sb, sa);
        return sw.Sections.IndexOf(body) < sw.Sections.IndexOf(guard) && !body.Labels.Any(l => l is DefaultSwitchLabelSyntax);
    }

    private readonly HashSet<ISymbol> _unfreedWarned = new(SymbolEqualityComparer.Default);

    /// <summary>
    /// ES0013 when a variable that owns its reference is given to an [Owned] parameter or a setter that takes a new one (it is used
    /// again, handed over more than once, or in a loop) and nothing else frees or keeps the variable's own: it would leak. A capture
    /// by a lambda on the stack is only a use (no frame owns the variable), and a Heap.Free, store or return on another branch of
    /// the same if, ?: or switch does not free it on the hand-over's path.
    /// </summary>
    private void WarnUnfreedOriginal(ISymbol v, IdentifierNameSyntax at, string to)
    {
        if (_unfreedWarned.Contains(v)) return;
        if (v is IParameterSymbol p && !IsOwned(p) && p.ContainingSymbol is not IMethodSymbol { MethodKind: MethodKind.PropertySet }) return;
        FrameScopeOf(v, out var fn);
        if (fn == null) return;
        if (v is ILocalSymbol)
        {
            if (v.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not VariableDeclaratorSyntax vd) return;
            var anyValue = false;
            if (vd.Initializer != null)
            {
                if (!OwnedValue(v, vd.Initializer.Value)) return;   // an alias: owns nothing
                anyValue = !IsNullConstant(vd.Initializer.Value);
            }
            foreach (var set in fn.DescendantNodes().OfType<AssignmentExpressionSyntax>())
                if (set.Left is IdentifierNameSyntax l && l.Identifier.ValueText == v.Name && SymbolEqualityComparer.Default.Equals(Model(l).GetSymbolInfo(l).Symbol, v))
                {
                    if (IsOwnedCompound(set, v)) { anyValue |= set.IsKind(SyntaxKind.AddAssignmentExpression) && !IsNullConstant(set.Right); continue; }
                    if (!set.IsKind(SyntaxKind.SimpleAssignmentExpression) || !OwnedValue(v, set.Right)) return;
                    anyValue |= !IsNullConstant(set.Right);
                }
            if (!anyValue) return;
        }
        foreach (var u in fn.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (u.Identifier.ValueText != v.Name || !SymbolEqualityComparer.Default.Equals(Model(u).GetSymbolInfo(u).Symbol, v)) continue;
            if (CaptureOf(u, fn) == CaptureKind.Kept) return;   // captured by a stored closure: its frame owns it
            var node = ValueSite(u, out var parent);
            if (parent is AssignmentExpressionSyntax set && set.Left == node) continue;
            if (OnOtherBranch(u, at)) continue;   // freed, stored or given away only on a path that does not reach this hand-over
            if (parent is ArgumentSyntax arg && arg.Expression == node && IsHeapFreeArgument(arg)) return;   // freed
            if (IsHandoverSite(node, parent)) continue;
            var site = Classify(u);
            if (site.Kind == SiteKind.Borrowed) continue;
            if (site.Kind == SiteKind.Kept && parent is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.AddAssignmentExpression } add && add.Right == node
                && Model(add).GetSymbolInfo(add.Left).Symbol is IEventSymbol) continue;
            return;   // stored, returned or copied: that owner frees it
        }
        _unfreedWarned.Add(v);
        _diagnostics.Add(Diagnostic.Create(ESharp.Analyzers.Descriptors.ClosureNeverFreed, at.GetLocation(),
            $"'{v.Name}' is given to {to} but is used again, given more than once or given inside a loop, so the callee takes a reference of its own and '{v.Name}' keeps one that is never freed: call Heap.Free(ref {v.Name}) after its last use"));
    }

    // ------------------------------------------------------------------ frames

    /// <summary>The frames of one function: which of its scopes hold variables captured by heap closures.</summary>
    private Dictionary<SyntaxNode, Frame> FramePlan(SyntaxNode fn)
    {
        if (_framePlans.TryGetValue(fn, out var plan)) return plan;
        plan = new Dictionary<SyntaxNode, Frame>();
        _framePlans[fn] = plan;
        Frame FrameFor(SyntaxNode scope)
        {
            if (!plan.TryGetValue(scope, out var f))
            {
                var hash = TreeHash(scope.SyntaxTree);
                plan[scope] = f = new Frame { Struct = $"ES_frame_{hash}_{scope.SpanStart}", Var = $"es_fr{scope.SpanStart}", Scope = scope, Function = fn };
            }
            return f;
        }
        foreach (var lam in fn.DescendantNodes().OfType<LambdaExpressionSyntax>())
        {
            if (!IsHeapLambda(lam)) continue;
            var (locals, usesThis) = FindCaptures(lam);
            foreach (var v in locals)
            {
                var scope = FrameScopeOf(v, out var owner);
                if (scope == null || owner != fn) continue;
                var f = FrameFor(scope);
                if (!f.Vars.Contains(v, SymbolEqualityComparer.Default)) f.Vars.Add(v);
            }
            if (usesThis && fn is not LambdaExpressionSyntax && ContainingTypeOf(fn) is { } self && IsHeapClass(self))
                FrameFor(fn).SelfType = self;
        }
        foreach (var f in plan.Values)
        {
            if (f.Scope == fn) continue;
            for (var p = f.Scope.Parent; p != null; p = p.Parent)
            {
                if (p == fn) { f.Up = plan.GetValueOrDefault(fn); break; }
                if (p is BlockSyntax b && plan.TryGetValue(b, out var up) && b != BodyBlock(fn)) { f.Up = up; break; }
            }
        }
        return plan;
    }

    private INamedTypeSymbol? ContainingTypeOf(SyntaxNode fn)
    {
        var model = Model(fn);
        var sym = fn is ArrowExpressionClauseSyntax arrow ? model.GetEnclosingSymbol(arrow.Expression.SpanStart) : model.GetDeclaredSymbol(fn);
        return sym?.ContainingType;
    }

    /// <summary>The frames reachable at <paramref name="pos"/> in function <paramref name="fn"/>, innermost first; through a heap lambda they go on into the function around it.</summary>
    private List<Frame> FrameChain(SyntaxNode pos, SyntaxNode fn)
    {
        var plan = FramePlan(fn);
        var chain = new List<Frame>();
        var body = BodyBlock(fn);
        for (var p = pos.Parent; p != null && p != fn; p = p.Parent)
            if (p is BlockSyntax b && b != body && plan.TryGetValue(b, out var f)) chain.Add(f);
        if (plan.TryGetValue(fn, out var bf)) chain.Add(bf);
        if (fn is LambdaExpressionSyntax outer && IsHeapLambda(outer) && FunctionOf(outer) is { } outerFn)
            chain.AddRange(EnvChain(outer, outerFn));
        return chain;
    }

    /// <summary>The frames a heap lambda's env reaches: from the innermost frame holding something it captures, outwards.</summary>
    private List<Frame> EnvChain(LambdaExpressionSyntax lam, SyntaxNode fn)
    {
        var chain = FrameChain(lam, fn);
        var (locals, usesThis) = FindCaptures(lam);
        var first = chain.FindIndex(f => f.Vars.Any(v => locals.Contains(v, SymbolEqualityComparer.Default)) || usesThis && f.SelfType != null);
        return first < 0 ? new List<Frame>() : chain.Skip(first).ToList();
    }

    private string FrameRef(Frame f)
    {
        var i = _outerFrames.IndexOf(f);
        return i >= 0 ? $"_up{i}" : f.Var;
    }

    /// <summary>Allocates the frame of a scope as it is entered, and points the scope's captured variables at it.</summary>
    private void EmitFrame(SyntaxNode scope)
    {
        if (_fnNode == null || !FramePlan(_fnNode).TryGetValue(scope, out var f)) return;
        _usesClosures = true;
        var fields = new StringBuilder();
        foreach (var v in f.Vars)
        {
            var type = v is ILocalSymbol l ? l.Type : ((IParameterSymbol)v).Type;
            if (type is IArrayTypeSymbol) { Unsupported(scope, $"a stored lambda that captures the array '{v.Name}'"); continue; }
            fields.Append(' ').Append(Decl(type, FrameField(v), scope)).Append(';');
        }
        if (f.SelfType != null) fields.Append($" {TypeName(f.SelfType)} *{ThisName};");
        var owned = f.Vars.Where(v => FrameOwns(f, v) == Ownership.Strong).ToList();
        var fini = owned.Count == 0 ? "" :
            $"static void {f.Struct}_fini(es_frame *f) {{ {string.Concat(owned.Select(v => $"es_closure_release(((struct {f.Struct} *)f)->{FrameField(v)}.env); "))}}}\n";
        _spans[f.Struct] = $"struct {f.Struct} {{ es_frame hdr;{fields} }};\n{fini}";
        var up = f.Up != null ? f.Up.Var : _outerFrames.Count > 0 ? "_env" : "NULL";
        Line($"struct {f.Struct} *{f.Var} __attribute__((cleanup(es_frame_drop))) = (struct {f.Struct} *)es_frame_new(sizeof(struct {f.Struct}), {up});");
        if (owned.Count > 0) Line($"{f.Var}->hdr.fini = {f.Struct}_fini;");
        foreach (var v in f.Vars)
        {
            if (v is IParameterSymbol p) Line($"{f.Var}->{FrameField(v)} = {(_captures.TryGetValue(p, out var cur) ? cur : p.Name)};");
            _captures[v] = $"{f.Var}->{FrameField(v)}";
        }
        if (f.SelfType != null) Line($"{f.Var}->{ThisName} = {ThisName};");
    }

    /// <summary>The start of a heap lambda's function: pointers to the frames its env reaches, and its captured variables mapped into them.</summary>
    private void HeapLambdaPrologue(LambdaExpressionSyntax lam, IMethodSymbol m)
    {
        var fn = FunctionOf(lam)!;
        _outerFrames = EnvChain(lam, fn);
        for (var i = 0; i < _outerFrames.Count; i++)
            Line($"struct {_outerFrames[i].Struct} *_up{i} __attribute__((unused)) = (struct {_outerFrames[i].Struct} *){(i == 0 ? "_env" : $"_up{i - 1}->hdr.up")};");
        var (locals, usesThis) = FindCaptures(lam);
        foreach (var v in locals)
        {
            var k = _outerFrames.FindIndex(f => f.Vars.Contains(v, SymbolEqualityComparer.Default));
            if (k >= 0) _captures[v] = $"_up{k}->{FrameField(v)}";
        }
        if (usesThis)
        {
            var k = _outerFrames.FindIndex(f => f.SelfType != null);
            if (k >= 0)
            {
                Line($"{TypeName(_outerFrames[k].SelfType!)} *{ThisName} __attribute__((unused)) = _up{k}->{ThisName};");
                _this = ThisKind.Pointer;
            }
        }
    }

    /// <summary>A heap closure value: the lambda's function and a new reference to the innermost frame it uses.</summary>
    private string HeapLambda(LambdaExpressionSyntax lam, IMethodSymbol m, string dt)
    {
        var fn = FunctionOf(lam);
        if (fn == null || fn != _fnNode) return Unsupported(lam, "a stored lambda here");
        var (locals, usesThis) = FindCaptures(lam);
        var chain = FrameChain(lam, fn);
        foreach (var v in locals)
        {
            if (v is IParameterSymbol { Type.TypeKind: TypeKind.Delegate } dp && !IsOwned(dp) && dp.ContainingSymbol is not IMethodSymbol { MethodKind: MethodKind.PropertySet })
                return Unsupported(lam, $"a stored lambda that captures the borrowed delegate parameter '{v.Name}' (the caller's closure may live on its stack); mark the parameter [Owned]");
            if (!chain.Any(f => f.Vars.Contains(v, SymbolEqualityComparer.Default)))
                return Unsupported(lam, FrameScopeOf(v, out var owner) == null && owner != null
                    ? $"a stored lambda that captures '{v.Name}', which is declared in a for, foreach, using, switch section, pattern or out variable; copy it into a local declared in a block"
                    : $"a stored lambda that captures '{v.Name}' from outside a lambda that is only borrowed (an argument); store the outer lambda too, or pass '{v.Name}' as a parameter");
        }
        if (usesThis && !chain.Any(f => f.SelfType != null))
            return Unsupported(lam, "a stored lambda that uses 'this' here (inside a lambda that is only borrowed, or in a struct)");
        var env = EnvChain(lam, fn);
        if (env.Count == 0) return Unsupported(lam, "a stored lambda here");
        _usesClosures = true;
        ValueSite(lam, out var site);
        var borrowedForRemoval = site is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SubtractAssignmentExpression };
        var envRef = FrameRef(env[0]);
        // Into a variable of the very frame the closure points at (see Ownership.Weak): no reference, or the two would hold each other.
        var intoOwnFrame = IntoWeakSlot(lam);
        return $"(({dt}){{ {FuncName(m)}, {(borrowedForRemoval || intoOwnFrame ? envRef : $"es_closure_retain({envRef})")} }})";
    }

    // ------------------------------------------------------------------ delegates owned by frames (issue #85)

    /// <summary>
    /// How a frame holds a delegate variable it captured. None: the frame does not own it (an alias of a field, a value that was
    /// stored, returned or handed to an [Owned] parameter, a borrowed parameter, or anything not followed): the frame never releases
    /// it, as before. Strong: the variable owns its reference (an [Owned] parameter, a setter's value, a local only ever given new
    /// closures, null or fresh calls, and only called, compared, passed to borrowed parameters, added to an event, which takes its own
    /// reference, or Heap.Free'd, which nulls it); the frame releases it when it is freed. Weak: Strong, but every closure the variable
    /// is given points at this same frame (a lambda over the variables of the scope that declares it, or over 'this'); such a value
    /// takes no reference at all, so the frame and the closure do not keep each other alive, and the frame releases nothing for it.
    /// </summary>
    private enum Ownership { None, Strong, Weak }

    private readonly Dictionary<ISymbol, Ownership> _ownership = new(SymbolEqualityComparer.Default);

    private Ownership FrameOwns(Frame f, ISymbol v)
    {
        if (_ownership.TryGetValue(v, out var known)) return known;
        _ownership[v] = Ownership.None;   // asked again while deciding: not owned (the old behaviour, always memory-safe)
        return _ownership[v] = DecideOwnership(f, v);
    }

    private Ownership DecideOwnership(Frame f, ISymbol v)
    {
        var values = new List<ExpressionSyntax>();
        var strong = false;
        switch (v)
        {
            case IParameterSymbol { RefKind: RefKind.None, Type.TypeKind: TypeKind.Delegate } p:
                if (!IsOwned(p) && p.ContainingSymbol is not IMethodSymbol { MethodKind: MethodKind.PropertySet }) return Ownership.None;
                strong = true;   // the caller handed over a reference
                break;
            case ILocalSymbol { RefKind: RefKind.None, Type.TypeKind: TypeKind.Delegate } l:
                if (l.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not VariableDeclaratorSyntax vd) return Ownership.None;
                if (vd.Initializer != null) values.Add(vd.Initializer.Value);
                break;
            default:
                return Ownership.None;
        }
        var freed = false;
        foreach (var id in f.Function.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (id.Identifier.ValueText != v.Name || !SymbolEqualityComparer.Default.Equals(Model(id).GetSymbolInfo(id).Symbol, v)) continue;
            var node = ValueSite(id, out var parent);
            if (parent is AssignmentExpressionSyntax set && set.Left == id)
            {
                if (!set.IsKind(SyntaxKind.SimpleAssignmentExpression) && !set.IsKind(SyntaxKind.CoalesceAssignmentExpression)) return Ownership.None;
                values.Add(set.Right);
                continue;
            }
            if (parent is ArgumentSyntax arg && arg.Expression == id && IsHeapFreeArgument(arg)) { freed = true; continue; }
            var site = Classify(id);
            if (site.Kind == SiteKind.Borrowed) continue;
            // E += v: the event takes a reference of its own (v is not a new delegate), so v still owns its one.
            if (site.Kind == SiteKind.Kept && parent is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.AddAssignmentExpression } add && add.Right == node
                && Model(add).GetSymbolInfo(add.Left).Symbol is IEventSymbol) continue;
            // Given to an [Owned] parameter or a setter that takes a reference of its own (issue #110): v still owns its one.
            if (site.Kind == SiteKind.Kept && IsHandoverSite(node, parent) && !MovesAt(v, id)) continue;
            return Ownership.None;   // copied, stored, returned, handed on: someone else may free it
        }
        var weak = false;
        foreach (var value in values)
        {
            if (!FreshValue(value, new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default))) return Ownership.None;
            foreach (var leaf in FreshLeaves(value))
            {
                if (leaf is not LambdaExpressionSyntax lam) { strong = true; continue; }   // a fresh call: a reference of its own
                if (!IsHeapLambda(lam) || FunctionOf(lam) is not { } lamFn) continue;     // no closure: a null env, nothing to hold
                var env = EnvChain(lam, lamFn);
                if (env.Count == 0) continue;
                if (env[0] == f) weak = true; else strong = true;
            }
        }
        return weak && !strong && !freed ? Ownership.Weak : Ownership.Strong;
    }

    /// <summary>The lambdas and calls a fresh value (see <see cref="FreshValue"/>) can be, through ?:, ??, casts and switch arms; null is left out.</summary>
    private static IEnumerable<ExpressionSyntax> FreshLeaves(ExpressionSyntax v)
    {
        v = Strip(v);
        switch (v)
        {
            case CastExpressionSyntax c:
                return FreshLeaves(c.Expression);
            case ConditionalExpressionSyntax c:
                return FreshLeaves(c.WhenTrue).Concat(FreshLeaves(c.WhenFalse));
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } b:
                return FreshLeaves(b.Left).Concat(FreshLeaves(b.Right));
            case SwitchExpressionSyntax sw:
                return sw.Arms.SelectMany(a => FreshLeaves(a.Expression));
            case LambdaExpressionSyntax or InvocationExpressionSyntax:
                return new[] { v };
            default:
                return Array.Empty<ExpressionSyntax>();
        }
    }

    /// <summary>True when <paramref name="lam"/> is the value given to a delegate variable that its frame holds weakly.</summary>
    private bool IntoWeakSlot(LambdaExpressionSyntax lam)
    {
        var node = ValueSite(lam, out var site);
        var target = site switch
        {
            EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax vd } => Model(vd).GetDeclaredSymbol(vd),
            AssignmentExpressionSyntax a when a.Right == node && (a.IsKind(SyntaxKind.SimpleAssignmentExpression) || a.IsKind(SyntaxKind.CoalesceAssignmentExpression))
                => Model(a).GetSymbolInfo(a.Left).Symbol,
            _ => null,
        };
        if (target is not (ILocalSymbol or IParameterSymbol) || FrameScopeOf(target, out var owner) is not { } scope || owner == null) return false;
        return FramePlan(owner).TryGetValue(scope, out var f) && f.Vars.Contains(target, SymbolEqualityComparer.Default)
            && FrameOwns(f, target) == Ownership.Weak;
    }

    // ------------------------------------------------------------------ events

    private static bool IsFieldLikeEvent(IEventSymbol ev) =>
        ev.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is VariableDeclaratorSyntax { Parent.Parent: EventFieldDeclarationSyntax };

    private static string StaticEventName(IEventSymbol ev) => $"{TypeName(ev.ContainingType)}_{ev.Name}";

    /// <summary>The C lvalue of an event (its es_event list), or null after reporting why not.</summary>
    private string? EventPlace(ExpressionSyntax e, IEventSymbol ev)
    {
        e = Strip(e);
        if (!IsFieldLikeEvent(ev)) { Unsupported(e, "an event with add/remove accessors; declare it as 'event Action Name;'"); return null; }
        if (ev.ContainingType.TypeKind != TypeKind.Class || IsInterfaceType(ev.ContainingType)) { Unsupported(e, "an event outside a class"); return null; }
        var invoke = (ev.Type as INamedTypeSymbol)?.DelegateInvokeMethod;
        if (invoke == null || !invoke.ReturnsVoid || invoke.Parameters.Any(p => p.RefKind != RefKind.None))
        { Unsupported(e, "an event whose delegate type returns a value or has ref/out parameters"); return null; }
        _usesClosures = true;
        if (ev.IsStatic) return StaticEventName(ev);
        switch (e)
        {
            case IdentifierNameSyntax when _this == ThisKind.Pointer:
                return $"{ThisName}->{MemberPath(_thisType, ev.ContainingType, ev.Name)}";
            case MemberAccessExpressionSyntax ma:
                var recvType = Model(ma).GetTypeInfo(ma.Expression).Type;
                return $"{Expr(ma.Expression)}->{MemberPath(recvType, ev.ContainingType, ev.Name)}";
            default:
                Unsupported(e, "an event used here");
                return null;
        }
    }

    /// <summary><c>E += d</c> and <c>E -= d</c>.</summary>
    private string EventAssignment(AssignmentExpressionSyntax a, IEventSymbol ev)
    {
        if (!a.IsKind(SyntaxKind.AddAssignmentExpression) && !a.IsKind(SyntaxKind.SubtractAssignmentExpression))
            return Unsupported(a, "assigning an event; use += and -=, and Heap.Free(ref E) inside the class to drop every handler");
        var place = EventPlace(a.Left, ev);
        if (place == null) return "0";
        var dt = CType(ev.Type, a);
        var t = $"_h{++_temp}";
        var value = Expr(a.Right, top: true);
        if (a.IsKind(SyntaxKind.SubtractAssignmentExpression))
            return $"({{ {dt} {t} = {value}; es_event_remove(&({place}), (void (*)(void)){t}.fn, {t}.env); }})";
        // A new lambda's reference goes to the event; any other value (a variable, a field, a call) is shared, so the event takes its own.
        if (IsFreshDelegate(a.Right) is not bool fresh) return "0";
        return $"({{ {dt} {t} = {value}; es_event_add(&({place}), (void (*)(void)){t}.fn, {(fresh ? $"{t}.env" : $"es_closure_retain({t}.env)")}); }})";
    }

    /// <summary>
    /// <c>d += x</c> and <c>d -= x</c> on a delegate that is not an event (a local, parameter, field, static or auto-property), as in
    /// dotnet: d becomes a multicast delegate, { trampoline, es_mc } where the es_mc is a reference-counted list of { fn, env } that owns
    /// one reference per entry (the events' es_dg and closure references). Invoking it calls every entry in order and gives the last
    /// result; -= removes the last matching entry (or the last matching run, for a multicast operand), and removing the last entry
    /// leaves null. The old value's reference is dropped, so d must own its closure, as Heap.Free(ref d) assumes; Heap.Free(ref d)
    /// then releases the entries.
    /// </summary>
    private string DelegateCompound(AssignmentExpressionSyntax a, INamedTypeSymbol del, bool top)
    {
        var invoke = del.DelegateInvokeMethod;
        if (invoke == null) return Unsupported(a, "+= or -= on this delegate");
        if (Split.Active || LibMode) return Unsupported(a, "+= or -= on a delegate that is not an event in a precompiled package or an Amiga library (the multicast trampoline must be one function per program)");
        if (invoke.ReturnsByRef || invoke.ReturnsByRefReadonly || invoke.Parameters.Any(p => p.RefKind != RefKind.None))
            return Unsupported(a, "+= or -= on a delegate type with ref or out parameters or a ref return");
        if (WrittenProperty(a.Left) != null) return Unsupported(a, "+= or -= on a property with accessors; use an auto-property, a field or a local");
        if (IsRefVariable(Model(a).GetSymbolInfo(a.Left).Symbol) != null)
            return Unsupported(a, "+= or -= on a ref, out or in delegate variable");
        if (!RequireSimple(a.Left, "+= or -= on a delegate")) return "0";
        if (!CheckCompoundTarget(a)) return "0";
        _usesClosures = true;
        _usesMulticast = true;
        var dt = CType(del, a);
        var (add, sub) = MulticastHelpers(del, invoke, dt, a);
        if (IsNullConstant(a.Right)) return "((void)0)";   // adding or removing null changes nothing
        if (!RunsNoCode(a.Right)) return HeldCompound(a, dt, add, sub);
        var l = Expr(a.Left);
        string call;
        if (a.IsKind(SyntaxKind.SubtractAssignmentExpression)) call = $"{sub}({l}, {Expr(a.Right, top: true)})";
        else
        {
            if (IsFreshDelegate(a.Right) is not bool fresh) return "0";
            call = $"{add}({l}, {Expr(a.Right, top: true)}, {(fresh ? 1 : 0)})";
        }
        var s = $"{l} = {call}";
        return top ? s : $"({s})";
    }

    private bool _usesMulticast;

    /// <summary>
    /// Issue #175: <c>d += Make()</c> (or -=) whose operand runs code, in C#'s order: the place of d is taken once, its value is loaded and
    /// held, then the operand runs, and the new value is the loaded one with the operand added (or removed), as in dotnet, where a += or
    /// -= the operand makes on d is lost. The operand cannot free the loaded list (it is held), and whatever d holds by then (the loaded
    /// value, or one the operand put there) gives up d's reference only after the new value is made, so an operand that reads d keeps it.
    /// </summary>
    private string HeldCompound(AssignmentExpressionSyntax a, string dt, string add, string sub)
    {
        var id = ++_temp;
        string p = $"_cp{id}", o = $"_co{id}", v = $"_cv{id}", c = $"_cc{id}";
        var place = Expr(a.Left, top: true);
        string op;
        var value = Expr(a.Right, top: true);
        if (a.IsKind(SyntaxKind.SubtractAssignmentExpression)) op = $"{sub}({o}, {v})";
        else
        {
            if (IsFreshDelegate(a.Right) is not bool fresh) return "0";
            op = $"{add}({o}, {v}, {(fresh ? 1 : 0)})";
        }
        return $"({{ __typeof__(&({place})) {p} = &({place}); {dt} {o} = *{p}; es_frame_hold({o}.env); {dt} {v} = {value}; {dt} {c} = *{p}; "
            + $"es_closure_retain({o}.env); *{p} = {op}; es_closure_release({c}.env); es_frame_release({o}.env); }})";
    }

    private readonly Dictionary<ISymbol, bool> _ownsValues = new(SymbolEqualityComparer.Default);

    /// <summary>
    /// += and -= drop the reference of the value they replace, so the variable must own it: a borrowed parameter does not (the es_mc frame
    /// would leak, and Heap.Free is refused), and a variable that was ever given a copy of another delegate (a variable, a field, a parameter,
    /// a call that may return one) shares that owner's reference, so dropping it frees the other owner's closure.
    /// </summary>
    private bool CheckCompoundTarget(AssignmentExpressionSyntax a)
    {
        var sym = Model(a).GetSymbolInfo(a.Left).Symbol;
        if (IsBorrowedParameter(sym))
        {
            ReportOnce(a, $"+= or -= on the borrowed delegate parameter '{sym!.Name}' (the new value could not be freed); mark the parameter [Owned]");
            return false;
        }
        if (sym is not (ILocalSymbol or IParameterSymbol or IFieldSymbol or IPropertySymbol))
        {
            ReportOnce(a, "+= or -= on this kind of delegate variable (only a local, parameter, field or auto-property whose every value is a new lambda, a method or null)");
            return false;
        }
        if (!_ownsValues.TryGetValue(sym, out var owns))
            _ownsValues[sym] = owns = AllValuesFresh(sym);
        if (!owns)
            ReportOnce(a, $"+= or -= on '{sym.Name}', which is also given a copy of another delegate (a variable, field, parameter or a call that may return one): that copy shares the other owner's reference, which += would drop; give it only lambdas, methods or null, or build the list in a variable of its own");
        if (owns && CopyOutlivesCompound(sym) is { } why)
        {
            if (_copyReported.Add(sym)) ReportOnce(a, why);   // once per variable, not once per += / -= on it
            return false;
        }
        return owns;
    }

    private readonly Dictionary<ISymbol, string?> _copyChecks = new(SymbolEqualityComparer.Default);
    private readonly HashSet<ISymbol> _copyReported = new(SymbolEqualityComparer.Default);

    /// <summary>
    /// += and -= release the list the variable pointed at, so any other holder of the list's pointer would be left with freed memory.
    /// The check is a whitelist, sound by construction: every read of a variable that has a += / -= (in its own function for a local
    /// or parameter, anywhere in the program for a field, static or property) must be one of the forms <see cref="SafeRead"/> accepts.
    /// Any other read, of any syntax (a pattern, an operator, an argument, a constructor initializer, a form E# supports later), may copy
    /// the pointer, and makes every += / -= on the variable ES0099. Returns the message, or null.
    /// </summary>
    private string? CopyOutlivesCompound(ISymbol d)
    {
        if (_copyChecks.TryGetValue(d, out var known)) return known;
        return _copyChecks[d] = CopyOutlivesCompoundCore(d);
    }

    private string? CopyOutlivesCompoundCore(ISymbol d)
    {
        SyntaxNode? fn = null;
        if (d is ILocalSymbol { RefKind: RefKind.None } or IParameterSymbol { RefKind: RefKind.None }) FrameScopeOf(d, out fn);
        var nodes = fn != null ? fn.DescendantNodes() : _compilation.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes());
        // A copy is named first; a read refused only because a neighbouring argument or operand runs code is named when there is no copy.
        IdentifierNameSyntax? runsCode = null;
        foreach (var u in nodes.OfType<IdentifierNameSyntax>())
        {
            if (!Reads(u, d)) continue;
            _impureSeen = false;
            if (SafeRead(u, d)) continue;
            if (_impureSeen) { runsCode ??= u; continue; }
            return Where(u) + " in a way that may copy it: "
                + "a copy shares the list's pointer, which += or -= releases, so using the copy afterwards would read freed memory. "
                + $"A delegate variable that has += or -= may only be {(fn != null ? "" : "(anywhere in the program) ")}called, compared or tested for null, "
                + "assigned, added to or removed from a delegate or event, freed with Heap.Free, given to an [Owned] parameter or a setter with a body, "
                + "given to a borrowed delegate parameter of a method or delegate of the program (by value and by position, the receiver running no code), "
                + "given to an inlined LINQ operator, "
                + "or moved into a local by 'x = v;' directly followed by 'v = null;'; build the list in a variable that is only used that way";
        }
        if (runsCode != null)
            return Where(runsCode) + " next to an argument or operand that runs code (a call, a property with a body, a user-defined operator or conversion, an assignment): "
                + $"C evaluates '{d.Name}' and that code in either order, so a += or -= the code makes could free the list '{d.Name}' was read as "
                + "(a call of it, a borrowed argument before the code, and the operand of a += / -= are held; this form is not); "
                + "evaluate the argument or operand into a local first";
        return null;
    }

    private string Where(IdentifierNameSyntax u)
    {
        var line = u.GetLocation().GetLineSpan();
        var d = Model(u).GetSymbolInfo(u).Symbol!;
        return $"+= or -= on '{d.Name}', which is also read at {System.IO.Path.GetFileName(line.Path)} line {line.StartLinePosition.Line + 1} ('{ReadText(u)}')";
    }

    private static string ReadText(IdentifierNameSyntax u)
    {
        SyntaxNode n = u.Parent is MemberAccessExpressionSyntax ma && ma.Name == u ? ma : u;
        if (n.Parent is ExpressionSyntax or ArgumentSyntax or SubpatternSyntax) n = n.Parent;
        var t = n.ToString();
        return t.Length > 60 ? t[..60] + "..." : t;
    }

    private bool Reads(SyntaxNode n, ISymbol d) =>
        n is IdentifierNameSyntax u && u.Identifier.ValueText == d.Name
        && SymbolEqualityComparer.Default.Equals(Model(u).GetSymbolInfo(u).Symbol?.OriginalDefinition, d.OriginalDefinition);

    private bool IsCompoundOn(SyntaxNode n, ISymbol d) =>
        n is AssignmentExpressionSyntax x && (x.IsKind(SyntaxKind.AddAssignmentExpression) || x.IsKind(SyntaxKind.SubtractAssignmentExpression))
        && SymbolEqualityComparer.Default.Equals(Model(x).GetSymbolInfo(x.Left).Symbol?.OriginalDefinition, d.OriginalDefinition);

    /// <summary>
    /// The whitelist of reads of a delegate variable d that has a += / -=. <paramref name="u"/> is the name (alone or as the last link
    /// of <c>a.b.d</c>); its receiver links are reads of other variables and are checked for them.
    /// </summary>
    private bool SafeRead(IdentifierNameSyntax u, ISymbol d)
    {
        ExpressionSyntax read = u.Parent is MemberAccessExpressionSyntax { RawKind: (int)SyntaxKind.SimpleMemberAccessExpression } ma && ma.Name == u ? ma : u;
        var outer = read;
        while (outer.Parent is ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression })
            outer = (ExpressionSyntax)outer.Parent;
        switch (outer.Parent)
        {
            // A write: d = x, d ??= x (also a null test) and d += x / d -= x as the target, when the value of the assignment is thrown
            // away (else that value is a copy). The compound itself releases the old list and builds the new one; an operand that runs
            // code (d += Make()) is evaluated after the old value is loaded and held (HeldCompound), so a += it makes cannot free that list.
            case AssignmentExpressionSyntax a when a.Left == outer:
                if (!ValueDiscarded(a)) return false;
                if (a.IsKind(SyntaxKind.SimpleAssignmentExpression) || a.IsKind(SyntaxKind.CoalesceAssignmentExpression)) return true;
                return IsCompoundOn(a, d);
            // A call of d, d.Invoke(...) or d?.Invoke(...): a multicast value is called through the trampoline, which holds its own
            // reference to the list while the entries run, so a += / -= made by an entry cannot free the list under the call. A single
            // closure is held around the call too (see HoldsAroundCall), so a -= that empties d from inside its own call (d -= d) frees it
            // when the call returns (issue #174). Arguments that run code (by value, positional) are evaluated after d is loaded and held,
            // into temporaries in order (HeldCall, issue #175), so a += / -= they make cannot free the list being called.
            case InvocationExpressionSyntax inv when inv.Expression == outer:
                return CallArgumentsOk(inv.ArgumentList, outer);
            case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Invoke", Parent: InvocationExpressionSyntax inv2 } m when m.Expression == outer && inv2.Expression == m:
                return CallArgumentsOk(inv2.ArgumentList, outer);
            case ConditionalAccessExpressionSyntax { WhenNotNull: InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax { Name.Identifier.ValueText: "Invoke" } } inv3 } ca when ca.Expression == outer:
                return CallArgumentsOk(inv3.ArgumentList, outer);
            // A null test (d == null, d != null) or a delegate comparison (d == e, d != e): the built-in operator compares the pointer or
            // the entries while it runs and keeps nothing; the other operand must run no code, because C evaluates both in either order.
            case BinaryExpressionSyntax b when (b.IsKind(SyntaxKind.EqualsExpression) || b.IsKind(SyntaxKind.NotEqualsExpression))
                && Model(b).GetSymbolInfo(b).Symbol is not IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator }:
                return IsNullConstant(b.Left == outer ? b.Right : b.Left) || Pure(b.Left == outer ? b.Right : b.Left);
            // d is null, d is not null, d is { } and d is not { } (issue #175): a test of the pointer that keeps nothing.
            case IsPatternExpressionSyntax ip when ip.Expression == outer && NullTestPattern(ip.Pattern, top: true):
                return true;
            // Heap.Free(ref d) releases the list (a copy used after it is not checked, as for any delegate).
            case ArgumentSyntax arg when arg.Expression == outer && arg.RefKindKeyword.IsKind(SyntaxKind.RefKeyword) && IsHeapFreeArgument(arg):
                return true;
            // An [Owned] parameter takes a reference of its own (or the whole list at the variable's last use, see MovesAt), so a later
            // += / -= on d cannot free it. The rest of the call must run no code, because C evaluates the arguments in any order.
            case ArgumentSyntax arg when arg.Expression == outer && IsHandoverSite(outer, arg):
                return arg.Parent is ArgumentListSyntax { Parent: InvocationExpressionSyntax call } list
                    && list.Arguments.All(x => x == arg || x.RefKindKeyword.IsKind(SyntaxKind.None) && Pure(x.Expression))
                    && (call.Expression is not MemberAccessExpressionSyntax recv || Pure(recv.Expression));
            // A borrowed (not [Owned]) delegate parameter of a call that holds the list until it returns (issue #175, HeldArguments): a
            // borrowed parameter cannot be kept past the call (ES0012), so a += / -= on d inside the callee cannot free what it uses.
            case ArgumentSyntax arg when arg.Expression == outer && arg.Parent is ArgumentListSyntax { Parent: InvocationExpressionSyntax hcall } hlist
                && Model(hcall).GetSymbolInfo(hcall).Symbol is IMethodSymbol hm && HeldArguments(hcall, hm) is { } held && held.Contains(hlist.Arguments.IndexOf(arg)):
                return true;
            // A delegate argument of an inlined LINQ operator (a.Where(d), a.Count(d)): the loop loads d once and holds it until it ends
            // (issue #175, LinqSnapshots). The source, the steps before this one and the call's own earlier arguments (the Aggregate
            // seed) must run no code, as C# evaluates them before d and the loop loads d before any of them (LinqReadFirst).
            case ArgumentSyntax arg when arg.Expression == outer && arg.RefKindKeyword.IsKind(SyntaxKind.None) && IsSimple(outer)
                && arg.Parent is ArgumentListSyntax { Parent: InvocationExpressionSyntax lcall } && IsLinqCall(lcall, out _, out _)
                && ParameterOf(arg)?.OriginalDefinition.Type.TypeKind == TypeKind.Delegate:
                return LinqReadFirst(outer);
            // A setter with a body takes a reference of its own in the same way, when the value of the assignment is thrown away.
            case AssignmentExpressionSyntax a when a.Right == outer && IsHandoverSite(outer, a):
                return ValueDiscarded(a) && (a.Left is not MemberAccessExpressionSyntax target || Pure(target.Expression));
            // The operand of a += / -= on a delegate variable or an event, d itself included (d += d, g -= d, E += d, d += (c ? d : x)):
            // the add and remove helpers take references of their own to the operand's entries while they run and keep no pointer to
            // its list. The value must be thrown away. An operand that runs code (d += (Ready() ? d : x)) is evaluated into a temporary
            // before the add or remove (HeldCompound, and an event's add), and d is its value, read last: nothing runs between that read
            // and the helper, which takes references of its own.
            default:
                var node = ValueSite(outer, out var parent);
                if (parent is AssignmentExpressionSyntax self && self.Right == node
                    && (self.IsKind(SyntaxKind.AddAssignmentExpression) || self.IsKind(SyntaxKind.SubtractAssignmentExpression)))
                    return ValueDiscarded(self);
                return IsMove(read, outer);
        }
    }

    /// <summary>The arguments of a call of d: by value; when one runs code, positional too and d a name or a path (HeldCall's temporaries).</summary>
    private bool CallArgumentsOk(ArgumentListSyntax list, ExpressionSyntax callee)
    {
        if (!list.Arguments.All(x => x.RefKindKeyword.IsKind(SyntaxKind.None))) return false;
        if (list.Arguments.All(x => RunsNoCode(x.Expression))) return true;
        return IsSimple(callee) && list.Arguments.All(x => x.NameColon == null);
    }

    /// <summary>d is null, not null, { } (no type, clauses or designation) and not { }, through parentheses.</summary>
    private bool NullTestPattern(PatternSyntax p, bool top)
    {
        switch (p)
        {
            case ParenthesizedPatternSyntax pp:
                return NullTestPattern(pp.Pattern, top);
            case ConstantPatternSyntax cp:
                return IsNullConstant(cp.Expression);
            case RecursivePatternSyntax { Type: null, PositionalPatternClause: null, PropertyPatternClause.Subpatterns.Count: 0 } rp:
                return rp.Designation is null or DiscardDesignationSyntax;
            case UnaryPatternSyntax up when up.OperatorToken.IsKind(SyntaxKind.NotKeyword) && top:
                return NullTestPattern(up.Pattern, top: false);
            default:
                return false;
        }
    }

    /// <summary>
    /// <paramref name="fn"/> is a by-value argument of a LINQ call, and nothing C# evaluates
    /// before it runs code: the chain's source, the arguments of the steps before, and the call's earlier arguments (the Aggregate seed, or the source of Enumerable.Count(a, d)).
    /// The loop of the chain loads a held delegate before all of them (LinqSnapshots), which then gives the value C# reads.
    /// </summary>
    private bool LinqReadFirst(ExpressionSyntax fn)
    {
        SyntaxNode node = fn;
        while (node.Parent is ParenthesizedExpressionSyntax p) node = p;
        if (node.Parent is not ArgumentSyntax arg || !arg.RefKindKeyword.IsKind(SyntaxKind.None)
            || arg.Parent is not ArgumentListSyntax { Parent: InvocationExpressionSyntax call } list
            || !IsLinqCall(call, out _, out var recv))
            return false;
        var index = list.Arguments.IndexOf(arg);
        return list.Arguments.Take(index).All(x => x.RefKindKeyword.IsKind(SyntaxKind.None) && RunsNoCode(x.Expression)) && (recv == null || LinqLinksRunNoCode(recv));
    }

    /// <summary>The source of a LINQ chain and the arguments of its steps up to <paramref name="recv"/> run no code (Range included).</summary>
    private bool LinqLinksRunNoCode(ExpressionSyntax recv)
    {
        for (var e = Strip(recv); ; )
        {
            if (e is InvocationExpressionSyntax li && IsLinqCall(li, out _, out var r))
            {
                if (!li.ArgumentList.Arguments.All(x => x.RefKindKeyword.IsKind(SyntaxKind.None) && RunsNoCode(x.Expression))) return false;
                if (r == null) return true;
                e = Strip(r);
                continue;
            }
            return e is not QueryExpressionSyntax && RunsNoCode(e);
        }
    }

    /// <summary>
    /// A move, not a copy: <c>Action x = P;</c> (or <c>x = P;</c>) into a local, directly followed in the same block by <c>P = null;</c>,
    /// where every link of P before the variable is <c>this</c>, a type, a local, a parameter or a field (no property or call, which could
    /// run code or answer with another object). The list then has one owner, the local, and a later += / -= on P starts from null
    /// (the way to free an auto-property's list). A += from an interrupt or another task between the two statements is not checked.
    /// </summary>
    private bool IsMove(ExpressionSyntax read, ExpressionSyntax outer)
    {
        if (outer != read || !PlainLinks(read)) return false;
        StatementSyntax? stmt = null;
        if (read.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Variables.Count: 1, Parent: LocalDeclarationStatementSyntax ld } } vd }
            && Model(vd).GetDeclaredSymbol(vd) is ILocalSymbol { RefKind: RefKind.None })
            stmt = ld;
        else if (read.Parent is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression, Parent: ExpressionStatementSyntax es } a && a.Right == read
            && Model(a).GetSymbolInfo(a.Left).Symbol is ILocalSymbol { RefKind: RefKind.None })
            stmt = es;
        if (stmt?.Parent is not BlockSyntax block) return false;
        var i = block.Statements.IndexOf(stmt);
        return i + 1 < block.Statements.Count
            && block.Statements[i + 1] is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } clear }
            && clear.Right.IsKind(SyntaxKind.NullLiteralExpression) && SyntaxFactory.AreEquivalent(clear.Left, read);
    }

    /// <summary>The links of <c>a.b.d</c> before d: this, a type, or a local, parameter or field (recursively).</summary>
    private bool PlainLinks(ExpressionSyntax read)
    {
        if (read is IdentifierNameSyntax) return true;
        if (read is not MemberAccessExpressionSyntax { RawKind: (int)SyntaxKind.SimpleMemberAccessExpression } m) return false;
        for (var e = m.Expression; ; )
        {
            if (e is ThisExpressionSyntax) return true;
            var sym = Model(e).GetSymbolInfo(e).Symbol;
            if (sym is INamespaceOrTypeSymbol) return true;
            if (e is IdentifierNameSyntax) return sym is ILocalSymbol { RefKind: RefKind.None } or IParameterSymbol { RefKind: RefKind.None } or IFieldSymbol;
            if (e is MemberAccessExpressionSyntax { RawKind: (int)SyntaxKind.SimpleMemberAccessExpression } inner && sym is IFieldSymbol) { e = inner.Expression; continue; }
            return false;
        }
    }

    /// <summary>
    /// True when the value of the assignment (or call) is thrown away: an expression statement, a for initializer or incrementor, an
    /// object initializer entry, or the expression body of a void method, accessor, local function or lambda.
    /// </summary>
    private bool ValueDiscarded(ExpressionSyntax x)
    {
        switch (x.Parent)
        {
            case ExpressionStatementSyntax:
                return true;
            case ForStatementSyntax f:
                return f.Incrementors.Contains(x) || f.Initializers.Contains(x);
            case InitializerExpressionSyntax { RawKind: (int)SyntaxKind.ObjectInitializerExpression }:
                return true;
            case ArrowExpressionClauseSyntax { Parent: { } owner }:
                return Model(owner).GetDeclaredSymbol(owner) is IMethodSymbol { ReturnsVoid: true };
            case LambdaExpressionSyntax lam when lam.Body == x:
                return Model(lam).GetSymbolInfo(lam).Symbol is IMethodSymbol { ReturnsVoid: true };
            default:
                return false;
        }
    }

    /// <summary>
    /// An expression that runs no code of the program: literals, locals, parameters, this, fields and auto-properties, built-in
    /// operators and conversions, ?: and ??, and lambdas or method groups (made, not called). Anything else (a call, a property with a
    /// body, a user-defined operator or conversion, an assignment, an object creation, a pattern) is not pure.
    /// </summary>
    private bool Pure(ExpressionSyntax e)
    {
        // A user-defined conversion the context applies (an argument, an operand, the operand of +=) is not part of e's own operation.
        var pure = !Model(e).GetConversion(e).IsUserDefined;
        e = Strip(e);   // a parenthesized expression has no operation of its own
        if (pure && !Model(e).GetConversion(e).IsUserDefined)
        {
            if (Model(e).GetSymbolInfo(e).Symbol is INamespaceOrTypeSymbol) return true;
            var op = Model(e).GetOperation(e);
            pure = op != null && PureOp(op);
        }
        else pure = false;
        if (!pure) _impureSeen = true;
        return pure;
    }

    private bool _impureSeen;

    private static bool PureOp(IOperation op) => op switch
    {
        IAnonymousFunctionOperation or IMethodReferenceOperation => true,
        IDelegateCreationOperation dc => PureOp(dc.Target),
        ILiteralOperation or ILocalReferenceOperation or IParameterReferenceOperation or IInstanceReferenceOperation or IDefaultValueOperation
            or ITypeOfOperation or ISizeOfOperation => true,
        IFieldReferenceOperation f => f.Instance == null || PureOp(f.Instance),
        IPropertyReferenceOperation p => IsAutoProperty(p.Property) && p.Arguments.Length == 0 && (p.Instance == null || PureOp(p.Instance)),
        IBinaryOperation b => b.OperatorMethod == null && PureOp(b.LeftOperand) && PureOp(b.RightOperand),
        IUnaryOperation un => un.OperatorMethod == null && PureOp(un.Operand),
        IConversionOperation c => c.OperatorMethod == null && PureOp(c.Operand),
        IConditionalOperation c => PureOp(c.Condition) && PureOp(c.WhenTrue) && (c.WhenFalse == null || PureOp(c.WhenFalse)),
        ICoalesceOperation c => PureOp(c.Value) && PureOp(c.WhenNull),
        IParenthesizedOperation p => PureOp(p.Operand),
        _ => false,
    };

    /// <summary>
    /// True when every value <paramref name="sym"/> is given is new or holds no closure (a lambda, a method group, null, a call that returns
    /// a new lambda): through =, ??=, an initializer or a parameter default. Any other way of writing it is taken as a copy that it does not
    /// own: a ref or out argument (except Heap.Free), a ref to it (ref local, ref return, ref conditional), a deconstruction, and a variable
    /// declared by a pattern or an out var.
    /// </summary>
    private bool AllValuesFresh(ISymbol sym)
    {
        foreach (var r in sym.DeclaringSyntaxReferences)
            if (r.GetSyntax() is SingleVariableDesignationSyntax) return false;   // is Action d, case Action d, out Action d, var (d, x)
        bool Is(SemanticModel model, ExpressionSyntax e) => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(Strip(e)).Symbol, sym);
        foreach (var tree in _compilation.SyntaxTrees)
        {
            var model = Model(tree);
            foreach (var n in tree.GetRoot().DescendantNodes())
            {
                ExpressionSyntax? value = null;
                switch (n)
                {
                    case AssignmentExpressionSyntax asg when asg.IsKind(SyntaxKind.SimpleAssignmentExpression) || asg.IsKind(SyntaxKind.CoalesceAssignmentExpression):
                        if (asg.Left is TupleExpressionSyntax or DeclarationExpressionSyntax)
                        {
                            if (asg.Left.DescendantNodes().OfType<ExpressionSyntax>().Any(x => Is(model, x))) return false;
                        }
                        else if (Is(model, asg.Left)) value = asg.Right;
                        break;
                    case ArgumentSyntax arg when arg.RefKindKeyword.IsKind(SyntaxKind.RefKeyword) || arg.RefKindKeyword.IsKind(SyntaxKind.OutKeyword):
                        if (Is(model, arg.Expression) && !IsHeapFreeArgument(arg)) return false;
                        break;
                    case RefExpressionSyntax re:
                        if (Is(model, re.Expression)) return false;
                        break;
                    case VariableDeclaratorSyntax { Initializer: { } init } vd:
                        if (SymbolEqualityComparer.Default.Equals(model.GetDeclaredSymbol(vd), sym)) value = init.Value;
                        break;
                    case PropertyDeclarationSyntax { Initializer: { } pinit } pd:
                        if (SymbolEqualityComparer.Default.Equals(model.GetDeclaredSymbol(pd), sym)) value = pinit.Value;
                        break;
                    case ParameterSyntax { Default: { } def } ps:
                        if (SymbolEqualityComparer.Default.Equals(model.GetDeclaredSymbol(ps), sym)) value = def.Value;
                        break;
                }
                if (value != null && !NewOrEmptyValue(value)) return false;
            }
        }
        return true;
    }

    private bool NewOrEmptyValue(ExpressionSyntax e)
    {
        e = Strip(e);
        switch (e)
        {
            case LambdaExpressionSyntax:
                return true;
            case ExpressionSyntax when IsNullConstant(e):
                return true;
            case InvocationExpressionSyntax inv:
                return IsFreshCall(inv, new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default));
            case CastExpressionSyntax c:
                return NewOrEmptyValue(c.Expression);
            case ConditionalExpressionSyntax c:
                return NewOrEmptyValue(c.WhenTrue) && NewOrEmptyValue(c.WhenFalse);
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } b:
                return NewOrEmptyValue(b.Left) && NewOrEmptyValue(b.Right);
            case SwitchExpressionSyntax sw:
                return sw.Arms.All(arm => NewOrEmptyValue(arm.Expression));
            case ObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 1 } oc:
                return NewOrEmptyValue(oc.ArgumentList.Arguments[0].Expression);
            default:
                // A method group (a name or member access that is a method, not a variable): its environment is null.
                return Model(e).GetSymbolInfo(e).Symbol is IMethodSymbol;
        }
    }

    /// <summary>The functions that add to and remove from a multicast delegate of type <paramref name="dt"/> (and its trampoline), written once per type.</summary>
    private (string Add, string Sub) MulticastHelpers(INamedTypeSymbol del, IMethodSymbol invoke, string dt, SyntaxNode at)
    {
        string mc = dt + "_mc", add = dt + "_add", sub = dt + "_sub";
        var key = "ES_zmc_" + dt;
        if (_spans.ContainsKey(key)) return (add, sub);
        var ps = invoke.Parameters.Select((p, i) => Decl(p.Type, $"a{i}", at)).Prepend("void *env").ToList();
        var args = string.Join(", ", invoke.Parameters.Select((_, i) => $"a{i}"));
        var comma = args.Length == 0 ? "" : ", ";
        var isVoid = invoke.ReturnType.SpecialType == SpecialType.System_Void;
        var ft = $"__typeof__((({dt} *)0)->fn)";
        var sb = new StringBuilder();
        sb.Append($"static __attribute__((unused)) {Decl(invoke.ReturnType, $"{mc}({string.Join(", ", ps)})", at)}\n{{\n");
        sb.Append("    es_mc *m = (es_mc *)env;\n    m->h.rc++;\n");
        sb.Append($"    for (int32_t i = 0; i < m->n - 1; i++) (({ft})m->items[i].fn)(m->items[i].env{comma}{args});\n");
        if (isVoid)
            sb.Append($"    (({ft})m->items[m->n - 1].fn)(m->items[m->n - 1].env{comma}{args});\n    es_frame_release(m);\n");
        else
            sb.Append($"    {Decl(invoke.ReturnType, "r", at)} = (({ft})m->items[m->n - 1].fn)(m->items[m->n - 1].env{comma}{args});\n    es_frame_release(m);\n    return r;\n");
        sb.Append("}\n");
        sb.Append($"static __attribute__((unused)) {dt} {add}({dt} cur, {dt} v, int fresh)\n{{\n");
        sb.Append($"    es_vfn f = (es_vfn)cur.fn;\n    es_dg_add((es_vfn){mc}, &f, &cur.env, (es_vfn)v.fn, v.env, fresh);\n    cur.fn = ({ft})f;\n    return cur;\n}}\n");
        sb.Append($"static __attribute__((unused)) int {dt}_eq({dt} a, {dt} b)\n{{\n    return es_dg_eq((es_vfn){mc}, (es_vfn)a.fn, a.env, (es_vfn)b.fn, b.env);\n}}\n");
        sb.Append($"static __attribute__((unused)) {dt} {sub}({dt} cur, {dt} v)\n{{\n");
        sb.Append($"    es_vfn f = (es_vfn)cur.fn;\n    es_dg_sub((es_vfn){mc}, &f, &cur.env, (es_vfn)v.fn, v.env);\n    cur.fn = ({ft})f;\n    return cur;\n}}\n");
        _spans[key] = sb.ToString();
        return (add, sub);
    }

    /// <summary>
    /// Issue #174: a call of a delegate variable that some <c>-=</c> or <c>Heap.Free(ref ...)</c> can empty (a local or parameter in its
    /// own function, a field, static or auto-property anywhere in the program) holds the closure's frame (a single closure's environment,
    /// or a multicast list) for the length of the call, so that code run by the call that removes or frees the running closure (d -= d,
    /// Heap.Free(ref d), through another closure) only drops the variable's reference: the frame is freed when the call returns, and the
    /// rest of the call reads live memory. As in dotnet, the call runs the value the variable had when it started (a multicast list is a
    /// snapshot: its later entries still run). The variable owns every value it holds (the += / -= check, or every value new for one only
    /// freed), so its environment is a heap frame or null, never a stack closure. A delegate type with a ref return is left as it was.
    /// </summary>
    private bool HoldsAroundCall(ExpressionSyntax callee, IMethodSymbol invoke) =>
        !invoke.ReturnsByRef && !invoke.ReturnsByRefReadonly && HoldInfo(callee) is { Emptied: true };

    /// <summary>
    /// Issue #175: a delegate variable whose list a += or -= can replace (and so release), or that -= or Heap.Free can empty, is held
    /// wherever its value is used while code of the program runs: around a call that receives it as a borrowed argument (<c>Fire(d)</c>),
    /// around a call of it whose arguments run code (<c>d(Get())</c>), around an inlined LINQ operator that calls it (<c>a.Where(d)</c>),
    /// and around a += / -= on it whose operand runs code (<c>d += Make()</c>). The variable owns every value it holds (the += / -= check,
    /// or every value new for one that is only freed), so its environment is a heap frame or null.
    /// </summary>
    private bool HoldsWhenShared(ExpressionSyntax e) =>
        Model(e).GetTypeInfo(Strip(e)).Type is INamedTypeSymbol { TypeKind: TypeKind.Delegate, DelegateInvokeMethod: { ReturnsByRef: false, ReturnsByRefReadonly: false } }
        && HoldInfo(e) is { Changed: true };

    /// <summary>For a local or parameter (not ref), a field or an auto-property: Emptied (some -= or Heap.Free), Changed (that, or some +=).</summary>
    private (bool Changed, bool Emptied)? HoldInfo(ExpressionSyntax e)
    {
        e = Strip(e);
        var sym = Model(e).GetSymbolInfo(e).Symbol;
        switch (sym)
        {
            case ILocalSymbol { RefKind: RefKind.None } or IParameterSymbol { RefKind: RefKind.None } or IFieldSymbol:
                break;
            case IPropertySymbol p when IsAutoProperty(p):
                break;
            default:
                return null;
        }
        sym = sym.OriginalDefinition;
        if (_holds.TryGetValue(sym, out var known)) return known;
        return _holds[sym] = ScanChanges(sym);
    }

    private readonly Dictionary<ISymbol, (bool Changed, bool Emptied)> _holds = new(SymbolEqualityComparer.Default);

    private (bool Changed, bool Emptied) ScanChanges(ISymbol d)
    {
        SyntaxNode? fn = null;
        if (d is ILocalSymbol or IParameterSymbol) FrameScopeOf(d, out fn);
        var nodes = fn != null ? fn.DescendantNodes() : _compilation.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes());
        bool added = false, removed = false, freed = false;
        foreach (var n in nodes)
        {
            // The += / -= check makes the variable own every value it holds (else the program does not build).
            if (n is AssignmentExpressionSyntax x && (x.IsKind(SyntaxKind.SubtractAssignmentExpression) || x.IsKind(SyntaxKind.AddAssignmentExpression))
                && SymbolEqualityComparer.Default.Equals(Model(x).GetSymbolInfo(x.Left).Symbol?.OriginalDefinition, d))
            {
                if (x.IsKind(SyntaxKind.SubtractAssignmentExpression)) removed = true; else added = true;
            }
            if (n is ArgumentSyntax arg && IsHeapFreeArgument(arg)
                && SymbolEqualityComparer.Default.Equals(Model(arg).GetSymbolInfo(Strip(arg.Expression)).Symbol?.OriginalDefinition, d))
                freed = true;
        }
        var emptied = removed || freed && !IsBorrowedParameter(d) && AllValuesFresh(d);
        return (emptied || added, emptied);
    }

    /// <summary>Pure without marking the read as refused for code next to it (for the checks that allow such code).</summary>
    private bool RunsNoCode(ExpressionSyntax e)
    {
        var seen = _impureSeen;
        var pure = Pure(e);
        _impureSeen = seen;
        return pure;
    }

    /// <summary>The arguments of a call of a delegate run code and can go into temporaries: no ref, out or in, no names.</summary>
    private bool ArgumentsRunCode(ArgumentListSyntax list) =>
        list.Arguments.Any(x => !RunsNoCode(x.Expression)) && list.Arguments.All(x => x.RefKindKeyword.IsKind(SyntaxKind.None) && x.NameColon == null);

    /// <summary>
    /// The call <c>value.fn(value.env, args)</c> with the frame held around it (see <see cref="HoldsAroundCall"/>); <paramref name="skipNull"/>:
    /// ?.Invoke, nothing when fn is null. When an argument runs code (issue #175), the delegate is loaded and held first and the arguments
    /// go into temporaries in order, as C# evaluates them (the delegate, then the arguments, which ?.Invoke skips on null), so a += / -= or
    /// Heap.Free that an argument makes cannot free the list being called, and the call runs the value the variable had, as in dotnet.
    /// </summary>
    private string HeldCall(string value, ITypeSymbol type, SeparatedSyntaxList<ArgumentSyntax> arguments, IMethodSymbol invoke, SyntaxNode at, bool skipNull)
    {
        _usesClosures = true;
        var t = $"_d{++_temp}";
        var temps = arguments.Count > 0 && ArgumentsRunCode((ArgumentListSyntax)arguments[0].Parent!);
        var pre = new StringBuilder();
        var args = new List<string>();
        var inPlace = temps ? arguments.ToList() : ByPosition(arguments, invoke).ToList();   // named arguments only without temporaries
        // Issue #88: a delegate type with optional parameters; the defaults are constants, so they need no temporaries.
        var omitted = OmittedParameters(arguments, invoke);
        if (!temps && omitted.Count > 0) { args.AddRange(CallArgs(arguments, invoke, at)); inPlace.Clear(); }
        for (var i = 0; i < inPlace.Count; i++)
        {
            var value1 = Argument(inPlace[i], invoke);
            if (!temps) { args.Add(value1); continue; }
            var a = $"_a{++_temp}";
            pre.Append($"{Decl(invoke.Parameters[i].Type, a, at)} = {value1}; ");
            args.Add(a);
        }
        if (temps) args.AddRange(omitted.Select(p => DefaultArgument(p, at)));
        var call = $"{t}.fn({string.Join(", ", args.Prepend($"{t}.env"))})";
        var head = $"{CType(type, at)} {t} = {value}; ";
        if (skipNull) return $"({{ {head}if ({t}.fn != NULL) {{ es_frame_hold({t}.env); {pre}{call}; es_frame_release({t}.env); }} }})";
        // A value nobody reads (c(); as a statement) takes the void form: a statement expression ending in an unused _r is
        // -Wunused-value, an error under clang -Werror.
        if (invoke.ReturnsVoid || at is ExpressionSyntax e && ValueDiscarded(e)) return $"({{ {head}es_frame_hold({t}.env); {pre}{call}; es_frame_release({t}.env); }})";
        var r = $"_r{++_temp}";
        return $"({{ {head}es_frame_hold({t}.env); {pre}{Decl(invoke.ReturnType, r, at)} = {call}; es_frame_release({t}.env); {r}; }})";
    }

    private readonly HashSet<InvocationExpressionSyntax> _heldArgCalls = new();
    private readonly Dictionary<ArgumentSyntax, string> _argOverride = new();

    /// <summary>
    /// Issue #175: the arguments of a call that are delegate variables held around it (see <see cref="HoldsWhenShared"/>) because they are
    /// given to borrowed parameters (not [Owned], not ref, out or in, of a delegate type, not a type parameter): the callee may call its
    /// parameter after a += / -= or Heap.Free on the variable (made by the callee or by code it runs) released the list it was given. A
    /// borrowed parameter cannot be kept past the call (ES0012), so holding the list until the call returns is enough. Null when the call
    /// has no such argument, or a shape this does not cover: then the arguments are emitted as before (a variable with += / -= is refused
    /// there by the copy check). Covered: a method or local function of the program (not extern, not an extension), with every argument
    /// by value, positional and one per parameter, and a receiver that runs no code; arguments before the last held one that run code go
    /// into temporaries first, so everything is evaluated in C#'s order. A call of a delegate, with the callee and every argument before
    /// the last held one running no code.
    /// </summary>
    private List<int>? HeldArguments(InvocationExpressionSyntax inv, IMethodSymbol m)
    {
        var args = inv.ArgumentList.Arguments;
        List<int>? held = null;
        for (var i = 0; i < args.Count && i < m.Parameters.Length; i++)
        {
            var a = args[i];
            var p = m.Parameters[i];
            if (a.NameColon != null || !a.RefKindKeyword.IsKind(SyntaxKind.None) || p.IsParams || p.RefKind != RefKind.None || IsHandoverParameter(p)
                || p.OriginalDefinition.Type.TypeKind != TypeKind.Delegate)
                continue;
            var e = Strip(a.Expression);
            if (!IsSimple(e) || !SymbolEqualityComparer.Default.Equals(Model(e).GetTypeInfo(e).Type, p.Type) || !HoldsWhenShared(e)) continue;
            (held ??= new List<int>()).Add(i);
        }
        if (held == null) return null;
        if (args.Count != m.Parameters.Length || m.Parameters.Any(p => p.IsParams) || m.ReturnsByRef || m.ReturnsByRefReadonly
            || args.Any(x => x.NameColon != null || !x.RefKindKeyword.IsKind(SyntaxKind.None)))
            return null;
        var last = held.Max();
        switch (m.MethodKind)
        {
            case MethodKind.Ordinary or MethodKind.LocalFunction:
                if (m.IsExtern || !m.OriginalDefinition.Locations.Any(l => l.IsInSource) || HasAttribute(m, "NativeAttribute") || HasAttribute(m, "AmigaLibAttribute"))
                    return null;
                switch (inv.Expression)
                {
                    case IdentifierNameSyntax or GenericNameSyntax:
                        return held;
                    case MemberAccessExpressionSyntax { RawKind: (int)SyntaxKind.SimpleMemberAccessExpression } ma:
                        var r = Strip(ma.Expression);
                        return r is ThisExpressionSyntax or BaseExpressionSyntax || Model(r).GetSymbolInfo(r).Symbol is INamespaceOrTypeSymbol || RunsNoCode(r) ? held : null;
                    default:
                        return null;
                }
            case MethodKind.DelegateInvoke:
                var callee = inv.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Invoke" } inva ? inva.Expression : inv.Expression;
                if (!IsSimple(callee) || Model(callee).GetSymbolInfo(callee).Symbol is IEventSymbol || !RunsNoCode(callee)) return null;
                return Enumerable.Range(0, last).All(i => held.Contains(i) || RunsNoCode(args[i].Expression)) ? held : null;
            default:
                return null;
        }
    }

    /// <summary>The call with its held arguments (see <see cref="HeldArguments"/>) loaded into temporaries and held until it returns.</summary>
    private string HeldArgumentCall(InvocationExpressionSyntax inv, IMethodSymbol m, List<int> held)
    {
        _usesClosures = true;
        var args = inv.ArgumentList.Arguments;
        var last = held.Max();
        var temps = m.MethodKind != MethodKind.DelegateInvoke && Enumerable.Range(0, last).Any(i => !held.Contains(i) && !RunsNoCode(args[i].Expression));
        var sb = new StringBuilder("({ ");
        var holds = new List<string>();
        for (var i = 0; i <= last; i++)
        {
            if (held.Contains(i))
            {
                var h = $"_ha{++_temp}";
                sb.Append($"{CType(m.Parameters[i].Type, inv)} {h} = {Expr(Strip(args[i].Expression), top: true)}; es_frame_hold({h}.env); ");
                _argOverride[args[i]] = h;
                holds.Add(h);
            }
            else if (temps)
            {
                var t = $"_a{++_temp}";
                sb.Append($"{Decl(m.Parameters[i].Type, t, inv)} = {Argument(args[i], m)}; ");
                _argOverride[args[i]] = t;
            }
        }
        string call;
        _heldArgCalls.Add(inv);
        try { call = Invocation(inv); }
        finally
        {
            _heldArgCalls.Remove(inv);
            foreach (var a in args) _argOverride.Remove(a);
        }
        var release = string.Concat(holds.Select(h => $"es_frame_release({h}.env); "));
        if (m.ReturnsVoid || ValueDiscarded(inv)) return $"{sb}{call}; {release}}})";
        var r = $"_r{++_temp}";
        return $"{sb}{Decl(m.ReturnType, r, inv)} = {call}; {release}{r}; }})";
    }

    /// <summary>Raising an event: every handler in order, on a snapshot of the count (handlers added meanwhile wait for the next raise; removals are deferred).</summary>
    private string EventRaise(IEventSymbol ev, ExpressionSyntax callee, ArgumentListSyntax args, IMethodSymbol invoke, SyntaxNode at)
    {
        var place = EventPlace(callee, ev);
        if (place == null) return "0";
        var dt = CType(ev.Type, at);
        var e = $"_ev{++_temp}";
        var sb = new StringBuilder($"({{ es_event *{e} = &({place}); ");
        // The arguments go into temporaries in the order written (C# runs them so), then to the handlers in parameter order: a named
        // argument goes where its parameter is, and a left-out optional parameter gets its default (issue #88).
        var slots = new string?[invoke.Parameters.Length];
        for (var i = 0; i < args.Arguments.Count; i++)
        {
            var k = ParameterIndex(args.Arguments[i], i, invoke);
            var tmp = $"{e}_a{k}";
            sb.Append($"{Decl(invoke.Parameters[k].Type, tmp, at)} = {Expr(args.Arguments[i].Expression, top: true)}; ");
            slots[k] = tmp;
        }
        foreach (var p in OmittedParameters(args.Arguments, invoke)) slots[invoke.Parameters.IndexOf(p)] = DefaultArgument(p, at);
        var names = new List<string> { $"{e}->items[{e}_i].env" };
        for (var k = 0; k < slots.Length; k++)
            names.Add(slots[k] ?? Unsupported(at, $"raising event '{ev.Name}' without an argument for '{invoke.Parameters[k].Name}'"));
        sb.Append($"int32_t {e}_n = {e}->count; uint32_t {e}_s = es_event_begin({e}); ");
        sb.Append($"for (int32_t {e}_i = 0; {e}_i < {e}_n; {e}_i++) if ({e}->items[{e}_i].dead == 0 || {e}->items[{e}_i].dead > {e}_s) ((__typeof__((({dt} *)0)->fn)){e}->items[{e}_i].fn)({string.Join(", ", names)}); ");
        sb.Append($"es_event_end({e}); }})");
        return sb.ToString();
    }

    /// <summary><c>x?.Invoke(args)</c> on an event or a delegate whose type returns void.</summary>
    private string? ConditionalInvoke(ConditionalAccessExpressionSyntax ca)
    {
        if (ca.WhenNotNull is not InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax { Name.Identifier.ValueText: "Invoke" } } inv) return null;
        if (Model(inv).GetSymbolInfo(inv).Symbol is not IMethodSymbol { MethodKind: MethodKind.DelegateInvoke } invoke) return null;
        if (Model(ca.Expression).GetSymbolInfo(ca.Expression).Symbol is IEventSymbol ev)
            return EventRaise(ev, ca.Expression, inv.ArgumentList, invoke, ca);
        if (!invoke.ReturnsVoid) return Unsupported(ca, "?.Invoke on a delegate that returns a value");
        var type = Model(ca.Expression).GetTypeInfo(ca.Expression).Type!;
        if (IsSimple(ca.Expression) && (HoldsAroundCall(ca.Expression, invoke) || ArgumentsRunCode(inv.ArgumentList) && HoldsWhenShared(ca.Expression)))
            return HeldCall(Expr(ca.Expression, top: true), type, inv.ArgumentList.Arguments, invoke, ca, skipNull: true);
        var t = $"_d{++_temp}";
        var head = $"{CType(type, ca)} {t} = {Expr(ca.Expression, top: true)}; ";
        // Issue #181: the delegate is loaded first; the arguments (run only when it is not null) in C# order.
        var ops = ArgumentOperands(inv.ArgumentList.Arguments, invoke);
        var plan = OrderPlan(ops, out var flat);
        var spills = plan == null ? null : Spill(flat, plan, ca);
        try
        {
            var args = CallArgs(inv.ArgumentList.Arguments, invoke, inv).Prepend($"{t}.env");
            var call = $"{t}.fn({string.Join(", ", args)});";
            return spills == null ? $"({{ {head}if ({t}.fn != NULL) {call} }})" : $"({{ {head}if ({t}.fn != NULL) {{ {spills.Pre}{call} }} }})";
        }
        finally { spills?.Done(); }
    }

    /// <summary>The C runtime for heap closures and events (needs es_new).</summary>
    private void AppendClosureRuntime(StringBuilder result)
    {
        foreach (var line in new[]
        {
            "/* Heap closures: reference-counted frames of captured variables, each holding a reference to the frame around it.",
            "   A frame that owns delegate variables (an [Owned] parameter, a setter's value, a local only given new closures) has a fini",
            "   that drops their references before the frame is freed. */",
            "typedef struct es_frame { int32_t rc; struct es_frame *up; void (*fini)(struct es_frame *); } es_frame;",
            RuntimeState("int32_t es_frames_live;"),
            "static __attribute__((unused)) void *es_frame_new(size_t n, void *up)",
            "{",
            "    es_frame *f = (es_frame *)es_new(n);",
            "    f->rc = 1;",
            "    f->up = (es_frame *)up;",
            "    if (up != NULL) ((es_frame *)up)->rc++;",
            "    es_frames_live++;",
            "    return f;",
            "}",
            "static __attribute__((unused)) void es_frame_release(void *p)",
            "{",
            "    es_frame *f = (es_frame *)p;",
            "    while (f != NULL && --f->rc == 0)",
            "    {",
            "        es_frame *up = f->up;",
            "        if (f->fini != NULL) f->fini(f);",
            "        " + FreeName + "(f);",
            "        es_frames_live--;",
            "        f = up;",
            "    }",
            "}",
            "static __attribute__((unused)) void es_frame_drop(void *slot) { es_frame_release(*(void **)slot); }",
            "/* A call of a delegate variable that -= or Heap.Free can empty holds the closure's frame while it runs (issue #174). */",
            "static __attribute__((unused)) void es_frame_hold(void *p) { if (p != NULL) ((es_frame *)p)->rc++; }",
            "/* References held by closures (a stored lambda, or an event's copy of a delegate), for Heap.LiveClosures(). */",
            RuntimeState("int32_t es_closures_live;"),
            "static __attribute__((unused)) void *es_closure_retain(void *p)",
            "{",
            "    if (p != NULL) { ((es_frame *)p)->rc++; es_closures_live++; }",
            "    return p;",
            "}",
            "static __attribute__((unused)) void es_closure_release(void *p)",
            "{",
            "    if (p != NULL) { es_closures_live--; es_frame_release(p); }",
            "}",
            "/* Events: a list of handlers, each owning one reference to its closure. A raise works on a snapshot, as in C#: handlers added",
            "   meanwhile are not called, handlers removed meanwhile still are (dead is the stamp of the removal); entries are dropped once no raise runs. */",
            "typedef struct { void (*fn)(void); void *env; uint32_t dead; } es_dg;",
            "typedef struct { es_dg *items; int32_t count, cap, live, busy; uint32_t stamp; } es_event;",
            "static __attribute__((unused)) void es_event_compact(es_event *e)",
            "{",
            "    int32_t n = 0;",
            "    for (int32_t i = 0; i < e->count; i++)",
            "    {",
            "        if (e->items[i].dead != 0) es_closure_release(e->items[i].env);",
            "        else e->items[n++] = e->items[i];",
            "    }",
            "    e->count = n;",
            "    if (n == 0) { " + FreeName + "(e->items); e->items = NULL; e->cap = 0; }",
            "}",
            "static __attribute__((unused)) void es_event_add(es_event *e, void (*fn)(void), void *env)",
            "{",
            "    if (fn == NULL) return;",
            "    if (e->count == e->cap)",
            "    {",
            "        int32_t cap = e->cap == 0 ? 4 : e->cap * 2;",
            "        es_dg *items = (es_dg *)es_new((size_t)cap * sizeof(es_dg));",
            "        for (int32_t i = 0; i < e->count; i++) items[i] = e->items[i];",
            "        " + FreeName + "(e->items);",
            "        e->items = items;",
            "        e->cap = cap;",
            "    }",
            "    e->items[e->count].fn = fn;",
            "    e->items[e->count].env = env;",
            "    e->items[e->count].dead = 0;",
            "    e->count++;",
            "    e->live++;",
            "}",
            "static __attribute__((unused)) void es_event_remove(es_event *e, void (*fn)(void), void *env)",
            "{",
            "    if (fn == NULL) return;",
            "    for (int32_t i = e->count - 1; i >= 0; i--)",
            "        if (e->items[i].dead == 0 && e->items[i].fn == fn && e->items[i].env == env)",
            "        {",
            "            e->items[i].dead = ++e->stamp;",
            "            e->live--;",
            "            if (e->busy == 0) es_event_compact(e);",
            "            return;",
            "        }",
            "}",
            "static __attribute__((unused)) void es_event_clear(es_event *e)",
            "{",
            "    uint32_t s = ++e->stamp;",
            "    for (int32_t i = 0; i < e->count; i++) if (e->items[i].dead == 0) e->items[i].dead = s;",
            "    e->live = 0;",
            "    if (e->busy == 0) es_event_compact(e);",
            "}",
            "static __attribute__((unused)) uint32_t es_event_begin(es_event *e) { e->busy++; return ++e->stamp; }",
            "static __attribute__((unused)) void es_event_end(es_event *e) { if (--e->busy == 0 && e->live != e->count) es_event_compact(e); }",
        }) result.AppendLine(line);
        if (_usesMulticast)
            foreach (var line in new[]
        {
            "/* Multicast delegates (d += x on a delegate that is not an event): { trampoline, es_mc }, the es_mc a reference-counted frame holding",
            "   one reference per entry. It never changes once built: += and -= make a new one and drop the old. */",
            "typedef void (*es_vfn)(void);",
            "typedef struct { es_frame h; int32_t n; es_dg items[1]; } es_mc;",
            "static __attribute__((unused)) void es_mc_fini(es_frame *f)",
            "{",
            "    es_mc *m = (es_mc *)f;",
            "    for (int32_t i = 0; i < m->n; i++) es_closure_release(m->items[i].env);",
            "}",
            "static __attribute__((unused)) es_dg *es_mc_items(es_vfn tramp, es_vfn fn, void *env, es_dg *one, int32_t *n)",
            "{",
            "    if (fn == tramp) { es_mc *m = (es_mc *)env; *n = m->n; return m->items; }",
            "    one->fn = fn; one->env = env; one->dead = 0; *n = 1;",
            "    return one;",
            "}",
            "static __attribute__((unused)) es_mc *es_mc_new(int32_t n)",
            "{",
            "    es_mc *m = (es_mc *)es_frame_new(sizeof(es_mc) + (size_t)(n > 1 ? n - 1 : 0) * sizeof(es_dg), NULL);",
            "    m->h.fini = es_mc_fini;",
            "    es_closures_live++;   /* the reference of the delegate that holds it */",
            "    return m;",
            "}",
            "static __attribute__((unused)) void es_mc_push(es_mc *m, const es_dg *d)",
            "{",
            "    m->items[m->n].fn = d->fn; m->items[m->n].env = es_closure_retain(d->env); m->items[m->n].dead = 0;",
            "    m->n++;",
            "}",
            "/* cur += v: v hands over its reference when fresh, else the entries take their own. The old value's reference is dropped. */",
            "static __attribute__((unused)) void es_dg_add(es_vfn tramp, es_vfn *cfn, void **cenv, es_vfn vfn, void *venv, int fresh)",
            "{",
            "    es_dg c1, v1; int32_t nc, nv;",
            "    if (vfn == NULL) return;",
            "    if (*cfn == NULL) { if (!fresh) es_closure_retain(venv); *cfn = vfn; *cenv = venv; return; }",
            "    es_dg *ci = es_mc_items(tramp, *cfn, *cenv, &c1, &nc);",
            "    es_dg *vi = es_mc_items(tramp, vfn, venv, &v1, &nv);",
            "    es_mc *m = es_mc_new(nc + nv);",
            "    for (int32_t i = 0; i < nc; i++) es_mc_push(m, &ci[i]);",
            "    for (int32_t i = 0; i < nv; i++) es_mc_push(m, &vi[i]);",
            "    es_closure_release(*cenv);",
            "    if (fresh) es_closure_release(venv);",
            "    *cfn = tramp; *cenv = m;",
            "}",
            "static __attribute__((unused)) int es_dg_eq(es_vfn tramp, es_vfn afn, void *aenv, es_vfn bfn, void *benv)",
            "{",
            "    es_dg a1, b1; int32_t na, nb;",
            "    if (afn != bfn) return 0;",
            "    if (aenv == benv) return 1;",
            "    if (afn != tramp) return 0;",
            "    es_dg *ai = es_mc_items(tramp, afn, aenv, &a1, &na);",
            "    es_dg *bi = es_mc_items(tramp, bfn, benv, &b1, &nb);",
            "    if (na != nb) return 0;",
            "    for (int32_t i = 0; i < na; i++) if (ai[i].fn != bi[i].fn || ai[i].env != bi[i].env) return 0;",
            "    return 1;",
            "}",
            "/* cur -= v: the last entry (or run of entries) equal to v goes; no match changes nothing; nothing left is null. */",
            "static __attribute__((unused)) void es_dg_sub(es_vfn tramp, es_vfn *cfn, void **cenv, es_vfn vfn, void *venv)",
            "{",
            "    es_dg c1, v1; int32_t nc, nv, k;",
            "    if (vfn == NULL || *cfn == NULL) return;",
            "    es_dg *ci = es_mc_items(tramp, *cfn, *cenv, &c1, &nc);",
            "    es_dg *vi = es_mc_items(tramp, vfn, venv, &v1, &nv);",
            "    for (k = nc - nv; k >= 0; k--)",
            "    {",
            "        int32_t j;",
            "        for (j = 0; j < nv; j++) if (ci[k + j].fn != vi[j].fn || ci[k + j].env != vi[j].env) break;",
            "        if (j == nv) break;",
            "    }",
            "    if (k < 0) return;",
            "    int32_t rest = nc - nv;",
            "    if (rest == 0) { es_closure_release(*cenv); *cfn = NULL; *cenv = NULL; return; }",
            "    if (rest == 1)",
            "    {",
            "        const es_dg *keep = &ci[k == 0 ? nv : 0];",
            "        es_vfn kf = keep->fn;",
            "        void *ke = es_closure_retain(keep->env);",
            "        es_closure_release(*cenv);",
            "        *cfn = kf; *cenv = ke;",
            "        return;",
            "    }",
            "    es_mc *m = es_mc_new(rest);",
            "    for (int32_t i = 0; i < nc; i++) if (i < k || i >= k + nv) es_mc_push(m, &ci[i]);",
            "    es_closure_release(*cenv);",
            "    *cfn = tramp; *cenv = m;",
            "}",
        }) result.AppendLine(line);
    }
}
