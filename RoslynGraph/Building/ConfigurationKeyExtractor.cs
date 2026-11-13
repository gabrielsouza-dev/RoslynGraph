using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RoslynGraph.Building;

/// <summary>
/// Detecta leituras de configuração do .NET e devolve o caminho completo (<c>Seção:Sub:Chave</c>).
/// Reconhece os tipos pelo nome completo, sem depender dos pacotes.
/// <para>Leituras: <c>cfg["A:B"]</c>, <c>cfg.GetSection("A")["B"]</c>, <c>GetRequiredSection</c>, <c>GetValue&lt;T&gt;("A")</c>,
/// <c>GetConnectionString("X")</c> (→ <c>ConnectionStrings:X</c>) e <c>Bind("A", obj)</c>. Seções guardadas em variáveis
/// locais (pelo inicializador) e em campos (inicializador ou atribuição única em construtor) mantêm o prefixo.</para>
/// <para>Bindings (options pattern): <c>services.Configure&lt;T&gt;(cfg.GetSection("A"))</c>,
/// <c>AddOptions&lt;T&gt;().Bind(...)</c>/<c>.BindConfiguration("A")</c>, <c>cfg.GetSection("A").Get&lt;T&gt;()</c> e
/// <c>cfg.GetSection("A").Bind(obj)</c> — as propriedades de <c>T</c> ficam ligadas a <c>A:Propriedade</c>.</para>
/// </summary>
internal static class ConfigurationKeyExtractor
{
    private const int MaxDepth = 8;

    private static readonly HashSet<string> ConfigurationTypes =
    [
        "Microsoft.Extensions.Configuration.IConfiguration",
        "Microsoft.Extensions.Configuration.IConfigurationSection",
        "Microsoft.Extensions.Configuration.IConfigurationRoot",
        "Microsoft.Extensions.Configuration.IConfigurationManager",
        "Microsoft.Extensions.Configuration.ConfigurationManager",
    ];

    private const string OptionsBuilderType = "Microsoft.Extensions.Options.OptionsBuilder<TOptions>";

    private static readonly HashSet<string> KeyedMethods = ["GetSection", "GetRequiredSection", "GetValue", "Bind"];

    public static string? TryGetKey(ExpressionSyntax expression, SemanticModel model, CancellationToken ct)
        => TryGetKey(expression, model, ct, depth: 0);

    /// <summary>Binding do options pattern: tipo de opções + caminho da seção.</summary>
    public static (ITypeSymbol OptionsType, string Section)? TryGetBinding(InvocationExpressionSyntax invocation, SemanticModel model, CancellationToken ct)
    {
        if (model.GetSymbolInfo(invocation, ct).Symbol is not IMethodSymbol method) return null;
        var args = invocation.ArgumentList.Arguments;
        var receiver = (invocation.Expression as MemberAccessExpressionSyntax)?.Expression;

        switch (method.Name)
        {
            // services.Configure<T>(cfg.GetSection("A")) / Configure<T>("name", section)
            case "Configure" when method.TypeArguments.Length == 1:
                foreach (var arg in args)
                    if (IsConfiguration(model.GetTypeInfo(arg.Expression, ct).Type) && TryGetKey(arg.Expression, model, ct) is { } key)
                        return (method.TypeArguments[0], key);
                return null;

            // services.AddOptions<T>().Bind(section) / .BindConfiguration("A")
            case "Bind" or "BindConfiguration" when IsOptionsBuilder(method.ContainingType):
            {
                var optionsType = method.ContainingType.TypeArguments[0];
                if (method.Name == "BindConfiguration")
                    return args.Count > 0 && ConstantString(args[0].Expression, model, ct) is { } path ? (optionsType, path) : null;
                return args.Count > 0 && TryGetKey(args[0].Expression, model, ct) is { } section ? (optionsType, section) : null;
            }

            // cfg.GetSection("A").Get<T>()
            case "Get" when method.TypeArguments.Length == 1 && receiver != null && IsConfiguration(model.GetTypeInfo(receiver, ct).Type):
                return TryGetKey(receiver, model, ct) is { } getSection ? (method.TypeArguments[0], getSection) : null;

            // cfg.GetSection("A").Bind(obj) / cfg.Bind("A", obj)
            case "Bind" when receiver != null && IsConfiguration(model.GetTypeInfo(receiver, ct).Type):
            {
                var prefix = TryGetKey(receiver, model, ct);
                if (args.Count == 1)
                    return prefix != null && model.GetTypeInfo(args[0].Expression, ct).Type is { } t1 ? (t1, prefix) : null;
                if (args.Count == 2 && ConstantString(args[0].Expression, model, ct) is { } key2 && model.GetTypeInfo(args[1].Expression, ct).Type is { } t2)
                    return (t2, Combine(prefix, key2));
                return null;
            }

            default:
                return null;
        }
    }

    private static string? TryGetKey(ExpressionSyntax expression, SemanticModel model, CancellationToken ct, int depth)
    {
        if (depth > MaxDepth) return null; // proteção contra cadeias/ciclos patológicos

        switch (expression)
        {
            case ElementAccessExpressionSyntax { ArgumentList.Arguments.Count: 1 } access
                when IsConfiguration(model.GetTypeInfo(access.Expression, ct).Type):
            {
                var key = ConstantString(access.ArgumentList.Arguments[0].Expression, model, ct);
                return key is null ? null : Combine(TryGetKey(access.Expression, model, ct, depth + 1), key);
            }

            case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member, ArgumentList.Arguments.Count: > 0 } invocation
                when IsConfiguration(model.GetTypeInfo(member.Expression, ct).Type):
            {
                if (model.GetSymbolInfo(invocation, ct).Symbol is not IMethodSymbol method) return null;
                var key = ConstantString(invocation.ArgumentList.Arguments[0].Expression, model, ct);
                if (key is null) return null;

                var prefix = TryGetKey(member.Expression, model, ct, depth + 1);
                if (method.Name == "GetConnectionString") return Combine(prefix, "ConnectionStrings:" + key);
                return KeyedMethods.Contains(method.Name) ? Combine(prefix, key) : null;
            }

            case ParenthesizedExpressionSyntax parenthesized:
                return TryGetKey(parenthesized.Expression, model, ct, depth + 1);

            // `this._section` → mesmo tratamento do identificador simples.
            case MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } thisAccess:
                return TryGetStoredKey(thisAccess.Name, model, ct, depth);

            case IdentifierNameSyntax identifier:
                return TryGetStoredKey(identifier, model, ct, depth);

            default:
                return null;
        }
    }

    /// <summary>
    /// Seção guardada em variável: local com inicializador (D-22) ou campo/propriedade com inicializador ou
    /// atribuída em construtor do próprio tipo (L-01). Só resolve se todas as atribuições levam à mesma chave.
    /// </summary>
    private static string? TryGetStoredKey(SimpleNameSyntax name, SemanticModel model, CancellationToken ct, int depth)
    {
        var symbol = model.GetSymbolInfo(name, ct).Symbol;
        var sources = symbol switch
        {
            ILocalSymbol local => LocalInitializers(local, ct),
            IFieldSymbol or IPropertySymbol => MemberAssignments(symbol, model.SyntaxTree, ct),
            _ => [],
        };

        string? result = null;
        foreach (var source in sources)
        {
            if (source.SyntaxTree != model.SyntaxTree) return null; // outro arquivo: sem SemanticModel aqui
            var key = TryGetKey(source, model, ct, depth + 1);
            if (key is null || (result != null && !string.Equals(result, key, StringComparison.OrdinalIgnoreCase))) return null;
            result = key;
        }
        return result;
    }

    private static IEnumerable<ExpressionSyntax> LocalInitializers(ILocalSymbol local, CancellationToken ct)
    {
        if (local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(ct) is VariableDeclaratorSyntax { Initializer.Value: { } value })
            yield return value;
    }

    private static List<ExpressionSyntax> MemberAssignments(ISymbol member, SyntaxTree tree, CancellationToken ct)
    {
        var result = new List<ExpressionSyntax>();
        foreach (var reference in member.DeclaringSyntaxReferences)
        {
            var declaration = reference.GetSyntax(ct);
            if (declaration.SyntaxTree != tree) continue;
            switch (declaration)
            {
                case VariableDeclaratorSyntax { Initializer.Value: { } fieldInit }: result.Add(fieldInit); break;
                case PropertyDeclarationSyntax { Initializer.Value: { } propInit }: result.Add(propInit); break;
            }

            // Atribuições em construtores do tipo que declara o membro: `_x = ...` ou `this._x = ...`.
            if (declaration.FirstAncestorOrSelf<TypeDeclarationSyntax>() is not { } type) continue;
            foreach (var ctor in type.Members.OfType<ConstructorDeclarationSyntax>())
            {
                foreach (var assignment in ctor.DescendantNodes().OfType<AssignmentExpressionSyntax>())
                {
                    if (!assignment.IsKind(SyntaxKind.SimpleAssignmentExpression)) continue;
                    var target = assignment.Left switch
                    {
                        IdentifierNameSyntax id => id.Identifier.ValueText,
                        MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } m => m.Name.Identifier.ValueText,
                        _ => null,
                    };
                    if (target == member.Name) result.Add(assignment.Right);
                }
            }
        }
        return result;
    }

    private static bool IsConfiguration(ITypeSymbol? type)
    {
        if (type is null) return false;
        if (ConfigurationTypes.Contains(type.OriginalDefinition.ToDisplayString())) return true;
        return type.AllInterfaces.Any(i => ConfigurationTypes.Contains(i.OriginalDefinition.ToDisplayString()));
    }

    private static bool IsOptionsBuilder(INamedTypeSymbol? type)
        => type is { TypeArguments.Length: 1 } && type.OriginalDefinition.ToDisplayString() == OptionsBuilderType;

    private static string? ConstantString(ExpressionSyntax expression, SemanticModel model, CancellationToken ct)
        => model.GetConstantValue(expression, ct) is { HasValue: true, Value: string s } && s.Length > 0 ? s : null;

    private static string Combine(string? prefix, string key) => string.IsNullOrEmpty(prefix) ? key : prefix + ":" + key;
}
