namespace RoslynGraph.Building;

/// <summary>Opções de construção do grafo. Os padrões priorizam respostas compactas para LLMs.</summary>
public sealed class GraphBuildOptions
{
    /// <summary>Guarda o corpo dos membros no nó. Padrão false: o código é lido sob demanda (get_source).</summary>
    public bool IncludeMemberBodies { get; set; }

    /// <summary>Inclui arquivos não-C# (JSON etc.) via <see cref="Documents.IDocumentNodeProvider"/>.</summary>
    public bool IncludeDocuments { get; set; } = true;

    /// <summary>Diretórios ignorados na varredura de documentos (comparação pelo nome do segmento).</summary>
    public HashSet<string> ExcludedDirectories { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "node_modules", ".git", ".vs", ".idea", ".vscode", ".roslyngraph", "TestResults", "packages",
    };

    /// <summary>Arquivos ignorados (gerados/enormes, sem valor semântico).</summary>
    public HashSet<string> ExcludedFileNames { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        "package-lock.json", "packages.lock.json", "project.assets.json", "yarn.lock",
    };

    /// <summary>Sufixos ignorados (ex.: <c>.deps.json</c>, <c>.runtimeconfig.json</c>).</summary>
    public List<string> ExcludedFileSuffixes { get; } = [".deps.json", ".runtimeconfig.json", ".nuget.dgspec.json"];

    /// <summary>Profundidade máxima de chaves JSON transformadas em nós.</summary>
    public int MaxJsonDepth { get; set; } = 8;

    /// <summary>Limite de nós por arquivo JSON (proteção contra arquivos gigantes).</summary>
    public int MaxJsonNodesPerFile { get; set; } = 2000;

    /// <summary>Tamanho máximo do valor escalar guardado no nó (excedente vira "…").</summary>
    public int MaxJsonValueLength { get; set; } = 120;

    /// <summary>Mascara valores cujo nome de chave parece segredo (senha, token, connection string...).</summary>
    public bool RedactSecrets { get; set; } = true;

    /// <summary>Fragmentos (case-insensitive) de nome de chave considerados sensíveis.</summary>
    public List<string> SecretKeyMarkers { get; } =
        ["password", "pwd", "secret", "token", "apikey", "api_key", "connectionstring", "clientsecret", "privatekey", "credential"];

    /// <summary>Padrões de nome de arquivo cujas chaves são candidatas a <c>reads-config</c>.</summary>
    public List<string> ConfigurationFilePatterns { get; } = ["appsettings*.json", "*settings.json", "*.config.json"];

    /// <summary>Paralelismo máximo ao processar documentos C#.</summary>
    public int MaxDegreeOfParallelism { get; set; } = Environment.ProcessorCount;
}
