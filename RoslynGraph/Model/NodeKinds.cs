namespace RoslynGraph.Model;

/// <summary>Tipos de nó conhecidos pelo núcleo. Strings (e não enum) para que plugins possam estender.</summary>
public static class NodeKinds
{
    // Estrutura
    public const string Solution = "solution";
    public const string Project = "project";
    public const string Namespace = "namespace";

    // Tipos C#
    public const string Class = "class";
    public const string Interface = "interface";
    public const string Struct = "struct";
    public const string Record = "record";
    public const string Enum = "enum";
    public const string Delegate = "delegate";

    // Membros C#
    public const string Method = "method";
    public const string Constructor = "constructor";
    public const string Property = "property";
    public const string Field = "field";
    public const string Event = "event";

    // Documentos não-C#
    public const string Folder = "folder";
    public const string File = "file";
    public const string JsonObject = "json-object";
    public const string JsonArray = "json-array";
    public const string JsonValue = "json-value";

    // MSBuild / NuGet
    public const string MsBuildProperty = "msbuild-property";
    public const string PackageReference = "package-reference";
    /// <summary>Pacote NuGet (nó compartilhado entre projetos, filho de <see cref="NodeIds.Packages"/>).</summary>
    public const string Package = "package";

    private static readonly HashSet<string> TypeKinds = [Class, Interface, Struct, Record, Enum, Delegate];
    private static readonly HashSet<string> MemberKinds = [Method, Constructor, Property, Field, Event];

    public static bool IsType(string kind) => TypeKinds.Contains(kind);
    public static bool IsMember(string kind) => MemberKinds.Contains(kind);
    public static bool IsCode(string kind) => IsType(kind) || IsMember(kind);
}

/// <summary>Chaves de <see cref="GraphNode.Properties"/> usadas pelo núcleo.</summary>
public static class NodeProperties
{
    public const string ConfigKey = "configKey";
    public const string ValueType = "valueType";
    public const string Value = "value";
    public const string ChildCount = "childCount";
    public const string ParseError = "parseError";
    public const string Truncated = "truncated";
    public const string Modifiers = "modifiers";
    public const string UnresolvedConfigKeys = "unresolvedConfigKeys";
    public const string FilePath = "filePath";
    public const string Version = "version";
    public const string PackageId = "package";
    public const string Redacted = "***";
}
