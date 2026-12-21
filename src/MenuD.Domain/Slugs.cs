using System.Text.RegularExpressions;

namespace SeuMenu.Domain;

public static partial class Slugs
{
    /// <summary>Caminhos que não podem virar slug de loja (rotas do próprio sistema).</summary>
    public static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "admin", "painel", "login", "logout", "uploads", "api", "lib", "error", "not-found",
        "conta", "account", "static", "assets", "_framework", "_content", "_blazor", "health",
        "carteirinha", "privacidade", "termos", "signin-google",
    };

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
