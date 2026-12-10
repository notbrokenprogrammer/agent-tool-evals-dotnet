using System.Diagnostics;

namespace Metagraph;

public class Proposals(Store db, PlatformClient platform)
{
    public Proposal Owned(string id, string user)
    {
        var p = db.Find<Proposal>("proposals", id);
        return p?.Origin.UserId == user ? p : throw new Fault(404, "proposal_missing");
    }
    public async Task<Proposal> Create(Scope s, Node project, Node source, string teacherId, string reason, CancellationToken ct)
    {
        var teacher = await platform.Node(teacherId, ct);
        var links = await platform.Send<Evidence[]>(HttpMethod.Get, "objects/" + source.Id + "/related", null, ct);
        Fault.Require(project.Kind == "project" && project.SupervisorId is null && source.Kind == "protocol" && teacher.Kind == "teacher"
            && links.Contains(new Evidence(project.Id, source.Id, teacherId)) && reason?.Trim().Length is > 0 and <= 600, 422, "invalid_proposal");
        return db.Transaction(r =>
        {
            if (r.Find<Proposal>("proposals", s.RunId) is { } existing) return existing;
            var p = new Proposal(s.RunId, s, project.Id, teacher.Id, source.Id, project.Version, source.Version, reason, "Pending", DateTimeOffset.UtcNow);
            Telemetry.Record(r, s, "ProposalCreated", new { proposalId = p.Id });
            return r.Save("proposals", p.Id, p);
        });
    }
    public async Task<Proposal> Decide(string id, string user, string action, CancellationToken ct)
    {
        Fault.Require(action is "approve" or "reject", 400, "invalid_decision");
        var owned = Owned(id, user);
        var original = db.Find<Run>("runs", owned.Origin.RunId);
        var decisionRequest = Activity.Current;
        using var span = ActivityContext.TryParse(original?.TraceParent, null, out var runContext)
            ? Telemetry.Source.StartActivity("proposal.decide", ActivityKind.Internal, runContext,
                links: decisionRequest is null ? null : [new ActivityLink(decisionRequest.Context)])
            : Telemetry.Source.StartActivity("proposal.decide");
        span?.SetTag("run.id", owned.Origin.RunId);
        var p = db.Transaction(r =>
        {
            var cur = r.Find<Proposal>("proposals", id)!;
            if (action == "approve" && cur.Status is "Applied" or "Applying" || action == "reject" && cur.Status == "Rejected") return cur;
            Fault.Require(cur.Status == "Pending", 409, cur.Status == "Conflict" ? "version_conflict" : "decision_conflict");
            if (action == "approve") Fault.Require(r.Find<Run>("runs", cur.Origin.RunId)?.Status == "Completed", 409, "run_incomplete");
            var cfg = r.Find<Agent>("agents", cur.Origin.AgentId);
            Fault.Require(cfg is not null && Policy.Allowed(cfg, user) && cfg.Settings.Tools.Contains("CreateProposal"), 403, "permission_revoked");
            var next = cur with { Status = action == "approve" ? "Applying" : "Rejected", DecidedAt = DateTimeOffset.UtcNow, DecidedBy = user };
            Telemetry.Record(r, cur.Origin, action == "approve" ? "ProposalApproved" : "ProposalRejected");
            return r.Save("proposals", id, next);
        });
        if (p.Status != "Applying") return p;
        int version;
        try
        {
            version = await platform.Send<int>(HttpMethod.Put, "changes/" + id, p, ct);
            // A deterministic memory key and the core receipt make retry after a lost response safe.
            await platform.SaveMemory("fact-" + id, "semantic", $"{p.ProjectId}: SupervisorId = {p.TeacherId} ({p.SourceId})",
                p.Origin, p.SourceId, user, ct);
        }
        catch (Fault ex) when (ex.Status == 409 && ex.Message == "version_conflict")
        {
            db.Transaction(r =>
            {
                Telemetry.Record(r, p.Origin, "ProposalConflict");
                return r.Save("proposals", id, p with { Status = "Conflict" });
            });
            throw;
        }
        return db.Transaction(r =>
        {
            var cur = r.Find<Proposal>("proposals", id)!;
            if (cur.Status == "Applied") return cur;
            Telemetry.Record(r, p.Origin, "MemorySaved", new { kind = "semantic" });
            Telemetry.Record(r, p.Origin, "ProposalApplied", new { version });
            return r.Save("proposals", id, p with { Status = "Applied", AppliedVersion = version });
        });
    }
}
