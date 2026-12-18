using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;

namespace SeuMenu.Infrastructure.Services;

/// <summary>Conta de e-mail que envia os avisos (seção "Email" da configuração; a senha fica em secret/variável de ambiente).</summary>
public class EmailOptions
{
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public string? User { get; set; }
    public string? Password { get; set; }
    public string? From { get; set; }
    public string FromName { get; set; } = "Menu-D";
    /// <summary>Conexão criptografada. Desligar só para um servidor de teste na própria máquina.</summary>
    public bool UseTls { get; set; } = true;
    /// <summary>Endereço do site, para os links dos e-mails.</summary>
    public string SiteUrl { get; set; } = "https://menu-d.com.br";
}

public interface IMailer
{
    /// <summary>Falso quando o e-mail não foi configurado: nada é enviado.</summary>
    bool Enabled { get; }
    Task SendAsync(IReadOnlyCollection<string> to, string subject, string text, string html, CancellationToken ct = default);
}

public class SmtpMailer(EmailOptions options) : IMailer
{
    public bool Enabled => !string.IsNullOrWhiteSpace(options.Host) && !string.IsNullOrWhiteSpace(options.From);

    public async Task SendAsync(IReadOnlyCollection<string> to, string subject, string text, string html, CancellationToken ct = default)
    {
        if (!Enabled) throw new InvalidOperationException("E-mail não configurado.");
        using var message = new MailMessage
        {
            From = new MailAddress(options.From!, options.FromName, Encoding.UTF8),
            Subject = subject.ReplaceLineEndings(" "),
            SubjectEncoding = Encoding.UTF8,
            Body = text,
            BodyEncoding = Encoding.UTF8,
        };
        foreach (var address in to) message.To.Add(address);
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(html, Encoding.UTF8, MediaTypeNames.Text.Html));

        // Porta 587: a conexão vira criptografada (STARTTLS) antes de mandar a senha.
        using var client = new SmtpClient(options.Host, options.Port) { EnableSsl = options.UseTls };
        if (!string.IsNullOrWhiteSpace(options.User)) client.Credentials = new NetworkCredential(options.User, options.Password);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await client.SendMailAsync(message, timeout.Token);
    }
}
