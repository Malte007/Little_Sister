namespace LittleSister.Api.Live;

/// <summary>
/// Merkt sich laufende Live-Verbindungen (WebSocket-Relais) pro Benutzer und Kamera.
/// Verliert der Benutzer die Kamera oder wird er gelöscht, enden offene Streams sofort.
/// </summary>
internal sealed class LiveRelayRegistry
{
    private readonly object gate = new();
    private readonly Dictionary<Guid, Dictionary<Guid, List<Relay>>> byUser = [];

    public Registration Register(Guid userId, Guid cameraId, CancellationToken requestAborted)
    {
        var relay = new Relay(requestAborted);
        lock (gate)
        {
            if (!byUser.TryGetValue(userId, out var cameras))
                byUser[userId] = cameras = [];
            if (!cameras.TryGetValue(cameraId, out var relays))
                cameras[cameraId] = relays = [];
            relays.Add(relay);
        }
        return new Registration(this, userId, cameraId, relay);
    }

    public void Abort(Guid userId, IReadOnlyCollection<Guid> cameraIds)
    {
        List<Relay> aborted = [];
        lock (gate)
        {
            if (!byUser.TryGetValue(userId, out var cameras))
                return;
            foreach (var cameraId in cameraIds)
                if (cameras.Remove(cameraId, out var relays))
                    aborted.AddRange(relays);
            if (cameras.Count == 0)
                byUser.Remove(userId);
        }
        foreach (var relay in aborted)
            relay.Cancel();
    }

    public void AbortUser(Guid userId)
    {
        List<Relay> aborted = [];
        lock (gate)
        {
            if (byUser.Remove(userId, out var cameras))
                foreach (var relays in cameras.Values)
                    aborted.AddRange(relays);
        }
        foreach (var relay in aborted)
            relay.Cancel();
    }

    private void Release(Guid userId, Guid cameraId, Relay relay)
    {
        lock (gate)
        {
            if (byUser.TryGetValue(userId, out var cameras) && cameras.TryGetValue(cameraId, out var relays))
            {
                relays.Remove(relay);
                if (relays.Count == 0)
                    cameras.Remove(cameraId);
                if (cameras.Count == 0)
                    byUser.Remove(userId);
            }
        }
        // Auch nach einem Entzug aufräumen. Abort hat das Relais dann schon aus der Liste genommen.
        relay.Dispose();
    }

    internal sealed class Registration(LiveRelayRegistry owner, Guid userId, Guid cameraId, Relay relay) : IDisposable
    {
        public CancellationToken Token => relay.Token;

        public void Dispose() => owner.Release(userId, cameraId, relay);
    }

    internal sealed class Relay
    {
        private readonly CancellationTokenSource cts;
        private int disposed;

        public Relay(CancellationToken requestAborted) => cts = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);

        public CancellationToken Token => cts.Token;

        /// <summary>Wird beendet, wenn der Zugriff entzogen wird. Danach räumt der Relais-Aufruf selbst auf.</summary>
        public void Cancel()
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { /* Verbindung wurde gerade regulär beendet */ }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
                cts.Dispose();
        }
    }
}
