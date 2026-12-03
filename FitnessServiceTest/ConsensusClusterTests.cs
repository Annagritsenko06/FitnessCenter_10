using FitnessCenter.Shared.Models;

namespace FitnessServiceTest;

public class ConsensusClusterTests
{
    [Fact]
    public void Constructor_CreatesFiveUniqueNodesAndElectsHighestAvailable()
    {
        var cluster = new ConsensusCluster();

        var nodes = cluster.GetNodes();

        Assert.Equal(5, nodes.Count);
        Assert.Equal(5, nodes.Select(node => node.Id).Distinct().Count());
        Assert.All(nodes, node =>
        {
            Assert.Equal("AVAILABLE", node.Status);
            Assert.Equal(4, node.PeerIds.Count);
        });
        Assert.Equal(5, cluster.LeaderId);//уронить
        Assert.Single(nodes, node => node.Role == "LEADER");
    }

    [Fact]
    public void Election_ExcludesFailedNodesAndRepeatedElectionKeepsOneLeader()
    {
        var cluster = new ConsensusCluster();
        cluster.SetNodeAvailability(5, available: false);

        var leader = cluster.ElectLeader();

        Assert.Equal(4, leader?.Id);
        Assert.Single(cluster.GetNodes(), node => node.Role == "LEADER");
        Assert.Equal("FAILED", cluster.GetNode(5)?.Status);
    }

    [Fact]
    public void LeaderFailure_LogsHeartbeatTimeoutAndElectsNewLeader()
    {
        var cluster = new ConsensusCluster();

        cluster.SetNodeAvailability(5, available: false);

        Assert.Equal(4, cluster.LeaderId);
        Assert.Contains(cluster.GetJournal(), entry => entry.Contains("HEARTBEAT TIMEOUT"));
        Assert.Contains(cluster.GetJournal(), entry => entry.Contains("Node 4 elected as LEADER"));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public void Proposal_RequiresMajorityOfAllClusterNodes(int failedNodes, bool expectedConsensus)
    {
        var cluster = new ConsensusCluster();
        for (var nodeId = 5; nodeId > 5 - failedNodes; nodeId--)
        {
            cluster.SetNodeAvailability(nodeId, available: false);
        }

        var result = cluster.Propose("TrainingStatus=Completed");

        Assert.Equal(3, result.Majority);
        Assert.Equal(expectedConsensus, result.ConsensusAchieved);
        Assert.Equal(5 - failedNodes, result.YesVotes);
    }

    [Fact]
    public void Proposal_RecordsNoVotesAndCanStillReachMajority()
    {
        var cluster = new ConsensusCluster();
        Assert.True(cluster.SetVote(1, votesYes: false));
        Assert.True(cluster.SetVote(2, votesYes: false));

        var result = cluster.Propose("TrainingStatus=Cancelled");

        Assert.True(result.ConsensusAchieved);
        Assert.Equal(3, result.YesVotes);
        Assert.Equal(2, result.NoVotes);
    }

    [Fact]
    public void FailedNode_CannotVote()
    {
        var cluster = new ConsensusCluster();
        cluster.SetNodeAvailability(2, available: false);

        Assert.False(cluster.SetVote(2, votesYes: true));
    }

    [Fact]
    public void InvalidNodeId_IsRejected()
    {
        var cluster = new ConsensusCluster();

        Assert.False(cluster.SetNodeAvailability(6, available: false));
        Assert.False(cluster.SetVote(0, votesYes: true));
        Assert.Null(cluster.GetNode(6));
    }

    [Fact]
    public void EmptyProposal_IsRejected()
    {
        var cluster = new ConsensusCluster();

        Assert.Throws<ArgumentException>(() => cluster.Propose(" "));
    }

    [Fact]
    public void ConcurrentProposals_KeepClusterStateConsistent()
    {
        var cluster = new ConsensusCluster();

        Parallel.For(0, 20, index => cluster.Propose($"TrainingStatus=Proposal{index}"));

        Assert.Single(cluster.GetNodes(), node => node.Role == "LEADER");
        Assert.Equal(5, cluster.GetNodes().Count(node => node.Status == "AVAILABLE"));
    }
}
