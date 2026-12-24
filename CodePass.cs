using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace N2Porter;

/// <summary>Which symbols are Netick 2's, and the rule keys for them.</summary>
sealed class N2
{
    readonly HashSet<string> _assemblies;

    public N2(HashSet<string> assemblies) => _assemblies = assemblies;

    public bool Is(ISymbol s) => s?.ContainingAssembly != null && _assemblies.Contains(s.ContainingAssembly.Name);

    /// <summary>The Netick 2 symbol <paramref name="s"/> is, or overrides; null for neither.</summary>
    public ISymbol Of(ISymbol s)
    {
        for (int i = 0; s != null && i < 64; i++)
        {
            if (s is IMethodSymbol { ReducedFrom: { } r })
                s = r;
            if (Is(s))
                return s.OriginalDefinition;
            s = s switch
            {
                IMethodSymbol m => m.OverriddenMethod,
                IPropertySymbol p => p.OverriddenProperty,
                IEventSymbol e => e.OverriddenEvent,
                _ => null,
            };
        }

        return null;
    }

    public static string Key(ISymbol s) => $"{s.ContainingType?.Name}.{s.Name}";

    public static bool TryRule(Dictionary<string, string> rules, ISymbol s, out string value)
    {
        for (var t = s.ContainingType; t != null; t = t.BaseType)
            if (rules.TryGetValue($"{t.Name}.{s.Name}", out value))
                return true;
        return rules.TryGetValue($"*.{s.Name}", out value);
    }
}

static class CodePass
{
    public static void Run(UnityProject p, Report report)
    {
        var comp   = CSharpCompilation.Create("N2Game", p.Files.Select(f => f.Tree).Concat(p.Context),
                                            p.References.Select(r => (MetadataReference)MetadataReference.CreateFromFile(r)),
                                            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        var ours   = p.Files.Select(f => f.Tree).ToHashSet();
        var errors = comp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error && ours.Contains(d.Location.SourceTree)).ToList();
        if (errors.Count > 0)
            report.Notes.Add($"The scripts have {errors.Count} error(s) against Netick 2 as found, and names that bind to nothing are not ported:" +
                             string.Concat(errors.Take(10).Select(e => $"\n  - {e}")));
        var n2   = new N2(p.N2Assemblies);
        var plan = new Plan(comp, p.Files, n2, report);
        CallbackWrites.Find(comp, p.Files, n2, report);
        foreach (var f in p.Files)
        {
            var    model = comp.GetSemanticModel(f.Tree);
            var    rw    = new Rewriter(model, n2, plan, report, f.Path);
            var    root  = Usings.Add(rw.Visit(f.Tree.GetRoot()), Usings.Named(model, n2), report);
            string text  = root.ToFullString();
            if (text == f.Text)
                continue;
            f.NewText = text;
            report.Change("Scripts changed");
            var changes = f.Tree.WithRootAndOptions(root, f.Tree.Options).GetChanges(f.Tree);
            var after   = SourceText.From(text);
            report.Lines[f.Path] = pos => after.Lines.GetLineFromPosition(Math.Min(After(changes, pos), after.Length)).LineNumber + 1;
        }
    }

    // Where a position in the original text is in the ported text.
    static int After(IList<TextChange> changes, int pos)
    {
        int shift = 0;
        foreach (var c in changes)
        {
            if (c.Span.End <= pos)
                shift += c.NewText.Length - c.Span.Length;
            else
            {
                if (c.Span.Start < pos)
                    pos = c.Span.Start;
                break;
            }
        }

        return pos + shift;
    }

    public static ISymbol Sym(SemanticModel m, SyntaxNode n)
    {
        var i = m.GetSymbolInfo(n);
        return i.Symbol ?? (i.CandidateSymbols.Length > 0 ? i.CandidateSymbols[0] : null);
    }

}

/// <summary>The usings a ported script needs: Netick 3 keeps some of Netick 2's types in another namespace, as
/// <c>[Networked]</c> in <c>Netick.Unity</c>.</summary>
static class Usings
{
    // The Netick 3 namespaces of the Netick 2 types a script names without qualifying them.
    public static SortedSet<string> Named(SemanticModel m, N2 n2)
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var name in m.SyntaxTree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>())
        {
            if (name.Parent is QualifiedNameSyntax q && q.Right == name || name.Parent is MemberAccessExpressionSyntax ma && ma.Name == name ||
                name.Parent is MemberBindingExpressionSyntax or AliasQualifiedNameSyntax)
                continue;
            var s    = CodePass.Sym(m, name);
            var type = s as INamedTypeSymbol ?? (s is IMethodSymbol { MethodKind: MethodKind.Constructor } c ? c.ContainingType : null);
            if (type == null || type.ContainingType != null || !n2.Is(type))
                continue;
            string n3 = Rules.Types.TryGetValue(type.Name, out string to) ? to : type.Name;
            if (Netick3.Namespaces.TryGetValue(n3, out string ns) || n3.EndsWith("Attribute") && Netick3.Namespaces.TryGetValue(n3[..^9], out ns))
                found.Add(ns);
        }

        return found;
    }

    // A using for each namespace the ported script does not import yet, after its last top-level Netick using (or its
    // last top-level one), outside any #if.
    public static SyntaxNode Add(SyntaxNode root, SortedSet<string> namespaces, Report report)
    {
        if (root is not CompilationUnitSyntax cu)
            return root;
        var imported = cu.DescendantNodes().OfType<UsingDirectiveSyntax>().Where(u => u.Alias == null && u.StaticKeyword == default).Select(u => u.Name.ToString()).ToHashSet();
        foreach (var ns in cu.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>())
            for (string n = ns.Name.ToString(); n.Length > 0; n = n.Contains('.') ? n[..n.LastIndexOf('.')] : "")
                imported.Add(n);
        var missing = namespaces.Where(n => !imported.Contains(n)).ToList();
        if (missing.Count == 0)
            return root;

        int last = -1, netick = -1, depth = 0;
        for (int i = 0; i < cu.Usings.Count; i++)
        {
            foreach (var t in cu.Usings[i].GetLeadingTrivia())
                depth += t.Kind() switch { SyntaxKind.IfDirectiveTrivia => 1, SyntaxKind.EndIfDirectiveTrivia => -1, _ => 0 };
            if (depth != 0 || cu.Usings[i].Alias != null || cu.Usings[i].StaticKeyword != default)
                continue;
            last = i;
            if (cu.Usings[i].Name.ToString().StartsWith("Netick"))
                netick = i;
        }

        int at = netick >= 0 ? netick : last;

        string eol   = cu.ToFullString().Contains("\r\n") ? "\r\n" : "\n";
        var    added = missing.Select(n => ParseCompilationUnit($"using {n};{eol}").Usings[0]).ToList();
        foreach (string n in missing)
            report.Change($"`using {n};` added for the types Netick 3 keeps there");
        return cu.WithUsings(cu.Usings.InsertRange(at + 1, added));
    }
}

/// <summary>What the rewrite needs to know across files: the property type each <c>OnChangedData</c> stands for, the
/// methods that handle a listener callback or sandbox event, and the RPCs that read their caller.</summary>
sealed class Plan
{
    public readonly Dictionary<IMethodSymbol, (Rules.Signature Sig, bool Rename)> Handlers = new(SymbolEqualityComparer.Default);
    public readonly Dictionary<IMethodSymbol, string>                             Context = new(SymbolEqualityComparer.Default);
    public readonly Dictionary<SyntaxNode, string>                                ChangedData = new();

    readonly N2                               _n2;
    readonly CSharpCompilation                _comp;
    readonly Dictionary<ISymbol, ITypeSymbol> _slots     = new(SymbolEqualityComparer.Default);
    readonly HashSet<ISymbol>                 _conflicts = new(SymbolEqualityComparer.Default);
    bool                                      _changed;

    public Plan(CSharpCompilation comp, List<SourceFile> files, N2 n2, Report report)
    {
        _n2   = n2;
        _comp = comp;
        var uses   = new List<(IdentifierNameSyntax Type, ISymbol Slot, SemanticModel Model, string File)>();
        var models = files.Select(f => (f, m: comp.GetSemanticModel(f.Tree))).ToList();
        foreach (var (f, m) in models)
        {
            foreach (var node in f.Tree.GetRoot().DescendantNodes())
            {
                switch (node)
                {
                    case IdentifierNameSyntax id when id.Identifier.Text == "OnChangedData" && n2.Is(CodePass.Sym(m, id)):
                        var slot = SlotOf(id, m);
                        if (slot == null)
                            report.Todo(f.Path, id.SpanStart, "`OnChangedData` takes the property's type here: `OnChangedData<T>`.");
                        else
                        {
                            uses.Add((id, slot, m, f.Path));
                            _slots.TryAdd(slot, null);
                        }

                        break;
                    case IdentifierNameSyntax id when id.Identifier.Text is "CurrentRpcSource" or "CurrentRpcCaller" && n2.Is(CodePass.Sym(m, id)):
                        var rpc = id.FirstAncestorOrSelf<MethodDeclarationSyntax>();
                        if (rpc != null && m.GetDeclaredSymbol(rpc) is { } rs && rs.GetAttributes().Any(a => n2.Is(a.AttributeClass) && a.AttributeClass.Name is "Rpc" or "RpcAttribute"))
                            Context.TryAdd(rs, rs.Parameters.Any(x => x.Name == "context") ? "rpcContext" : "context");
                        break;
                    case MethodDeclarationSyntax md:
                        Method(md, m.GetDeclaredSymbol(md), m, f.Path, report);
                        break;
                    case AssignmentExpressionSyntax a when a.IsKind(SyntaxKind.AddAssignmentExpression) || a.IsKind(SyntaxKind.SubtractAssignmentExpression):
                        if (CodePass.Sym(m, a.Left) is IEventSymbol ev && n2.Is(ev) && ev.ContainingType.Name == "NetworkCallbacks" &&
                            Rules.Signatures.TryGetValue(ev.Name, out var sig) && CodePass.Sym(m, a.Right) is IMethodSymbol h && !n2.Is(h) && h.DeclaringSyntaxReferences.Length > 0)
                            Handle(h.OriginalDefinition, sig, false, f.Path, a, report);
                        break;
                }
            }
        }

        for (_changed = true; _changed;)
        {
            _changed = false;
            foreach (var (f, m) in models)
                foreach (var node in f.Tree.GetRoot().DescendantNodes())
                    Flow(node, m);
        }

        foreach (var (id, slot, m, file) in uses)
        {
            if (_conflicts.Contains(slot))
                report.Todo(file, id.SpanStart, "`OnChangedData` here serves properties of different types: split it, one `OnChangedData<T>` per type.");
            else if (_slots[slot] == null)
                report.Todo(file, id.SpanStart, "`OnChangedData` here takes the property's type, `OnChangedData<T>`, which was not found.");
            else
                ChangedData[id] = _slots[slot].ToMinimalDisplayString(m, id.SpanStart);
        }
    }

    void Handle(IMethodSymbol h, Rules.Signature sig, bool rename, string file, SyntaxNode at, Report report)
    {
        if (Handlers.TryGetValue(h, out var had) && had.Sig != sig)
            report.Todo(file, at.SpanStart, $"`{h.Name}` handles callbacks with different parameters: give each its own method.");
        else
            Handlers[h] = (sig, rename);
    }

    void Method(MethodDeclarationSyntax md, IMethodSymbol ms, SemanticModel m, string file, Report report)
    {
        if (ms == null)
            return;
        if (md.Modifiers.Any(SyntaxKind.OverrideKeyword) && _n2.Of(ms) is IMethodSymbol b && b.ContainingType.Name == "NetworkEventsListener" &&
            Rules.Signatures.TryGetValue(b.Name, out var sig))
            Handle(ms, sig, true, file, md, report);
        foreach (var attr in md.AttributeLists.SelectMany(l => l.Attributes))
        {
            if (CodePass.Sym(m, attr) is not IMethodSymbol ctor || !_n2.Is(ctor) || ctor.ContainingType.Name is not ("OnChanged" or "OnChangedAttribute"))
                continue;
            var arg = attr.ArgumentList?.Arguments.FirstOrDefault();
            if (arg == null || ms.Parameters.Length == 0 || m.GetConstantValue(arg.Expression).Value is not string name)
                continue;
            if (ChangedType(ms.ContainingType, name) is { } t)
                Set(ms.Parameters[0], t);
        }
    }

    // The type a handler of the named member takes. A string's is the NetworkString of its capacity: `size`, 32 if none is given.
    ITypeSymbol ChangedType(INamedTypeSymbol type, string name)
    {
        for (var t = type; t != null; t = t.BaseType)
            foreach (var s in t.GetMembers(name))
            {
                var held = s is IPropertySymbol p ? p.Type : s is IFieldSymbol f ? f.Type : null;
                if (held == null)
                    continue;
                if (held.SpecialType != SpecialType.System_String)
                    return held;
                var a    = s.GetAttributes().FirstOrDefault(x => _n2.Is(x.AttributeClass) && x.AttributeClass.Name is "Networked" or "NetworkedAttribute");
                int size = 0;
                for (int i = 0; a?.AttributeConstructor != null && i < a.ConstructorArguments.Length; i++)
                    if (a.AttributeConstructor.Parameters[i].Name == "size" && a.ConstructorArguments[i].Value is int n)
                        size = n;
                return _comp.GetTypeByMetadataName($"Netick.NetworkString{(size > 1 ? size : 32)}");
            }

        return null;
    }

    void Set(ISymbol slot, ITypeSymbol type)
    {
        if (!_slots.TryGetValue(slot, out var had) || had == null)
        {
            _slots[slot] = type;
            _changed     = true;
        }
        else if (!SymbolEqualityComparer.Default.Equals(had, type))
            _conflicts.Add(slot);
    }

    void Unify(ISymbol a, ISymbol b)
    {
        a = a?.OriginalDefinition;
        b = b?.OriginalDefinition;
        if (a == null || b == null || !_slots.ContainsKey(a) || !_slots.ContainsKey(b))
            return;
        if (_slots[a] != null)
            Set(b, _slots[a]);
        if (_slots[b] != null)
            Set(a, _slots[b]);
    }

    // Where an OnChangedData flows from one slot to another: arguments to parameters, delegate invocations, handlers.
    void Flow(SyntaxNode node, SemanticModel m)
    {
        if (node is InvocationExpressionSyntax inv && CodePass.Sym(m, inv) is IMethodSymbol target)
        {
            ISymbol del = null;
            if (target.MethodKind == MethodKind.DelegateInvoke)
                del = inv.Expression switch
                {
                    MemberAccessExpressionSyntax ma => CodePass.Sym(m, ma.Expression),
                    MemberBindingExpressionSyntax when inv.Parent is ConditionalAccessExpressionSyntax ca => CodePass.Sym(m, ca.Expression),
                    _ => CodePass.Sym(m, inv.Expression),
                };
            var args = inv.ArgumentList.Arguments;
            for (int i = 0; i < args.Count; i++)
            {
                var from = CodePass.Sym(m, args[i].Expression);
                if (from == null)
                    continue;
                if (del != null)
                    Unify(del, from);
                else
                {
                    var p = args[i].NameColon != null
                        ? target.Parameters.FirstOrDefault(x => x.Name == args[i].NameColon.Name.Identifier.Text)
                        : i < target.Parameters.Length ? target.Parameters[i] : null;
                    Unify(p, from);
                }
            }
        }
        else if (node is AssignmentExpressionSyntax a && CodePass.Sym(m, a.Right) is IMethodSymbol { Parameters.Length: > 0 } h)
            Unify(CodePass.Sym(m, a.Left), h.Parameters[0]);
    }

    // The parameter, field, event, property or local whose declared type holds this OnChangedData.
    static ISymbol SlotOf(IdentifierNameSyntax id, SemanticModel m)
    {
        foreach (var a in id.Ancestors())
        {
            switch (a)
            {
                case ParameterSyntax p:
                    return m.GetDeclaredSymbol(p);
                case VariableDeclarationSyntax v:
                    return v.Variables.Count > 0 ? m.GetDeclaredSymbol(v.Variables[0]) : null;
                case PropertyDeclarationSyntax p:
                    return m.GetDeclaredSymbol(p);
                case EventDeclarationSyntax e:
                    return m.GetDeclaredSymbol(e);
                case StatementSyntax or MemberDeclarationSyntax or ExpressionSyntax and not TypeSyntax:
                    return null;
            }
        }

        return null;
    }
}

/// <summary>Change callbacks that write networked state, themselves or through the game's methods, overrides and event
/// handlers they reach. Netick 3 calls them once the change is shown, after the tick that made it, so those writes move.</summary>
static class CallbackWrites
{
    public static void Find(CSharpCompilation comp, List<SourceFile> files, N2 n2, Report report)
    {
        var models    = files.ToDictionary(f => f.Tree, f => (Model: comp.GetSemanticModel(f.Tree), f.Path));
        var overrides = new Dictionary<ISymbol, List<ISymbol>>(SymbolEqualityComparer.Default);
        var listeners = new Dictionary<ISymbol, List<ISymbol>>(SymbolEqualityComparer.Default);
        var handlers  = new List<(ISymbol Method, string File, int Pos)>();
        foreach (var (tree, (m, path)) in models)
        {
            foreach (var node in tree.GetRoot().DescendantNodes())
            {
                switch (node)
                {
                    case MethodDeclarationSyntax md when m.GetDeclaredSymbol(md) is { } ms:
                        for (var b = ms.OverriddenMethod; b != null; b = b.OverriddenMethod)
                            Add(overrides, b.OriginalDefinition, ms);
                        if (md.AttributeLists.SelectMany(l => l.Attributes).Any(a => CodePass.Sym(m, a) is IMethodSymbol c && n2.Is(c) && c.ContainingType.Name is "OnChanged" or "OnChangedAttribute"))
                            handlers.Add((ms, path, md.Identifier.SpanStart));
                        break;
                    case AssignmentExpressionSyntax a when a.IsKind(SyntaxKind.AddAssignmentExpression) && a.Right is not InvocationExpressionSyntax &&
                                                           CodePass.Sym(m, a.Right) is IMethodSymbol h && IsDelegate(CodePass.Sym(m, a.Left)):
                        Add(listeners, CodePass.Sym(m, a.Left).OriginalDefinition, h);
                        break;
                    case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "AddListener" } ma } inv
                        when inv.ArgumentList.Arguments.Count == 1 && CodePass.Sym(m, inv.ArgumentList.Arguments[0].Expression) is IMethodSymbol h && CodePass.Sym(m, ma.Expression) is { } e:
                        Add(listeners, e.OriginalDefinition, h);
                        break;
                }
            }
        }

        foreach (var (handler, file, pos) in handlers)
        {
            var writes = new List<string>();
            var seen   = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            var next   = new Queue<ISymbol>();
            next.Enqueue(handler);
            while (next.Count > 0 && writes.Count < 4)
            {
                var ms = next.Dequeue().OriginalDefinition;
                if (!seen.Add(ms))
                    continue;
                foreach (var r in ms.DeclaringSyntaxReferences)
                {
                    if (!models.TryGetValue(r.SyntaxTree, out var at))
                        continue;
                    foreach (var node in r.GetSyntax().DescendantNodes())
                    {
                        var target = node switch
                        {
                            AssignmentExpressionSyntax a => a.Left,
                            PrefixUnaryExpressionSyntax u when u.IsKind(SyntaxKind.PreIncrementExpression) || u.IsKind(SyntaxKind.PreDecrementExpression) => u.Operand,
                            PostfixUnaryExpressionSyntax u when u.IsKind(SyntaxKind.PostIncrementExpression) || u.IsKind(SyntaxKind.PostDecrementExpression) => u.Operand,
                            _ => null,
                        };
                        if (target != null)
                        {
                            var held = CodePass.Sym(at.Model, target is ElementAccessExpressionSyntax ea ? ea.Expression : target);
                            if (held is IPropertySymbol p && p.GetAttributes().Any(x => n2.Is(x.AttributeClass) && x.AttributeClass.Name is "Networked" or "NetworkedAttribute"))
                            {
                                string w = $"`{p.Name}` in `{Name(ms)}`";
                                if (!writes.Contains(w))
                                    writes.Add(w);
                            }
                            else if (held is IPropertySymbol { SetMethod: { } set } && target is not ElementAccessExpressionSyntax)
                                next.Enqueue(set);
                        }
                        else if (node is InvocationExpressionSyntax inv && CodePass.Sym(at.Model, inv) is IMethodSymbol call)
                        {
                            var called = call.ReducedFrom ?? call;
                            if (called.MethodKind == MethodKind.DelegateInvoke || called.Name == "Invoke" && !called.DeclaringSyntaxReferences.Any(x => models.ContainsKey(x.SyntaxTree)))
                            {
                                var e = inv.Expression switch
                                {
                                    MemberAccessExpressionSyntax ma => CodePass.Sym(at.Model, ma.Expression),
                                    MemberBindingExpressionSyntax when inv.Parent is ConditionalAccessExpressionSyntax ca => CodePass.Sym(at.Model, ca.Expression),
                                    _ => CodePass.Sym(at.Model, inv.Expression),
                                };
                                if (e != null && listeners.TryGetValue(e.OriginalDefinition, out var hs))
                                    hs.ForEach(next.Enqueue);
                            }
                            else
                            {
                                next.Enqueue(called);
                                if (overrides.TryGetValue(called.OriginalDefinition, out var os))
                                    os.ForEach(next.Enqueue);
                            }
                        }
                    }
                }
            }

            if (writes.Count > 0)
                report.Todo(file, pos, $"This change callback writes networked state: {string.Join(", ", writes.Take(3))}{(writes.Count > 3 ? " and more" : "")}. " +
                                       "Netick 3 calls it once the change is shown, a frame or more after the tick that made it, not from the setter: " +
                                       "the write lands late, and a value set and set back within a few ticks may never call it. " +
                                       "Make the write in the tick that makes the change, and keep the callback for what it shows.");
        }
    }

    static void Add(Dictionary<ISymbol, List<ISymbol>> map, ISymbol key, ISymbol value)
    {
        if (!map.TryGetValue(key, out var list))
            map[key] = list = new List<ISymbol>();
        list.Add(value);
    }

    static bool IsDelegate(ISymbol s) => s is IEventSymbol || (s as IFieldSymbol)?.Type.TypeKind == TypeKind.Delegate || (s as IPropertySymbol)?.Type.TypeKind == TypeKind.Delegate;

    // Where a write is: a lambda by the method it is in.
    static string Name(ISymbol s)
    {
        while (s is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction } && s.ContainingSymbol != null)
            s = s.ContainingSymbol;
        return s is IMethodSymbol { AssociatedSymbol: IPropertySymbol p } ? $"{s.ContainingType?.Name}.{p.Name}" : $"{s.ContainingType?.Name}.{s.Name}";
    }
}

/// <summary>Rewrites one script. Every rule asks the semantic model what a name binds to in Netick 2 before it
/// rewrites the node, so a game's own members of the same name are left alone.</summary>
sealed class Rewriter : CSharpSyntaxRewriter
{
    readonly SemanticModel _m;
    readonly N2            _n2;
    readonly Plan          _plan;
    readonly Report        _r;
    readonly string        _file;

    public Rewriter(SemanticModel m, N2 n2, Plan plan, Report r, string file)
    {
        _m    = m;
        _n2   = n2;
        _plan = plan;
        _r    = r;
        _file = file;
    }

    ISymbol Sym(SyntaxNode n)               => CodePass.Sym(_m, n);
    ISymbol N2Of(SyntaxNode n)              => _n2.Of(Sym(n));
    void    Todo(SyntaxNode n, string text) => _r.Todo(_file, n.SpanStart, text);

    void Note(string text)
    {
        if (!_r.Notes.Contains(text))
            _r.Notes.Add(text);
    }

    SyntaxNode Done(string what, SyntaxNode n)
    {
        _r.Change(what);
        return n;
    }

    // A rename that compiles but means something a little different: noted once.
    SyntaxNode Renamed(ISymbol s, string what, SyntaxNode n)
    {
        if (N2.TryRule(Rules.Notes, s, out string note) && !_r.Notes.Contains(note))
            _r.Notes.Add(note);
        return Done(what, n);
    }

    static ExpressionSyntax Expr(string text, SyntaxNode like) => ParseExpression(text).WithTriviaFrom(like);
    static string           Dot(string receiver, string rest)  => receiver == null ? rest : $"{receiver}.{rest}";

    // The rewritten text of a node, without its outer trivia.
    string Text(SyntaxNode n) => Visit(n).WithoutTrivia().ToFullString();

    // The rewritten text of an expression, parenthesized unless it is a primary expression.
    string Operand(ExpressionSyntax e)
    {
        string t = Text(e);
        return e is IdentifierNameSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax or ElementAccessExpressionSyntax or
                    LiteralExpressionSyntax or ParenthesizedExpressionSyntax or ThisExpressionSyntax ? t : $"({t})";
    }

    string Receiver(ExpressionSyntax target) => target is MemberAccessExpressionSyntax ma ? Operand(ma.Expression) : null;

    public override SyntaxNode VisitIdentifierName(IdentifierNameSyntax node)
    {
        if (node.IsVar)
            return node;
        if (_plan.ChangedData.TryGetValue(node, out string t))
            return Done("`OnChangedData` typed by its property", ParseTypeName($"OnChangedData<{t}>").WithTriviaFrom(node));
        var s = N2Of(node);
        if (s == null)
            return node;
        _r.LagCompensation |= s.ContainingAssembly?.Name == "Netick.Unity.Pro";
        if (s is INamedTypeSymbol type)
            return Rules.Types.TryGetValue(type.Name, out string n) ? Done($"`{type.Name}` is `{n}`", node.WithIdentifier(Identifier(n).WithTriviaFrom(node.Identifier))) : node;
        if (!N2.TryRule(Rules.Members, s, out string to))
        {
            if (N2.TryRule(Rules.Manual, s, out string text) && text != null)
                Todo(node, text);
            return node;
        }

        if (to.Length > 0 && !to.Contains('.'))
            return Renamed(s, $"`{s.Name}` is `{to}`", node.WithIdentifier(Identifier(to).WithTriviaFrom(node.Identifier)));
        if (node.Parent is MemberAccessExpressionSyntax ma && ma.Name == node)
            return node;   // the member access rewrites it with its receiver
        if (node.Parent is MemberBindingExpressionSyntax || to.Length == 0)
        {
            Todo(node, $"`{s.Name}`: {(to.Length == 0 ? "drop it" : $"use `{to}`")}.");
            return node;
        }

        return Done($"`{s.Name}` is `{to}`", Expr(to, node));
    }

    public override SyntaxNode VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
    {
        var s = N2Of(node.Name);
        if (s == null)
            return base.VisitMemberAccessExpression(node);
        if (EngineOf(node.Expression, out string sandbox))
        {
            if (!Rules.Engine.TryGetValue(s.Name, out string to) || to.Length == 0)
            {
                Todo(node, $"`Engine.{s.Name}` has no counterpart on the sandbox.");
                return base.VisitMemberAccessExpression(node);
            }

            return Done("`Engine` members are on the sandbox", Expr(Dot(sandbox, to), node));
        }

        if (ClockOf(node.Expression, out string clock) && Rules.Timer.TryGetValue(s.Name, out string member))
            return Done("`Timer` members are on the sandbox", Expr(Dot(clock, member), node));

        if (s.Name is "CurrentRpcSource" or "CurrentRpcCaller" && Enclosing(node) is { } rpc && _plan.Context.TryGetValue(rpc, out string context))
            return Done("RPC caller read from an `RpcContext` parameter", Expr($"{context}.Source", node));
        if (N2.TryRule(Rules.Members, s, out string path) && (path.Length == 0 || path.Contains('.')))
        {
            string recv = Operand(node.Expression);
            return Done(path.Length == 0 ? $"`.{s.Name}` dropped" : $"`{s.Name}` is `{path}`", Expr(path.Length == 0 ? recv : $"{recv}.{path}", node));
        }

        return base.VisitMemberAccessExpression(node);
    }

    // `x.Timer`, Netick 2's clock: the sandbox expression its members move to.
    bool ClockOf(ExpressionSyntax e, out string sandbox)
    {
        sandbox = null;
        if (N2Of(e) is not IPropertySymbol { Name: "Timer" } p)
            return false;
        var ma = e as MemberAccessExpressionSyntax;
        if (p.ContainingType.Name == "NetworkSandbox")
            sandbox = ma != null ? Operand(ma.Expression) : null;
        else if (ma == null || !EngineOf(ma.Expression, out sandbox))
            return false;
        return true;
    }

    IMethodSymbol Enclosing(SyntaxNode n) => n.FirstAncestorOrSelf<MethodDeclarationSyntax>() is { } md ? _m.GetDeclaredSymbol(md) : null;

    // `x.Engine`: the sandbox expression its members move to.
    bool EngineOf(ExpressionSyntax e, out string sandbox)
    {
        sandbox = null;
        if (N2Of(e) is not IPropertySymbol { Name: "Engine" } p)
            return false;
        string recv = e is MemberAccessExpressionSyntax ma ? Operand(ma.Expression) : null;
        sandbox = p.ContainingType.Name == "NetworkSandbox" ? recv : Dot(recv, "Sandbox");
        return true;
    }

    public override SyntaxNode VisitInvocationExpression(InvocationExpressionSyntax node)
    {
        var raw = Sym(node) as IMethodSymbol;
        var m   = _n2.Of(raw) as IMethodSymbol;
        if (m == null)
            return base.VisitInvocationExpression(node);
        var    args = node.ArgumentList.Arguments;
        string recv = Receiver(node.Expression);
        string A(int i) => Text(args[i].Expression);
        string P(int i) => Operand(args[i].Expression);
        switch (N2.Key(m))
        {
            case "NetworkSandbox.Connect" when args.Count >= 2 && args.All(a => a.NameColon == null):
                string data = args.Count == 4 ? $", new System.ReadOnlySpan<byte>({A(2)}, 0, {A(3)})" : args.Count == 3 ? $", {A(2)}" : "";
                return Done("`Connect` takes the address first", Expr($"{Dot(recv, "Connect")}({A(1)}, {A(0)}{data})", node));
            case "NetworkSandbox.GetPlayerById" when args.Count == 1:
                return Done("`GetPlayerById(id)` is the id", Expr(P(0), node));
            case "NetworkBehaviour.ClearState" or "NetworkObject.ClearState" when args.Count > 0:
                return Done("`ClearState` takes no arguments", Expr($"{Dot(recv, "ClearState")}()", node));
            case "NetworkBehaviour.SetStateFrom" or "NetworkObject.SetStateFrom" when m.Parameters[0].Type.Name.EndsWith("StateRef"):
                if (args.Count != 3)
                    break;
                return Done("`SetStateFrom` takes the reference and the world state only", Expr($"{Dot(recv, "SetStateFrom")}({A(0)}, {A(1)})", node));
            case "NetworkBehaviour.SetStateFrom" or "NetworkObject.SetStateFrom" when args.Count == 2:
                return Done("`SetStateFrom` takes the state only", Expr($"{Dot(recv, "SetStateFrom")}({A(0)})", node));
            case "Network.Shutdown" when args.Count > 0:
            case "Network.ShutdownImmediately":
                return Done("`Network.Shutdown()`", Expr($"{Dot(recv, "Shutdown")}()", node));
            case "Network.ShutdownSandbox" when args.Count == 1:
                return Done("`sandbox.Shutdown()`", Expr($"{P(0)}.Shutdown()", node));
            case "NetworkSandbox.AttachEventsListener" when args.Count == 1:
                return Done("`Events.Subscribe`", Expr(Dot(recv, $"Events.Subscribe({A(0)})"), node));
            case "NetworkSandbox.DetachEventsListener" when args.Count == 1:
                return Done("`Events.Unsubscribe`", Expr(Dot(recv, $"Events.Unsubscribe({A(0)})"), node));
            case "NetworkSandbox.StartReplayRecording":
                return Done("`Recorder.Start`", Expr(Dot(recv, args.Count > 0 ? $"Recorder.Start(file: {A(0)})" : "Recorder.Start()"), node));
            case "NetworkSandbox.StopReplayRecording":
                return Done("`Recorder.Stop`", Expr(Dot(recv, "Recorder.Stop()"), node));
            case "OnChangedData.GetPreviousValue":
            case var k when k.StartsWith("OnChangedData.GetPreviousNetwork"):
                return Done("`change.Previous`", Expr(Dot(recv, "Previous"), node));
            case "NetworkBehaviour.GetRef" when raw.TypeArguments.Length == 1:
                return Done("references convert by themselves", Expr($"((NetworkBehaviourRef<{raw.TypeArguments[0].ToMinimalDisplayString(_m, node.SpanStart)}>){recv ?? "this"})", node));
            case "NetworkObject.GetRef":
                return Done("references convert by themselves", Expr($"((NetworkObjectRef){recv ?? "this"})", node));
            case "NetickUnityUtils.SetEnabled" when raw.ReducedFrom != null && args.Count == 2 && recv != null:
                return Done("`sandbox.SetComponentEnabled`", Expr($"{P(0)}.SetComponentEnabled({recv}, {A(1)})", node));
            case "NetickUnityUtils.SetEnabled" when args.Count == 3:
                return Done("`sandbox.SetComponentEnabled`", Expr($"{P(1)}.SetComponentEnabled({A(0)}, {A(2)})", node));
            case "NetworkSandbox.FindObjectOfType" or "NetworkSandbox.FindObjectsOfType" or "NetworkSandbox.FindGameObjectWithTag" or "NetworkSandbox.FindGameObjectsWithTag"
                when ArgumentFor(m, args, "activeOnly") is int ai:
                var found = (InvocationExpressionSyntax)base.VisitInvocationExpression(node);
                var given = found.ArgumentList.Arguments[ai];
                var flipped = Argument(NameColon(IdentifierName("includeInactive")).WithTrailingTrivia(Space), default, Expr(Not(given.Expression), given.Expression)).WithTriviaFrom(given);
                return Done("`activeOnly` is Unity's `includeInactive`, negated", found.WithArgumentList(found.ArgumentList.WithArguments(found.ArgumentList.Arguments.Replace(given, flipped))));
            case "FileReplayTransport.GetLatestReplayFilePathAsync" when node.Parent is not AwaitExpressionSyntax:
                Todo(node, "`GetLatestReplayFilePathAsync()`: `Network.LatestReplay()` returns the path at once.");
                break;
        }

        var r = (InvocationExpressionSyntax)base.VisitInvocationExpression(node);
        if (m.Name is "SetInput" or "GetInput" or "FetchInput")
            r = RenameArgument(r, "index", "player", "input's `index:` is `player:`");
        r = RenameArgument(r, "inputSource", "inputOwner", "`inputSource:` is `inputOwner:`");
        return RenameArgument(r, "includeInputSource", "includeInputOwner", "`includeInputSource:` is `includeInputOwner:`");
    }

    // The index of the argument given for parameter `name`, by name or position; null when it is left out.
    static int? ArgumentFor(IMethodSymbol m, SeparatedSyntaxList<ArgumentSyntax> args, string name)
    {
        for (int i = 0; i < args.Count; i++)
            if (args[i].NameColon != null ? args[i].NameColon.Name.Identifier.Text == name : i < m.Parameters.Length && m.Parameters[i].Name == name)
                return i;
        return null;
    }

    // The negation of a rewritten bool expression: a literal flips and a leading `!` drops.
    static string Not(ExpressionSyntax e) => e switch
    {
        LiteralExpressionSyntax l when l.IsKind(SyntaxKind.TrueLiteralExpression) => "false",
        LiteralExpressionSyntax l when l.IsKind(SyntaxKind.FalseLiteralExpression) => "true",
        PrefixUnaryExpressionSyntax u when u.IsKind(SyntaxKind.LogicalNotExpression) => u.Operand.WithoutTrivia().ToFullString(),
        IdentifierNameSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax or
            ElementAccessExpressionSyntax or ParenthesizedExpressionSyntax => $"!{e.WithoutTrivia().ToFullString()}",
        _ => $"!({e.WithoutTrivia().ToFullString()})",
    };

    InvocationExpressionSyntax RenameArgument(InvocationExpressionSyntax r, string from, string to, string what)
    {
        if (!r.ArgumentList.Arguments.Any(a => a.NameColon?.Name.Identifier.Text == from))
            return r;
        var renamed = r.ArgumentList.Arguments.Select(a => a.NameColon?.Name.Identifier.Text == from ? a.WithNameColon(a.NameColon.WithName(IdentifierName(to))) : a);
        return (InvocationExpressionSyntax)Done(what, r.WithArgumentList(r.ArgumentList.WithArguments(SeparatedList(renamed, r.ArgumentList.Arguments.GetSeparators()))));
    }

    // Lag Compensation for GameObjects is in the Netick.Unity namespace.
    public override SyntaxNode VisitUsingDirective(UsingDirectiveSyntax node)
    {
        if (node.Alias != null || node.StaticKeyword != default || node.Name?.ToString() != "Netick.Unity.Pro")
            return base.VisitUsingDirective(node);
        _r.LagCompensation = true;
        var usings = node.Parent is CompilationUnitSyntax cu ? cu.Usings : ((BaseNamespaceDeclarationSyntax)node.Parent).Usings;
        if (usings.Any(u => u.Alias == null && u.Name?.ToString() == "Netick.Unity"))
            return Done("`using Netick.Unity.Pro;` dropped", null);
        return Done("`using Netick.Unity.Pro;` is `using Netick.Unity;`", node.WithName(ParseName("Netick.Unity").WithTriviaFrom(node.Name)));
    }

    // A player or connection was an object, so null was no player; a peer id is a struct with Invalid for none.
    public override SyntaxNode VisitLiteralExpression(LiteralExpressionSyntax node)
    {
        if (node.IsKind(SyntaxKind.NullLiteralExpression) && IsPlayer(_m.GetTypeInfo(node).ConvertedType))
            return Done("`null` player is `NetworkPlayerId.Invalid`", Expr("NetworkPlayerId.Invalid", node));
        return base.VisitLiteralExpression(node);
    }

    // `player == null` compiles against a struct too, and is then always false.
    public override SyntaxNode VisitBinaryExpression(BinaryExpressionSyntax node)
    {
        if (!node.IsKind(SyntaxKind.EqualsExpression) && !node.IsKind(SyntaxKind.NotEqualsExpression))
            return base.VisitBinaryExpression(node);
        bool leftNull = node.Left.IsKind(SyntaxKind.NullLiteralExpression), rightNull = node.Right.IsKind(SyntaxKind.NullLiteralExpression);
        if (leftNull == rightNull || !IsPlayer(_m.GetTypeInfo(leftNull ? node.Right : node.Left).Type))
            return base.VisitBinaryExpression(node);
        var r = (BinaryExpressionSyntax)base.VisitBinaryExpression(node);
        _r.Change("`null` player is `NetworkPlayerId.Invalid`");
        return leftNull ? r.WithLeft(Expr("NetworkPlayerId.Invalid", r.Left)) : r.WithRight(Expr("NetworkPlayerId.Invalid", r.Right));
    }

    // A Netick 2 player or connection type, which Netick 3 names by a peer id.
    bool IsPlayer(ITypeSymbol t)
    {
        for (; t != null; t = t.BaseType)
            if (_n2.Is(t) && Rules.Types.TryGetValue(t.Name, out string to) && to == "NetworkPlayerId")
                return true;
        return false;
    }

    public override SyntaxNode VisitAwaitExpression(AwaitExpressionSyntax node)
    {
        if (node.Expression is InvocationExpressionSyntax inv && N2Of(inv) is IMethodSymbol { Name: "GetLatestReplayFilePathAsync" })
            return Done("`Network.LatestReplay()`", Expr("Network.LatestReplay()", node));
        return base.VisitAwaitExpression(node);
    }

    public override SyntaxNode VisitDeclarationExpression(DeclarationExpressionSyntax node)
    {
        if (node.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax inv } } && !node.Type.IsVar &&
            N2Of(inv) is IMethodSymbol { Name: "TryGetConnectionRefusalData" })
            return Done("refusal data is a `ReadOnlySpan<byte>`", node.WithType(ParseTypeName("System.ReadOnlySpan<byte>").WithTriviaFrom(node.Type)));
        return base.VisitDeclarationExpression(node);
    }

    public override SyntaxNode VisitAssignmentExpression(AssignmentExpressionSyntax node)
    {
        if (node.IsKind(SyntaxKind.SimpleAssignmentExpression) && N2Of(node.Left) is IPropertySymbol { Name: "InputSource" } p && node.Parent is ExpressionStatementSyntax)
        {
            string recv   = node.Left is MemberAccessExpressionSyntax ma ? Operand(ma.Expression) : null;
            string target = p.ContainingType.Name == "NetworkObject" ? recv : Dot(recv, "Object");
            return Done("input owner set with `SetInputOwner`", Expr($"{Dot(target, "SetInputOwner")}({Text(node.Right)})", node));
        }

        if ((node.IsKind(SyntaxKind.AddAssignmentExpression) || node.IsKind(SyntaxKind.SubtractAssignmentExpression)) &&
            N2Of(node.Left) is IEventSymbol { ContainingType.Name: "NetworkCallbacks" } ev && Rules.Signatures.TryGetValue(ev.Name, out var sig) &&
            node.Right is LambdaExpressionSyntax lambda)
        {
            var r = (AssignmentExpressionSyntax)base.VisitAssignmentExpression(node);
            return r.WithRight(Lambda(lambda, (LambdaExpressionSyntax)r.Right, sig));
        }

        if (node.Left is ElementAccessExpressionSyntax el && IsNetworkedCollection(Sym(el.Expression)) && node.Parent is ExpressionStatementSyntax)
        {
            string value = node.IsKind(SyntaxKind.SimpleAssignmentExpression) ? Text(node.Right) : $"{Text(el)} {node.OperatorToken.Text[..^1]} {Operand(node.Right)}";
            return Done("element writes on a `[Networked]` collection use `Set`", Expr($"{Text(el.Expression)}.Set({Keys(el)}, {value})", node));
        }

        return base.VisitAssignmentExpression(node);
    }

    public override SyntaxNode VisitPostfixUnaryExpression(PostfixUnaryExpressionSyntax node) => Step(node, node.Operand, node.OperatorToken) ?? base.VisitPostfixUnaryExpression(node);
    public override SyntaxNode VisitPrefixUnaryExpression(PrefixUnaryExpressionSyntax node) => Step(node, node.Operand, node.OperatorToken) ?? base.VisitPrefixUnaryExpression(node);

    // `Items[i]++` on a [Networked] collection, a property in Netick 3, written through `Set`.
    SyntaxNode Step(ExpressionSyntax node, ExpressionSyntax operand, SyntaxToken op)
    {
        if (operand is not ElementAccessExpressionSyntax el || op.Text is not ("++" or "--") || node.Parent is not ExpressionStatementSyntax || !IsNetworkedCollection(Sym(el.Expression)))
            return null;
        return Done("element writes on a `[Networked]` collection use `Set`", Expr($"{Text(el.Expression)}.Set({Keys(el)}, {Text(el)} {op.Text[0]} 1)", node));
    }

    string Keys(ElementAccessExpressionSyntax el) => string.Join(", ", el.ArgumentList.Arguments.Select(a => Text(a.Expression)));

    // A [Networked] collection field of Netick 2, which Netick 3 makes a get-only property.
    bool IsNetworkedCollection(ISymbol s) =>
        s is IFieldSymbol f && f.GetAttributes().Any(a => _n2.Is(a.AttributeClass) && a.AttributeClass.Name is "Networked" or "NetworkedAttribute") &&
        _n2.Is(f.Type) && f.Type.AllInterfaces.Any(i => i.Name == "INetworkCollection");

    // `x?.SetEnabled(sandbox, on)`: the sandbox's call throws on null, so the null test stays.
    public override SyntaxNode VisitExpressionStatement(ExpressionStatementSyntax node)
    {
        if (node.Expression is ConditionalAccessExpressionSyntax { WhenNotNull: InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax } inv } ca &&
            _n2.Of(Sym(inv)) is IMethodSymbol m && N2.Key(m) == "NetickUnityUtils.SetEnabled" && inv.ArgumentList.Arguments.Count == 2)
        {
            var    a      = inv.ArgumentList.Arguments;
            string target = Text(ca.Expression);
            return Done("`sandbox.SetComponentEnabled`", ParseStatement($"if ({target} != null) {Operand(a[0].Expression)}.SetComponentEnabled({target}, {Text(a[1].Expression)});").WithTriviaFrom(node));
        }

        return base.VisitExpressionStatement(node);
    }

    // A listener callback's or event handler's parameters, as Netick 3 passes them.
    ParameterListSyntax Reshape(
        SeparatedSyntaxList<ParameterSyntax> original,
        SeparatedSyntaxList<ParameterSyntax> rewritten,
        Rules.Signature                      sig,
        bool                                 typed,
        SyntaxNode                           body)
    {
        var list = new List<string>();
        if (sig.Before != null)
            list.Add(typed ? sig.Before : sig.Before.Split(' ')[^1]);
        foreach (int i in sig.Keep.Where(i => i < rewritten.Count))
            list.Add(rewritten[i].WithoutTrivia().ToFullString());
        if (sig.After != null)
            list.Add(typed ? sig.After : sig.After.Split(' ')[^1]);
        for (int i = 0; i < original.Count; i++)
        {
            if (sig.Keep.Contains(i) || body == null || _m.GetDeclaredSymbol(original[i]) is not { } dropped)
                continue;
            if (body.DescendantNodes().OfType<IdentifierNameSyntax>().Any(id => id.Identifier.Text == dropped.Name && SymbolEqualityComparer.Default.Equals(Sym(id), dropped)))
                Todo(original[i], $"`{dropped.Name}` is not passed to `{sig.Name}` in Netick 3.");
        }

        return ParseParameterList($"({string.Join(", ", list)})");
    }

    ExpressionSyntax Lambda(LambdaExpressionSyntax original, LambdaExpressionSyntax rewritten, Rules.Signature sig)
    {
        var (op, rp) = (original, rewritten) switch
        {
            (ParenthesizedLambdaExpressionSyntax o, ParenthesizedLambdaExpressionSyntax r) => (o.ParameterList.Parameters, r.ParameterList.Parameters),
            (SimpleLambdaExpressionSyntax o, SimpleLambdaExpressionSyntax r) => (SingletonSeparatedList(o.Parameter), SingletonSeparatedList(r.Parameter)),
            _ => default,
        };
        bool typed = op.Count > 0 && op[0].Type != null;
        var  list  = Reshape(op, rp, sig, typed, original.Body).WithTrailingTrivia(Space);
        _r.Change("handler lambdas take Netick 3's parameters");
        var (block, body) = (rewritten.Block, rewritten.ExpressionBody);
        if (sig.ServerOnly && list.Parameters.Count > 0)
        {
            var    first   = list.Parameters[0];
            string sandbox = first.Identifier.Text.Length > 0 ? first.Identifier.Text : first.Type?.ToString();   // `(s, p)` parses as types
            if (block != null && !ChecksPeer(block.Statements.FirstOrDefault()))
                block = ServerChecked(block, sandbox, sig, Indent(original.FirstAncestorOrSelf<StatementSyntax>() ?? (SyntaxNode)original));
            else if (body != null)
            {
                block = (BlockSyntax)ParseStatement($"{{ if (!{sandbox}.IsServer) return; {body.WithoutTrivia().ToFullString()}; }}").WithTriviaFrom(body);
                body  = null;
                Checked(sig);
            }
        }

        return ParenthesizedLambdaExpression(rewritten.AsyncKeyword, list, rewritten.ArrowToken, block, body).WithTriviaFrom(rewritten);
    }

    string Eol => _m.SyntaxTree.GetText().ToString().Contains("\r\n") ? "\r\n" : "\n";

    // The whitespace a line starts with before this node.
    static string Indent(SyntaxNode n)
    {
        var lead = n.GetLeadingTrivia();
        return lead.Count > 0 && lead[^1].IsKind(SyntaxKind.WhitespaceTrivia) ? lead[^1].ToString() : "";
    }

    // A handler that tests which peer it runs on first needs no server check.
    static bool ChecksPeer(StatementSyntax first) =>
        first is IfStatementSyntax i && i.Condition.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(n => n.Identifier.Text is "IsServer" or "IsClient" or "IsHost");

    void Checked(Rules.Signature sig) => _r.Change($"`{sig.Name}` handlers return on every peer but the server, the only one Netick 2 told");

    // What `inner` adds to `outer`, else four spaces.
    static string Step(string outer, string inner) => inner.Length > outer.Length && inner.StartsWith(outer) ? inner[outer.Length..] : "    ";

    // Netick 2 told only the server of this callback and Netick 3 tells every member: the handler returns on the others.
    MethodDeclarationSyntax ServerCheck(MethodDeclarationSyntax original, MethodDeclarationSyntax r, Rules.Signature sig)
    {
        if (r.ParameterList.Parameters.Count == 0)
            return r;
        string sandbox = r.ParameterList.Parameters[0].Identifier.Text, outer = Indent(original);
        if (r.Body != null)
            return ChecksPeer(r.Body.Statements.FirstOrDefault()) ? r : r.WithBody(ServerChecked(r.Body, sandbox, sig, outer));
        if (r.ExpressionBody == null)
            return r;
        string step = Step(original.Parent is TypeDeclarationSyntax t ? Indent(t) : "", outer), inner = outer + step, eol = Eol;
        var block = (BlockSyntax)ParseStatement($"{outer}{{{eol}{inner}if (!{sandbox}.IsServer){eol}{inner}{step}return;{eol}" +
                                                    $"{inner}{r.ExpressionBody.Expression.WithoutTrivia().ToFullString()};{eol}{outer}}}{eol}");
        Checked(sig);
        return r.WithParameterList(r.ParameterList.WithTrailingTrivia(EndOfLine(eol))).WithExpressionBody(null).WithSemicolonToken(default).WithBody(block);
    }

    // The check as the block's first statement, indented as its statements are. An empty handler needs none.
    BlockSyntax ServerChecked(BlockSyntax block, string sandbox, Rules.Signature sig, string outer)
    {
        if (block.Statements.Count == 0)
            return block;
        string inner = Indent(block.Statements[0]);
        Checked(sig);
        return block.WithStatements(block.Statements.Insert(0, ParseStatement($"{inner}if (!{sandbox}.IsServer){Eol}{inner}{Step(outer, inner)}return;{Eol}")));
    }

    public override SyntaxNode VisitMethodDeclaration(MethodDeclarationSyntax node)
    {
        var    ms      = _m.GetDeclaredSymbol(node);
        string rename  = null;
        bool   handler = _plan.Handlers.TryGetValue(ms, out var h);
        if (!handler && node.Modifiers.Any(SyntaxKind.OverrideKeyword) && _n2.Of(ms) is IMethodSymbol b && !SymbolEqualityComparer.Default.Equals(b, ms))
        {
            if (N2.TryRule(Rules.Members, b, out string to) && to.Length > 0 && !to.Contains('.'))
                rename = to;
            else if (N2.TryRule(Rules.Manual, b, out string text) && text != null)
                Todo(node, text);
        }

        var r = (MethodDeclarationSyntax)base.VisitMethodDeclaration(node);
        if (handler)
        {
            r = r.WithParameterList(Reshape(node.ParameterList.Parameters, r.ParameterList.Parameters, h.Sig, true, (SyntaxNode)node.Body ?? node.ExpressionBody)
                                    .WithTriviaFrom(r.ParameterList));
            _r.Change("handlers take Netick 3's parameters");
            if (h.Rename)
                rename = h.Sig.Name;
            if (h.Sig.ServerOnly)
                r = ServerCheck(node, r, h.Sig);
        }

        if (rename != null && rename != node.Identifier.Text)
            r = (MethodDeclarationSyntax)Renamed(_n2.Of(ms), $"`{node.Identifier.Text}` is `{rename}`", r.WithIdentifier(Identifier(rename).WithTriviaFrom(r.Identifier)));
        if (_plan.Context.TryGetValue(ms, out string context))
        {
            string ps = r.ParameterList.Parameters.ToFullString().Trim();
            r = r.WithParameterList(ParseParameterList($"({ps}{(ps.Length > 0 ? ", " : "")}RpcContext {context} = default)").WithTriviaFrom(r.ParameterList));
        }

        return r;
    }

    // The name of the constructor parameter an attribute argument sets.
    static string Param(IMethodSymbol ctor, AttributeArgumentSyntax a, int i) =>
        a.NameColon != null ? a.NameColon.Name.Identifier.Text : a.NameEquals == null && i < ctor.Parameters.Length ? ctor.Parameters[i].Name : null;

    public override SyntaxNode VisitAttribute(AttributeSyntax node)
    {
        if (Sym(node) is not IMethodSymbol ctor || !_n2.Is(ctor))
            return base.VisitAttribute(node);
        string type = ctor.ContainingType.Name;
        if (type is "Rpc" or "RpcAttribute")
            return KeepUnreliable(node, ctor, (AttributeSyntax)base.VisitAttribute(node));
        if (node.ArgumentList == null || type is not ("Networked" or "NetworkedAttribute" or "OnChanged" or "OnChangedAttribute" or "Smooth" or "SmoothAttribute"))
            return base.VisitAttribute(node);
        var  parts   = new List<string>();
        bool changed = false;
        for (int i = 0; i < node.ArgumentList.Arguments.Count; i++)
        {
            var    a = node.ArgumentList.Arguments[i];
            string v = Text(a.Expression);
            switch (Param(ctor, a, i))
            {
                case "size":
                    parts.Add($"capacity: {v}");
                    changed = true;
                    break;
                case "relevancy":
                    changed = true;
                    if (Sym(a.Expression) is IFieldSymbol { Name: "InputSource" })
                        parts.Add("relevancy: Relevancy.InputOwner");
                    else if (Sym(a.Expression) is not IFieldSymbol { Name: "Everyone" })
                        Todo(a, "`relevancy:` takes `Relevancy.Everyone`, `Relevancy.InputOwner` or `Relevancy.StateOwner`.");
                    break;
                case "precision" when a.NameColon == null:
                    parts.Add($"precision: {v}");
                    changed = true;
                    break;
                case "ensureSafety":
                    changed = true;
                    break;
                case "auto":
                    changed = true;
                    if (v != "true")
                    {
                        bool angle = UsesAngleLerp(node);
                        if (angle)
                            parts.Add("angle: true");
                        Note(angle
                            ? "`[Smooth(false)]`: rewritten to `[Smooth(angle: true)]` because this class interpolates the property with `LerpAngle`. " +
                              "During `NetworkRender` the property reads its angle-interpolated value directly; remove the manual `LerpAngle` call if no longer needed."
                            : "`[Smooth(false)]`: Netick 3 has no such switch. During `NetworkRender` the property reads its interpolated value, and " +
                              "everywhere else the simulation's; for angles wrapped at 360 degrees, use `[Smooth(angle: true)]`; `TryGetInterpolator` gives the interpolation for a custom curve.");
                    }

                    break;
                case "interpolationSource":
                    parts.Add($"source: {v}");
                    changed = true;
                    break;
                case "invokeDuringResimulation":
                    Todo(a, "Change callbacks run once a frame at render, never in a resimulation. A handler that applies the value to the engine " +
                            "(a Transform's rotation, say) does it in an override of `NetcodeIntoGameEngine`, which runs when state is received or " +
                            "rolled back; game rules run in the tick that writes the value.");
                    changed = true;
                    break;
                default:
                    parts.Add(Text(a));
                    break;
            }
        }

        if (!changed)
            return base.VisitAttribute(node);
        _r.Change($"`[{type}]` arguments");
        return node.WithArgumentList(parts.Count == 0 ? null : ParseAttributeArgumentList($"({string.Join(", ", parts)})"));
    }

    // True when the enclosing type interpolates this [Smooth(false)] property using LerpAngle.
    static bool UsesAngleLerp(AttributeSyntax attr)
    {
        if (attr.FirstAncestorOrSelf<PropertyDeclarationSyntax>() is not { } prop ||
            prop.FirstAncestorOrSelf<TypeDeclarationSyntax>() is not { } decl)
            return false;
        string name = prop.Identifier.Text;
        bool hasLerpAngle = false, hasPropInterp = false;
        foreach (var inv in decl.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            string called = inv.Expression switch
            {
                MemberAccessExpressionSyntax ma => ma.Name.Identifier.Text,
                IdentifierNameSyntax id => id.Identifier.Text,
                _ => null
            };
            if (called == "LerpAngle")
                hasLerpAngle = true;
            else if (called is "FindInterpolator" or "TryGetInterpolator")
            {
                string args = inv.ArgumentList.ToString();
                if (args.Contains($"nameof({name})") || args.Contains($"\"{name}\""))
                    hasPropInterp = true;
            }
        }

        return hasLerpAngle && hasPropInterp;
    }

    // Netick 2's RPCs are unreliable unless they say otherwise, and Netick 3's reliable: write Netick 2's default out.
    AttributeSyntax KeepUnreliable(AttributeSyntax original, IMethodSymbol ctor, AttributeSyntax r)
    {
        var given = original.ArgumentList?.Arguments ?? default;
        for (int i = 0; i < given.Count; i++)
            if (Param(ctor, given[i], i) == "isReliable")
                return r;
        _r.Change("`[Rpc]` without `isReliable` gets `isReliable: false`, Netick 2's default");
        string ps = r.ArgumentList?.Arguments.ToFullString().Trim() ?? "";
        return r.WithArgumentList(ParseAttributeArgumentList($"({ps}{(ps.Length > 0 ? ", " : "")}isReliable: false)"));
    }

    public override SyntaxNode VisitStructDeclaration(StructDeclarationSyntax node) => DropNetworked(node, (TypeDeclarationSyntax)base.VisitStructDeclaration(node));
    public override SyntaxNode VisitClassDeclaration(ClassDeclarationSyntax node)   => DropNetworked(node, (TypeDeclarationSyntax)base.VisitClassDeclaration(node));

    // [Networked] on a type: Netick 3 takes it on members only.
    SyntaxNode DropNetworked(TypeDeclarationSyntax original, TypeDeclarationSyntax r)
    {
        for (int i = original.AttributeLists.Count - 1; i >= 0; i--)
        {
            var drop = original.AttributeLists[i].Attributes.Select((a, k) => (a, k))
                               .Where(x => Sym(x.a) is IMethodSymbol c && _n2.Is(c) && c.ContainingType.Name is "Networked" or "NetworkedAttribute")
                               .Select(x => x.k).ToList();
            if (drop.Count == 0)
                continue;
            _r.Change("`[Networked]` on a type removed");
            var list = r.AttributeLists[i];
            if (drop.Count < list.Attributes.Count)
            {
                r = r.WithAttributeLists(r.AttributeLists.Replace(list, list.WithAttributes(SeparatedList(list.Attributes.Where((_, k) => !drop.Contains(k))))));
                continue;
            }

            var  lead    = list.GetLeadingTrivia();
            bool ownLine = list.GetTrailingTrivia().Any(t => t.IsKind(SyntaxKind.EndOfLineTrivia));
            if (ownLine && lead.Count > 0 && lead[^1].IsKind(SyntaxKind.WhitespaceTrivia))
                lead = lead.RemoveAt(lead.Count - 1);
            r = r.WithAttributeLists(r.AttributeLists.RemoveAt(i));
            var next = r.AttributeLists.Count > i ? r.AttributeLists[i].GetFirstToken() : r.Modifiers.Count > 0 ? r.Modifiers[0] : r.Keyword;
            r = r.ReplaceToken(next, next.WithLeadingTrivia(lead.AddRange(next.LeadingTrivia)));
        }

        return r;
    }

    // A [Networked] collection field is a get-only property in Netick 3.
    public override SyntaxNode VisitFieldDeclaration(FieldDeclarationSyntax node)
    {
        var r = (FieldDeclarationSyntax)base.VisitFieldDeclaration(node);
        if (node.Declaration.Variables.Count != 1 || _m.GetDeclaredSymbol(node.Declaration.Variables[0]) is not IFieldSymbol f || !IsNetworkedCollection(f))
            return r;
        var  stripped = r.WithModifiers(TokenList(r.Modifiers.Where(t => !t.IsKind(SyntaxKind.ReadOnlyKeyword))));
        var  v        = stripped.Declaration.Variables[0];
        var  create   = node.Declaration.Variables[0].Initializer?.Value as BaseObjectCreationExpressionSyntax;
        bool sized    = node.AttributeLists.SelectMany(l => l.Attributes).Any(a => Sym(a) is IMethodSymbol c && c.ContainingType.Name is "Networked" or "NetworkedAttribute" &&
                                                                                    a.ArgumentList != null && a.ArgumentList.Arguments.Select((x, i) => Param(c, x, i)).Contains("size"));
        if (!sized && create?.ArgumentList?.Arguments.Count == 1)
        {
            // The capacity was the constructor's argument: Netick 3 takes it on the attribute.
            var    a    = stripped.AttributeLists.SelectMany(l => l.Attributes).First(a => a.Name.ToString() is "Networked" or "NetworkedAttribute" or "Netick.Networked");
            string args = a.ArgumentList?.Arguments.ToFullString().Trim();
            stripped = stripped.ReplaceNode(a, a.WithArgumentList(ParseAttributeArgumentList($"({(string.IsNullOrEmpty(args) ? "" : args + ", ")}capacity: {Text(create.ArgumentList.Arguments[0].Expression)})")));
            v        = stripped.Declaration.Variables[0];
        }

        bool array = f.Type.OriginalDefinition.Name == "NetworkArray";
        if (!array && create?.Initializer != null)
            Todo(node, $"`{f.Name}`: only an array takes starting values in Netick 3.");
        string full = stripped.ToFullString();
        string init = v.Initializer != null && array ? $" = {v.Initializer.Value.WithoutTrivia().ToFullString()};" : "";
        string text = full[..v.Identifier.Span.End] + " { get; }" + init + stripped.SemicolonToken.TrailingTrivia.ToFullString();
        return Done("`[Networked]` collections are get-only properties", ParseMemberDeclaration(text));
    }

    // Netick 2's launch data: Netick 3's has its fields under other names and takes a transport, not its provider. A struct's
    // default mode was Server; Netick 3's is Host.
    public override SyntaxNode VisitObjectCreationExpression(ObjectCreationExpressionSyntax node)
    {
        if (Sym(node.Type) is not INamedTypeSymbol { Name: "SandboxLaunchData" } t || !_n2.Is(t))
            return base.VisitObjectCreationExpression(node);
        var set = new List<string>();
        foreach (var e in node.Initializer?.Expressions ?? default)
        {
            string field = e is AssignmentExpressionSyntax { Left: IdentifierNameSyntax name } ? name.Identifier.Text : null;
            string value = field != null ? Text(((AssignmentExpressionSyntax)e).Right) : null;
            switch (field)
            {
                case "StartMode":
                    set.Add($"Mode = {value}");
                    break;
                case "TransportProvider":
                    set.Add($"Transport = {value}.MakeTransportInstance()");
                    break;
                case "NetworkedPrefabs":
                    set.Add($"Prefabs = {value}");
                    break;
                case "SandboxPrefab" or "Config" or "Port":
                    set.Add($"{field} = {value}");
                    break;
                default:
                    Todo(e, "Set Netick 3's `SandboxLaunchData` here by hand: `Mode`, `Transport`, `Port`, `Prefabs`, `Config` and `SandboxPrefab`.");
                    return base.VisitObjectCreationExpression(node);
            }
        }

        if (!set.Exists(s => s.StartsWith("Mode = ", StringComparison.Ordinal)))
            set.Insert(0, "Mode = NetworkStartMode.Server");
        return Done("launch data", Expr($"new SandboxLaunchData {{ {string.Join(", ", set)} }}", node));
    }
}
