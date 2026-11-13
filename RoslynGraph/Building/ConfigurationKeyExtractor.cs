using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RoslynGraph.Building;

/// <summary>
/// Detecta leituras de configuração do .NET com chave constante e devolve o caminho completo
/// (<c>Seção:Sub:Chave</c>). Reconhece os tipos pelo nome completo, sem depender do pacote.
/// Suporta: <c>cfg["A:B"]</c>, <c>cfg.GetSection("A")["B"]</c>, <c>GetRequiredSection</c>,
/// <c>GetValue&lt;T&gt;("A")</c>, <c>GetConnectionString("X")</c> (→ <c>ConnectionStrings:X</c>) e <c>Bind("A", obj)</c>.
/// </summary>
internal static class ConfigurationKeyExtractor
{
    private static readonly HashSet<string> ConfigurationTypes =
    [
        "Microsoft.Extensions.Configuration.IConfiguration",
        "Microsoft.Extensions.Configuration.IConfigurationSection",
        "Microsoft.Extensions.Configuration.IConfigurationRoot",
        "Microsoft.Extensions.Configuration.IConfigurationManager",
        "Microsoft.Extensions.Configuration.ConfigurationManager",
    ];

    private static readonly HashSet<string> KeyedMethods = ["GetSection", "GetRequiredSection", "GetValue", "Bind"];

    public static string? TryGetKey(ExpressionSyntax expression, SemanticModel model, CancellationToken ct)
        => TryGetKey(expression, model, ct, depth: 0);

    private static string? TryGetKey(ExpressionSyntax expression, SemanticModel model, CancellationToken ct, int depth)
    {
        if (depth > 8) return null; // proteção contra cadeias/ciclos patológicos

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

            // Seção guardada em local: `var s = cfg.GetSection("A"); s["B"]` → "A:B" (D-22).
            // Só segue locais com inicializador; reatribuições posteriores não são rastreadas.
            case IdentifierNameSyntax identifier
                when model.GetSymbolInfo(identifier, ct).Symbol is ILocalSymbol local
                     && local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(ct) is VariableDeclaratorSyntax { Initializer.Value: { } initializer }
                     && initializer.SyntaxTree == identifier.SyntaxTree:
                return TryGetKey(initializer, model, ct, depth + 1);

            default:
                return null;
        }
    }

    private static bool IsConfiguration(ITypeSymbol? type)
    {
        if (type is null) return false;
        if (ConfigurationTypes.Contains(type.OriginalDefinition.ToDisplayString())) return true;
        return type.AllInterfaces.Any(i => ConfigurationTypes.Contains(i.OriginalDefinition.ToDisplayString()));
    }

    private static string? ConstantString(ExpressionSyntax expression, SemanticModel model, CancellationToken ct)
        => model.GetConstantValue(expression, ct) is { HasValue: true, Value: string s } && s.Length > 0 ? s : null;

    private static string Combine(string? prefix, string key) => string.IsNullOrEmpty(prefix) ? key : prefix + ":" + key;
}
