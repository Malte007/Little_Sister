using System.Net;
using System.Net.Sockets;
using LittleSister.Core.Settings;
using LittleSister.Infrastructure.Security;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace LittleSister.Infrastructure.Mail;

/// <summary>Zugang zum Mailserver mit Passwort im Klartext; nur für den Versand, nie speichern oder protokollieren.</summary>
public sealed record MailServer(string Host, int Port, string Security, string? Username, string? Password, string From)
{
    /// <summary>Damit das Passwort auch nicht versehentlich über einen Log-Platzhalter ins Protokoll gerät.</summary>
    public override string ToString() => $"{Host}:{Port}";
}

/// <summary>Versand fehlgeschlagen; <see cref="Code"/> ist der Fehlercode für die Oberfläche.</summary>
public sealed class MailException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;

    /// <summary>Lohnt sich ein neuer Versuch? Falsche Zugangsdaten werden durch Warten nicht richtig.</summary>
    public bool Temporary => Code is "mailUnreachable" or "mailFailed";
}

/// <summary>Verschickt Mails über den eingestellten Mailserver.</summary>
public sealed class MailSender(SmtpPasswordProtector passwords)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>So lange darf der Verbindungsaufbau je Adresse des Mailservers dauern.</summary>
    private static readonly TimeSpan AddressTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Zugang aus den Einstellungen; null = noch nicht vollständig eingetragen.</summary>
    public MailServer? ServerFrom(SystemSettings s) =>
        string.IsNullOrWhiteSpace(s.SmtpHost) || string.IsNullOrWhiteSpace(s.MailFrom)
            ? null
            : new MailServer(s.SmtpHost, s.SmtpPort, s.SmtpSecurity, s.SmtpUsername, passwords.Unprotect(s.SmtpProtectedPassword), s.MailFrom);

    /// <summary>Nur eine einfache Adresse, z. B. name@example.com (kein Anzeigename, keine Liste).</summary>
    public static bool IsAddress(string? address) =>
        address is { Length: > 2 and <= 254 } && !address.Any(char.IsControl)
        && MailboxAddress.TryParse(address, out var parsed) && parsed.Address == address
        && address.IndexOf('@') is > 0 and var at && at < address.Length - 1;

    /// <summary>Schickt den Text an alle Empfänger: eine gemeinsame Mail (BCC) oder je Empfänger eine eigene.</summary>
    /// <param name="pending">Empfänger; erledigte werden entfernt, damit ein neuer Versuch niemandem doppelt schreibt.</param>
    /// <returns>Anzahl der Empfänger, die der Mailserver angenommen hat.</returns>
    public async Task<int> SendAsync(MailServer server, MailText text, byte[]? photo, string photoName, List<string> pending, bool bcc, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout + TimeSpan.FromSeconds(10 * pending.Count));
        // Ohne Sperrlisten-Abfrage wie bei .NET üblich: ein nicht erreichbarer Sperrlisten-Server würde sonst jeden Versand verhindern
        using var client = new SmtpClient { Timeout = (int)Timeout.TotalMilliseconds, CheckCertificateRevocation = false };
        var connected = false;
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(server.Host, timeout.Token);
            var socket = await ConnectAsync(addresses, server.Port, AddressTimeout, timeout.Token);
            await client.ConnectAsync(socket, server.Host, server.Port, Options(server), timeout.Token);
            connected = true;
            if (!string.IsNullOrEmpty(server.Username))
            {
                // „Automatisch“ darf das Passwort nicht stillschweigend über eine offene Verbindung schicken
                if (!client.IsEncrypted && server.Security != SmtpSecurity.None)
                    throw new MailException("mailNotEncrypted", "Mailserver bietet keine Verschlüsselung an");
                await client.AuthenticateAsync(server.Username, server.Password ?? "", timeout.Token);
            }

            var from = new MailboxAddress("Little Sister", server.From);
            var accepted = 0;
            MailException? rejected = null;
            foreach (var group in bcc ? [[.. pending]] : pending.Select(r => new[] { r }).ToArray())
            {
                // Gemeinsame Mail: sichtbar ist nur der Absender, niemand sieht die Adressen der anderen
                using var message = Compose(text, photo, photoName, from, group.Length > 1 ? from : new MailboxAddress("", group[0]));
                var request = new Request(message, from, group.Select(r => new MailboxAddress("", r)));
                try
                {
                    var result = await client.SendAsync(request, timeout.Token);
                    accepted += result.AcceptedRecipients.Count;
                }
                catch (SmtpCommandException) when (request.NoneAccepted)
                {
                    rejected = new MailException("mailRecipientRejected", request.Answer); // Diese Adresse nimmt der Server nicht an; die übrigen trotzdem bedienen
                }
                pending.RemoveAll(group.Contains);
            }
            await client.DisconnectAsync(true, timeout.Token);
            return accepted > 0 || rejected is null ? accepted : throw rejected;
        }
        catch (Exception ex) when (ex is not MailException && !ct.IsCancellationRequested)
        {
            throw Translate(ex, server, connected);
        }
    }

    /// <summary>
    /// Verbindet mit der ersten erreichbaren Adresse, IPv4 zuerst. MailKit selbst würde die ganze Wartezeit an einer
    /// Adresse verbrauchen, die nie antwortet (z. B. IPv6 eingerichtet, aber ohne Weg ins Internet).
    /// </summary>
    public static async Task<Socket> ConnectAsync(IEnumerable<IPAddress> addresses, int port, TimeSpan perAddress, CancellationToken ct)
    {
        Exception error = new SocketException((int)SocketError.HostNotFound);
        foreach (var address in addresses.OrderBy(a => a.AddressFamily != AddressFamily.InterNetwork))
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(perAddress);
            Socket? socket = null;
            try
            {
                socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                await socket.ConnectAsync(address, port, limit.Token);
                return socket;
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                socket?.Dispose();
                error = ex is OperationCanceledException ? new TimeoutException($"Keine Antwort von {address}:{port}") : ex;
            }
            catch
            {
                socket?.Dispose();
                throw;
            }
        }
        throw error;
    }

    private static SecureSocketOptions Options(MailServer server) => server.Security switch
    {
        SmtpSecurity.Ssl => SecureSocketOptions.SslOnConnect,
        SmtpSecurity.StartTls => SecureSocketOptions.StartTls,
        SmtpSecurity.None => SecureSocketOptions.None,
        _ => server.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTlsWhenAvailable,
    };

    private static MimeMessage Compose(MailText text, byte[]? photo, string photoName, MailboxAddress from, MailboxAddress to)
    {
        var body = new BodyBuilder { TextBody = text.Plain, HtmlBody = text.Html };
        if (photo is not null)
        {
            var image = body.LinkedResources.Add(photoName, photo, new ContentType("image", "jpeg"));
            image.ContentId = MailText.PhotoId;
        }
        var message = new MimeMessage { Subject = text.Subject, Body = body.ToMessageBody() };
        message.From.Add(from);
        message.To.Add(to);
        // Abwesenheitsantworten unterdrücken
        message.Headers.Add("Auto-Submitted", "auto-generated");
        return message;
    }

    private static MailException Translate(Exception ex, MailServer server, bool connected)
    {
        var code = ex switch
        {
            AuthenticationException => "mailAuthFailed",
            SslHandshakeException => "mailTlsFailed",
            // Vor der Verbindung: kein STARTTLS; danach: keine Anmeldung möglich
            NotSupportedException => connected ? "mailAuthFailed" : "mailNotEncrypted",
            SocketException or OperationCanceledException or TimeoutException or IOException or ServiceNotConnectedException => "mailUnreachable",
            SmtpCommandException { ErrorCode: SmtpErrorCode.SenderNotAccepted } => "mailSenderRejected",
            // 4xx = vorübergehend, 5xx = endgültig
            SmtpCommandException { StatusCode: >= (SmtpStatusCode)500 } => "mailRejected",
            _ => "mailFailed",
        };
        // Antwort des Servers hilft bei der Fehlersuche; das Passwort steht dort nicht, wird zur Sicherheit aber entfernt
        var message = string.IsNullOrEmpty(server.Password) ? ex.Message : ex.Message.Replace(server.Password, "***");
        return new MailException(code, message);
    }

    /// <summary>Lehnt der Server nur einzelne Empfänger ab, bekommen die übrigen ihre Mail trotzdem.</summary>
    private sealed class Request(MimeMessage message, MailboxAddress sender, IEnumerable<MailboxAddress> recipients)
        : SmtpSendRequest(message, sender, recipients)
    {
        /// <summary>Letzte Ablehnung des Servers im Wortlaut.</summary>
        public string Answer { get; private set; } = "";

        public bool NoneAccepted { get; private set; }

        public override void OnRecipientNotAccepted(MailboxAddress recipient, SmtpResponse response) => Answer = response.ResponseText;

        public override void OnNoRecipientsAccepted() => NoneAccepted = true; // MailKit wirft danach selbst; eine eigene Ausnahme hier würde die Verbindung trennen
    }
}
