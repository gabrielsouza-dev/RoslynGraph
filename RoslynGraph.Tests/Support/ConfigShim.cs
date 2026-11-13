namespace RoslynGraph.Tests.Support;

/// <summary>
/// Shim mínimo das APIs de configuração/options do .NET. O extrator reconhece os tipos pelo nome completo,
/// então os testes não precisam dos pacotes NuGet. Mantenha nomes e assinaturas iguais aos reais.
/// </summary>
public static class ConfigShim
{
    public const string Code = """
        namespace Microsoft.Extensions.Configuration
        {
            public interface IConfiguration
            {
                string? this[string key] { get; }
                IConfigurationSection GetSection(string key);
            }
            public interface IConfigurationSection : IConfiguration { }
            public static class ConfigurationExtensions
            {
                public static string? GetConnectionString(this IConfiguration c, string name) => null;
                public static T? GetValue<T>(this IConfiguration c, string key) => default;
                public static T? Get<T>(this IConfiguration c) => default;
                public static void Bind(this IConfiguration c, object instance) { }
                public static void Bind(this IConfiguration c, string key, object instance) { }
            }
        }
        namespace Microsoft.Extensions.Options
        {
            public class OptionsBuilder<TOptions> where TOptions : class
            {
                public OptionsBuilder<TOptions> Bind(Microsoft.Extensions.Configuration.IConfiguration config) => this;
                public OptionsBuilder<TOptions> BindConfiguration(string configSectionPath) => this;
            }
        }
        namespace Microsoft.Extensions.DependencyInjection
        {
            public interface IServiceCollection { }
            public static class OptionsServiceCollectionExtensions
            {
                public static IServiceCollection Configure<TOptions>(this IServiceCollection services, Microsoft.Extensions.Configuration.IConfiguration config) where TOptions : class => services;
                public static Microsoft.Extensions.Options.OptionsBuilder<TOptions> AddOptions<TOptions>(this IServiceCollection services) where TOptions : class => new();
            }
        }
        """;
}
