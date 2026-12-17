using System.Runtime.InteropServices;
using static LittleSister.Infrastructure.Ai.OpenVinoNative;

namespace LittleSister.Infrastructure.Ai;

/// <summary>Name und Form eines Ein- oder Ausgangs; -1 steht für eine variable Größe.</summary>
public sealed record TensorInfo(string Name, long[] Shape);

/// <summary>Ein- und Ausgänge eines Modells, ohne es zu kompilieren.</summary>
public sealed record ModelSignature(IReadOnlyList<TensorInfo> Inputs, IReadOnlyList<TensorInfo> Outputs);

/// <summary>Ergebnis eines Ausgangs: Form und Werte (float32).</summary>
public sealed record TensorData(long[] Shape, float[] Values);

/// <summary>
/// OpenVINO-Kern: findet Geräte (CPU, GPU = Intel-Grafik), liest ONNX-Modelle und kompiliert sie.
/// Mit Cache-Ordner muss die Grafik ein Modell nur beim ersten Mal (einige Sekunden) übersetzen.
/// </summary>
public sealed class OpenVinoCore : IDisposable
{
    private nint core;

    public OpenVinoCore(string? libraryDirectory, string? cacheDirectory)
    {
        UseLibraryDirectory(libraryDirectory);
        try
        {
            Check(ov_core_create(out core), "Kern anlegen");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new OpenVinoException($"OpenVINO-Bibliothek nicht gefunden ({ex.Message})");
        }
        if (!string.IsNullOrEmpty(cacheDirectory))
        {
            Directory.CreateDirectory(cacheDirectory);
            Check(ov_core_set_property(core, "", "CACHE_DIR", cacheDirectory), "Cache-Ordner setzen");
        }
    }

    /// <summary>Verfügbare Geräte, z. B. „CPU“, „GPU“.</summary>
    public IReadOnlyList<string> Devices()
    {
        Check(ov_core_get_available_devices(core, out var list), "Geräte abfragen");
        try
        {
            var result = new List<string>();
            for (var i = 0; i < (int)list.Size; i++)
                result.Add(Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(list.Devices, i * nint.Size)) ?? "");
            return result;
        }
        finally { ov_available_devices_free(ref list); }
    }

    /// <summary>Klarname des Geräts, z. B. „Intel(R) UHD Graphics 730 (iGPU)“.</summary>
    public string DeviceName(string device)
    {
        Check(ov_core_get_property(core, device, "FULL_DEVICE_NAME", out var value), "Gerätename lesen");
        return TakeString(value);
    }

    /// <summary>Liest nur die Ein- und Ausgänge, z. B. um die Modellfamilie zu erkennen.</summary>
    public ModelSignature ReadSignature(string modelPath)
    {
        var model = Read(modelPath);
        try { return Signature(model); }
        finally { ov_model_free(model); }
    }

    /// <summary>
    /// Kompiliert das Modell für ein Gerät. Variable Eingänge werden auf <paramref name="inputShape"/>
    /// festgelegt (z. B. D-FINE mit 1×3×640×640), damit auch die Grafik es ausführen kann.
    /// </summary>
    public OpenVinoModel Compile(string modelPath, string device, long[]? inputShape = null)
    {
        var model = Read(modelPath);
        try
        {
            var signature = Signature(model);
            var input = signature.Inputs[0];
            if (inputShape is not null && input.Shape.Any(d => d < 0))
            {
                Check(ov_partial_shape_create_static(inputShape.Length, inputShape, out var shape), "Form anlegen");
                try { Check(ov_model_reshape_input_by_name(model, input.Name, shape), "Eingang festlegen"); }
                finally { ov_partial_shape_free(ref shape); }
                signature = Signature(model);
            }
            Check(ov_core_compile_model(core, model, device, 0, out var compiled), $"Kompilieren für {device}");
            return new OpenVinoModel(compiled, signature);
        }
        finally { ov_model_free(model); }
    }

    private nint Read(string modelPath)
    {
        if (!File.Exists(modelPath))
            throw new FileNotFoundException("Modelldatei fehlt", modelPath);
        Check(ov_core_read_model(core, modelPath, null, out var model), "Modell lesen");
        return model;
    }

    private static ModelSignature Signature(nint model)
    {
        Check(ov_model_inputs_size(model, out var inputs), "Eingänge zählen");
        Check(ov_model_outputs_size(model, out var outputs), "Ausgänge zählen");
        var inList = new List<TensorInfo>();
        var outList = new List<TensorInfo>();
        for (nuint i = 0; i < inputs; i++)
        {
            Check(ov_model_const_input_by_index(model, i, out var port), "Eingang lesen");
            inList.Add(Port(port));
        }
        for (nuint i = 0; i < outputs; i++)
        {
            Check(ov_model_const_output_by_index(model, i, out var port), "Ausgang lesen");
            outList.Add(Port(port));
        }
        return new ModelSignature(inList, outList);
    }

    private static TensorInfo Port(nint port)
    {
        try
        {
            Check(ov_port_get_any_name(port, out var name), "Name lesen");
            Check(ov_port_get_partial_shape(port, out var shape), "Form lesen");
            try
            {
                if (shape.Rank.Min != shape.Rank.Max || shape.Rank.Max is < 0 or > 8)
                    throw new OpenVinoException("Modell mit variabler Dimensionszahl wird nicht unterstützt");
                var dims = new long[shape.Rank.Max];
                for (var d = 0; d < dims.Length; d++)
                {
                    var dim = Marshal.PtrToStructure<Dimension>(shape.Dims + d * Marshal.SizeOf<Dimension>());
                    dims[d] = dim.Min == dim.Max ? dim.Max : -1;
                }
                return new TensorInfo(TakeString(name), dims);
            }
            finally { ov_partial_shape_free(ref shape); }
        }
        finally { ov_output_const_port_free(port); }
    }

    public void Dispose()
    {
        if (core != 0)
            ov_core_free(core);
        core = 0;
    }
}

/// <summary>Kompiliertes Modell mit einer Rechenanfrage; nicht threadsicher, Aufrufer sperrt.</summary>
public sealed class OpenVinoModel : IDisposable
{
    private nint compiled, request;

    internal OpenVinoModel(nint compiled, ModelSignature signature)
    {
        this.compiled = compiled;
        Signature = signature;
        Check(ov_compiled_model_create_infer_request(compiled, out request), "Rechenanfrage anlegen");
    }

    public ModelSignature Signature { get; }

    /// <summary>Rechnet ein Bild: Eingabe (float32, Form wie Eingang 0), Ergebnis aller Ausgänge.</summary>
    public IReadOnlyList<TensorData> Infer(ReadOnlySpan<float> input)
    {
        Check(ov_infer_request_get_input_tensor_by_index(request, 0, out var inTensor), "Eingabe holen");
        try
        {
            Check(ov_tensor_get_size(inTensor, out var size), "Eingabegröße lesen");
            if ((int)size != input.Length)
                throw new OpenVinoException($"Eingabe hat {input.Length} Werte, das Modell erwartet {size}");
            Check(ov_tensor_data(inTensor, out var data), "Eingabe beschreiben");
            unsafe { input.CopyTo(new Span<float>((void*)data, input.Length)); }
        }
        finally { ov_tensor_free(inTensor); }

        Check(ov_infer_request_infer(request), "Rechnen");

        var results = new List<TensorData>();
        for (var i = 0; i < Signature.Outputs.Count; i++)
        {
            Check(ov_infer_request_get_output_tensor_by_index(request, (nuint)i, out var outTensor), "Ausgabe holen");
            try
            {
                Check(ov_tensor_get_shape(outTensor, out var shape), "Ausgabeform lesen");
                long[] dims;
                try
                {
                    dims = new long[shape.Rank];
                    Marshal.Copy(shape.Dims, dims, 0, dims.Length);
                }
                finally { ov_shape_free(ref shape); }
                Check(ov_tensor_get_size(outTensor, out var count), "Ausgabegröße lesen");
                Check(ov_tensor_data(outTensor, out var data), "Ausgabe lesen");
                var values = new float[(int)count];
                Marshal.Copy(data, values, 0, values.Length);
                results.Add(new TensorData(dims, values));
            }
            finally { ov_tensor_free(outTensor); }
        }
        return results;
    }

    public void Dispose()
    {
        if (request != 0) ov_infer_request_free(request);
        if (compiled != 0) ov_compiled_model_free(compiled);
        request = compiled = 0;
    }
}
