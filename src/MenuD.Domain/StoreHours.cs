using System.Globalization;
using System.Text;

namespace MenuD.Domain;

/// <summary>Um horário de funcionamento num dia da semana. Fechar antes de abrir = passa da meia-noite.</summary>
public class StoreOpeningPeriod : Entity
{
    public Guid StoreId { get; set; }
    public DayOfWeek Day { get; set; }
    public TimeOnly Opens { get; set; }
    public TimeOnly Closes { get; set; }

    public bool CrossesMidnight => Closes <= Opens;
}

/// <summary>Regras do horário automático. Tudo no horário de Brasília.</summary>
public static class StoreHours
{
    /// <summary>Semana como no Brasil: segunda primeiro.</summary>
    public static readonly DayOfWeek[] Week =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    public const int MaxPeriodsPerDay = 3;

    public static bool IsWithin(IEnumerable<StoreOpeningPeriod> periods, DateTimeOffset now)
    {
        var local = Billing.BrazilTime(now);
        var day = local.DayOfWeek;
        var yesterday = Previous(day);
        var time = TimeOnly.FromDateTime(local.DateTime);
        foreach (var p in periods)
        {
            if (!p.CrossesMidnight)
            {
                if (p.Day == day && time >= p.Opens && time < p.Closes) return true;
            }
            else
            {
                if (p.Day == day && time >= p.Opens) return true;
                if (p.Day == yesterday && time < p.Closes) return true;
            }
        }
        return false;
    }

    /// <summary>"Abre hoje às 18:00", "Abre amanhã às 11:00", "Abre sex. às 18:00". Null se não houver horário.</summary>
    public static string? NextOpeningText(IReadOnlyCollection<StoreOpeningPeriod> periods, DateTimeOffset now)
    {
        if (periods.Count == 0) return null;
        var local = Billing.BrazilTime(now);
        var time = TimeOnly.FromDateTime(local.DateTime);
        for (var offset = 0; offset <= 7; offset++)
        {
            var day = (DayOfWeek)(((int)local.DayOfWeek + offset) % 7);
            var next = periods.Where(p => p.Day == day && (offset > 0 || p.Opens > time)).OrderBy(p => p.Opens).FirstOrDefault();
            if (next is null) continue;
            var when = offset switch { 0 => "hoje", 1 => "amanhã", _ => ShortName(day) };
            return $"Abre {when} às {Time(next.Opens)}";
        }
        return null;
    }

    /// <summary>"Hoje: 11:00 às 14:00 e 18:00 às 23:00" ou "Hoje: fechado".</summary>
    public static string TodayText(IEnumerable<StoreOpeningPeriod> periods, DateTimeOffset now)
    {
        var today = Billing.BrazilTime(now).DayOfWeek;
        var text = DayText(periods.Where(p => p.Day == today));
        return $"Hoje: {text}";
    }

    /// <summary>Resumo da semana, juntando dias seguidos iguais: "Seg. a sex.: 18:00 às 23:00 · Sáb. e dom.: 11:00 às 23:00".</summary>
    public static string Summary(IReadOnlyCollection<StoreOpeningPeriod> periods)
    {
        var parts = new List<string>();
        var i = 0;
        while (i < Week.Length)
        {
            var text = DayText(periods.Where(p => p.Day == Week[i]));
            var j = i;
            while (j + 1 < Week.Length && DayText(periods.Where(p => p.Day == Week[j + 1])) == text) j++;
            if (text != "fechado")
            {
                var days = i == j ? ShortName(Week[i]) : j == i + 1 ? $"{ShortName(Week[i])} e {ShortName(Week[j])}" : $"{ShortName(Week[i])} a {ShortName(Week[j])}";
                parts.Add($"{Capitalize(days)}: {text}");
            }
            i = j + 1;
        }
        return parts.Count == 0 ? "Sem horário cadastrado" : string.Join(" · ", parts);
    }

    public static string DayText(IEnumerable<StoreOpeningPeriod> periods)
    {
        var list = periods.OrderBy(p => p.Opens).Select(p => $"{Time(p.Opens)} às {Time(p.Closes)}").ToList();
        return list.Count == 0 ? "fechado" : string.Join(" e ", list);
    }

    public static string? Validate(IReadOnlyCollection<StoreOpeningPeriod> periods)
    {
        if (periods.Any(p => !Enum.IsDefined(p.Day))) return "Dia da semana inválido.";
        if (periods.Any(p => p.Opens == p.Closes)) return "Cada horário precisa de abertura e fechamento diferentes.";
        if (periods.GroupBy(p => p.Day).Any(g => g.Count() > MaxPeriodsPerDay)) return $"No máximo {MaxPeriodsPerDay} horários por dia.";
        return null;
    }

    public static string FullName(DayOfWeek day) => Capitalize(Formatting.PtBr.DateTimeFormat.GetDayName(day));

    public static string ShortName(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "seg.",
        DayOfWeek.Tuesday => "ter.",
        DayOfWeek.Wednesday => "qua.",
        DayOfWeek.Thursday => "qui.",
        DayOfWeek.Friday => "sex.",
        DayOfWeek.Saturday => "sáb.",
        _ => "dom.",
    };

    public static string Time(TimeOnly t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static DayOfWeek Previous(DayOfWeek d) => (DayOfWeek)(((int)d + 6) % 7);

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Formatting.PtBr) + s[1..];
}

public static class TextSearch
{
    /// <summary>Para comparar sem maiúsculas, acentos nem espaços extras ("São  José" = "sao jose").</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var decomposed = string.Join(' ', text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToLowerInvariant().Normalize(NormalizationForm.FormD);
        return new string(decomposed.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
    }
}
