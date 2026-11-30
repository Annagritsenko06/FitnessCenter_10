namespace FitnessCenter.Shared.Models;

public enum StorageInstance
{
    Primary,
    Replica
}

public sealed class ReplicationState
{
    public bool PrimaryAvailable { get; private set; } = true;
    public bool ReplicaAvailable { get; private set; } = true;

    public bool TryGetActiveInstance(out StorageInstance instance)
    {
        if (PrimaryAvailable)
        {
            instance = StorageInstance.Primary;
            return true;
        }

        if (ReplicaAvailable)
        {
            instance = StorageInstance.Replica;
            return true;
        }

        instance = default;
        return false;
    }

    public bool TryGetRecoverySource(StorageInstance recoveringInstance, out StorageInstance source)
    {
        source = recoveringInstance == StorageInstance.Primary
            ? StorageInstance.Replica
            : StorageInstance.Primary;

        return source == StorageInstance.Primary
            ? PrimaryAvailable
            : ReplicaAvailable;
    }

    public void SetPrimaryAvailable(bool available) => PrimaryAvailable = available;

    public void SetReplicaAvailable(bool available) => ReplicaAvailable = available;
}
