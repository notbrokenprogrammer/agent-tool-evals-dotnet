using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Metagraph;

// Reference implementation of the proposed neighbouring APIs. Runs as a separate service.
public static class Platform
{
    public static void Map(WebApplication app, Store db)
    {
        db.Transaction(r =>
        {
            if (r.Find<Node>("nodes", "P-17") is not null) return false;
            foreach (var n in new[] {
                new Node("P-17","project",1,"Каталог кафедральных проектов"),
                new Node("D-9","protocol",1,"Решение 4. Назначить преподавателя T-3 руководителем проекта P-17."),
                new Node("T-3","teacher",1,"Ирина Соколова") }) r.Save("nodes", n.Id, n);
            r.Save("evidence", "D-9", new Evidence("P-17", "D-9", "T-3"));
            return true;
        });
        var g = app.MapGroup("/v1");
        g.MapGet("/objects/{id}", (string id) => db.Find<Node>("nodes", id) ?? throw new Fault(404, "object_missing"));
        g.MapGet("/objects/{id}/related", (string id) =>
        {
            Fault.Require(db.Find<Node>("nodes", id) != null, 404, "object_missing");
            return db.All<Evidence>("evidence").Where(e => e.ProjectId == id || e.SourceId == id || e.TeacherId == id);
        });
        g.MapPost("/query", (Query q) =>
        {
            Fault.Require(q.Language == "metaquery-v1" && q.Expression == Policy.QueryText, 400, "unsupported_query");
            return db.All<Evidence>("evidence").Where(e => e.ProjectId == q.ProjectId).Select(e => e.SourceId);
        });
        g.MapPut("/changes/{id}", (string id, Proposal p) => db.Transaction(r =>
        {
            Fault.Require(p.Id == id && p.DecidedBy == p.Origin.UserId && p.Status == "Applying", 403, "approval_required");
            if (r.Find<int?>("receipts", id) is int version) return version;
            var project = r.Find<Node>("nodes", p.ProjectId) ?? throw new Fault(404, "project_missing");
            var source = r.Find<Node>("nodes", p.SourceId);
            Fault.Require(r.Find<Evidence>("evidence", p.SourceId) == new Evidence(p.ProjectId, p.SourceId, p.TeacherId)
                && r.Find<Node>("nodes", p.TeacherId)?.Kind == "teacher", 422, "invalid_evidence");
            Fault.Require(project.Version == p.ExpectedVersion && source?.Version == p.SourceVersion, 409, "version_conflict");
            var updated = project with { SupervisorId = p.TeacherId, Version = project.Version + 1 };
            r.Save("nodes", project.Id, updated);
            return r.Save("receipts", id, updated.Version);
        }));
        g.MapPost("/memory/search", (MemorySearch q) => db.All<MemoryRecord>("memory")
            .Where(r => Policy.Visible(r, q.Scope) && (q.Kind == null || r.Kind == q.Kind))
            .OrderByDescending(r => q.Prompt.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase)
                .Count(term => term.Length >= 3 && (r.Text.Contains(term, StringComparison.OrdinalIgnoreCase) || r.Source.Equals(term, StringComparison.OrdinalIgnoreCase))))
            .ThenByDescending(r => r.Time).Take(Math.Clamp(q.Limit, 0, 20)));
        g.MapPut("/memory/{id}", (string id, MemoryRecord r) =>
        {
            Fault.Require(id == r.Id && r.Kind is "working" or "episode" or "semantic", 400, "invalid_memory");
            db.Transaction(rows =>
            {
                if (rows.Find<MemoryRecord>("memory", id) is { } existing)
                {
                    Fault.Require(existing == (r with { Time = existing.Time }), 409, "memory_key_conflict");
                    return existing;
                }
                return rows.Save("memory", id, r);
            });
            return Results.NoContent();
        });
        g.MapPost("/processes", (ProcessStart p) =>
        {
            Fault.Require(p.Name == "review-card" && db.Find<Node>("nodes", p.ProjectId)?.Kind == "project", 422, "invalid_process");
            var id = db.Transaction(r =>
            {
                if (r.Find<string>("processIds", p.Origin.RunId) is { } existing) return existing;
                r.Save("processes", p.Origin.RunId, p);
                return r.Save("processIds", p.Origin.RunId, p.Origin.RunId + "-review");
            });
            return Results.Json(id);
        });
        g.MapPut("/events/{id}", (string id, TraceEvent e) =>
        {
            Fault.Require(id == e.EventId, 400, "invalid_event");
            db.Save("bus", id, e);
            return Results.NoContent();
        });
        g.MapGet("/events", (string runId) => db.All<TraceEvent>("bus").Where(e => e.Origin.RunId == runId));
    }
}

public class PlatformClient(HttpClient http, IHttpClientFactory? clients = null)
{
    public Task<T> Send<T>(HttpMethod verb, string route, object? body, CancellationToken ct) =>
        Request<T>(http, verb, route, body, ct);
    public Task<string[]> Query(Query query, CancellationToken ct) => Post<string[]>("metaquery", "query", query, ct);
    public Task<string> StartProcess(ProcessStart input, CancellationToken ct) => Post<string>("process", "processes", input, ct);
    private async Task<T> Post<T>(string service, string route, object body, CancellationToken ct)
    {
        using var namedClient = clients?.CreateClient(service);
        return await Request<T>(namedClient ?? http, HttpMethod.Post, route, body, ct);
    }
    private static async Task<T> Request<T>(HttpClient client, HttpMethod verb, string route, object? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(verb, route);
        if (body is not null) req.Content = JsonContent.Create(body);
        using var res = await client.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
        {
            ErrorDto? error = null;
            try { error = await res.Content.ReadFromJsonAsync<ErrorDto>(cancellationToken: ct); }
            catch (System.Text.Json.JsonException) { /* Gateways may return empty or non-JSON error bodies. */ }
            throw new Fault((int)res.StatusCode, error?.Code ?? "platform_error");
        }
        if (res.StatusCode == System.Net.HttpStatusCode.NoContent) return default!;
        return (await res.Content.ReadFromJsonAsync<T>(cancellationToken: ct))!;
    }
    public Task<Node> Node(string id, CancellationToken ct)
    {
        Fault.Require(Policy.Identifier(id), 400, "invalid_object_id");
        return Send<Node>(HttpMethod.Get, "objects/" + id, null, ct);
    }
    public Task<MemoryRecord[]> Memory(Scope s, string prompt, int limit, CancellationToken ct, string? kind = null) =>
        Send<MemoryRecord[]>(HttpMethod.Post, "memory/search", new MemorySearch(s, prompt, limit, kind), ct);
    public Task SaveMemory(string id, string kind, string text, Scope s, string source, string author, CancellationToken ct) =>
        Send<object>(HttpMethod.Put, "memory/" + id, new MemoryRecord(id, kind, text, s, source, author, DateTimeOffset.UtcNow), ct);
}
