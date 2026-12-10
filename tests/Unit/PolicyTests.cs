using Metagraph;
using Xunit;

namespace Unit;

public class PolicyTests
{
    private static readonly Scope Origin = new("editor", "alice", "first", "task", "run");
    [Theory]
    [InlineData("working", "first", "task", true)]
    [InlineData("working", "first", "other", false)]
    [InlineData("episode", "first", "other", true)]
    [InlineData("episode", "second", "task", false)]
    [InlineData("semantic", "second", "other", true)]
    public void MemoryVisibility(string kind, string session, string task, bool expected)
    {
        var entry = new MemoryRecord("m", kind, "fact", Origin, "D-9", "alice", DateTimeOffset.UtcNow);
        Assert.Equal(expected, Policy.Visible(entry, Origin with { SessionId = session, TaskId = task }));
        Assert.False(Policy.Visible(entry, Origin with { UserId = "bob" }));
        Assert.False(Policy.Visible(entry, Origin with { AgentId = "other" }));
    }
    [Theory]
    [InlineData(-1)]
    [InlineData(21)]
    public void MemoryBudgetIsBounded(int limit)
    {
        var settings = new AgentSettings("имя", "описание", "demo", "script", "instruction", Policy.Tools, limit, []);
        Assert.Equal(400, Assert.Throws<Fault>(() => Policy.Validate(settings)).Status);
    }
    [Fact]
    public async Task ForbiddenToolFailsBeforeAnyNetworkCall()
    {
        var settings = new AgentSettings("имя", "описание", "demo", "script", "instruction", ["QueryProtocols"], 1, []);
        var tools = new AgentTools(Origin, new Agent("editor", "alice", 1, settings), null!, null!, null!);
        Assert.Equal(["QueryProtocols"], tools.Functions().Select(f => f.Name));
        var error = await Assert.ThrowsAsync<Fault>(() => tools.StartProcess("P-17", default));
        Assert.Equal(403, error.Status);
    }
}
