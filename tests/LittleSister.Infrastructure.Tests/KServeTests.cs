using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using LittleSister.Infrastructure.Ai;

namespace LittleSister.Infrastructure.Tests;

/// <summary>Externer KI-Server per Open Inference Protocol (KServe V2).</summary>
public class KServeTests
{
    [Theory]
    [InlineData("http://192.168.0.10:8000", "http://192.168.0.10:8000/")]
    [InlineData("http://unraid:8000/", "http://unraid:8000/")]
    [InlineData("https://ki.example/kserve", "https://ki.example/kserve/")]
    [InlineData(" http://host:8000 ", "http://host:8000/")]
    [InlineData("ftp://host", null)]
    [InlineData("http://user:pass@host:8000", null)]
    [InlineData("http://host:8000/?x=1", null)]
    [InlineData("host:8000", null)]
    [InlineData("", null)]
    public void ParseBaseUrl_NurHttpOhneAnmeldedaten(string url, string? expected) =>
        Assert.Equal(expected, KServeClient.ParseBaseUrl(url)?.ToString());

    [Fact]
    public void ParseResponse_BinaerUndJson_InGewuenschterReihenfolge()
    {
        float[] boxes = [0.5f, 0.5f, 0.2f, 0.4f];
        var header = """
            {"outputs":[
              {"name":"boxes","shape":[1,1,4],"datatype":"FP32","parameters":{"binary_data_size":16}},
              {"name":"logits","shape":[1,1,2],"datatype":"FP32","data":[3.0,-1.0]}]}
            """u8.ToArray();
        var raw = header.Concat(MemoryMarshal.AsBytes(boxes.AsSpan()).ToArray()).ToArray();

        var result = KServeClient.ParseResponse(raw, header.Length.ToString(), ["logits", "boxes"]);

        Assert.Equal([3f, -1f], result[0].Values);
        Assert.Equal([1L, 1, 2], result[0].Shape);
        Assert.Equal(boxes, result[1].Values);
    }

    [Fact]
    public void ParseResponse_FehlenderAusgang_GibtCode()
    {
        var raw = """{"outputs":[]}"""u8.ToArray();
        var ex = Assert.Throws<KServeException>(() => KServeClient.ParseResponse(raw, null, ["output"]));
        Assert.Equal("aiExternalInvalid", ex.Code);
    }

    [Fact]
    public async Task Client_SchicktBinaerdaten_UndLiestSignatur()
    {
        var handler = new FakeServer();
        var client = new KServeClient(new HttpClient(handler), new Uri("http://ki:8000/"), "yolox s");

        var signature = await client.SignatureAsync(CancellationToken.None);
        Assert.Equal("images", signature.Inputs[0].Name);
        Assert.Equal([1L, 3, 640, 640], signature.Inputs[0].Shape);
        Assert.Equal(ModelFamily.Yolox, ModelAdapter.Detect(signature));
        Assert.Equal("/v2/models/yolox%20s", handler.LastPath);

        var outputs = await client.InferAsync("images", [1, 3, 2, 2], new float[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 },
            ["output"], CancellationToken.None);
        Assert.Equal("/v2/models/yolox%20s/infer", handler.LastPath);
        // Eingabe kommt hinter dem JSON-Kopf als float32 an
        Assert.Equal(12, handler.ReceivedFloats!.Length);
        Assert.Equal(12f, handler.ReceivedFloats[^1]);
        Assert.Contains("\"binary_data\":true", handler.ReceivedHeader);
        Assert.Equal([0.25f, 0.75f], outputs[0].Values);
    }

    [Fact]
    public async Task Client_UnbekanntesModell_UndNichtErreichbar_GebenCodes()
    {
        var missing = new KServeClient(new HttpClient(new FakeServer { Status = HttpStatusCode.NotFound }), new Uri("http://ki:8000/"), "x");
        Assert.Equal("aiExternalModelMissing", (await Assert.ThrowsAsync<KServeException>(() => missing.SignatureAsync(CancellationToken.None))).Code);

        // Port 9 (discard) auf localhost nimmt praktisch nie Verbindungen an
        var offline = new KServeClient(new HttpClient { Timeout = TimeSpan.FromSeconds(5) }, new Uri("http://127.0.0.1:9/"), "x");
        Assert.Equal("aiExternalUnreachable", (await Assert.ThrowsAsync<KServeException>(() => offline.SignatureAsync(CancellationToken.None))).Code);
    }

    /// <summary>Antwortet wie OpenVINO Model Server: Signatur als JSON, Ergebnis als JSON-Kopf + Binärdaten.</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;
        public string? LastPath { get; private set; }
        public string? ReceivedHeader { get; private set; }
        public float[]? ReceivedFloats { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastPath = request.RequestUri!.AbsolutePath;
            if (Status != HttpStatusCode.OK)
                return new HttpResponseMessage(Status) { Content = new StringContent("""{"error":"Model with requested name is not found"}""") };
            if (request.Method == HttpMethod.Get)
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        {"name":"yolox_s","inputs":[{"name":"images","datatype":"FP32","shape":[1,3,640,640]}],
                         "outputs":[{"name":"output","datatype":"FP32","shape":[1,8400,85]}]}
                        """),
                };

            var body = await request.Content!.ReadAsByteArrayAsync(ct);
            var length = int.Parse(request.Headers.GetValues("Inference-Header-Content-Length").Single());
            ReceivedHeader = Encoding.UTF8.GetString(body, 0, length);
            ReceivedFloats = MemoryMarshal.Cast<byte, float>(body.AsSpan(length)).ToArray();

            var header = """{"outputs":[{"name":"output","shape":[1,2],"datatype":"FP32","parameters":{"binary_data_size":8}}]}"""u8.ToArray();
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([.. header, .. MemoryMarshal.AsBytes(new float[] { 0.25f, 0.75f }.AsSpan()).ToArray()]),
            };
            response.Headers.TryAddWithoutValidation("Inference-Header-Content-Length", header.Length.ToString());
            return response;
        }
    }

    /// <summary>
    /// Echter Lauf gegen einen KI-Server (z. B. OpenVINO Model Server mit YOLOX-S), nur wenn die Umgebung ihn bereitstellt:
    /// LITTLESISTER_TEST_KSERVE = Adresse, LITTLESISTER_TEST_KSERVE_MODEL = Modellname, LITTLESISTER_TEST_IMAGE = Bild mit Hund und Fahrrad.
    /// </summary>
    [Fact]
    public async Task EchterServer_ErkenntHundUndFahrrad()
    {
        var url = Environment.GetEnvironmentVariable("LITTLESISTER_TEST_KSERVE");
        var model = Environment.GetEnvironmentVariable("LITTLESISTER_TEST_KSERVE_MODEL");
        var image = Environment.GetEnvironmentVariable("LITTLESISTER_TEST_IMAGE");
        if (url is null || model is null || image is null)
            return;

        var client = new KServeClient(new HttpClient(), KServeClient.ParseBaseUrl(url)!, model);
        var signature = await client.SignatureAsync(CancellationToken.None);
        var adapter = ModelAdapter.For(ModelAdapter.Detect(signature)!.Value);
        var size = (int)signature.Inputs[0].Shape[2];

        var psi = new ProcessStartInfo("ffmpeg") { RedirectStandardOutput = true };
        foreach (var a in new[] { "-loglevel", "error", "-i", image, "-vf", adapter.ScaleFilter(size), "-f", "image2pipe", "-c:v", "ppm", "pipe:1" })
            psi.ArgumentList.Add(a);
        using var ffmpeg = Process.Start(psi)!;
        var frame = await PpmReader.ReadAsync(ffmpeg.StandardOutput.BaseStream, CancellationToken.None);

        var input = new float[3 * size * size];
        adapter.Prepare(frame!, size, input);
        var outputs = await client.InferAsync(signature.Inputs[0].Name, [1, 3, size, size], input,
            [.. signature.Outputs.Select(o => o.Name)], CancellationToken.None);
        var labels = adapter.Parse(outputs, frame!, size, CocoClasses.All, 0.5f).Select(d => d.Label).ToList();
        Assert.Contains("dog", labels);
        Assert.Contains("bicycle", labels);
    }
}
