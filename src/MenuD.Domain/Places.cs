namespace MenuD.Domain;

public sealed record City(string Name, string State)
{
    public string Label => $"{Name} - {State}";
}

/// <summary>Municípios do Brasil, para escolher a cidade digitando.</summary>
public static class Cities
{
    private static readonly Lazy<(City City, string Key)[]> All = new(() =>
    {
        using var reader = new StreamReader(typeof(Cities).Assembly.GetManifestResourceStream("cidades.txt")!);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r').Split('\t'))
            .Select(p => new City(p[1], p[0]))
            .Select(c => (c, TextSearch.Normalize($"{c.Name} {c.State}"))).ToArray();
    });

    /// <summary>Estado do DDD do telefone ("5516999990000" → "SP"). Null se não reconhecer.</summary>
    public static string? StateOfPhone(string? phone) =>
        CustomerHabits.PhoneKey(phone) is { Length: 10 or 11 } key && int.TryParse(key[..2], out var ddd) ? ddd switch
        {
            >= 11 and <= 19 => "SP",
            21 or 22 or 24 => "RJ",
            27 or 28 => "ES",
            31 or 32 or 33 or 34 or 35 or 37 or 38 => "MG",
            >= 41 and <= 46 => "PR",
            47 or 48 or 49 => "SC",
            51 or 53 or 54 or 55 => "RS",
            61 => "DF",
            62 or 64 => "GO",
            63 => "TO",
            65 or 66 => "MT",
            67 => "MS",
            68 => "AC",
            69 => "RO",
            71 or 73 or 74 or 75 or 77 => "BA",
            79 => "SE",
            81 or 87 => "PE",
            82 => "AL",
            83 => "PB",
            84 => "RN",
            85 or 88 => "CE",
            86 or 89 => "PI",
            91 or 93 or 94 => "PA",
            92 or 97 => "AM",
            95 => "RR",
            96 => "AP",
            98 or 99 => "MA",
            _ => null,
        } : null;

    /// <summary>"ribeirao p", "Ribeirão Preto - SP" e "ribeirao preto sp" acham a cidade. Primeiro as que começam com o texto e, entre elas, as do estado preferido.</summary>
    public static IReadOnlyList<City> Search(string? term, string? preferredState = null, int take = 6)
    {
        var key = TextSearch.Normalize(term?.Replace(" - ", " ").Replace('/', ' '));
        if (key.Length < 2) return [];
        return All.Value.Where(c => c.Key.Contains(key))
            .OrderBy(c => c.Key.StartsWith(key) ? 0 : 1).ThenBy(c => c.City.State == preferredState ? 0 : 1).ThenBy(c => c.City.Name.Length).ThenBy(c => c.Key, StringComparer.Ordinal)
            .Take(take).Select(c => c.City).ToList();
    }
}

/// <summary>Compara nomes de bairro como uma pessoa faria: "Jd. Aeroporto" é o mesmo que "Jardim Aeroporto".</summary>
public static class Neighborhoods
{
    private static readonly Dictionary<string, string> Short = new()
    {
        ["jd"] = "jardim", ["jdm"] = "jardim", ["jard"] = "jardim",
        ["vl"] = "vila", ["pq"] = "parque", ["pque"] = "parque", ["prq"] = "parque",
        ["res"] = "residencial", ["resid"] = "residencial", ["cond"] = "condominio",
        ["cj"] = "conjunto", ["conj"] = "conjunto", ["hab"] = "habitacional", ["lot"] = "loteamento",
        ["sta"] = "santa", ["sto"] = "santo", ["s"] = "sao", ["dr"] = "doutor", ["prof"] = "professor", ["pres"] = "presidente",
    };

    public static string Key(string? name)
    {
        var words = TextSearch.Normalize(name?.Replace('.', ' ')).Split(' ');
        for (var i = 0; i < words.Length - 1; i++) // a última palavra nunca é abreviação ("Setor S")
            if (Short.TryGetValue(words[i], out var full)) words[i] = full;
        return string.Join(' ', words);
    }

    public static bool Same(string? a, string? b) => Key(a) == Key(b);

    /// <summary>O bairro aparece na busca? Vale parte do nome, com ou sem abreviação.</summary>
    public static bool Matches(string name, string? term)
    {
        var typed = TextSearch.Normalize(term);
        return Key(name).Contains(Key(term)) || TextSearch.Normalize(name).Contains(typed);
    }
}
