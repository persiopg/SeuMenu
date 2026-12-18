using System.Globalization;
using System.Text;

namespace SeuMenu.Domain;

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
        return onlyNumber && digits.Length is 11 or 14 ? digits : null;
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
