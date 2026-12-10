using System.Diagnostics;
using Microsoft.Extensions.AI;

namespace Metagraph;

public class AgentTools(Scope scope, Agent agent, PlatformClient platform, Proposals proposals, Telemetry telemetry)
{
    private Node? projectSnapshot;
    private Node? sourceSnapshot;
    private readonly HashSet<string> discovered = [];
    public Proposal? Created { get; private set; }
    public IList<AITool> Functions()
    {
        var all = new AIFunction[] {
            AIFunctionFactory.Create(QueryProtocols,name:"QueryProtocols",description:"Find protocol document IDs for a project using MetaQuery."),
            AIFunctionFactory.Create(GetObject,name:"GetObject",description:"Read project or teacher by object ID, including its version."),
            AIFunctionFactory.Create(GetFragment,name:"GetFragment",description:"Read the text of a protocol discovered by QueryProtocols."),
            AIFunctionFactory.Create(GetRelated,name:"GetRelated",description:"Get evidence links for an object."),
            AIFunctionFactory.Create(CreateProposal,name:"CreateProposal",description:"Stage a supervisor change based on the project and protocol already read."),
            AIFunctionFactory.Create(StartProcess,name:"StartProcess",description:"Start a review-card process for the project.") };
        return all.Where(f => agent.Settings.Tools.Contains(f.Name)).Cast<AITool>().ToList();
    }
    private async Task<T> Invoke<T>(string name, Func<Task<T>> call)
    {
        Fault.Require(agent.Settings.Tools.Contains(name), 403, "tool_forbidden");
        using var span = Telemetry.Source.StartActivity("tool." + name);
        var timer = Stopwatch.StartNew();
        try
        {
            var result = await call();
            telemetry.Emit(scope, "ToolCalled", new { name, elapsedMs = timer.ElapsedMilliseconds });
            return result;
        }
        catch (Exception ex)
        {
            var code = ex is Fault f ? f.Message : "tool_error";
            span?.SetStatus(ActivityStatusCode.Error, code);
            telemetry.Emit(scope, "ToolFailed", new { name, code, elapsedMs = timer.ElapsedMilliseconds });
            throw;
        }
    }
    public Task<string[]> QueryProtocols(string projectId, CancellationToken ct) => Invoke("QueryProtocols", async () =>
    {
        Fault.Require(Policy.Identifier(projectId), 400, "invalid_project");
        var ids = await platform.Query(new Query("metaquery-v1", Policy.QueryText, projectId), ct);
        projectSnapshot = await platform.Node(projectId, ct);
        sourceSnapshot = null;
        discovered.Clear();
        discovered.UnionWith(ids);
        return ids;
    });
    public Task<Node> GetObject(string id, CancellationToken ct) => Invoke("GetObject", () => platform.Node(id, ct));
    public Task<Node> GetFragment(string id, CancellationToken ct) => Invoke("GetFragment", async () =>
    {
        Fault.Require(discovered.Contains(id), 422, "query_source_first");
        var node = await platform.Node(id, ct);
        Fault.Require(node.Kind == "protocol", 422, "expected_protocol");
        return sourceSnapshot = node;
    });
    public Task<Evidence[]> GetRelated(string id, CancellationToken ct) => Invoke("GetRelated", () =>
    {
        Fault.Require(Policy.Identifier(id), 400, "invalid_object_id");
        return platform.Send<Evidence[]>(HttpMethod.Get, "objects/" + id + "/related", null, ct);
    });
    public Task<Proposal> CreateProposal(string teacherId, string reason, CancellationToken ct) =>
        Invoke("CreateProposal", async () =>
        {
            Fault.Require(projectSnapshot != null && sourceSnapshot != null, 422, "read_evidence_first");
            return Created = await proposals.Create(scope, projectSnapshot!, sourceSnapshot!, teacherId, reason, ct);
        });
    public Task<string> StartProcess(string projectId, CancellationToken ct) => Invoke("StartProcess", () =>
    {
        Fault.Require(Policy.Identifier(projectId), 400, "invalid_project");
        return platform.StartProcess(new ProcessStart("review-card", projectId, scope), ct);
    });
}
