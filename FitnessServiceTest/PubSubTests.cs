using System.Collections.Concurrent;
using FitnessCenter.Shared.Models;

namespace FitnessServiceTest;

public class PubSubTests
{
    [Fact]
    public void EventCreation_StoresDomainDataAndRejectsUnknownTypes()
    {
        var message = PubSubEvent.Create(
            FitnessEventTypes.TrainingBooked,
            12,
            4,
            new Dictionary<string, string> { ["trainerId"] = "2" });

        Assert.NotEqual(Guid.Empty, message.EventId);
        Assert.Equal(FitnessEventTypes.TrainingBooked, message.EventType);
        Assert.Equal(12, message.EntityId);
        Assert.Equal(4, message.ClientId);
        Assert.Equal("2", message.Data["trainerId"]);
        Assert.Equal(DateTimeKind.Utc, message.CreatedAtUtc.Kind);
        Assert.Throws<ArgumentException>(() => PubSubEvent.Create("Unknown", 12, 4));
    }

    [Fact]
    public async Task Broker_DeliversOnlySubscribedEventsToMultipleSubscribers()
    {
        var broker = new EventBroker("test");
        var logger = new TestSubscriber("Logger");
        var schedule = new TestSubscriber("ScheduleService");
        var analytics = new TestSubscriber("AnalyticsService");
        broker.RegisterSubscriber(logger, [FitnessEventTypes.TrainingBooked]);
        broker.RegisterSubscriber(schedule, [FitnessEventTypes.TrainingBooked, FitnessEventTypes.TrainingCancelled]);
        broker.RegisterSubscriber(analytics, [FitnessEventTypes.MembershipPurchased]);

        var booked = PubSubEvent.Create(FitnessEventTypes.TrainingBooked, 1, 10);
        var cancelled = PubSubEvent.Create(FitnessEventTypes.TrainingCancelled, 2, 11);
        var purchased = PubSubEvent.Create(FitnessEventTypes.MembershipPurchased, 3, 12);
        Assert.True(broker.Publish(booked).Success);
        Assert.True(broker.Publish(cancelled).Success);
        Assert.True(broker.Publish(purchased).Success);

        await broker.RetryPendingAsync();

        Assert.Equal(new[] { booked.EventId }, logger.Received.Select(message => message.EventId));
        Assert.Equal(
            new[] { booked.EventId, cancelled.EventId }.Order(),
            schedule.Received.Select(message => message.EventId).Order());
        Assert.Equal(new[] { purchased.EventId }, analytics.Received.Select(message => message.EventId));
    }

    [Fact]
    public async Task Broker_ContinuesAfterSubscriberFailureAndRetriesPendingDelivery()
    {
        var broker = new EventBroker("test");
        var unavailable = new TestSubscriber("ScheduleService") { IsAvailable = false };
        var logger = new TestSubscriber("Logger");
        broker.RegisterSubscriber(unavailable, [FitnessEventTypes.TrainingBooked]);
        broker.RegisterSubscriber(logger, [FitnessEventTypes.TrainingBooked]);

        var message = PubSubEvent.Create(FitnessEventTypes.TrainingBooked, 1, 10);
        Assert.True(broker.Publish(message).Success);
        await broker.RetryPendingAsync();

        Assert.Single(logger.Received);
        Assert.Contains(broker.Deliveries, delivery =>
            delivery.SubscriberId == unavailable.Id && delivery.Status == "FAIL");
        Assert.Equal(3, broker.Deliveries.Count(delivery =>
            delivery.SubscriberId == unavailable.Id && delivery.Status == "FAIL"));
        Assert.Equal(1, broker.PendingCount);

        unavailable.IsAvailable = true;
        await broker.RetryPendingAsync();

        Assert.Single(unavailable.Received);
        Assert.Equal(0, broker.PendingCount);
    }

    [Fact]
    public async Task Broker_RetriesQueuedDeliveryAfterSubscriberRecovers()
    {
        var broker = new EventBroker("test");
        var subscriber = new TestSubscriber("ScheduleService") { IsAvailable = false };
        broker.RegisterSubscriber(subscriber, [FitnessEventTypes.TrainingBooked]);
        var message = PubSubEvent.Create(FitnessEventTypes.TrainingBooked, 1, 10);

        Assert.True(broker.Publish(message).Success);
        await WaitUntilAsync(() => broker.PendingCount == 1, TimeSpan.FromSeconds(3));
        subscriber.IsAvailable = true;
        await WaitUntilAsync(() => subscriber.Received.Count == 1, TimeSpan.FromSeconds(12));

        Assert.Equal(message.EventId, Assert.Single(subscriber.Received).EventId);
        Assert.Equal(0, broker.PendingCount);
    }

    [Fact]
    public async Task Publisher_FailsOverToSecondBrokerAndSupportsNewSubscribersWithoutChanges()
    {
        var primary = new EventBroker("primary");
        var secondary = new EventBroker("secondary");
        primary.SetAvailability(false);
        var publisher = new EventPublisher([primary, secondary]);
        var analytics = new TestSubscriber("AnalyticsService");
        secondary.RegisterSubscriber(analytics, [FitnessEventTypes.MembershipPurchased]);

        var message = PubSubEvent.Create(FitnessEventTypes.MembershipPurchased, 5, 15);
        var result = publisher.Publish(message);
        await secondary.RetryPendingAsync();

        Assert.True(result.Success);
        Assert.Equal("secondary", result.BrokerId);
        Assert.Single(analytics.Received);
        Assert.Empty(primary.PublishedEvents);
        Assert.Single(secondary.PublishedEvents);
    }

    [Fact]
    public void Publisher_ReturnsErrorWhenEveryBrokerIsUnavailable()
    {
        var primary = new EventBroker("primary");
        var secondary = new EventBroker("secondary");
        primary.SetAvailability(false);
        secondary.SetAvailability(false);
        var publisher = new EventPublisher([primary, secondary]);

        var result = publisher.Publish(PubSubEvent.Create(FitnessEventTypes.TrainingBooked, 1, 10));

        Assert.False(result.Success);
        Assert.Contains("недоступны", result.Message);
        Assert.Empty(primary.PublishedEvents);
        Assert.Empty(secondary.PublishedEvents);
    }

    private sealed class TestSubscriber(string id) : IEventSubscriber
    {
        private readonly ConcurrentQueue<PubSubEvent> _received = new();

        public string Id { get; } = id;
        public bool IsAvailable { get; set; } = true;
        public IReadOnlyList<PubSubEvent> Received => _received.ToArray();

        public Task HandleAsync(PubSubEvent message, CancellationToken cancellationToken)
        {
            if (!IsAvailable)
            {
                throw new InvalidOperationException("Subscriber unavailable.");
            }

            _received.Enqueue(message);
            return Task.CompletedTask;
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        if (!condition())
        {
            Assert.Fail("Условие не выполнилось в отведенное время.");
        }
    }
}
