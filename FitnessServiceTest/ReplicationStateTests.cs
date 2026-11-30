using FitnessCenter.Shared.Models;

namespace FitnessServiceTest;

public class ReplicationStateTests
{
    [Fact]
    public void InitialState_UsesPrimary()
    {
        var state = new ReplicationState();

        Assert.True(state.PrimaryAvailable);
        Assert.True(state.ReplicaAvailable);
        Assert.True(state.TryGetActiveInstance(out var instance));
        Assert.Equal(StorageInstance.Primary, instance);
    }

    [Fact]
    public void PrimaryUnavailable_FailsOverToReplica()
    {
        var state = new ReplicationState();
        state.SetPrimaryAvailable(false);

        Assert.True(state.TryGetActiveInstance(out var instance));
        Assert.Equal(StorageInstance.Replica, instance);
    }

    [Fact]
    public void BothInstancesUnavailable_HasNoActiveInstance()
    {
        var state = new ReplicationState();
        state.SetPrimaryAvailable(false);
        state.SetReplicaAvailable(false);

        Assert.False(state.TryGetActiveInstance(out _));
    }

    [Fact]
    public void PrimaryRecovery_RestoresPrimaryAsActive()
    {
        var state = new ReplicationState();
        state.SetPrimaryAvailable(false);
        state.SetPrimaryAvailable(true);

        Assert.True(state.TryGetActiveInstance(out var instance));
        Assert.Equal(StorageInstance.Primary, instance);
    }

    [Fact]
    public void PrimaryRecovery_RequiresReplicaAsSynchronizationSource()
    {
        var state = new ReplicationState();
        state.SetPrimaryAvailable(false);

        Assert.True(state.TryGetRecoverySource(StorageInstance.Primary, out var source));
        Assert.Equal(StorageInstance.Replica, source);

        state.SetReplicaAvailable(false);
        Assert.False(state.TryGetRecoverySource(StorageInstance.Primary, out _));
    }

    [Fact]
    public void ReplicaRecovery_RequiresPrimaryAsSynchronizationSource()
    {
        var state = new ReplicationState();
        state.SetReplicaAvailable(false);

        Assert.True(state.TryGetRecoverySource(StorageInstance.Replica, out var source));
        Assert.Equal(StorageInstance.Primary, source);

        state.SetPrimaryAvailable(false);
        Assert.False(state.TryGetRecoverySource(StorageInstance.Replica, out _));
    }
}
