namespace FitnessCenter.Shared.Models;

public static class FitnessEventTypes
{
    public const string TrainingBooked = "TrainingBooked";
    public const string TrainingCancelled = "TrainingCancelled";
    public const string MembershipPurchased = "MembershipPurchased";

    public static IReadOnlySet<string> All { get; } = new HashSet<string>
    {
        TrainingBooked,
        TrainingCancelled,
        MembershipPurchased
    };
}

public sealed record PubSubEvent(
    string EventType,
    int EntityId,
    int ClientId,
    DateTime CreatedAtUtc,
    IReadOnlyDictionary<string, string> Data)
{
    public Guid EventId { get; init; } = Guid.NewGuid();

    public static PubSubEvent Create(
        string eventType,
        int entityId,
        int clientId,
        IReadOnlyDictionary<string, string>? data = null)
    {
        if (!FitnessEventTypes.All.Contains(eventType))
        {
            throw new ArgumentException($"Неизвестный тип события: {eventType}", nameof(eventType));
        }

        if (entityId <= 0 || clientId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(entityId), "Идентификаторы должны быть положительными.");
        }

        return new PubSubEvent(
            eventType,
            entityId,
            clientId,
            DateTime.UtcNow,
            data ?? new Dictionary<string, string>());
    }
}
