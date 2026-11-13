using System.Text.Json.Serialization;

namespace RoslynGraph.Model;

/// <summary>
/// Nó genérico do grafo. Um único tipo para tudo (C#, pastas, arquivos, chaves JSON...) — o que muda é
/// <see cref="Kind"/> e o dicionário <see cref="Properties"/>. Isso permite que plugins e provedores de
/// documento criem novos tipos de nó sem mexer em hierarquias de classes nem em discriminadores de JSON.
/// </summary>
public sealed class GraphNode
{
    /// <summary>Id legível e único. Para símbolos C#, é o nome totalmente qualificado (com parâmetros).</summary>
    public required string Id { get; init; }

    /// <summary>Hash determinístico do <see cref="Id"/>: estável entre varreduras e curto.</summary>
    public string StableId => NodeIds.StableId(Id);

    /// <summary>Tipo do nó. Veja <see cref="NodeKinds"/>; plugins podem definir outros.</summary>
    public required string Kind { get; init; }

    public required string Name { get; init; }

    /// <summary>Pai na hierarquia de navegação (namespace → tipo → membro; projeto → pasta → arquivo → chave).</summary>
    public string? ParentId { get; init; }

    public string? Project { get; set; }

    /// <summary>public, internal, private... (null quando não se aplica).</summary>
    public string? Accessibility { get; set; }

    /// <summary>Tipo de retorno (métodos) ou tipo declarado (propriedades/campos), totalmente qualificado.</summary>
    public string? ReturnType { get; set; }

    public List<ParameterInfo>? Parameters { get; set; }

    public SourceLocation? Location { get; set; }

    /// <summary>Corpo do membro. Só preenchido com <c>IncludeMemberBodies</c>; prefira buscar o código sob demanda.</summary>
    public string? Body { get; set; }

    /// <summary>Metadados extensíveis (ex.: <c>layer</c>, <c>configKey</c>, <c>value</c>).</summary>
    public Dictionary<string, string>? Properties { get; set; }

    public string? Get(string key) => Properties != null && Properties.TryGetValue(key, out var v) ? v : null;

    public GraphNode Set(string key, string? value)
    {
        if (value is null)
        {
            Properties?.Remove(key);
            return this;
        }
        (Properties ??= new Dictionary<string, string>(StringComparer.Ordinal))[key] = value;
        return this;
    }

    /// <summary>Cópia com dicionário de propriedades e lista de parâmetros independentes.</summary>
    public GraphNode Clone() => new()
    {
        Id = Id,
        Kind = Kind,
        Name = Name,
        ParentId = ParentId,
        Project = Project,
        Accessibility = Accessibility,
        ReturnType = ReturnType,
        Parameters = Parameters?.ToList(),
        Location = Location,
        Body = Body,
        Properties = Properties is null ? null : new Dictionary<string, string>(Properties, StringComparer.Ordinal),
    };

    [JsonIgnore]
    public bool IsCodeSymbol => NodeKinds.IsCode(Kind);

    public override string ToString() => $"{Kind}:{Id}";
}

public sealed record ParameterInfo(string Name, string Type);

/// <summary>Posição no arquivo (linhas 1-based, inclusivas).</summary>
public sealed record SourceLocation(string FilePath, int StartLine, int EndLine);
