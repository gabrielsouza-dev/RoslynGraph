using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using RoslynGraph.Model;

namespace RoslynGraph.Building;

/// <summary>
/// Extrai tipos, membros e relações de um documento C#. Não tem estado: cada documento gera um
/// <see cref="GraphFragment"/> independente, o que permite processar documentos em paralelo.
/// </summary>
internal static class CSharpDocumentExtractor
{
    public static async Task<GraphFragment> ExtractAsync(Document document, string projectName, GraphBuildOptions options, CancellationToken ct)
    {
        var fragment = new GraphFragment();
        var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
        var model = await document.GetSemanticModelAsync(ct).ConfigureAwait(false);
        if (root is null || model is null)
        {
            fragment.Diagnostics.Add($"Could not analyze document '{document.FilePath ?? document.Name}'.");
            return fragment;
        }

        var ctx = new Context(fragment, model, projectName, options, ct);

        if (root is CompilationUnitSyntax unit && unit.Members.Any(m => m is GlobalStatementSyntax))
            ExtractTopLevelStatements(ctx, unit);

        // Cada declaração de tipo é visitada uma única vez; membros vêm só de Members diretos,
        // então tipos aninhados não duplicam membros (defeito D-14).
        foreach (var declaration in root.DescendantNodes(n => n is not BaseMethodDeclarationSyntax and not BasePropertyDeclarationSyntax))
        {
            switch (declaration)
            {
                case BaseTypeDeclarationSyntax typeDecl:
                    ExtractType(ctx, typeDecl);
                    break;
                case DelegateDeclarationSyntax delegateDecl when model.GetDeclaredSymbol(delegateDecl, ct) is INamedTypeSymbol d:
                    AddTypeNode(ctx, d, delegateDecl);
                    break;
            }
        }

        return fragment;
    }

    private sealed record Context(GraphFragment Fragment, SemanticModel Model, string Project, GraphBuildOptions Options, CancellationToken Ct);

    private static void ExtractType(Context ctx, BaseTypeDeclarationSyntax typeDecl)
    {
        if (ctx.Model.GetDeclaredSymbol(typeDecl, ctx.Ct) is not INamedTypeSymbol symbol) return;
        var typeId = AddTypeNode(ctx, symbol, typeDecl);

        if (symbol.TypeKind == TypeKind.Class && symbol.BaseType is { SpecialType: not SpecialType.System_Object } baseType)
            AddEdge(ctx, typeId, baseType, EdgeKinds.Inherits);

        foreach (var iface in symbol.Interfaces)
            AddEdge(ctx, typeId, iface, EdgeKinds.Implements);

        if (typeDecl is not TypeDeclarationSyntax withMembers) return; // enum: membros não viram nós

        // Primary constructor (C# 12 / records posicionais): parâmetros são dependências do tipo (D-23).
        if (withMembers.ParameterList is { } primaryParameters)
        {
            foreach (var parameter in primaryParameters.Parameters)
                if (ctx.Model.GetDeclaredSymbol(parameter, ctx.Ct) is IParameterSymbol p)
                    AddUses(ctx, typeId, typeId, p.Type);
        }

        foreach (var member in withMembers.Members)
        {
            switch (member)
            {
                case BaseFieldDeclarationSyntax field:
                    foreach (var variable in field.Declaration.Variables)
                        if (ctx.Model.GetDeclaredSymbol(variable, ctx.Ct) is { } fieldSymbol)
                            ExtractMember(ctx, typeId, fieldSymbol, variable, bodyOwner: variable);
                    break;
                case BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax:
                    if (ctx.Model.GetDeclaredSymbol(member, ctx.Ct) is { } memberSymbol)
                        ExtractMember(ctx, typeId, memberSymbol, member, bodyOwner: member);
                    break;
            }
        }
    }

    /// <summary>
    /// Top-level statements: o compilador sintetiza <c>Program.&lt;Main&gt;$</c>. Criamos o tipo <c>Program</c> e um
    /// membro de ponto de entrada cujo "corpo" são os statements globais (D-21).
    /// </summary>
    private static void ExtractTopLevelStatements(Context ctx, CompilationUnitSyntax unit)
    {
        if (ctx.Model.GetDeclaredSymbol(unit, ctx.Ct) is not IMethodSymbol entryPoint) return;

        var programType = entryPoint.ContainingType;
        var typeId = SymbolIds.For(programType);
        ctx.Fragment.Nodes.Add(new GraphNode
        {
            Id = typeId,
            Kind = NodeKinds.Class,
            Name = programType.Name,
            ParentId = AddNamespaceChain(ctx, programType.ContainingNamespace),
            Project = ctx.Project,
            Accessibility = "internal",
        }.Set(NodeProperties.Modifiers, "static"));

        var statements = unit.Members.OfType<GlobalStatementSyntax>().ToList();
        var id = SymbolIds.For(entryPoint);
        var first = LocationOf(statements[0]);
        var last = LocationOf(statements[^1]);
        ctx.Fragment.Nodes.Add(new GraphNode
        {
            Id = id,
            Kind = NodeKinds.Method,
            Name = entryPoint.Name,
            ParentId = typeId,
            Project = ctx.Project,
            Accessibility = "private",
            ReturnType = SymbolIds.TypeName(entryPoint.ReturnType),
            Location = first is null || last is null ? null : first with { EndLine = last.EndLine },
            Body = ctx.Options.IncludeMemberBodies ? string.Join(Environment.NewLine, statements) : null,
        }.Set(NodeProperties.Modifiers, "static entry-point"));

        foreach (var statement in statements)
            AnalyzeBody(ctx, id, statement);
    }

    private static string AddTypeNode(Context ctx, INamedTypeSymbol symbol, SyntaxNode syntax)
    {
        var id = SymbolIds.For(symbol);
        var parentId = symbol.ContainingType is { } containing
            ? SymbolIds.For(containing)
            : AddNamespaceChain(ctx, symbol.ContainingNamespace);

        var node = new GraphNode
        {
            Id = id,
            Kind = TypeKindOf(symbol),
            Name = symbol.Name,
            ParentId = parentId,
            Project = ctx.Project,
            Accessibility = AccessibilityText(symbol.DeclaredAccessibility),
            Location = LocationOf(syntax),
        };
        node.Set(NodeProperties.Modifiers, Modifiers(symbol));
        ctx.Fragment.Nodes.Add(node);
        return id;
    }

    private static void ExtractMember(Context ctx, string typeId, ISymbol symbol, SyntaxNode syntax, SyntaxNode bodyOwner)
    {
        if (symbol.IsImplicitlyDeclared) return;

        var id = SymbolIds.For(symbol);
        var (kind, returnType, parameters) = symbol switch
        {
            IMethodSymbol m => (m.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor ? NodeKinds.Constructor : NodeKinds.Method,
                                m.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor ? null : m.ReturnType,
                                m.Parameters),
            IPropertySymbol p => (NodeKinds.Property, (ITypeSymbol?)p.Type, p.Parameters),
            IFieldSymbol f => (NodeKinds.Field, f.Type, ImmutableParameters.Empty),
            IEventSymbol e => (NodeKinds.Event, e.Type, ImmutableParameters.Empty),
            _ => (null, null, ImmutableParameters.Empty),
        };
        if (kind is null) return;

        var node = new GraphNode
        {
            Id = id,
            Kind = kind,
            Name = kind == NodeKinds.Constructor ? symbol.ContainingType.Name : symbol.Name,
            ParentId = typeId,
            Project = ctx.Project,
            Accessibility = AccessibilityText(symbol.DeclaredAccessibility),
            ReturnType = returnType is null ? null : SymbolIds.TypeName(returnType),
            // Parâmetros vêm do símbolo (não da sintaxe): sempre têm tipo e são totalmente qualificados (D-17).
            Parameters = parameters.IsDefaultOrEmpty ? null : parameters.Select(p => new ParameterInfo(p.Name, SymbolIds.TypeName(p.Type))).ToList(),
            Location = LocationOf(syntax is VariableDeclaratorSyntax ? syntax.Parent!.Parent! : syntax),
            Body = ctx.Options.IncludeMemberBodies ? syntax.ToString() : null,
        };
        node.Set(NodeProperties.Modifiers, Modifiers(symbol));
        ctx.Fragment.Nodes.Add(node);

        // Arestas "uses" para tipos da solução presentes na assinatura.
        if (returnType != null) AddUses(ctx, id, typeId, returnType);
        foreach (var p in parameters) AddUses(ctx, id, typeId, p.Type);

        AnalyzeBody(ctx, id, bodyOwner);
    }

    private static void AnalyzeBody(Context ctx, string memberId, SyntaxNode owner)
    {
        foreach (var node in owner.DescendantNodes())
        {
            switch (node)
            {
                case InvocationExpressionSyntax invocation:
                    if (ResolveMethod(ctx.Model, invocation, ctx.Ct) is { } method && method.MethodKind is not (MethodKind.LocalFunction or MethodKind.AnonymousFunction))
                        AddEdge(ctx, memberId, method, EdgeKinds.Invokes);
                    TryAddConfigReference(ctx, memberId, invocation);
                    if (ConfigurationKeyExtractor.TryGetBinding(invocation, ctx.Model, ctx.Ct) is { } binding
                        && binding.OptionsType is INamedTypeSymbol optionsType && IsInSource(optionsType))
                        ctx.Fragment.ConfigBindings.Add(new ConfigBinding(memberId, SymbolIds.For(optionsType), binding.Section));
                    break;

                case BaseObjectCreationExpressionSyntax creation:
                    if (ctx.Model.GetSymbolInfo(creation, ctx.Ct).Symbol is IMethodSymbol ctor)
                        AddEdge(ctx, memberId, ctor.ContainingType, EdgeKinds.Creates);
                    break;

                case ElementAccessExpressionSyntax elementAccess:
                    TryAddConfigReference(ctx, memberId, elementAccess);
                    AddAccess(ctx, memberId, ctx.Model.GetSymbolInfo(elementAccess, ctx.Ct).Symbol);
                    break;

                case IdentifierNameSyntax identifier when !IsInsideNameof(identifier):
                    AddAccess(ctx, memberId, ctx.Model.GetSymbolInfo(identifier, ctx.Ct).Symbol);
                    break;
            }
        }
    }

    /// <summary>Aresta "accesses" para propriedade/indexador/campo declarado na solução.</summary>
    private static void AddAccess(Context ctx, string memberId, ISymbol? symbol)
    {
        if (symbol is not (IPropertySymbol or IFieldSymbol) || symbol.IsImplicitlyDeclared || !IsInSource(symbol)) return;
        if (symbol is IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum }) return; // membros de enum não são nós
        var targetId = SymbolIds.For(symbol);
        if (targetId != memberId) ctx.Fragment.Edges.Add(new GraphEdge(memberId, targetId, EdgeKinds.Accesses));
    }

    private static bool IsInsideNameof(SyntaxNode node)
        => node.Ancestors().OfType<InvocationExpressionSyntax>()
               .Any(i => i.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" });

    private static void TryAddConfigReference(Context ctx, string memberId, ExpressionSyntax expression)
    {
        if (ConfigurationKeyExtractor.TryGetKey(expression, ctx.Model, ctx.Ct) is { } key)
            ctx.Fragment.ConfigReferences.Add((memberId, key));
    }

    private static IMethodSymbol? ResolveMethod(SemanticModel model, InvocationExpressionSyntax invocation, CancellationToken ct)
    {
        var info = model.GetSymbolInfo(invocation, ct);
        return (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) as IMethodSymbol;
    }

    private static void AddUses(Context ctx, string sourceId, string ownerTypeId, ITypeSymbol type)
    {
        foreach (var named in FlattenTypes(type))
        {
            if (!IsInSource(named)) continue;
            var targetId = SymbolIds.For(named);
            if (targetId == ownerTypeId) continue;
            ctx.Fragment.Edges.Add(new GraphEdge(sourceId, targetId, EdgeKinds.Uses));
        }
    }

    private static IEnumerable<INamedTypeSymbol> FlattenTypes(ITypeSymbol type)
    {
        switch (type)
        {
            case IArrayTypeSymbol array:
                foreach (var t in FlattenTypes(array.ElementType)) yield return t;
                break;
            case INamedTypeSymbol named:
                yield return named;
                foreach (var arg in named.TypeArguments)
                    foreach (var t in FlattenTypes(arg)) yield return t;
                break;
        }
    }

    private static void AddEdge(Context ctx, string sourceId, ISymbol target, string kind)
        => ctx.Fragment.Edges.Add(new GraphEdge(sourceId, SymbolIds.For(target), kind, IsExternal: !IsInSource(target)));

    /// <summary>"Externo" = fora do código-fonte da solução (D-16: antes comparava só o assembly atual).</summary>
    private static bool IsInSource(ISymbol symbol)
    {
        if (symbol is IMethodSymbol { ReducedFrom: { } reduced }) symbol = reduced;
        return symbol.OriginalDefinition.Locations.Any(l => l.IsInSource);
    }

    private static string AddNamespaceChain(Context ctx, INamespaceSymbol? ns)
    {
        if (ns is null || ns.IsGlobalNamespace)
        {
            ctx.Fragment.Nodes.Add(new GraphNode { Id = NodeIds.GlobalNamespace, Kind = NodeKinds.Namespace, Name = "<global>", ParentId = NodeIds.Solution });
            return NodeIds.GlobalNamespace;
        }

        var id = NodeIds.Namespace(ns.ToDisplayString());
        var parentId = ns.ContainingNamespace is { IsGlobalNamespace: false } parent
            ? AddNamespaceChain(ctx, parent)
            : NodeIds.Solution;
        ctx.Fragment.Nodes.Add(new GraphNode { Id = id, Kind = NodeKinds.Namespace, Name = ns.Name, ParentId = parentId });
        return id;
    }

    private static string TypeKindOf(INamedTypeSymbol symbol) => symbol switch
    {
        { IsRecord: true } => NodeKinds.Record,
        { TypeKind: TypeKind.Interface } => NodeKinds.Interface,
        { TypeKind: TypeKind.Struct } => NodeKinds.Struct,
        { TypeKind: TypeKind.Enum } => NodeKinds.Enum,
        { TypeKind: TypeKind.Delegate } => NodeKinds.Delegate,
        _ => NodeKinds.Class,
    };

    private static SourceLocation? LocationOf(SyntaxNode syntax)
    {
        var span = syntax.GetLocation().GetLineSpan();
        if (!span.IsValid || string.IsNullOrEmpty(span.Path)) return null;
        return new SourceLocation(span.Path, span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1);
    }

    internal static string? AccessibilityText(Accessibility accessibility) => accessibility switch
    {
        Microsoft.CodeAnalysis.Accessibility.Public => "public",
        Microsoft.CodeAnalysis.Accessibility.Internal => "internal",
        Microsoft.CodeAnalysis.Accessibility.Private => "private",
        Microsoft.CodeAnalysis.Accessibility.Protected => "protected",
        Microsoft.CodeAnalysis.Accessibility.ProtectedOrInternal => "protected internal",
        Microsoft.CodeAnalysis.Accessibility.ProtectedAndInternal => "private protected",
        _ => null,
    };

    private static string? Modifiers(ISymbol symbol)
    {
        var mods = new List<string>(4);
        if (symbol.IsStatic) mods.Add("static");
        if (symbol.IsAbstract && symbol is not INamedTypeSymbol { TypeKind: TypeKind.Interface }) mods.Add("abstract");
        if (symbol.IsVirtual) mods.Add("virtual");
        if (symbol.IsOverride) mods.Add("override");
        if (symbol.IsSealed && symbol is INamedTypeSymbol { TypeKind: TypeKind.Class }) mods.Add("sealed");
        if (symbol is IMethodSymbol { IsAsync: true }) mods.Add("async");
        return mods.Count == 0 ? null : string.Join(' ', mods);
    }

    private static class ImmutableParameters
    {
        public static readonly System.Collections.Immutable.ImmutableArray<IParameterSymbol> Empty = [];
    }
}
