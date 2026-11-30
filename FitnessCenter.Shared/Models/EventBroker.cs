namespace FitnessCenter.Shared.Models;

public interface IEventSubscriber
{
    string Id { get; }
    bool IsAvailable { get; }
    Task HandleAsync(PubSubEvent message, CancellationToken cancellationToken);
}

public sealed record EventDelivery(
    DateTime TimestampUtc,
    string BrokerId,
    Guid EventId,
    string EventType,
    int ClientId,
    string SubscriberId,
    int Attempt,
    string Status,
    string? Error);

public sealed record EventPublication(bool Success, string? BrokerId, string Message);

public sealed class EventBroker(string id)
{
    private const int MaxAttempts = 3;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan PendingRetryInterval = TimeSpan.FromSeconds(10);

    private readonly object _sync = new();
    private readonly SemaphoreSlim _dispatchLock = new(1, 1);
    private readonly Dictionary<string, SubscriberRegistration> _subscribers = new(StringComparer.Ordinal);
    private readonly Queue<PendingDelivery> _pending = new();
    private readonly List<EventDelivery> _deliveries = [];
    private readonly List<PubSubEvent> _publishedEvents = [];
    private bool _retryLoopRunning;
    private Task? _dispatchTask;

    public string Id { get; } = string.IsNullOrWhiteSpace(id)
        ? throw new ArgumentException("Идентификатор Broker не может быть пустым.", nameof(id))
        : id;

    public bool IsAvailable { get; private set; } = true;

    public IReadOnlyList<EventDelivery> Deliveries
    {
        get { lock (_sync) return _deliveries.ToArray(); }
    }

    public IReadOnlyList<PubSubEvent> PublishedEvents
    {
        get { lock (_sync) return _publishedEvents.ToArray(); }
    }

    public int PendingCount
    {
        get { lock (_sync) return _pending.Count; }
    }

    public IReadOnlyDictionary<string, IReadOnlyList<string>> Subscriptions
    {
        get
        {
            lock (_sync)
            {
                return _subscribers.ToDictionary(
                    entry => entry.Key,
                    entry => (IReadOnlyList<string>)entry.Value.EventTypes.ToArray(),
                    StringComparer.Ordinal);
            }
        }
    }

    public void RegisterSubscriber(IEventSubscriber subscriber, IEnumerable<string> eventTypes)
    {
        ArgumentNullException.ThrowIfNull(subscriber);
        ArgumentNullException.ThrowIfNull(eventTypes);

        var types = eventTypes.Distinct(StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        if (types.Count == 0 || types.Any(type => !FitnessEventTypes.All.Contains(type)))
        {
            throw new ArgumentException("Необходимо указать известные типы событий.", nameof(eventTypes));
        }

        lock (_sync)
        {
            _subscribers[subscriber.Id] = new SubscriberRegistration(subscriber, types);
        }
    }

    public bool Subscribe(string subscriberId, string eventType)
    {
        if (!FitnessEventTypes.All.Contains(eventType))
        {
            return false;
        }

        lock (_sync)
        {
            if (!_subscribers.TryGetValue(subscriberId, out var registration))
            {
                return false;
            }

            registration.EventTypes.Add(eventType);
            return true;
        }
    }

    public EventPublication Publish(PubSubEvent message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!FitnessEventTypes.All.Contains(message.EventType) || message.EntityId <= 0 || message.ClientId <= 0)
        {
            return new EventPublication(false, Id, "Некорректное событие.");
        }

        lock (_sync)
        {
            if (!IsAvailable)
            {
                return new EventPublication(false, Id, $"Broker {Id} недоступен.");
            }

            _publishedEvents.Add(message);
            foreach (var (subscriberId, registration) in _subscribers)
            {
                if (registration.EventTypes.Contains(message.EventType))
                {
                    _pending.Enqueue(new PendingDelivery(message, subscriberId));
                }
            }
        }

        Console.WriteLine(
            $"[{DateTime.UtcNow:HH:mm:ss.fff}] Broker {Id} → EVENT RECEIVED; " +
            $"{message.EventType}; Client {message.ClientId}");
        _ = DispatchPendingAsync();
        return new EventPublication(true, Id, "Событие принято в очередь Broker.");
    }

    public void SetAvailability(bool available)
    {
        lock (_sync)
        {
            IsAvailable = available;
        }

        if (available)
        {
            _ = DispatchPendingAsync();
        }
    }

    public Task RetryPendingAsync(CancellationToken cancellationToken = default) =>
        DispatchPendingAsync(cancellationToken);

    private Task DispatchPendingAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            if (_dispatchTask is { IsCompleted: false })
            {
                return _dispatchTask;
            }

            _dispatchTask = DispatchPendingCoreAsync(cancellationToken);
            return _dispatchTask;
        }
    }

    private async Task DispatchPendingCoreAsync(CancellationToken cancellationToken)
    {
        await _dispatchLock.WaitAsync(cancellationToken);
        try
        {
            List<PendingDelivery> batch;
            lock (_sync)
            {
                if (!IsAvailable)
                {
                    return;
                }

                batch = [.. _pending];
                _pending.Clear();
            }

            await Task.WhenAll(batch.Select(item => DeliverAsync(item, cancellationToken)));
            StartRetryLoopIfNeeded();
        }
        finally
        {
            _dispatchLock.Release();
        }
    }

    private void StartRetryLoopIfNeeded()
    {
        lock (_sync)
        {
            if (!IsAvailable || _pending.Count == 0 || _retryLoopRunning)
            {
                return;
            }

            _retryLoopRunning = true;
        }

        _ = RetryPendingLoopAsync();
    }

    private async Task RetryPendingLoopAsync()
    {
        while (true)
        {
            await Task.Delay(PendingRetryInterval);

            lock (_sync)
            {
                if (!IsAvailable || _pending.Count == 0)
                {
                    _retryLoopRunning = false;
                    return;
                }
            }

            await DispatchPendingAsync();
        }
    }

    private async Task DeliverAsync(PendingDelivery item, CancellationToken cancellationToken)
    {
        SubscriberRegistration? registration;
        lock (_sync)
        {
            _subscribers.TryGetValue(item.SubscriberId, out registration);
        }

        if (registration is null)
        {
            Record(item, 1, "UNAVAILABLE", "Подписчик не зарегистрирован.");
            return;
        }

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                if (!registration.Subscriber.IsAvailable)
                {
                    throw new InvalidOperationException($"Subscriber {item.SubscriberId} недоступен.");
                }

                await registration.Subscriber.HandleAsync(item.Message, cancellationToken);
                Record(item, attempt, "SUCCESS", null);
                return;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Record(item, attempt, "FAIL", exception.Message);
                if (attempt < MaxAttempts)
                {
                    await Task.Delay(RetryDelay, cancellationToken);
                }
            }
        }

        lock (_sync)
        {
            _pending.Enqueue(item);
        }
    }

    private void Record(PendingDelivery item, int attempt, string status, string? error)
    {
        var delivery = new EventDelivery(
            DateTime.UtcNow,
            Id,
            item.Message.EventId,
            item.Message.EventType,
            item.Message.ClientId,
            item.SubscriberId,
            attempt,
            status,
            error);

        lock (_sync)
        {
            _deliveries.Add(delivery);
        }

        Console.WriteLine(
            $"[{delivery.TimestampUtc:HH:mm:ss.fff}] Broker {Id} → {delivery.SubscriberId}; " +
            $"{delivery.EventType}; Client {delivery.ClientId}; Attempt {attempt} → {status}" +
            (error is null ? string.Empty : $"; ошибка: {error}"));
    }

    private sealed record SubscriberRegistration(
        IEventSubscriber Subscriber,
        HashSet<string> EventTypes);

    private sealed record PendingDelivery(PubSubEvent Message, string SubscriberId);
}

public sealed class EventPublisher
{
    private readonly IReadOnlyList<EventBroker> _brokers;

    public EventPublisher(IEnumerable<EventBroker> brokers)
    {
        _brokers = brokers?.ToArray() ?? throw new ArgumentNullException(nameof(brokers));
        if (_brokers.Count == 0)
        {
            throw new ArgumentException("Необходимо зарегистрировать хотя бы один Broker.", nameof(brokers));
        }
    }

    public EventPublication Publish(PubSubEvent message)
    {
        ArgumentNullException.ThrowIfNull(message);

        foreach (var broker in _brokers)
        {
            var result = broker.Publish(message);
            if (result.Success)
            {
                Console.WriteLine(
                    $"[{DateTime.UtcNow:HH:mm:ss.fff}] Publisher → Broker {broker.Id}; " +
                    $"{message.EventType}; Client {message.ClientId} → PUBLISH");
                return result;
            }
        }

        const string error = "Все Broker недоступны: каждый Broker недоступен.";
        Console.WriteLine($"[{DateTime.UtcNow:HH:mm:ss.fff}] Publisher → FAIL; {message.EventType}; {error}");
        return new EventPublication(false, null, error);
    }
}
