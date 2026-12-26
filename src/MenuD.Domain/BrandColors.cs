using System.Globalization;

namespace MenuD.Domain;

/// <summary>Deixa o texto legível com qualquer cor que a loja escolher, inclusive as claras (amarelo, branco).</summary>
public static class BrandColors
{
    /// <summary>Contraste mínimo (WCAG, texto grande ou em negrito e ícones).</summary>
    public const double MinContrast = 3;
    private const string White = "#FFFFFF";
    private const string Dark = "#1F2937";

    public static bool IsValid(string? color) =>
        color is { Length: 7 } && color[0] == '#' && color[1..].All(char.IsAsciiHexDigit);

    /// <summary>Cor do texto que fica em cima da cor da loja: branco ou, se ela for clara, escuro.</summary>
    public static string TextOn(string color) =>
        !IsValid(color) || Contrast(color, White) >= MinContrast ? White : Dark;

    /// <summary>A cor da loja para textos e ícones em fundo branco: a mesma ou, se for clara, escurecida até dar para ler.</summary>
    public static string Ink(string color)
    {
        if (!IsValid(color)) return color;
        var ink = color;
        while (Contrast(ink, White) < MinContrast)
        {
            var (r, g, b) = Rgb(ink);
            ink = $"#{(int)(r * .95):X2}{(int)(g * .95):X2}{(int)(b * .95):X2}";
        }
        return ink;
    }

    /// <summary>Variáveis de CSS usadas pelas páginas que levam a cor da loja.</summary>
    public static string Css(string color) => $"--brand:{color};--on-brand:{TextOn(color)};--brand-ink:{Ink(color)}";

    public static double Contrast(string a, string b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
    }

    private static double Luminance(string color)
    {
        var (r, g, b) = Rgb(color);
        return .2126 * Linear(r) + .7152 * Linear(g) + .0722 * Linear(b);

        static double Linear(int channel)
        {
            var c = channel / 255d;
            return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
        }
    }

    private static (int R, int G, int B) Rgb(string color)
    {
        var value = int.Parse(color.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return (value >> 16, (value >> 8) & 255, value & 255);
    }
}
