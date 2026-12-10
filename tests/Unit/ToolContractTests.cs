using System.Net;
using System.Net.Http.Json;
using Metagraph;
using Xunit;

namespace Unit;

public class ToolContractTests
{
    [Fact]
    public async Task ToolCallsUseThePlatformContract()
    {
        var scope = new Scope("editor", "alice", "s", "task", "run");
        var project = new Node("P-17", "project", 1, "Проект");
        var document = new Node("D-9", "protocol", 4, "Назначить T-3");
        var teacher = new Node("T-3", "teacher", 2, "Преподаватель");
        var evidence = new Evidence(project.Id, document.Id, teacher.Id);
        var scopeSent = false;
        static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
        var handler = new Handler(async (req, ct) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Get)
            {
                Assert.Equal("core", req.RequestUri.Host);
                return path switch
                {
                    "/v1/objects/P-17" => Json(project),
                    "/v1/objects/D-9" => Json(document),
                    "/v1/objects/T-3" => Json(teacher),
                    "/v1/objects/D-9/related" => Json(new[] { evidence }),
                    _ => throw new InvalidOperationException(path)
                };
            }
            Assert.Equal(HttpMethod.Post, req.Method);
            if (path == "/v1/query")
            {
                Assert.Equal("metaquery", req.RequestUri.Host);
                var query = await req.Content!.ReadFromJsonAsync<Query>(cancellationToken: ct);
                Assert.Equal(new Query("metaquery-v1", Policy.QueryText, project.Id), query);
                return Json(new[] { document.Id });
            }
            Assert.Equal("/v1/processes", path);
            Assert.Equal("process", req.RequestUri.Host);
            var command = await req.Content!.ReadFromJsonAsync<ProcessStart>(cancellationToken: ct);
            Assert.Equal(new ProcessStart("review-card", "P-17", scope), command);
            scopeSent = true;
            return Json("process-17");
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://core/v1/") };
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var db = new Store(Path.Combine(dir.FullName, "module.sqlite"));
            var platform = new PlatformClient(http, new NamedClients(handler));
            var settings = new AgentSettings("Test", "Review", "demo", "scripted-v1", "Test", Policy.Tools, 1, []);
            var tools = new AgentTools(scope, new Agent("editor", "alice", 1, settings), platform, new Proposals(db, platform), new Telemetry(db));
            Assert.Equal(project, await tools.GetObject(project.Id, default));
            Assert.Equal("query_source_first", (await Assert.ThrowsAsync<Fault>(() => tools.GetFragment(document.Id, default))).Message);
            Assert.Equal(document.Id, Assert.Single(await tools.QueryProtocols(project.Id, default)));
            Assert.Equal(document, await tools.GetFragment(document.Id, default));
            Assert.Equal(evidence, Assert.Single(await tools.GetRelated(document.Id, default)));
            var proposal = await tools.CreateProposal(teacher.Id, "Назначение по протоколу.", default);
            Assert.Equal(("Pending", project.Id, teacher.Id, document.Id, document.Version),
                (proposal.Status, proposal.ProjectId, proposal.TeacherId, proposal.SourceId, proposal.SourceVersion));
            Assert.Equal("process-17", await tools.StartProcess("P-17", default));
            Assert.True(scopeSent);
            Assert.Equal(6, db.All<TraceEvent>("trace").Count(e => e.Type == "ToolCalled"));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task UnstructuredPlatformFailureIsReturnedAsAContractError()
    {
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html>Gateway error</html>") })))
            { BaseAddress = new Uri("http://fixture/v1/") };
        var fault = await Assert.ThrowsAsync<Fault>(() => new PlatformClient(http).Node("P-17", default));
        Assert.Equal(502, fault.Status);
        Assert.Equal("platform_error", fault.Message);
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct);
    }
    private sealed class NamedClients(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { BaseAddress = new Uri($"http://{name}/v1/") };
    }
}
