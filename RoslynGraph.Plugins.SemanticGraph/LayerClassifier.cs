using System.Text.RegularExpressions;

namespace RoslynGraph.Plugins.SemanticGraph;

public enum ArchitectureLayer { Domain, Application, Infrastructure, Presentation, Shared, Unknown }

/// <summary>
/// Heurística de camada arquitetural (Clean/Onion). Ordem de prioridade:
/// 1) segmento de namespace explícito (o mais profundo vence); 2) tipo base; 3) sufixo do nome (por palavra);
/// 4) palavras-chave no nome. Comparações por palavra (PascalCase), não por substring — evita
/// "PagedList" → Presentation e "Homepage" → Presentation (D-19).
/// </summary>
public static partial class LayerClassifier
{
    private static readonly Dictionary<string, ArchitectureLayer> NamespaceSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Domain"] = ArchitectureLayer.Domain, ["Entities"] = ArchitectureLayer.Domain,
        ["ValueObjects"] = ArchitectureLayer.Domain, ["Aggregates"] = ArchitectureLayer.Domain,

        ["Application"] = ArchitectureLayer.Application, ["UseCases"] = ArchitectureLayer.Application,
        ["Features"] = ArchitectureLayer.Application, ["Handlers"] = ArchitectureLayer.Application,
        ["Commands"] = ArchitectureLayer.Application, ["Queries"] = ArchitectureLayer.Application,

        ["Infrastructure"] = ArchitectureLayer.Infrastructure, ["Infra"] = ArchitectureLayer.Infrastructure,
        ["Persistence"] = ArchitectureLayer.Infrastructure, ["Data"] = ArchitectureLayer.Infrastructure,
        ["Repositories"] = ArchitectureLayer.Infrastructure, ["Adapters"] = ArchitectureLayer.Infrastructure,
        ["Integrations"] = ArchitectureLayer.Infrastructure,

        ["Presentation"] = ArchitectureLayer.Presentation, ["Api"] = ArchitectureLayer.Presentation,
        ["Web"] = ArchitectureLayer.Presentation, ["Controllers"] = ArchitectureLayer.Presentation,
        ["Pages"] = ArchitectureLayer.Presentation, ["Views"] = ArchitectureLayer.Presentation,
        ["ViewModels"] = ArchitectureLayer.Presentation, ["UI"] = ArchitectureLayer.Presentation,
        ["Endpoints"] = ArchitectureLayer.Presentation,

        ["Shared"] = ArchitectureLayer.Shared, ["Common"] = ArchitectureLayer.Shared,
        ["Utils"] = ArchitectureLayer.Shared, ["Helpers"] = ArchitectureLayer.Shared,
        ["CrossCutting"] = ArchitectureLayer.Shared,
    };

    private static readonly (string Suffix, ArchitectureLayer Layer)[] NameSuffixes =
    [
        ("Entity", ArchitectureLayer.Domain), ("ValueObject", ArchitectureLayer.Domain),
        ("Aggregate", ArchitectureLayer.Domain), ("AggregateRoot", ArchitectureLayer.Domain),
        ("DomainEvent", ArchitectureLayer.Domain),

        ("Service", ArchitectureLayer.Application), ("Handler", ArchitectureLayer.Application),
        ("UseCase", ArchitectureLayer.Application), ("Validator", ArchitectureLayer.Application),

        ("Repository", ArchitectureLayer.Infrastructure), ("DbContext", ArchitectureLayer.Infrastructure),
        ("Client", ArchitectureLayer.Infrastructure), ("Gateway", ArchitectureLayer.Infrastructure),
        ("Adapter", ArchitectureLayer.Infrastructure),

        ("Controller", ArchitectureLayer.Presentation), ("ViewModel", ArchitectureLayer.Presentation),
        ("Dto", ArchitectureLayer.Presentation), ("Page", ArchitectureLayer.Presentation),
        ("Endpoint", ArchitectureLayer.Presentation), ("Hub", ArchitectureLayer.Presentation),

        ("Helper", ArchitectureLayer.Shared), ("Helpers", ArchitectureLayer.Shared),
        ("Utils", ArchitectureLayer.Shared), ("Extensions", ArchitectureLayer.Shared),
    ];

    private static readonly HashSet<string> InfrastructureWords = new(StringComparer.OrdinalIgnoreCase) { "Db", "Sql", "Http", "Redis", "Kafka", "Rabbit" };

    public static ArchitectureLayer Classify(string typeName, string? @namespace, string? baseTypeName)
    {
        // 1) Namespace: o segmento mais profundo que indica camada.
        if (!string.IsNullOrEmpty(@namespace))
        {
            foreach (var segment in @namespace.Split('.').Reverse())
                if (NamespaceSegments.TryGetValue(segment, out var layer)) return layer;
        }

        // 2) Tipo base.
        if (baseTypeName is { Length: > 0 } b)
        {
            if (b.Contains("DbContext", StringComparison.Ordinal)) return ArchitectureLayer.Infrastructure;
            if (b is "Controller" or "ControllerBase") return ArchitectureLayer.Presentation;
            if (b is "Entity" or "AggregateRoot") return ArchitectureLayer.Domain;
        }

        // 3) Sufixo do nome, alinhado em fronteira de palavra (genéricos ignorados: Repository`1 → Repository).
        var words = Words(StripGenerics(typeName));
        foreach (var (suffix, layer) in NameSuffixes.OrderByDescending(s => s.Suffix.Length))
            if (EndsWithWords(words, Words(suffix))) return layer;

        // 4) Palavras-chave de infraestrutura em qualquer posição.
        if (words.Any(InfrastructureWords.Contains)) return ArchitectureLayer.Infrastructure;

        return ArchitectureLayer.Unknown;
    }

    internal static string[] Words(string name)
        => PascalWords().Matches(name).Select(m => m.Value).ToArray();

    private static bool EndsWithWords(string[] words, string[] suffix)
    {
        if (suffix.Length == 0 || words.Length < suffix.Length) return false;
        for (var i = 1; i <= suffix.Length; i++)
            if (!string.Equals(words[^i], suffix[^i], StringComparison.Ordinal)) return false;
        return true;
    }

    private static string StripGenerics(string name)
    {
        var i = name.IndexOfAny(['<', '`']);
        return i > 0 ? name[..i] : name;
    }

    // "AppDbContext" → App, Db, Context; "HTTPClient" → HTTP, Client; "Order2Dto" → Order2, Dto
    [GeneratedRegex("[A-Z]+(?![a-z])|[A-Z]?[a-z0-9]+|[0-9]+")]
    private static partial Regex PascalWords();
}
