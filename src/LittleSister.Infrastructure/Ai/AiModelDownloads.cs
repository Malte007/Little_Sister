using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace LittleSister.Infrastructure.Ai;

/// <summary>Erreichbarkeit einer Download-Quelle.</summary>
public enum AiSourceState { Unknown, Available, Offline }

/// <summary>Fortschritt eines Downloads; <see cref="Error"/> gesetzt = fehlgeschlagen.</summary>
public sealed record AiDownloadProgress(long Received, long? Total, bool Done, string? Error);

/// <summary>
/// Lädt Katalogmodelle herunter (im Hintergrund, mit Fortschritt und Prüfsumme) und prüft, ob die Quellen
/// erreichbar sind. Verbindungen versuchen zuerst IPv4: In manchen Heimnetzen hängt IPv6 nur.
/// </summary>
public sealed class AiModelDownloads(AiModelStore store, ILogger<AiModelDownloads> logger) : IDisposable
{
    private static readonly TimeSpan CheckCacheTime = TimeSpan.FromMinutes(1);

    private readonly HttpClient http = CreateClient();
    private readonly ConcurrentDictionary<string, AiDownloadProgress> progress = new();
    private readonly ConcurrentDictionary<string, (AiSourceState State, DateTimeOffset At)> checks = new();

    /// <summary>Wird nach jedem erfolgreich installierten Download aufgerufen.</summary>
    public event Action<AiModelInfo>? Installed;

    public AiDownloadProgress? Progress(string id) => progress.GetValueOrDefault(id);

    /// <summary>Prüft alle Quellen gleichzeitig (Ergebnis eine Minute zwischengespeichert).</summary>
    public async Task<IReadOnlyDictionary<string, AiSourceState>> CheckAsync(CancellationToken ct)
    {
        var tasks = AiModelCatalog.Entries.ToDictionary(e => e.Id, e => CheckAsync(e, ct));
        await Task.WhenAll(tasks.Values);
        return tasks.ToDictionary(t => t.Key, t => t.Value.Result);
    }

    private async Task<AiSourceState> CheckAsync(AiCatalogEntry entry, CancellationToken ct)
    {
        if (checks.TryGetValue(entry.Id, out var cached) && DateTimeOffset.UtcNow - cached.At < CheckCacheTime)
            return cached.State;
        AiSourceState state;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            using var response = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, entry.Url), timeout.Token);
            // Hugging Face und GitHub leiten auf ihr Speichernetz um; schon die Umleitung zeigt, dass die Datei da ist
            state = response.IsSuccessStatusCode || (int)response.StatusCode is >= 300 and < 400 ? AiSourceState.Available : AiSourceState.Offline;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            state = AiSourceState.Offline;
        }
        checks[entry.Id] = (state, DateTimeOffset.UtcNow);
        return state;
    }

    /// <summary>Startet den Download im Hintergrund; false, wenn er schon läuft.</summary>
    public bool Start(AiCatalogEntry entry)
    {
        var running = progress.GetValueOrDefault(entry.Id);
        if (running is { Done: false, Error: null })
            return false;
        progress[entry.Id] = new AiDownloadProgress(0, null, false, null);
        _ = Task.Run(() => DownloadAsync(entry));
        return true;
    }

    private async Task DownloadAsync(AiCatalogEntry entry)
    {
        try
        {
            var (response, sha) = await GetFollowingRedirectsAsync(entry.Url);
            using (response)
            {
                var total = response.Content.Headers.ContentLength;
                await using var body = await response.Content.ReadAsStreamAsync();
                await using var counting = new ProgressStream(body, received => progress[entry.Id] = new AiDownloadProgress(received, total, false, null));
                var info = await store.InstallAsync(entry.Id, entry.Name, counting, entry.Url, entry.Sha256 ?? sha, null, CancellationToken.None);
                progress[entry.Id] = new AiDownloadProgress(info.SizeBytes, total, true, null);
                logger.LogInformation("KI-Modell {Model} installiert ({Size:N0} Byte)", entry.Name, info.SizeBytes);
                Installed?.Invoke(info);
            }
        }
        catch (Exception ex)
        {
            var code = ex switch
            {
                AiModelException model => model.Code,
                HttpRequestException or TaskCanceledException or IOException => "aiDownloadFailed",
                _ => "aiDownloadFailed",
            };
            logger.LogWarning("Download von {Model} fehlgeschlagen: {Error}", entry.Name, ex.Message);
            var last = progress.GetValueOrDefault(entry.Id);
            progress[entry.Id] = new AiDownloadProgress(last?.Received ?? 0, last?.Total, true, code);
        }
    }

    /// <summary>
    /// Folgt Umleitungen selbst, um unterwegs die Prüfsumme zu lesen: Hugging Face schickt sie als
    /// X-Linked-ETag (SHA-256) mit der Umleitung, nicht mit der Datei.
    /// </summary>
    private async Task<(HttpResponseMessage Response, string? Sha256)> GetFollowingRedirectsAsync(string url)
    {
        string? sha = null;
        var uri = new Uri(url);
        for (var hop = 0; hop < 6; hop++)
        {
            var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
            if (response.Headers.TryGetValues("X-Linked-ETag", out var tags))
                sha ??= ParseSha(tags.FirstOrDefault());
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            {
                uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
                response.Dispose();
                continue;
            }
            response.EnsureSuccessStatusCode();
            return (response, sha);
        }
        throw new HttpRequestException("Zu viele Umleitungen");
    }

    /// <summary>SHA-256 aus einem ETag ("…", W/"…"); null, wenn es keine 64 Hex-Zeichen sind.</summary>
    internal static string? ParseSha(string? etag)
    {
        var value = etag?.Replace("W/", "").Trim('"', ' ');
        return value is { Length: 64 } && value.All(Uri.IsHexDigit) ? value.ToLowerInvariant() : null;
    }

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectCallback = ConnectPreferIPv4Async,
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LittleSister");
        return client;
    }

    /// <summary>Verbindet zuerst über IPv4, dann über IPv6; jeder Versuch höchstens 10 s.</summary>
    internal static async ValueTask<Stream> ConnectPreferIPv4Async(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
        Exception? last = null;
        foreach (var address in addresses.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), timeout.Token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                last = ex;
                socket.Dispose();
            }
        }
        throw new HttpRequestException($"Keine Verbindung zu {context.DnsEndPoint.Host}", last);
    }

    public void Dispose() => http.Dispose();

    /// <summary>Lesestrom, der die bisher gelesenen Bytes meldet.</summary>
    private sealed class ProgressStream(Stream inner, Action<long> report) : Stream
    {
        private long received;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => received; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => Count(await inner.ReadAsync(buffer, ct));
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int Count(int read)
        {
            received += read;
            report(received);
            return read;
        }
    }
}
