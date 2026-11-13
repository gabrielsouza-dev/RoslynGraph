using Microsoft.CodeAnalysis;

namespace RoslynGraph.Model;

/// <summary>
/// Ids de símbolos C#: nome totalmente qualificado, com parâmetros de tipo e tipos dos parâmetros
/// (ex.: <c>Shop.Repo&lt;T&gt;.Find(System.Func&lt;T, bool&gt;)</c>). Incluir os parâmetros evita
/// a colisão de overloads que existia no formato antigo.
/// </summary>
public static class SymbolIds
{
    /// <summary>Formato único usado para ids, tipos de retorno e tipos de parâmetro (instância compartilhada).</summary>
    public static readonly SymbolDisplayFormat Format = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeContainingType | SymbolDisplayMemberOptions.IncludeParameters,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeParamsRefOut,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    /// <summary>
    /// Id do símbolo. Usa a definição original (genéricos construídos como <c>Box&lt;string&gt;.Get</c> viram
    /// <c>Box&lt;T&gt;.Get(T)</c>) e a forma não-reduzida de extension methods, para casar com o id da declaração.
    /// </summary>
    public static string For(ISymbol symbol)
    {
        if (symbol is IMethodSymbol { ReducedFrom: { } reduced }) symbol = reduced;
        return symbol.OriginalDefinition.ToDisplayString(Format);
    }

    public static string TypeName(ITypeSymbol type) => type.ToDisplayString(Format);

    /// <summary>
    /// Id do "pai provável" a partir do texto do id, respeitando <c>()</c> e <c>&lt;&gt;</c>:
    /// remove a lista de parâmetros (se houver) e o último segmento. <c>null</c> se não houver pai.
    /// </summary>
    public static string? GetParentCandidate(string id)
    {
        var text = id;
        if (text.EndsWith(')'))
        {
            var open = MatchingOpen(text, text.Length - 1, '(', ')');
            if (open > 0) text = text[..open];
        }

        var depth = 0;
        for (var i = text.Length - 1; i >= 0; i--)
        {
            switch (text[i])
            {
                case '>': case ')': case ']': depth++; break;
                case '<': case '(': case '[': depth--; break;
                case '.' when depth == 0: return text[..i];
            }
        }
        return null;
    }

    private static int MatchingOpen(string text, int closeIndex, char open, char close)
    {
        var depth = 0;
        for (var i = closeIndex; i >= 0; i--)
        {
            if (text[i] == close) depth++;
            else if (text[i] == open && --depth == 0) return i;
        }
        return -1;
    }
}
