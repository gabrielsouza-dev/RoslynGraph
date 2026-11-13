using System.Security.Cryptography;
using System.Text;

namespace RoslynGraph.Model;

/// <summary>
/// Convenção de ids dos nós que não são símbolos C#. Símbolos usam o nome qualificado sem prefixo
/// (veja <c>SymbolIds</c>); todo o resto leva prefixo <c>kind:</c> para não colidir.
/// </summary>
public static class NodeIds
{
    public const string Solution = "solution";
    public const string GlobalNamespace = "namespace:<global>";
    /// <summary>Agrupador dos pacotes NuGet na raiz da navegação.</summary>
    public const string Packages = "packages";

    public static string Project(string name) => "project:" + name;
    public static string Namespace(string fullName) => string.IsNullOrEmpty(fullName) ? GlobalNamespace : "namespace:" + fullName;
    public static string Folder(string project, string relativePath) => $"folder:{project}/{Normalize(relativePath)}";
    public static string File(string project, string relativePath) => $"file:{project}/{Normalize(relativePath)}";

    /// <summary>Chave JSON endereçada como na configuração do .NET: <c>json:App/appsettings.json#Logging:LogLevel</c>.</summary>
    public static string Json(string project, string relativePath, string keyPath) => $"json:{project}/{Normalize(relativePath)}#{keyPath}";

    public static string Package(string name) => "package:" + name;

    /// <summary>Hash curto (16 hex) e determinístico do id.</summary>
    public static string StableId(string id)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(id), hash);
        return Convert.ToHexStringLower(hash[..8]);
    }

    public static string Normalize(string relativePath) => relativePath.Replace('\\', '/').Trim('/');
}
