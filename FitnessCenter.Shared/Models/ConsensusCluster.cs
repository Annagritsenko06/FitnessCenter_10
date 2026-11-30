namespace FitnessCenter.Shared.Models;

public sealed record ConsensusNodeSnapshot(
    int Id,
    string Status,
    string Role,
    IReadOnlyList<int> PeerIds,
    bool VotesYes);

public sealed record ConsensusVote(int NodeId, string Vote);

public sealed record ConsensusProposalResult(
    string Proposal,
    int YesVotes,
    int NoVotes,
    int Majority,
    bool ConsensusAchieved,
    string Message,
    IReadOnlyList<ConsensusVote> Votes);

public sealed class ConsensusCluster
{
    private readonly object _sync = new();
    private readonly List<Node> _nodes;
    private readonly List<string> _journal = [];

    public ConsensusCluster(int nodeCount = 5)
    {
        if (nodeCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(nodeCount), "В кластере должен быть хотя бы один узел.");
        }

        _nodes = Enumerable.Range(1, nodeCount).Select(id => new Node(id, nodeCount)).ToList();
        foreach (var node in _nodes)
        {
            Log($"Node {node.Id} → AVAILABLE; Role = FOLLOWER");
        }

        ElectLeader();
    }

    public int NodeCount => _nodes.Count;

    public int Majority => NodeCount / 2 + 1;

    public int? LeaderId
    {
        get
        {
            lock (_sync)
            {
                return _nodes.FirstOrDefault(node => node.Role == NodeRole.Leader)?.Id;
            }
        }
    }

    public IReadOnlyList<ConsensusNodeSnapshot> GetNodes()
    {
        lock (_sync)
        {
            return _nodes.Select(ToSnapshot).ToArray();
        }
    }

    public IReadOnlyList<string> GetJournal()
    {
        lock (_sync)
        {
            return _journal.ToArray();
        }
    }

    public bool ContainsNode(int nodeId) => nodeId > 0 && nodeId <= NodeCount;

    public ConsensusNodeSnapshot? GetNode(int nodeId)
    {
        lock (_sync)
        {
            var node = FindNode(nodeId);
            return node is null ? null : ToSnapshot(node);
        }
    }

    public ConsensusNodeSnapshot? ElectLeader()
    {
        lock (_sync)
        {
            Log("Election started");
            foreach (var node in _nodes)
            {
                node.Role = NodeRole.Follower;
                Log($"Node {node.Id} {StatusText(node)}");
            }

            var leader = _nodes
                .Where(node => node.IsAvailable)
                .OrderByDescending(node => node.Id)
                .FirstOrDefault();

            if (leader is null)
            {
                Log("Election failed: no AVAILABLE nodes");
                return null;
            }

            leader.Role = NodeRole.Leader;
            Log($"Node {leader.Id} elected as LEADER");
            return ToSnapshot(leader);
        }
    }

    public bool SetNodeAvailability(int nodeId, bool available)
    {
        lock (_sync)
        {
            var node = FindNode(nodeId);
            if (node is null)
            {
                return false;
            }

            if (node.IsAvailable == available)
            {
                Log($"Node {node.Id} is already {(available ? "AVAILABLE" : "FAILED")}");
                return true;
            }

            if (!available)
            {
                var wasLeader = node.Role == NodeRole.Leader;
                var monitor = _nodes.FirstOrDefault(candidate => candidate.IsAvailable && candidate.Id != node.Id);
                Log($"Node {monitor?.Id ?? node.Id} → HEARTBEAT → Node {node.Id}");
                Log($"Node {node.Id} → NO RESPONSE; HEARTBEAT TIMEOUT");
                node.IsAvailable = false;
                node.Role = NodeRole.Follower;
                Log($"Node {node.Id} → FAILED; Role = FOLLOWER");

                if (wasLeader)
                {
                    ElectLeader();
                }
            }
            else
            {
                node.IsAvailable = true;
                node.Role = NodeRole.Follower;
                Log($"Node {node.Id} → AVAILABLE; Role = FOLLOWER");
                //ElectLeader();
            }

            return true;
        }
    }

    public bool SetVote(int nodeId, bool votesYes)
    {
        lock (_sync)
        {
            var node = FindNode(nodeId);
            if (node is null || !node.IsAvailable)
            {
                return false;
            }

            node.VotesYes = votesYes;
            Log($"Node {node.Id} vote preference → {(votesYes ? "YES" : "NO")}");
            return true;
        }
    }

    public ConsensusProposalResult Propose(string proposal)
    {
        if (string.IsNullOrWhiteSpace(proposal))
        {
            throw new ArgumentException("Предлагаемое значение не может быть пустым.", nameof(proposal));
        }

        lock (_sync)
        {
            var leader = _nodes.FirstOrDefault(node => node.Role == NodeRole.Leader && node.IsAvailable);
            if (leader is null)
            {
                Log($"Proposal rejected: no AVAILABLE leader; Value = {proposal}");
                return new ConsensusProposalResult(
                    proposal, 0, 0, Majority, false, "Нет доступного лидера для предложения.", []);
            }

            Log($"Leader Node {leader.Id} → PROPOSE {proposal}");
            var votes = new List<ConsensusVote>();
            foreach (var node in _nodes)
            {
                if (!node.IsAvailable)
                {
                    Log($"Node {node.Id} → NO RESPONSE");
                    continue;
                }

                var vote = node.VotesYes ? "YES" : "NO";
                votes.Add(new ConsensusVote(node.Id, vote));
                Log($"Node {node.Id} → {vote}");
            }

            var yesVotes = votes.Count(vote => vote.Vote == "YES");
            var noVotes = votes.Count - yesVotes;
            var achieved = yesVotes >= Majority;
            Log($"YES = {yesVotes}; NO = {noVotes}");
            Log($"Majority = {Majority}");
            Log(achieved ? "CONSENSUS ACHIEVED" : "CONSENSUS NOT ACHIEVED");

            return new ConsensusProposalResult(
                proposal,
                yesVotes,
                noVotes,
                Majority,
                achieved,
                achieved ? "Консенсус достигнут." : "Консенсус не достигнут: недостаточно голосов YES.",
                votes);
        }
    }

    private Node? FindNode(int nodeId) => _nodes.FirstOrDefault(node => node.Id == nodeId);

    private static ConsensusNodeSnapshot ToSnapshot(Node node) => new(
        node.Id,
        StatusText(node),
        node.Role == NodeRole.Leader ? "LEADER" : "FOLLOWER",
        Enumerable.Range(1, node.ClusterSize).Where(id => id != node.Id).ToArray(),
        node.VotesYes);

    private static string StatusText(Node node) => node.IsAvailable ? "AVAILABLE" : "FAILED";

    private void Log(string message) =>
        _journal.Add($"[{DateTimeOffset.Now:HH:mm:ss.fff}] {message}");

    private sealed class Node(int id, int clusterSize)
    {
        public int Id { get; } = id;
        public int ClusterSize { get; } = clusterSize;
        public bool IsAvailable { get; set; } = true;
        public bool VotesYes { get; set; } = true;
        public NodeRole Role { get; set; } = NodeRole.Follower;
    }

    private enum NodeRole
    {
        Follower,
        Leader
    }
}
