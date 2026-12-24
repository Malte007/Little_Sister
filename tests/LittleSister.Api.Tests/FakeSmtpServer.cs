using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using MimeKit;

namespace LittleSister.Api.Tests;

/// <summary>Kleiner Mailserver im Test (ohne Verschlüsselung): nimmt Mails an und merkt sich, was er bekommen hat.</summary>
internal sealed class FakeSmtpServer : IDisposable
{
    internal sealed record Mail(string[] Recipients, MimeMessage Message);

    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();

    public FakeSmtpServer()
    {
        listener.Start();
        _ = AcceptAsync();
    }

    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    /// <summary>Angenommene Zugangsdaten; null = ohne Anmeldung.</summary>
    public (string User, string Password)? Login { get; init; }

    /// <summary>Diese Adresse lehnt der Server ab.</summary>
    public string? Reject { get; init; }

    public ConcurrentQueue<Mail> Mails { get; } = new();

    /// <summary>Alles, was der Client geschickt hat (ohne Mailinhalt).</summary>
    public ConcurrentQueue<string> Commands { get; } = new();

    public async Task<Mail[]> WaitAsync(int count, double seconds = 20)
    {
        for (var until = DateTime.UtcNow.AddSeconds(seconds); Mails.Count < count && DateTime.UtcNow < until;)
            await Task.Delay(50);
        return [.. Mails];
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
                _ = ServeAsync(await listener.AcceptTcpClientAsync(stop.Token));
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private async Task ServeAsync(TcpClient tcp)
    {
        using var _ = tcp;
        await using var stream = tcp.GetStream();
        using var reader = new StreamReader(stream, Encoding.Latin1);
        async Task Reply(string text) => await stream.WriteAsync(Encoding.ASCII.GetBytes(text + "\r\n"));

        var recipients = new List<string>();
        await Reply("220 test");
        while (await reader.ReadLineAsync() is { } line)
        {
            Commands.Enqueue(line);
            switch (line.Split(' ', ':')[0].ToUpperInvariant())
            {
                case "EHLO":
                    await Reply(Login is null ? "250 test" : "250-test\r\n250 AUTH PLAIN");
                    break;
                case "AUTH":
                    var expected = Login is { } l ? Convert.ToBase64String(Encoding.UTF8.GetBytes($"\0{l.User}\0{l.Password}")) : null;
                    await Reply(line.EndsWith(" " + expected) ? "235 ok" : "535 falsches Passwort");
                    break;
                case "RCPT":
                    var address = line[(line.IndexOf('<') + 1)..line.IndexOf('>')];
                    if (address == Reject)
                        await Reply("550 unbekannt");
                    else
                    {
                        recipients.Add(address);
                        await Reply("250 ok");
                    }
                    break;
                case "DATA":
                    await Reply("354 los");
                    var content = new StringBuilder();
                    while (await reader.ReadLineAsync() is { } data && data != ".")
                        content.Append(data.StartsWith('.') ? data[1..] : data).Append("\r\n");
                    using (var memory = new MemoryStream(Encoding.Latin1.GetBytes(content.ToString())))
                        Mails.Enqueue(new Mail([.. recipients], await MimeMessage.LoadAsync(memory)));
                    recipients.Clear();
                    await Reply("250 ok");
                    break;
                case "RSET":
                    recipients.Clear();
                    await Reply("250 ok");
                    break;
                case "QUIT":
                    await Reply("221 tschüss".Replace("ü", "ue"));
                    return;
                default:
                    await Reply("250 ok");
                    break;
            }
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        listener.Dispose();
    }
}
