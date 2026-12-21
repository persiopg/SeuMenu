using System.Text.RegularExpressions;

namespace MenuD.Domain;

public static partial class Slugs
{
    /// <summary>Caminhos que não podem virar slug de loja (rotas do próprio sistema).</summary>
    public static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "admin", "painel", "login", "logout", "uploads", "api", "lib", "error", "not-found",
        "conta", "account", "static", "assets", "_framework", "_content", "_blazor", "health",
        "carteirinha", "privacidade", "termos", "signin-google", "cadastro", "planos",
    };

    /// <summary>"Pizzaria do Zé!" → "pizzaria-do-ze". Sempre devolve algo válido (completa curto, corta longo).</summary>
    public static string FromName(string? name)
    {
        var chars = TextSearch.Normalize(name).Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray();
        var slug = string.Join('-', new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        if (slug.Length > 36) slug = slug[..36].TrimEnd('-');
        if (slug.Length < 3 || Reserved.Contains(slug)) slug = slug.Length == 0 ? "loja" : $"loja-{slug}";
        return slug;
    }

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex Pattern();

    public static string? Validate(string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug)) return "Informe o endereço (slug).";
        if (slug.Length is < 3 or > 40) return "O endereço deve ter entre 3 e 40 caracteres.";
        if (!Pattern().IsMatch(slug)) return "Use apenas letras minúsculas, números e hífens (ex.: pizzaria-do-ze).";
        if (Reserved.Contains(slug)) return "Este endereço é reservado pelo sistema.";
        return null;
    }
}
