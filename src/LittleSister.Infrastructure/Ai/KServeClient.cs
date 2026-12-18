using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LittleSister.Infrastructure.Ai;

/// <summary>Fehler des externen KI-Servers; <see cref="Code"/> geht an die Oberfläche.</summary>
public sealed class KServeException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    public string Code { get; } = code;
}

/// <summary>
/// Spricht das Open Inference Protocol (KServe V2) per HTTP, z. B. mit OpenVINO Model Server oder NVIDIA Triton.
/// Ein- und Ausgaben gehen als Binärdaten (Erweiterung „binary_data“) statt als JSON-Zahlenliste: das spart
/// bei 640×640 rund 10 MB Text je Bild.
/// </summary>
public sealed class KServeClient(HttpClient http, Uri baseUrl, string model)
{
    private const string HeaderLength = "Inference-Header-Content-Length";

    public string Model { get; } = model;

    private Uri ModelUri(string suffix = "") => new(baseUrl, $"v2/models/{Uri.EscapeDataString(Model)}{suffix}");

    /// <summary>Ein- und Ausgänge laut Server (GET /v2/models/{name}).</summary>
    public async Task<ModelSignature> SignatureAsync(CancellationToken ct)
    {
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, ModelUri()), ct);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))
                   ?? throw new KServeException("aiExternalInvalid", "Leere Antwort");
        return new ModelSignature(Tensors(json["inputs"]), Tensors(json["outputs"]));

        static IReadOnlyList<TensorInfo> Tensors(JsonNode? list) =>
            list is JsonArray a
                ? [.. a.Select(t => new TensorInfo(
                    t!["name"]!.GetValue<string>(),
                    [.. t["shape"]!.AsArray().Select(d => d!.GetValue<long>())]))]
                : throw new KServeException("aiExternalInvalid", "Ein- oder Ausgänge fehlen");
    }

    /// <summary>Rechnet ein Bild (float32, Form <paramref name="shape"/>) und liefert die Ausgänge in der Reihenfolge von <paramref name="outputs"/>.</summary>
    public async Task<IReadOnlyList<TensorData>> InferAsync(
        string input, long[] shape, ReadOnlyMemory<float> data, IReadOnlyList<string> outputs, CancellationToken ct)
    {
        var bytes = MemoryMarshal.AsBytes(data.Span).ToArray();
        var header = new JsonObject
        {
            ["inputs"] = new JsonArray(new JsonObject
            {
                ["name"] = input,
                ["shape"] = new JsonArray([.. shape.Select(d => (JsonNode)d)]),
                ["datatype"] = "FP32",
                ["parameters"] = new JsonObject { ["binary_data_size"] = bytes.Length },
            }),
            ["outputs"] = new JsonArray([.. outputs.Select(o => (JsonNode)new JsonObject
            {
                ["name"] = o,
                ["parameters"] = new JsonObject { ["binary_data"] = true },
            })]),
        };
        var headerBytes = Encoding.UTF8.GetBytes(header.ToJsonString());
        var body = new byte[headerBytes.Length + bytes.Length];
        headerBytes.CopyTo(body, 0);
        bytes.CopyTo(body, headerBytes.Length);

        var request = new HttpRequestMessage(HttpMethod.Post, ModelUri("/infer")) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Headers.TryAddWithoutValidation(HeaderLength, headerBytes.Length.ToString());
        using var response = await SendAsync(request, ct);
        var raw = await response.Content.ReadAsByteArrayAsync(ct);
        return ParseResponse(raw, response.Headers.TryGetValues(HeaderLength, out var v) ? v.FirstOrDefault() : null, outputs);
    }

    /// <summary>Liest die Antwort: JSON-Kopf, danach die Binärdaten der Ausgänge nacheinander (oder Werte als JSON-Liste).</summary>
    internal static IReadOnlyList<TensorData> ParseResponse(byte[] raw, string? headerLength, IReadOnlyList<string> wanted)
    {
        var jsonLength = int.TryParse(headerLength, out var l) && l > 0 && l <= raw.Length ? l : raw.Length;
        var json = JsonNode.Parse(raw.AsSpan(0, jsonLength)) as JsonObject
                   ?? throw new KServeException("aiExternalInvalid", "Antwort ist kein JSON");
        var offset = jsonLength;
        var byName = new Dictionary<string, TensorData>();
        foreach (var o in json["outputs"]?.AsArray() ?? throw new KServeException("aiExternalInvalid", "Keine Ausgänge"))
        {
            var name = o!["name"]!.GetValue<string>();
            var shape = o["shape"]!.AsArray().Select(d => d!.GetValue<long>()).ToArray();
            if (o["datatype"]?.GetValue<string>() is { } type && type != "FP32")
                throw new KServeException("aiExternalUnsupported", $"Ausgang {name} hat Typ {type}");
            float[] values;
            if (o["parameters"]?["binary_data_size"]?.GetValue<long>() is { } size)
            {
                if (size % 4 != 0 || offset + size > raw.Length)
                    throw new KServeException("aiExternalInvalid", $"Binärdaten von {name} unvollständig");
                values = MemoryMarshal.Cast<byte, float>(raw.AsSpan(offset, (int)size)).ToArray();
                offset += (int)size;
            }
            else
                values = o["data"]?.AsArray().Select(d => d!.GetValue<float>()).ToArray()
                         ?? throw new KServeException("aiExternalInvalid", $"Ausgang {name} ohne Werte");
            byName[name] = new TensorData(shape, values);
        }
        return [.. wanted.Select(n => byName.GetValueOrDefault(n) ?? throw new KServeException("aiExternalInvalid", $"Ausgang {n} fehlt"))];
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new KServeException("aiExternalUnreachable", $"Server {baseUrl.Authority} nicht erreichbar: {ex.Message}", ex);
        }
        if (response.IsSuccessStatusCode)
            return response;
        var text = await response.Content.ReadAsStringAsync(ct);
        response.Dispose();
        // 404 = Modellname auf dem Server unbekannt
        throw new KServeException(response.StatusCode == System.Net.HttpStatusCode.NotFound ? "aiExternalModelMissing" : "aiExternalFailed",
            $"Server antwortet {(int)response.StatusCode}: {text[..Math.Min(text.Length, 300)]}");
    }

    /// <summary>Prüft die Adresse: http(s), absolut, ohne Anmeldedaten; endet immer mit „/“.</summary>
    public static Uri? ParseBaseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query))
            return null;
        return uri.AbsolutePath.EndsWith('/') ? uri : new Uri(uri + "/");
    }
}
