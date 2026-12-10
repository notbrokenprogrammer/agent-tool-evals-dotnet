namespace Metagraph;

public static class Catalog
{
    public static void Map(WebApplication app, Store db)
    {
        db.Transaction(r =>
        {
            if (r.Find<string>("meta", "seed") != null) return false;
            var s = new AgentSettings("Редактор карточки", "Найти руководителя по протоколу", "demo", "scripted-v1",
                "You verify project records and stage one evidence-backed supervisor change.", Policy.Tools, 8, ["bob"]);
            r.Save("agents", "project-editor", new Agent("project-editor", "alice", 1, s));
            r.Save("meta", "seed", "v1");
            return true;
        });
        // A singleton instance owns this database in the demo. A killed run can be inspected after restart.
        foreach (var run in db.All<Run>("runs").Where(x => x.Status == "Running"))
        {
            db.Transaction(r =>
            {
                Telemetry.Record(r, run.Scope, "AgentRunFailed", new { error = "service_restarted" });
                return r.Save("runs", run.Scope.RunId, run with { Status = "Failed", Error = "service_restarted" });
            });
        }
        static string User(HttpContext c) => (string)c.Items["user"]!;
        Agent AgentFor(string id, string user)
        {
            var a = db.Find<Agent>("agents", id);
            return a != null && Policy.Allowed(a, user) ? a : throw new Fault(404, "agent_missing");
        }
        Run RunFor(string id, string user)
        {
            var r = db.Find<Run>("runs", id);
            return r?.Scope.UserId == user ? r : throw new Fault(404, "run_missing");
        }
        static Agent Owned(Rows r, string id, string user)
        {
            var a = r.Find<Agent>("agents", id);
            return a?.Owner == user ? a : throw new Fault(404, "agent_missing");
        }
        var g = app.MapGroup("/v1");
        g.MapGet("/agents", (HttpContext c) => db.All<Agent>("agents").Where(a => Policy.Allowed(a, User(c))));
        g.MapGet("/agents/{id}", (string id, HttpContext c) => AgentFor(id, User(c)));
        g.MapPost("/agents", (AgentSettings s, HttpContext c) =>
        {
            Policy.Validate(s);
            var a = new Agent(Guid.NewGuid().ToString("N"), User(c), 1, s);
            db.Save("agents", a.Id, a);
            return TypedResults.Created("/v1/agents/" + a.Id, a);
        });
        g.MapPut("/agents/{id}", (string id, AgentSettings s, HttpContext c) => db.Transaction(r =>
        {
            var a = Owned(r, id, User(c));
            Policy.Validate(s);
            return r.Save("agents", id, a with { Settings = s, Version = a.Version + 1 });
        }));
        g.MapDelete("/agents/{id}", (string id, HttpContext c) =>
        {
            db.Transaction(r => { Owned(r, id, User(c)); return r.Delete("agents", id); });
            return TypedResults.NoContent();
        });
        g.MapPost("/agents/{id}/runs", (string id, RunInput input, HttpContext c, Runtime runtime, CancellationToken ct) =>
            runtime.Execute(AgentFor(id, User(c)), User(c), input, ct));
        g.MapGet("/runs", (HttpContext c) => db.All<Run>("runs")
            .Where(r => r.Scope.UserId == User(c)).Reverse().Take(50));
        g.MapGet("/runs/{id}", (string id, HttpContext c) => RunFor(id, User(c)));
        g.MapGet("/runs/{id}/trace", (string id, HttpContext c) =>
        {
            RunFor(id, User(c));
            return db.All<TraceEvent>("trace").Where(e => e.Origin.RunId == id);
        });
        g.MapGet("/agents/{id}/memory", (string id, string sessionId, string taskId, string? q, HttpContext c, PlatformClient p, CancellationToken ct) =>
        {
            var a = AgentFor(id, User(c));
            return p.Memory(new Scope(id, User(c), sessionId, taskId, "lookup"), q ?? "", a.Settings.MemoryLimit, ct);
        });
        g.MapGet("/objects/{id}", (string id, PlatformClient p, CancellationToken ct) => p.Node(id, ct));
        g.MapGet("/proposals/{id}", (string id, HttpContext c, Proposals p) => p.Owned(id, User(c)));
        g.MapPost("/proposals/{id}/decision", (string id, Decision d, HttpContext c, Proposals p, CancellationToken ct) =>
            p.Decide(id, User(c), d.Action, ct));
    }
}
