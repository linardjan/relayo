using Relayo.Core.Automation;
using Relayo.Internal.Usedesk;

namespace Relayo.Tests;

public class DistributionTests
{
    private static readonly Guid Support = Guid.NewGuid();
    private static readonly Guid Sales = Guid.NewGuid();
    private static readonly Guid Anna = Guid.NewGuid();
    private static readonly Guid Boris = Guid.NewGuid();

    private static readonly UsedeskRuleLookups Lookups = new(
        new Dictionary<int, Guid> { [208] = Anna, [227] = Boris },
        new Dictionary<int, Guid> { [40] = Support, [41] = Sales },
        new Dictionary<int, string>(),
        new HashSet<int>());

    private static (AgentPool? Pool, string? Problem, List<string> Notes) Map(string value)
    {
        var notes = new List<string>();
        var (pool, problem) = UsedeskRuleMapping.Distribution(value, Lookups, notes);
        return (pool, problem, notes);
    }

    [Theory]
    [InlineData("group-40")]
    [InlineData("group-40,group-41")]
    [InlineData("{\"value\":\"group-40\",\"distribution_queue_enabled\":false}")]
    public void Groups(string value)
    {
        var (pool, problem, _) = Map(value);
        Assert.Null(problem);
        Assert.Contains(Support, pool!.Groups);
        Assert.Empty(pool.Users);
    }

    [Fact]
    public void Agents_of_groups_and_a_trailing_comma()
    {
        var (pool, problem, _) = Map("group-138_user-208,group-138_user-227,");
        Assert.Null(problem);
        Assert.Equal([Anna, Boris], pool!.Users);
        Assert.Empty(pool.Groups);
    }

    [Fact]
    public void Queue_and_problems()
    {
        Assert.Contains(Map("{\"value\":\"group-41\",\"distribution_queue_enabled\":true}").Notes, n => n.StartsWith("Distribution queue"));
        Assert.Contains("group #99 is not imported yet", Map("group-40,group-99").Problem);
        Assert.Contains("agent #300 is not imported yet", Map("group-40_user-300").Problem);
        Assert.Contains("unknown distribution target", Map("everyone").Problem);
        Assert.NotNull(Map("").Problem);
    }

    [Fact]
    public void Rules_get_the_distribution_actions()
    {
        var trigger = new UsedeskTrigger(1, "Distribute", null, true, false, 0, false, true, false,
            [new("and", "message_from_client", null, null, null)], [],
            [new(1, "assign_free_agent_online", "group-40", null), new(2, "assign_next_agent_online", "group-41", null)]);
        var m = UsedeskRuleMapping.Rule(trigger, Lookups);
        Assert.True(m.Complete);
        Assert.Equal(
        [
            new RuleAction("assign_least_busy", $"group:{Support}"),
            new RuleAction("assign_round_robin", $"group:{Sales}"),
        ], m.Input.Definition.Actions);
    }

    [Fact]
    public void Pool_round_trip()
    {
        var pool = AgentPool.Parse($"group:{Support}, user:{Anna},user:{Anna}");
        Assert.Equal([Support], pool!.Groups);
        Assert.Equal([Anna], pool.Users);
        Assert.Equal(pool.ToString(), AgentPool.Parse(pool.ToString())!.ToString());
        Assert.Null(AgentPool.Parse("group:not-a-guid"));
        Assert.Null(AgentPool.Parse(""));
        Assert.True(pool.Contains(Boris, [Support]));
        Assert.False(pool.Contains(Boris, [Sales]));
    }

    [Fact]
    public void Round_robin_goes_after_the_last_and_wraps()
    {
        var ordered = new[] { Anna, Boris, Support }.Order().ToList();
        Assert.Equal(ordered[0], RuleDistributionCursor.Next(ordered, null));
        Assert.Equal(ordered[1], RuleDistributionCursor.Next(ordered, ordered[0]));
        Assert.Equal(ordered[0], RuleDistributionCursor.Next(ordered, ordered[2]));
        // Последний назначенный ушёл из сети — следующий по порядку после него.
        Assert.Equal(ordered[2], RuleDistributionCursor.Next([ordered[0], ordered[2]], ordered[1]));
    }
}
