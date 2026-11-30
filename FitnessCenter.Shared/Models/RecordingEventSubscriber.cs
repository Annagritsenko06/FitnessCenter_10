using System.Collections.Concurrent;

namespace FitnessCenter.Shared.Models;

public sealed class RecordingEventSubscriber(string id, TimeSpan processingDelay) : IEventSubscriber
{
    private readonly ConcurrentQueue<PubSubEvent> _receivedEvents = new();
    private int _isAvailable = 1;

    public string Id { get; } = string.IsNullOrWhiteSpace(id)
        ? throw new ArgumentException("Идентификатор Subscriber не может быть пустым.", nameof(id))
        : id;

    public bool IsAvailable => Volatile.Read(ref _isAvailable) == 1;
    public IReadOnlyList<PubSubEvent> ReceivedEvents => _receivedEvents.ToArray();

    public void SetAvailability(bool available) =>
        Volatile.Write(ref _isAvailable, available ? 1 : 0);

    public async Task HandleAsync(PubSubEvent message, CancellationToken cancellationToken)
    {
        if (!IsAvailable)
        {
            throw new InvalidOperationException($"Subscriber {Id} недоступен.");
        }

        var startedAt = DateTime.UtcNow;
        Console.WriteLine(
            $"[{startedAt:HH:mm:ss.fff}] {Id} → START; {message.EventType}; Client {message.ClientId}");
        await Task.Delay(processingDelay, cancellationToken);
        if (!IsAvailable)
        {
            throw new InvalidOperationException($"Subscriber {Id} стал недоступен во время обработки.");
        }

        _receivedEvents.Enqueue(message);
        Console.WriteLine(
            $"[{DateTime.UtcNow:HH:mm:ss.fff}] {Id} → SUCCESS; {message.EventType}; " +
            $"Client {message.ClientId}; duration {(DateTime.UtcNow - startedAt).TotalMilliseconds:F0} ms");
    }
}
