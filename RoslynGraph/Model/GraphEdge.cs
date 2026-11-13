namespace RoslynGraph.Model;

/// <summary>
/// Aresta dirigida <c>Source → Target</c>. <see cref="IsExternal"/> indica que o alvo não está no código-fonte
/// da solução (BCL, pacotes NuGet) — nesse caso normalmente não existe nó para o alvo.
/// </summary>
public sealed record GraphEdge(string Source, string Target, string Kind, bool IsExternal = false)
{
    public override string ToString() => $"{Source} -{Kind}-> {Target}";
}

/// <summary>Tipos de aresta conhecidos pelo núcleo. Plugins podem usar outros valores.</summary>
public static class EdgeKinds
{
    /// <summary>Membro chama método/construtor/acessor.</summary>
    public const string Invokes = "invokes";
    /// <summary>Membro instancia um tipo (<c>new T()</c>).</summary>
    public const string Creates = "creates";
    /// <summary>Tipo herda de classe base.</summary>
    public const string Inherits = "inherits";
    /// <summary>Tipo implementa interface.</summary>
    public const string Implements = "implements";
    /// <summary>Membro/tipo usa um tipo da solução na assinatura (parâmetro, retorno, campo, propriedade).</summary>
    public const string Uses = "uses";
    /// <summary>Membro lê/escreve propriedade, indexador ou campo da solução (alvos externos são omitidos).</summary>
    public const string Accesses = "accesses";
    /// <summary>Projeto depende de outro projeto (ProjectReference) ou de pacote NuGet (PackageReference).</summary>
    public const string DependsOn = "depends-on";
    /// <summary>Código lê uma chave de configuração (ex.: <c>config["A:B"]</c>) que existe em um JSON.</summary>
    public const string ReadsConfig = "reads-config";

    public static readonly IReadOnlyList<string> All = [Invokes, Creates, Inherits, Implements, Uses, Accesses, ReadsConfig, DependsOn];
}
