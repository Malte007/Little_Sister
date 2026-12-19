using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using LittleSister.Core.Cameras;

namespace LittleSister.Infrastructure.Onvif;

/// <summary>
/// Schlanker ONVIF-Client (SOAP 1.2): Geräteinfo, Profile und RTSP-Adressen für die Einrichtung,
/// außerdem Ereignisse (Bewegung) per PullPoint-Abonnement.
/// Authentifiziert per WS-Security UsernameToken (Digest); HTTP-Digest übernimmt der HttpClientHandler.
/// </summary>
public sealed class OnvifClient(Func<NetworkCredential?, HttpMessageHandler> handlerFactory, TimeProvider time)
{
    private static readonly XNamespace Soap = "http://www.w3.org/2003/05/soap-envelope";
    private const string DeviceNs = "http://www.onvif.org/ver10/device/wsdl";
    private const string MediaNs = "http://www.onvif.org/ver10/media/wsdl";
    private const string SchemaNs = "http://www.onvif.org/ver10/schema";
    private const string EventsNs = "http://www.onvif.org/ver10/events/wsdl";
    private const string NotificationNs = "http://docs.oasis-open.org/wsn/b-2";
    private const string AddressingNs = "http://www.w3.org/2005/08/addressing";

    public OnvifClient(TimeProvider time)
        : this(credential => new HttpClientHandler { Credentials = credential, PreAuthenticate = false }, time) { }

    /// <summary>Üblicher Pfad des Gerätedienstes; fast alle Kameras nutzen ihn.</summary>
    public const string DefaultDevicePath = "/onvif/device_service";

    /// <summary>
    /// Vervollständigt die Eingabe zur Adresse des Gerätedienstes: "192.168.0.160:8080" und
    /// "http://192.168.0.160:8080" werden zu "http://192.168.0.160:8080/onvif/device_service".
    /// Ein angegebener Pfad bleibt unverändert.
    /// </summary>
    public static string NormalizeDeviceAddress(string? address)
    {
        address = address?.Trim() ?? "";
        if (address.Length == 0)
            return address;
        if (!address.Contains("://", StringComparison.Ordinal))
            address = "http://" + address;
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.AbsolutePath == "/" && uri.Query.Length == 0)
            address = uri.GetLeftPart(UriPartial.Authority) + DefaultDevicePath;
        return address;
    }

    /// <summary>Fragt Gerät und Medienprofile ab und schlägt Haupt- und Substream vor.</summary>
    public async Task<OnvifProbeResult> ProbeAsync(string deviceAddress, string? username, string? password, CancellationToken ct = default)
    {
        deviceAddress = NormalizeDeviceAddress(deviceAddress);
        if (!Uri.TryCreate(deviceAddress, UriKind.Absolute, out var deviceUri) || deviceUri.Scheme is not ("http" or "https"))
            throw new OnvifException("onvifInvalidAddress", "Ungültige ONVIF-Adresse.");

        var credential = string.IsNullOrEmpty(username) ? null : new NetworkCredential(username, password);
        using var http = new HttpClient(handlerFactory(credential)) { Timeout = TimeSpan.FromSeconds(8) };

        // Die Kamera prüft den Zeitstempel im Login; weicht ihre Uhr ab, rechnen wir mit ihrer Zeit
        var offset = await GetClockOffsetAsync(http, deviceUri, ct);
        var auth = credential is null ? null : new Auth(username!, password ?? "", offset);

        var info = await SendAsync(http, deviceUri, $"<GetDeviceInformation xmlns=\"{DeviceNs}\"/>", auth, ct);
        var device = new OnvifDeviceInfo(
            Value(info, "Manufacturer"), Value(info, "Model"), Value(info, "FirmwareVersion"), Value(info, "SerialNumber"));

        var caps = await SendAsync(http, deviceUri, $"<GetCapabilities xmlns=\"{DeviceNs}\"><Category>Media</Category></GetCapabilities>", auth, ct);
        var mediaAddress = caps.Descendants().FirstOrDefault(e => e.Name.LocalName == "Media")?
            .Elements().FirstOrDefault(e => e.Name.LocalName == "XAddr")?.Value.Trim();
        var mediaUri = Uri.TryCreate(mediaAddress, UriKind.Absolute, out var m) ? m : deviceUri;

        var profilesXml = await SendAsync(http, mediaUri, $"<GetProfiles xmlns=\"{MediaNs}\"/>", auth, ct);
        var profiles = new List<OnvifProfile>();
        foreach (var profile in profilesXml.Descendants().Where(e => e.Name.LocalName == "Profiles"))
        {
            var token = profile.Attribute("token")?.Value;
            if (token is null)
                continue;
            var encoder = profile.Elements().FirstOrDefault(e => e.Name.LocalName == "VideoEncoderConfiguration");
            if (encoder is null)
                continue; // Reine Audio- oder Metadatenprofile

            var resolution = encoder.Elements().FirstOrDefault(e => e.Name.LocalName == "Resolution");
            var streamUri = await GetStreamUriAsync(http, mediaUri, token, auth, ct);
            profiles.Add(new OnvifProfile(
                token,
                Value(profile, "Name") ?? token,
                Value(encoder, "Encoding"),
                ParseInt(resolution, "Width"),
                ParseInt(resolution, "Height"),
                streamUri is null ? null : StreamUrl.WithoutCredentials(streamUri, out _, out _)));
        }

        // Größte Auflösung für die Aufnahme, kleinste für Live-Kacheln
        var ordered = profiles.Where(p => p.StreamUri is not null).OrderByDescending(p => p.Width * p.Height).ToList();
        var main = ordered.FirstOrDefault()?.StreamUri;
        var sub = ordered.Count > 1 ? ordered[^1].StreamUri : null;
        return new OnvifProbeResult(device, profiles, main, sub == main ? null : sub, offset);
    }

    /// <summary>
    /// Fragt die Ereignisthemen der Kamera ab (GetEventProperties) und liefert die Objektgruppen, die ihre eigene KI
    /// meldet (siehe <see cref="Core.Cameras.OnvifObjects"/>); leer bei Kameras ohne Objekterkennung.
    /// </summary>
    public async Task<IReadOnlyList<string>> GetObjectGroupsAsync(string deviceAddress, string? username, string? password, CancellationToken ct = default)
    {
        deviceAddress = NormalizeDeviceAddress(deviceAddress);
        if (!Uri.TryCreate(deviceAddress, UriKind.Absolute, out var deviceUri) || deviceUri.Scheme is not ("http" or "https"))
            throw new OnvifException("onvifInvalidAddress", "Ungültige ONVIF-Adresse.");

        var credential = string.IsNullOrEmpty(username) ? null : new NetworkCredential(username, password);
        using var http = new HttpClient(handlerFactory(credential)) { Timeout = TimeSpan.FromSeconds(8) };
        var offset = await GetClockOffsetAsync(http, deviceUri, ct);
        var auth = credential is null ? null : new Auth(username!, password ?? "", offset);

        var eventsUri = await FindEventsAddressAsync(http, deviceUri, auth, ct);
        var response = await SendAsync(http, eventsUri, $"<GetEventProperties xmlns=\"{EventsNs}\"/>", auth, ct,
            Addressing($"{EventsNs}/EventPortType/GetEventPropertiesRequest", eventsUri.ToString()));
        return ParseObjectGroups(response);
    }

    /// <summary>
    /// Hört kurz bei der Kamera mit und liefert die Objektgruppen, zu denen sie Meldungen schickt. Viele Kameras
    /// (z. B. Reolink) schicken gleich nach dem Anmelden den aktuellen Zustand jeder Erkennung, auch wenn sie diese
    /// in GetEventProperties nicht nennen. Endet nach <paramref name="duration"/> oder sobald alle Gruppen da sind.
    /// </summary>
    public async Task<IReadOnlyList<string>> ListenObjectGroupsAsync(
        string deviceAddress, string? username, string? password, TimeSpan duration, IOnvifEventCallback? push, CancellationToken ct = default)
    {
        var groups = new HashSet<string>();
        await using var subscription = await SubscribeEventsAsync(deviceAddress, username, password, ct, push);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(duration);
        try
        {
            while (groups.Count < Core.Cameras.OnvifObjects.Groups.Count)
            {
                cts.Token.ThrowIfCancellationRequested();
                var events = await subscription.PullAsync(cts.Token);
                foreach (var e in events)
                    if (e.ObjectGroup is { } group)
                        groups.Add(group);
                // Manche Kameras antworten sofort statt zu warten: nicht im Kreis fragen
                if (events.Count == 0)
                    await Task.Delay(TimeSpan.FromMilliseconds(200), cts.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Zeit um: zurückgeben, was bis dahin kam
        }
        var order = Core.Cameras.OnvifObjects.Groups.Keys.ToList();
        return [.. groups.OrderBy(order.IndexOf)];
    }

    /// <summary>Objektgruppen aus dem TopicSet einer GetEventProperties-Antwort, z. B. Reolink "RuleEngine/MyRuleDetector/PeopleDetect".</summary>
    internal static IReadOnlyList<string> ParseObjectGroups(XElement body)
    {
        var topicSet = body.Descendants().FirstOrDefault(e => e.Name.LocalName == "TopicSet");
        if (topicSet is null)
            return [];
        // Themen sind verschachtelte Elemente; die Beschreibung der Meldungsinhalte gehört nicht dazu
        return topicSet.Descendants()
            .Where(e => !e.AncestorsAndSelf().Any(a => a.Name.LocalName == "MessageDescription"))
            .Select(e => string.Join('/', e.AncestorsAndSelf().TakeWhile(a => a != topicSet).Reverse().Select(a => a.Name.LocalName)))
            .Select(Core.Cameras.OnvifObjects.GroupOf)
            .OfType<string>()
            .Distinct()
            .OrderBy(g => Core.Cameras.OnvifObjects.Groups.Keys.ToList().IndexOf(g))
            .ToList();
    }

    /// <summary>
    /// Meldet sich für Ereignisse der Kamera an. Bevorzugt PullPoint (Little Sister fragt ab); kann die Kamera das
    /// nicht und ist <paramref name="push"/> angegeben, schickt die Kamera ihre Meldungen per WS-BaseNotification
    /// an Little Sister. Abgeholt wird in beiden Fällen mit <see cref="OnvifEventSubscription.PullAsync"/>;
    /// das Abonnement muss regelmäßig verlängert werden.
    /// </summary>
    public async Task<OnvifEventSubscription> SubscribeEventsAsync(
        string deviceAddress, string? username, string? password, CancellationToken ct = default, IOnvifEventCallback? push = null)
    {
        deviceAddress = NormalizeDeviceAddress(deviceAddress);
        if (!Uri.TryCreate(deviceAddress, UriKind.Absolute, out var deviceUri) || deviceUri.Scheme is not ("http" or "https"))
            throw new OnvifException("onvifInvalidAddress", "Ungültige ONVIF-Adresse.");

        var credential = string.IsNullOrEmpty(username) ? null : new NetworkCredential(username, password);
        // Abholen wartet bis zu PullTimeout auf neue Meldungen; die Verbindung braucht etwas Luft darüber
        var http = new HttpClient(handlerFactory(credential)) { Timeout = OnvifEventSubscription.PullTimeout + TimeSpan.FromSeconds(20) };
        try
        {
            var offset = await GetClockOffsetAsync(http, deviceUri, ct);
            var auth = credential is null ? null : new Auth(username!, password ?? "", offset);

            var eventsUri = await FindEventsAddressAsync(http, deviceUri, auth, ct);

            XElement response;
            try
            {
                var body = $"<CreatePullPointSubscription xmlns=\"{EventsNs}\"><InitialTerminationTime>{OnvifEventSubscription.Lifetime}</InitialTerminationTime></CreatePullPointSubscription>";
                response = await SendAsync(http, eventsUri, body, auth, ct,
                    Addressing($"{EventsNs}/EventPortType/CreatePullPointSubscriptionRequest", eventsUri.ToString()));
            }
            catch (OnvifException ex) when (ex.Code == "onvifFault" && push is not null)
            {
                // Kein PullPoint (z. B. "ActionNotSupported"): Die Kamera soll ihre Meldungen selbst schicken
                return await SubscribePushAsync(http, eventsUri, auth, push, ex.Message, ct);
            }

            var (subscriptionUri, parameters) = ParseSubscriptionReference(response);
            return new OnvifEventSubscription(this, http, subscriptionUri, parameters, auth);
        }
        catch
        {
            http.Dispose();
            throw;
        }
    }

    /// <summary>WS-BaseNotification: Die Kamera schickt jede Meldung per HTTP an die Rückrufadresse von Little Sister.</summary>
    private async Task<OnvifEventSubscription> SubscribePushAsync(
        HttpClient http, Uri eventsUri, Auth? auth, IOnvifEventCallback push, string pullPointError, CancellationToken ct)
    {
        var (token, events) = push.Register();
        try
        {
            var consumer = push.AddressFor(eventsUri.Host, token);
            var body = $"<Subscribe xmlns=\"{NotificationNs}\"><ConsumerReference><Address xmlns=\"{AddressingNs}\">"
                + $"{System.Security.SecurityElement.Escape(consumer.ToString())}</Address></ConsumerReference>"
                + $"<InitialTerminationTime>{OnvifEventSubscription.Lifetime}</InitialTerminationTime></Subscribe>";
            XElement response;
            try
            {
                response = await SendAsync(http, eventsUri, body, auth, ct,
                    Addressing("http://docs.oasis-open.org/wsn/bw-2/NotificationProducer/SubscribeRequest", eventsUri.ToString()));
            }
            catch (OnvifException ex) when (ex.Code == "onvifFault")
            {
                throw new OnvifException("onvifNoEventSubscription",
                    $"Die Kamera nimmt weder PullPoint ({pullPointError}) noch Subscribe ({ex.Message}) an.", ex);
            }

            var (managerUri, parameters) = ParseSubscriptionReference(response);
            return new OnvifEventSubscription(this, http, managerUri, parameters, auth, events, () => push.Unregister(token), consumer);
        }
        catch
        {
            push.Unregister(token);
            throw;
        }
    }

    /// <summary>Adresse und Referenzparameter eines Abonnements aus der Antwort der Kamera.</summary>
    private static (Uri Address, string Parameters) ParseSubscriptionReference(XElement response)
    {
        var reference = response.Descendants().FirstOrDefault(e => e.Name.LocalName == "SubscriptionReference")
            ?? throw new OnvifException("onvifInvalidResponse", "Antwort ohne Abonnement.");
        var address = reference.Elements().FirstOrDefault(e => e.Name.LocalName == "Address")?.Value.Trim();
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri))
            throw new OnvifException("onvifInvalidResponse", "Abonnement ohne Adresse.");

        // Manche Kameras erwarten ihre Referenzparameter in jeder weiteren Anfrage zurück
        var parameters = reference.Elements().FirstOrDefault(e => e.Name.LocalName == "ReferenceParameters")?.Elements()
            .Select(p =>
            {
                p.SetAttributeValue(XName.Get("IsReferenceParameter", AddressingNs), "true");
                return p.ToString(SaveOptions.DisableFormatting);
            })
            .ToList() ?? [];
        return (uri, string.Concat(parameters));
    }

    /// <summary>
    /// Sucht die Adresse des Ereignisdienstes. Kameras antworten hier sehr unterschiedlich: manche nur auf
    /// GetCapabilities mit "All", manche nur auf GetServices; manche melden eine unbrauchbare IP.
    /// </summary>
    private async Task<Uri> FindEventsAddressAsync(HttpClient http, Uri deviceUri, Auth? auth, CancellationToken ct)
    {
        var tried = new List<string>();
        foreach (var (name, body) in new[]
        {
            ("GetCapabilities(Events)", $"<GetCapabilities xmlns=\"{DeviceNs}\"><Category>Events</Category></GetCapabilities>"),
            ("GetCapabilities(All)", $"<GetCapabilities xmlns=\"{DeviceNs}\"><Category>All</Category></GetCapabilities>"),
            ("GetServices", $"<GetServices xmlns=\"{DeviceNs}\"><IncludeCapability>false</IncludeCapability></GetServices>"),
        })
        {
            try
            {
                var response = await SendAsync(http, deviceUri, body, auth, ct);
                if (ParseEventsAddress(response, deviceUri) is { } uri)
                    return uri;
                tried.Add($"{name}: keine Adresse");
            }
            catch (OnvifException ex) when (ex.Code == "onvifFault")
            {
                // Nicht unterstützte Abfrage: nächste Variante probieren
                tried.Add($"{name}: {ex.Message}");
            }
        }
        throw new OnvifException("onvifNoEvents", $"Die Kamera nennt keinen Ereignisdienst ({string.Join("; ", tried)}).");
    }

    /// <summary>Liest die Adresse des Ereignisdienstes aus GetCapabilities- oder GetServices-Antworten.</summary>
    internal static Uri? ParseEventsAddress(XElement body, Uri deviceUri)
    {
        var candidates = body.Descendants().Where(e => e.Name.LocalName == "Events")
            .Select(e => e.Elements().FirstOrDefault(x => x.Name.LocalName == "XAddr")?.Value)
            .Concat(body.Descendants().Where(e => e.Name.LocalName == "Service"
                    && e.Elements().Any(x => x.Name.LocalName == "Namespace" && x.Value.Trim() == EventsNs))
                .Select(e => e.Elements().FirstOrDefault(x => x.Name.LocalName == "XAddr")?.Value));

        foreach (var candidate in candidates)
        {
            // Manche Kameras nennen mehrere Adressen durch Leerzeichen getrennt (z. B. IPv4 und IPv6)
            foreach (var text in (candidate ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                    continue;
                // Unbrauchbare Hosts (0.0.0.0, localhost) durch die Adresse ersetzen, unter der die Kamera antwortet
                if (uri.Host is "0.0.0.0" or "localhost" || uri.Host.StartsWith("127.", StringComparison.Ordinal))
                    uri = new UriBuilder(uri) { Host = deviceUri.Host }.Uri;
                return uri;
            }
        }
        return null;
    }

    /// <summary>Holt neue Ereignisse ab; wartet höchstens <see cref="OnvifEventSubscription.PullTimeout"/>.</summary>
    internal async Task<IReadOnlyList<OnvifEvent>> PullAsync(OnvifEventSubscription s, CancellationToken ct)
    {
        var timeout = System.Xml.XmlConvert.ToString(OnvifEventSubscription.PullTimeout);
        var response = await SendAsync(s.Http, s.Address,
            $"<PullMessages xmlns=\"{EventsNs}\"><Timeout>{timeout}</Timeout><MessageLimit>64</MessageLimit></PullMessages>",
            s.Auth, ct, Addressing($"{EventsNs}/PullPointSubscription/PullMessagesRequest", s.Address.ToString(), s.ReferenceParameters));
        return ParseNotifications(response);
    }

    internal Task RenewAsync(OnvifEventSubscription s, CancellationToken ct) =>
        SendAsync(s.Http, s.Address,
            $"<Renew xmlns=\"{NotificationNs}\"><TerminationTime>{OnvifEventSubscription.Lifetime}</TerminationTime></Renew>",
            s.Auth, ct, Addressing("http://docs.oasis-open.org/wsn/bw-2/SubscriptionManager/RenewRequest", s.Address.ToString(), s.ReferenceParameters));

    internal Task UnsubscribeAsync(OnvifEventSubscription s, CancellationToken ct) =>
        SendAsync(s.Http, s.Address, $"<Unsubscribe xmlns=\"{NotificationNs}\"/>",
            s.Auth, ct, Addressing("http://docs.oasis-open.org/wsn/bw-2/SubscriptionManager/UnsubscribeRequest", s.Address.ToString(), s.ReferenceParameters));

    /// <summary>Liest die Meldungen aus einer PullMessages-Antwort: Thema, Quelle und Zustand (z. B. IsMotion).</summary>
    internal static IReadOnlyList<OnvifEvent> ParseNotifications(XElement body)
    {
        var result = new List<OnvifEvent>();
        foreach (var notification in body.Descendants().Where(e => e.Name.LocalName == "NotificationMessage"))
        {
            var topic = notification.Elements().FirstOrDefault(e => e.Name.LocalName == "Topic")?.Value.Trim() ?? "";
            var message = notification.Descendants().FirstOrDefault(e => e.Name.LocalName == "Message" && e.Attribute("UtcTime") is not null);
            Dictionary<string, string> Items(string section) =>
                message?.Elements().FirstOrDefault(e => e.Name.LocalName == section)?
                    .Elements().Where(e => e.Name.LocalName == "SimpleItem")
                    .GroupBy(e => e.Attribute("Name")?.Value ?? "")
                    .ToDictionary(g => g.Key, g => g.First().Attribute("Value")?.Value ?? "") ?? [];

            var source = string.Join(",", Items("Source").Select(kv => $"{kv.Key}={kv.Value}"));
            // Zustand: IsMotion (Bewegungserkennung), State (Alarm), sonst der erste Wert
            var data = Items("Data");
            var value = data.TryGetValue("IsMotion", out var m) ? m : data.TryGetValue("State", out var st) ? st : data.Values.FirstOrDefault();
            bool? active = value?.Trim().ToLowerInvariant() switch
            {
                "true" or "1" => true,
                "false" or "0" => false,
                _ => null,
            };
            result.Add(new OnvifEvent(topic, source, active));
        }
        return result;
    }

    /// <summary>SOAP-Aktion samt WS-Addressing-Kopf, den Ereignisdienste verlangen.</summary>
    private sealed record SoapAction(string Action, string Header);

    private static SoapAction Addressing(string action, string to, string referenceParameters = "") => new(action,
        $"<wsa:Action xmlns:wsa=\"{AddressingNs}\">{action}</wsa:Action>"
        + $"<wsa:To xmlns:wsa=\"{AddressingNs}\">{System.Security.SecurityElement.Escape(to)}</wsa:To>{referenceParameters}");

    private async Task<string?> GetStreamUriAsync(HttpClient http, Uri mediaUri, string token, Auth? auth, CancellationToken ct)
    {
        var body = $"""
            <GetStreamUri xmlns="{MediaNs}">
              <StreamSetup>
                <Stream xmlns="{SchemaNs}">RTP-Unicast</Stream>
                <Transport xmlns="{SchemaNs}"><Protocol>RTSP</Protocol></Transport>
              </StreamSetup>
              <ProfileToken>{System.Security.SecurityElement.Escape(token)}</ProfileToken>
            </GetStreamUri>
            """;
        var response = await SendAsync(http, mediaUri, body, auth, ct);
        return response.Descendants().FirstOrDefault(e => e.Name.LocalName == "Uri")?.Value.Trim();
    }

    private async Task<TimeSpan> GetClockOffsetAsync(HttpClient http, Uri deviceUri, CancellationToken ct)
    {
        try
        {
            var response = await SendAsync(http, deviceUri, $"<GetSystemDateAndTime xmlns=\"{DeviceNs}\"/>", null, ct);
            var utc = response.Descendants().FirstOrDefault(e => e.Name.LocalName == "UTCDateTime");
            if (utc is null)
                return TimeSpan.Zero;

            var date = utc.Elements().First(e => e.Name.LocalName == "Date");
            var timeOfDay = utc.Elements().First(e => e.Name.LocalName == "Time");
            var cameraTime = new DateTimeOffset(
                ParseInt(date, "Year"), ParseInt(date, "Month"), ParseInt(date, "Day"),
                ParseInt(timeOfDay, "Hour"), ParseInt(timeOfDay, "Minute"), ParseInt(timeOfDay, "Second"), TimeSpan.Zero);
            return cameraTime - time.GetUtcNow();
        }
        catch (OnvifException ex) when (ex.Code != "onvifUnreachable")
        {
            return TimeSpan.Zero; // Nicht jede Kamera liefert die Zeit ohne Login
        }
    }

    private async Task<XElement> SendAsync(HttpClient http, Uri uri, string body, Auth? auth, CancellationToken ct, SoapAction? action = null)
    {
        var envelope = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <s:Envelope xmlns:s="{Soap}"><s:Header>{action?.Header}{auth?.ToSecurityHeader(time)}</s:Header><s:Body>{body}</s:Body></s:Envelope>
            """;

        var content = new StringContent(envelope, Encoding.UTF8, "application/soap+xml");
        // Manche Kameras ordnen die Anfrage nur über die Aktion im Content-Type zu (SOAP 1.2)
        if (action is not null)
            content.Headers.ContentType!.Parameters.Add(new System.Net.Http.Headers.NameValueHeaderValue("action", $"\"{action.Action}\""));

        HttpResponseMessage response;
        try
        {
            response = await http.PostAsync(uri, content, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new OnvifException("onvifUnreachable", $"ONVIF-Gerät {uri.GetLeftPart(UriPartial.Path)} antwortet nicht.", ex);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            XDocument doc;
            try { doc = XDocument.Parse(text); }
            catch (System.Xml.XmlException ex)
            {
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                    throw new OnvifException("onvifUnauthorized", "Zugangsdaten abgelehnt.", ex);
                throw new OnvifException("onvifInvalidResponse", $"Ungültige Antwort ({(int)response.StatusCode}).", ex);
            }

            var fault = doc.Descendants(Soap + "Fault").FirstOrDefault();
            if (fault is not null || response.StatusCode == HttpStatusCode.Unauthorized)
            {
                var reason = string.Join(" ", fault?.Descendants().Where(e => e.Name.LocalName is "Value" or "Text").Select(e => e.Value) ?? []);
                var unauthorized = response.StatusCode == HttpStatusCode.Unauthorized
                    || reason.Contains("NotAuthorized", StringComparison.OrdinalIgnoreCase)
                    || reason.Contains("FailedAuthentication", StringComparison.OrdinalIgnoreCase)
                    || reason.Contains("Sender not Authorized", StringComparison.OrdinalIgnoreCase);
                throw new OnvifException(unauthorized ? "onvifUnauthorized" : "onvifFault", $"ONVIF-Fehler: {reason}");
            }

            return doc.Descendants(Soap + "Body").First();
        }
    }

    private static string? Value(XElement parent, string localName) =>
        parent.Descendants().FirstOrDefault(e => e.Name.LocalName == localName)?.Value.Trim();

    private static int ParseInt(XElement? parent, string localName) =>
        int.TryParse(parent?.Elements().FirstOrDefault(e => e.Name.LocalName == localName)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    /// <summary>WS-Security UsernameToken mit Passwort-Digest = Base64(SHA1(Nonce + Created + Passwort)).</summary>
    public sealed record Auth(string Username, string Password, TimeSpan ClockOffset)
    {
        public string ToSecurityHeader(TimeProvider time)
        {
            var nonce = RandomNumberGenerator.GetBytes(16);
            var created = (time.GetUtcNow() + ClockOffset).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            var digest = Convert.ToBase64String(SHA1.HashData([.. nonce, .. Encoding.UTF8.GetBytes(created), .. Encoding.UTF8.GetBytes(Password)]));

            return $"""
                <Security s:mustUnderstand="1" xmlns="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd">
                  <UsernameToken>
                    <Username>{System.Security.SecurityElement.Escape(Username)}</Username>
                    <Password Type="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-username-token-profile-1.0#PasswordDigest">{digest}</Password>
                    <Nonce EncodingType="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-soap-message-security-1.0#Base64Binary">{Convert.ToBase64String(nonce)}</Nonce>
                    <Created xmlns="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd">{created}</Created>
                  </UsernameToken>
                </Security>
                """;
        }
    }
}
