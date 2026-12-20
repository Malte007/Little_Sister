namespace LittleSister.Api.Live;

/// <summary>Merkt sich die offenen SignalR-Verbindungen von jedem Benutzer. So wirken Rechte-Änderungen sofort.</summary>
internal sealed class CameraHubConnections
{
    private readonly object gate = new();
    private readonly Dictionary<Guid, HashSet<string>> byUser = [];

    public void Add(Guid userId, string connectionId)
    {
        lock (gate)
        {
            if (!byUser.TryGetValue(userId, out var set))
                byUser[userId] = set = [];
            set.Add(connectionId);
        }
    }

    public void Remove(Guid userId, string connectionId)
    {
        lock (gate)
        {
            if (!byUser.TryGetValue(userId, out var set))
                return;
            set.Remove(connectionId);
            if (set.Count == 0)
                byUser.Remove(userId);
        }
    }

    public IReadOnlyList<string> ForUser(Guid userId)
    {
        lock (gate)
            return byUser.TryGetValue(userId, out var set) ? [.. set] : [];
    }

    public void RemoveUser(Guid userId)
    {
        lock (gate)
            byUser.Remove(userId);
    }
}
