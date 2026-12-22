using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LittleSister.Infrastructure.Live;

/// <summary>
/// Zugangsdaten der lokalen go2rtc-API. Das Passwort entsteht bei jedem Start von Little Sister neu
/// und steht nur im Speicher und in der Konfigurationsdatei (Rechte 0600), so dass andere lokale Prozesse
/// die API (Kamera-Passwörter, exec-Quellen) nicht nutzen können.
/// </summary>
public sealed class Go2rtcCredentials
{
    public string Username { get; } = "littlesister";

    public string Password { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));

    /// <summary>Wert für den HTTP-Header "Authorization" (Basic).</summary>
    public AuthenticationHeaderValue Header =>
        new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Username}:{Password}")));
}

/// <summary>Spricht mit der lokalen go2rtc-API (nur 127.0.0.1, mit Anmeldung).</summary>
public sealed class Go2rtcClient
{
    private readonly HttpClient http;
    private readonly Go2rtcCredentials credentials;

    public Go2rtcClient(HttpClient http, Go2rtcCredentials credentials)
    {
        this.http = http;
        this.credentials = credentials;
        http.DefaultRequestHeaders.Authorization = credentials.Header;
    }

    public Uri BaseAddress => http.BaseAddress!;

    /// <summary>Meldet eine WebSocket-Verbindung zu go2rtc an (vor <c>ConnectAsync</c> aufrufen).</summary>
    public void Authorize(ClientWebSocket socket) =>
        socket.Options.SetRequestHeader("Authorization", credentials.Header.ToString());

    /// <summary>WebSocket-Adresse für den Player (WebRTC-Aushandlung und MSE).</summary>
    public Uri WebSocketUri(string stream) =>
        new($"ws://{BaseAddress.Authority}/api/ws?src={Uri.EscapeDataString(stream)}");

    public async Task<bool> IsAliveAsync(CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync("api", ct);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    /// <summary>Namen und Quellen aller Streams.</summary>
    public async Task<Dictionary<string, string?>> GetStreamsAsync(CancellationToken ct)
    {
        var streams = await http.GetFromJsonAsync<Dictionary<string, JsonElement>>("api/streams", ct) ?? [];
        return streams.ToDictionary(
            s => s.Key,
            s => s.Value.TryGetProperty("producers", out var p) && p.ValueKind == JsonValueKind.Array && p.GetArrayLength() > 0
                ? p[0].GetProperty("url").GetString()
                : null);
    }

    /// <summary>Legt einen Stream an oder ändert seine Quelle. PATCH, weil PUT zusätzlich eine Konfigurationsdatei schreiben will.</summary>
    public async Task SetStreamAsync(string name, string source, CancellationToken ct)
    {
        using var response = await http.PatchAsync($"api/streams?name={Uri.EscapeDataString(name)}&src={Uri.EscapeDataString(source)}", null, ct);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>Entfernt einen Stream. go2rtc meldet 400, weil es keine Konfigurationsdatei gibt; gelöscht ist er trotzdem.</summary>
    public async Task DeleteStreamAsync(string name, CancellationToken ct)
    {
        using var response = await http.DeleteAsync($"api/streams?src={Uri.EscapeDataString(name)}", ct);
        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.BadRequest))
            response.EnsureSuccessStatusCode();
    }

    /// <summary>Aktuelles Standbild als JPEG oder null, wenn die Kamera keines liefert.</summary>
    public async Task<byte[]?> GetFrameAsync(string name, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync($"api/frame.jpeg?src={Uri.EscapeDataString(name)}", ct);
            if (!response.IsSuccessStatusCode)
                return null;
            // Kurz nach dem Verbindungsaufbau antwortet go2rtc teils mit leerem Inhalt; nur echte JPEGs weitergeben
            var frame = await response.Content.ReadAsByteArrayAsync(ct);
            return frame is [0xFF, 0xD8, ..] ? frame : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null; // Zeitlimit: Kamera liefert kein Bild
        }
    }
}
