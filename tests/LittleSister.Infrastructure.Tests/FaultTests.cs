using LittleSister.Core.Cameras;
using LittleSister.Infrastructure.Faults;
using LittleSister.Infrastructure.Mail;
using LittleSister.Infrastructure.Recording;
using Health = LittleSister.Infrastructure.Faults.FaultMonitor.Health;

namespace LittleSister.Infrastructure.Tests;

/// <summary>Wann gilt eine Kamera als offline, und wie steht das in der Mail?</summary>
public class FaultTests
{
    private static CameraStatus Status(CameraState state, EventState events = EventState.None, string? eventError = null, string? lastError = null) =>
        new(state, DateTimeOffset.UtcNow, lastError, Events: events, EventError: eventError);

    [Fact]
    public void Kamera_MitDauerndemStream_ZaehltDerAufnahmezustand()
    {
        foreach (var camera in new[] { new Camera { RecordingMode = RecordingMode.Continuous }, new Camera { RecordingMode = RecordingMode.Motion, PreRollSeconds = 5 } })
        {
            Assert.Equal(Health.Bad, FaultMonitor.CameraHealth(camera, Status(CameraState.Error)));
            Assert.Equal(Health.Bad, FaultMonitor.CameraHealth(camera, Status(CameraState.Connecting)));
            Assert.Equal(Health.Ok, FaultMonitor.CameraHealth(camera, Status(CameraState.Recording)));
            Assert.Equal(Health.Ok, FaultMonitor.CameraHealth(camera, Status(CameraState.Standby, EventState.Error)));
            Assert.Equal(Health.Unknown, FaultMonitor.CameraHealth(camera, Status(CameraState.Idle)));
            Assert.Equal(Health.Unknown, FaultMonitor.CameraHealth(camera, Status(CameraState.Error, lastError: "av_write: No space left on device")));
        }
    }

    [Theory]
    [InlineData(MotionDetection.Video, EventState.Connected, null, "Ok")]
    [InlineData(MotionDetection.Video, EventState.Error, "eventsFailed", "Bad")]
    [InlineData(MotionDetection.Ai, EventState.Error, "eventsFailed", "Bad")]
    [InlineData(MotionDetection.Ai, EventState.Connecting, null, "Unknown")]
    [InlineData(MotionDetection.Onvif, EventState.Error, "onvifUnreachable", "Bad")]
    [InlineData(MotionDetection.Onvif, EventState.Error, "onvifNoEvents", "Ok")]
    public void Kamera_OhneVorlauf_ZaehltDieBewegungserkennung(MotionDetection detection, EventState events, string? error, string expected)
    {
        var camera = new Camera { RecordingMode = RecordingMode.Motion, PreRollSeconds = 0, MotionDetection = detection };
        Assert.Equal(expected, FaultMonitor.CameraHealth(camera, Status(CameraState.Standby, events, error)).ToString());
    }

    [Theory]
    [InlineData(0.2, "1 Minute")]
    [InlineData(35, "35 Minuten")]
    [InlineData(61, "1 Stunde 1 Minute")]
    [InlineData(120, "2 Stunden")]
    [InlineData(3 * 1440 + 65, "3 Tage 1 Stunde")]
    public void Dauer_InWorten(double minutes, string expected) =>
        Assert.Equal(expected, MailText.Duration(TimeSpan.FromMinutes(minutes), german: true));

    [Fact]
    public void Mail_AufEnglisch()
    {
        var fault = new Fault(FaultKind.CameraOffline, Guid.NewGuid(), "Yard", DateTimeOffset.UnixEpoch, "cameraUnauthorized");
        var text = MailText.FaultBegan("en", fault, DateTimeOffset.UnixEpoch, "/rec", null);
        Assert.Equal("Camera offline – Yard", text.Subject);
        Assert.Contains("Since: 1970-01-01, 00:00\nReason: The camera rejects the user name or password", text.Plain);
    }
}
