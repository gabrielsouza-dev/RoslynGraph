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
    {
        switch (expression)
        {
            case ElementAccessExpressionSyntax { ArgumentList.Arguments.Count: 1 } access
                when IsConfiguration(model.GetTypeInfo(access.Expression, ct).Type):
            {
                var key = ConstantString(access.ArgumentList.Arguments[0].Expression, model, ct);
                return key is null ? null : Combine(TryGetKey(access.Expression, model, ct), key);
            }

            case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member, ArgumentList.Arguments.Count: > 0 } invocation
                when IsConfiguration(model.GetTypeInfo(member.Expression, ct).Type):
            {
                if (model.GetSymbolInfo(invocation, ct).Symbol is not IMethodSymbol method) return null;
                var key = ConstantString(invocation.ArgumentList.Arguments[0].Expression, model, ct);
                if (key is null) return null;

                var prefix = TryGetKey(member.Expression, model, ct);
                if (method.Name == "GetConnectionString") return Combine(prefix, "ConnectionStrings:" + key);
                return KeyedMethods.Contains(method.Name) ? Combine(prefix, key) : null;
            }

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
