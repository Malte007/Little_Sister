using System.Xml;
using System.Xml.Linq;
using LittleSister.Api.Security;
using LittleSister.Infrastructure.Data;
using LittleSister.Infrastructure.Events;
using LittleSister.Infrastructure.Security;
using LittleSister.Infrastructure.Onvif;

namespace LittleSister.Api.Endpoints;

/// <summary>Kamerasuche und -abfrage per ONVIF, nur für Admins.</summary>
internal static class OnvifEndpoints
{
    public static void MapOnvifEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/onvif").RequireAuthorization(Policies.Admin).WithTags("ONVIF");
        group.MapPost("/discover", Discover);
        group.MapPost("/probe", Probe);
        group.MapPost("/object-groups", ObjectGroups);

        // Meldungen von Kameras ohne PullPoint: ohne Anmeldung, geschützt durch den zufälligen Schlüssel im Pfad
        api.MapPost("/onvif/events/{token}", Notify).AllowAnonymous().ExcludeFromDescription();
    }

    /// <summary>Größte angenommene Notify-Nachricht; echte Meldungen haben wenige Kilobyte.</summary>
    private const int MaxNotifyBytes = 256 * 1024;

    private static async Task<IResult> Notify(string token, HttpRequest request, OnvifEventCallback callback, CancellationToken ct)
    {
        if (request.ContentLength > MaxNotifyBytes)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        using var buffer = new MemoryStream();
        await request.Body.CopyToAsync(buffer, ct);
        if (buffer.Length > MaxNotifyBytes)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        buffer.Position = 0;

        XDocument doc;
        try
        {
            // Keine DTDs und keine externen Verweise auswerten
            using var reader = XmlReader.Create(buffer, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            doc = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return Results.BadRequest();
        }

        return callback.Deliver(token, doc.Root!) ? Results.Ok() : Results.NotFound();
    }

    internal sealed record ProbeRequest(string Address, string? Username, string? Password);

    /// <param name="CameraId">Beim Bearbeiten: ohne Passwort gilt das gespeicherte dieser Kamera.</param>
    internal sealed record ObjectGroupsRequest(string Address, string? Username, string? Password, Guid? CameraId);

    /// <summary>
    /// Welche Objektgruppen meldet die Kamera-KI per ONVIF? Leer = keine (dann gibt es nur Bewegung).
    /// Zählt, was die Kamera in GetEventProperties nennt und was sie schon wirklich geschickt hat. Ist beides leer,
    /// hört Little Sister ein paar Sekunden bei der Kamera mit (Reolink schickt dann den Zustand jeder Erkennung).
    /// </summary>
    private static async Task<IResult> ObjectGroups(
        ObjectGroupsRequest request, OnvifClient client, LittleSisterDbContext db, CameraCredentialProtector credentials,
        OnvifObjectGroupsSeen seen, IOnvifEventCallback callback, CancellationToken ct)
    {
        var received = request.CameraId is { } cameraId ? seen.Get(cameraId) : [];
        var password = request.Password;
        if (password is null && request.CameraId is { } id && await db.Cameras.FindAsync([id], ct) is { } camera)
            password = credentials.Unprotect(camera.ProtectedPassword);
        try
        {
            var address = NormalizeAddress(request.Address);
            var announced = await client.GetObjectGroupsAsync(address, request.Username, password, ct);
            if (announced.Count > 0 || received.Count > 0)
                return Results.Ok(Ordered(announced.Concat(received)));

            IReadOnlyList<string> heard;
            try
            {
                heard = await client.ListenObjectGroupsAsync(address, request.Username, password, ListenDuration, callback, ct);
            }
            catch (OnvifException)
            {
                // Kein Abonnement möglich: dann gibt es eben keine Objektauswahl
                heard = [];
            }
            if (request.CameraId is { } known)
                foreach (var group in heard)
                    seen.Add(known, group);
            return Results.Ok(Ordered(heard));
        }
        catch (OnvifException) when (received.Count > 0)
        {
            // Abfrage gescheitert, aber die Kamera hat schon Objektmeldungen geschickt
            return Results.Ok(Ordered(received));
        }
        catch (OnvifException ex)
        {
            return Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: ex.Code, detail: ex.Message);
        }
    }

    private static async Task<IReadOnlyList<DiscoveredDevice>> Discover(OnvifDiscovery discovery, CancellationToken ct) =>
        await discovery.DiscoverAsync(TimeSpan.FromSeconds(3), ct);

    private static async Task<IResult> Probe(ProbeRequest request, OnvifClient client, CancellationToken ct)
    {
        try
        {
            return Results.Ok(await client.ProbeAsync(NormalizeAddress(request.Address), request.Username, request.Password, ct));
        }
        catch (OnvifException ex)
        {
            return Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: ex.Code, detail: ex.Message);
        }
    }

    /// <summary>So lange hört die Objektabfrage höchstens bei der Kamera mit.</summary>
    internal static readonly TimeSpan ListenDuration = TimeSpan.FromSeconds(4);

    /// <summary>Gruppen ohne Doppelte in fester Reihenfolge (Personen, Fahrzeuge, Tiere).</summary>
    private static List<string> Ordered(IEnumerable<string> groups)
    {
        var order = LittleSister.Core.Cameras.OnvifObjects.Groups.Keys.ToList();
        return [.. groups.Distinct().OrderBy(order.IndexOf)];
    }

    /// <summary>Erlaubt auch die Eingabe einer bloßen IP-Adresse ("192.168.1.20" oder "192.168.1.20:8000").</summary>
    internal static string NormalizeAddress(string? address) => OnvifClient.NormalizeDeviceAddress(address);
}
