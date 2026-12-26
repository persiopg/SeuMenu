using System.Globalization;
using System.Text;

namespace MenuD.Domain;

/// <summary>Monta o "Pix copia e cola" estático com valor (padrão BR Code do Banco Central). O mesmo texto vira o QR code.</summary>
public static class PixCode
{
    public static string Build(string key, string receiverName, string city, decimal amount, string reference)
    {
        var account = Field("00", "br.gov.bcb.pix") + Field("01", key);
        var body = Field("00", "01")
            + Field("26", account)
            + Field("52", "0000")
            + Field("53", "986")
            + Field("54", amount.ToString("0.00", CultureInfo.InvariantCulture))
            + Field("58", "BR")
            + Field("59", Ascii(receiverName, 25))
            + Field("60", Ascii(city, 15))
            + Field("62", Field("05", Reference(reference)))
            + "6304";
        return body + Crc16(body).ToString("X4", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Deixa a chave no formato do Banco Central: CPF/CNPJ só com números, celular com +55, e-mail e chave aleatória em minúsculas.
    /// Null se não parecer uma chave válida.
    /// </summary>
    public static string? NormalizeKey(string? input)
    {
        var key = (input ?? "").Trim();
        if (key.Contains('@')) return key.Length <= 77 && !key.Any(char.IsWhiteSpace) ? key.ToLowerInvariant() : null;
        if (Guid.TryParseExact(key, "D", out var random)) return random.ToString("D");

        var digits = Formatting.OnlyDigits(key);
        if (key.StartsWith('+')) return digits.Length is 12 or 13 && digits.StartsWith("55") ? "+" + digits : null;
        if (key.StartsWith('(')) return digits.Length is 10 or 11 ? "+55" + digits : null;
        var onlyNumber = key.All(c => char.IsAsciiDigit(c) || c is '.' or '-' or '/' or ' ');
        if (!onlyNumber) return null;
        // 11 números sem parênteses podem ser CPF ou celular: errar aqui mandaria o dinheiro para outra pessoa.
        if (digits.Length == 11) return IsCpf(digits) ? digits : digits[2] == '9' ? "+55" + digits : null;
        return digits.Length == 14 ? digits : null;
    }

    /// <summary>Como a chave foi entendida, para a pessoa conferir. Null se inválida.</summary>
    public static string? DescribeKey(string? input) => NormalizeKey(input) switch
    {
        null => null,
        ['+', ..] key => $"celular {Formatting.PhoneDisplay(key)}",
        { Length: 11 } key => $"CPF {key[..3]}.{key[3..6]}.{key[6..9]}-{key[9..]}",
        { Length: 14 } key => $"CNPJ {key[..2]}.{key[2..5]}.{key[5..8]}/{key[8..12]}-{key[12..]}",
        var key when key.Contains('@') => $"e-mail {key}",
        _ => "chave aleatória",
    };

    /// <summary>
    /// Pix copia e cola do pedido, com o valor certo. Null se a loja não cobra o Pix antes, se a chave é inválida
    /// ou se não há mais o que pagar.
    /// </summary>
    public static string? ForOrder(Store store, Order order)
    {
        if (!store.ShowPixKey || order.PaymentMethod != PaymentMethods.Pix || order.PaidAt is not null || order.Total <= 0
            || order.Status is OrderStatus.Completed or OrderStatus.Canceled) return null;
        return NormalizeKey(store.PixKey) is { } key
            ? Build(key, store.Name, string.IsNullOrWhiteSpace(store.City) ? "BRASIL" : store.City, order.Total, $"PEDIDO{order.Number}")
            : null;
    }

    private static bool IsCpf(string d)
    {
        if (d.Distinct().Count() == 1) return false;
        int Check(int length)
        {
            var rest = Enumerable.Range(0, length).Sum(i => (d[i] - '0') * (length + 1 - i)) * 10 % 11;
            return rest == 10 ? 0 : rest;
        }
        return Check(9) == d[9] - '0' && Check(10) == d[10] - '0';
    }

    /// <summary>CRC-16/CCITT-FALSE.</summary>
    public static ushort Crc16(string text)
    {
        ushort crc = 0xFFFF;
        foreach (var b in Encoding.ASCII.GetBytes(text))
        {
            crc ^= (ushort)(b << 8);
            for (var i = 0; i < 8; i++)
                crc = (ushort)((crc & 0x8000) != 0 ? (crc << 1) ^ 0x1021 : crc << 1);
        }
        return crc;
    }

    private static string Field(string id, string value) => $"{id}{value.Length:00}{value}";

    /// <summary>Identificação do pagamento, para quem recebe: só letras e números, até 25.</summary>
    private static string Reference(string text)
    {
        var clean = new string(text.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).Take(25).ToArray());
        return clean.Length == 0 ? "***" : clean;
    }

    private static string Ascii(string text, int max)
    {
        var clean = new string(text.Normalize(NormalizationForm.FormD).Where(c => c is >= ' ' and <= '~').ToArray()).Trim();
        return clean.Length <= max ? clean : clean[..max].TrimEnd();
    }
}
