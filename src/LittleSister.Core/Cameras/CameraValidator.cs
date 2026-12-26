using LittleSister.Core.Settings;

namespace LittleSister.Core.Cameras;

/// <summary>Prüft Kameradaten, bevor sie gespeichert werden.</summary>
public static class CameraValidator
{
    public const int MinQuotaGb = 1;

    public static readonly int[] Rotations = [0, 90, 180, 270];

    /// <summary>Grenzen für Vor- und Nachlauf in Sekunden.</summary>
    public const int MaxPreRollSeconds = 60;
    public const int MaxPostRollSeconds = 600;

    /// <summary>Grenzen der Empfindlichkeit der Bilderkennung.</summary>
    public const int MinSensitivity = 1;
    public const int MaxSensitivity = 100;

    public static Dictionary<string, string[]> Validate(
        string? name, string? mainStreamUrl, string? subStreamUrl, double quotaGb, int? maxRetentionDays, int rotation = 0,
        RecordingMode mode = RecordingMode.Continuous, string? onvifAddress = null, int preRollSeconds = 10, int postRollSeconds = 30,
        MotionDetection detection = MotionDetection.Video, int sensitivity = 50, string? zones = null,
        string? aiObjects = AiDefaults.Objects, int aiFramesPerSecond = AiDefaults.FramesPerSecond, int aiMinOverlapPercent = AiDefaults.MinOverlapPercent,
        string? onvifObjects = null)
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(name))
            errors["name"] = ["required"];

        if (!IsRtspUrl(mainStreamUrl))
            errors["mainStreamUrl"] = ["rtspUrlRequired"];

        if (!string.IsNullOrWhiteSpace(subStreamUrl) && !IsRtspUrl(subStreamUrl))
            errors["subStreamUrl"] = ["rtspUrlRequired"];

        if (quotaGb < MinQuotaGb)
            errors["quotaGb"] = [LimitError.AtLeast(MinQuotaGb)];

        if (maxRetentionDays is < 1)
            errors["maxRetentionDays"] = [LimitError.AtLeast(1)];

        if (!Rotations.Contains(rotation))
            errors["rotation"] = ["invalidRotation"];

        // Meldet die Kamera die Bewegung per ONVIF, gäbe es ohne ONVIF-Adresse nie ein Ereignis
        if (mode == RecordingMode.Motion && detection == MotionDetection.Onvif && string.IsNullOrWhiteSpace(onvifAddress))
            errors["recordingMode"] = ["motionNeedsOnvif"];

        if (!OnvifObjects.IsValid(onvifObjects))
            errors["onvifObjects"] = ["invalidOnvifObjects"];

        if (preRollSeconds is < 0 or > MaxPreRollSeconds)
            errors["preRollSeconds"] = [LimitError.Range(0, MaxPreRollSeconds)];

        if (postRollSeconds is < 0 or > MaxPostRollSeconds)
            errors["postRollSeconds"] = [LimitError.Range(0, MaxPostRollSeconds)];

        if (sensitivity is < MinSensitivity or > MaxSensitivity)
            errors["motionSensitivity"] = [LimitError.Range(MinSensitivity, MaxSensitivity)];

        // Mindestens ein Feld muss überwacht werden, sonst gäbe es nie Bewegung
        if (zones is not null && !MotionZones.IsValid(zones))
            errors["motionZones"] = ["invalidZones"];

        if (detection == MotionDetection.Ai)
        {
            // Ohne Objektart könnte die KI nie auslösen
            var objects = AiDefaults.ParseObjects(aiObjects);
            if (objects.Count == 0 || objects.Count > 100 || objects.Any(o => o.Length > 50))
                errors["aiObjects"] = ["invalidAiObjects"];
            if (aiFramesPerSecond is < AiDefaults.MinFramesPerSecond or > AiDefaults.MaxFramesPerSecond)
                errors["aiFramesPerSecond"] = [LimitError.Range(AiDefaults.MinFramesPerSecond, AiDefaults.MaxFramesPerSecond)];
            if (aiMinOverlapPercent is < 1 or > 100)
                errors["aiMinOverlapPercent"] = [LimitError.Range(1, 100)];
        }

        return errors;
    }

    /// <summary>Nur rtsp:// bzw. rtsps:// mit Host; Zugangsdaten gehören nicht in die URL, sondern in eigene Felder.</summary>
    public static bool IsRtspUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme == "rtsp" || uri.Scheme == "rtsps")
        && !string.IsNullOrEmpty(uri.Host);
}
