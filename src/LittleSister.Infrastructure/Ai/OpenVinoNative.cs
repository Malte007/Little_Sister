using System.Reflection;
using System.Runtime.InteropServices;

namespace LittleSister.Infrastructure.Ai;

/// <summary>
/// Schlanke Anbindung an die C-Schnittstelle von OpenVINO (libopenvino_c). Nur die Funktionen,
/// die Little Sister braucht; Zeiger werden als nint durchgereicht, Status 0 bedeutet OK.
/// </summary>
internal static partial class OpenVinoNative
{
    private const string Lib = "openvino_c";

    /// <summary>Ordner mit den OpenVINO-Bibliotheken; leer = Standard-Suchpfade des Systems.</summary>
    private static string? libraryDirectory;
    private static int resolverSet;

    /// <summary>Legt einmalig fest, wo libopenvino_c gesucht wird (vor dem ersten Aufruf).</summary>
    public static void UseLibraryDirectory(string? directory)
    {
        // Ein einmal gesetzter Ordner bleibt (die Bibliothek wird je Prozess nur einmal geladen)
        if (!string.IsNullOrEmpty(directory))
            libraryDirectory = directory;
        if (Interlocked.Exchange(ref resolverSet, 1) == 0)
            NativeLibrary.SetDllImportResolver(typeof(OpenVinoNative).Assembly, Resolve);
    }

    private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if (name != Lib)
            return 0;
        // Offizielle Linux-Bibliotheken tragen die Version im Namen (libopenvino_c.so.2651)
        var dirs = new[] { libraryDirectory, AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "openvino") };
        foreach (var dir in dirs.Where(d => !string.IsNullOrEmpty(d) && Directory.Exists(d)))
        {
            var file = Directory.EnumerateFiles(dir!, "libopenvino_c.so*").Order().FirstOrDefault()
                       ?? Directory.EnumerateFiles(dir!, "openvino_c.dll").FirstOrDefault();
            if (file is not null && NativeLibrary.TryLoad(file, out var handle))
                return handle;
        }
        return NativeLibrary.TryLoad(name, assembly, path, out var fallback) ? fallback : 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Shape { public long Rank; public nint Dims; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Dimension { public long Min; public long Max; }

    [StructLayout(LayoutKind.Sequential)]
    public struct PartialShape { public Dimension Rank; public nint Dims; }

    [StructLayout(LayoutKind.Sequential)]
    public struct AvailableDevices { public nint Devices; public nuint Size; }

    [LibraryImport(Lib)] public static partial int ov_core_create(out nint core);
    [LibraryImport(Lib)] public static partial void ov_core_free(nint core);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int ov_core_read_model(nint core, string modelPath, string? binPath, out nint model);
    // Variadisch in C; ohne Zusatz-Eigenschaften (Anzahl 0) genügt die feste Form
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int ov_core_compile_model(nint core, nint model, string device, nuint propertyCount, out nint compiled);
    // Variadisch in C: genau ein Schlüssel-Wert-Paar aus Zeichenketten
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int ov_core_set_property(nint core, string device, string key, string value);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int ov_core_get_property(nint core, string device, string key, out nint value);
    [LibraryImport(Lib)] public static partial int ov_core_get_available_devices(nint core, out AvailableDevices devices);
    [LibraryImport(Lib)] public static partial void ov_available_devices_free(ref AvailableDevices devices);
    [LibraryImport(Lib)] public static partial void ov_free(nint text);
    [LibraryImport(Lib)] public static partial nint ov_get_last_err_msg();

    [LibraryImport(Lib)] public static partial void ov_model_free(nint model);
    [LibraryImport(Lib)] public static partial int ov_model_inputs_size(nint model, out nuint size);
    [LibraryImport(Lib)] public static partial int ov_model_outputs_size(nint model, out nuint size);
    [LibraryImport(Lib)] public static partial int ov_model_const_input_by_index(nint model, nuint index, out nint port);
    [LibraryImport(Lib)] public static partial int ov_model_const_output_by_index(nint model, nuint index, out nint port);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int ov_model_reshape_input_by_name(nint model, string name, PartialShape shape);
    [LibraryImport(Lib)] public static partial int ov_port_get_any_name(nint port, out nint name);
    [LibraryImport(Lib)] public static partial int ov_port_get_partial_shape(nint port, out PartialShape shape);
    [LibraryImport(Lib)] public static partial void ov_output_const_port_free(nint port);
    [LibraryImport(Lib)] public static partial int ov_partial_shape_create_static(long rank, long[] dims, out PartialShape shape);
    [LibraryImport(Lib)] public static partial void ov_partial_shape_free(ref PartialShape shape);

    [LibraryImport(Lib)] public static partial void ov_compiled_model_free(nint compiled);
    [LibraryImport(Lib)] public static partial int ov_compiled_model_create_infer_request(nint compiled, out nint request);
    [LibraryImport(Lib)] public static partial void ov_infer_request_free(nint request);
    [LibraryImport(Lib)] public static partial int ov_infer_request_get_input_tensor_by_index(nint request, nuint index, out nint tensor);
    [LibraryImport(Lib)] public static partial int ov_infer_request_get_output_tensor_by_index(nint request, nuint index, out nint tensor);
    [LibraryImport(Lib)] public static partial int ov_infer_request_infer(nint request);
    [LibraryImport(Lib)] public static partial int ov_tensor_get_shape(nint tensor, out Shape shape);
    [LibraryImport(Lib)] public static partial int ov_shape_free(ref Shape shape);
    [LibraryImport(Lib)] public static partial int ov_tensor_get_size(nint tensor, out nuint size);
    [LibraryImport(Lib)] public static partial int ov_tensor_data(nint tensor, out nint data);
    [LibraryImport(Lib)] public static partial void ov_tensor_free(nint tensor);

    /// <summary>Wirft bei Fehlerstatus eine Ausnahme mit der Meldung von OpenVINO.</summary>
    public static void Check(int status, string what)
    {
        if (status == 0)
            return;
        var detail = Marshal.PtrToStringUTF8(ov_get_last_err_msg());
        throw new OpenVinoException($"OpenVINO: {what} fehlgeschlagen (Status {status}){(string.IsNullOrWhiteSpace(detail) ? "" : $": {detail.Trim()}")}");
    }

    /// <summary>Liest eine von OpenVINO angelegte Zeichenkette und gibt sie frei.</summary>
    public static string TakeString(nint text)
    {
        try { return Marshal.PtrToStringUTF8(text) ?? ""; }
        finally { ov_free(text); }
    }
}

/// <summary>Fehler aus OpenVINO (Modell, Gerät oder Bibliothek).</summary>
public sealed class OpenVinoException(string message) : Exception(message);
