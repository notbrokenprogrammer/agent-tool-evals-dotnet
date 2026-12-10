using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using DotNet.Testcontainers.Builders;
using Metagraph;
using Xunit;

namespace Containers;

public sealed class ContainerImageFactAttribute : FactAttribute
{
    public ContainerImageFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("METAGRAPH_TEST_IMAGE")))
            Skip = "Build the module image and set METAGRAPH_TEST_IMAGE to run the Docker acceptance test.";
    }
}

public class DefenseFlowTests
{
    [ContainerImageFact]
    public async Task ConfirmedFactSurvivesBothServiceRestarts()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = deadline.Token;
        var image = Environment.GetEnvironmentVariable("METAGRAPH_TEST_IMAGE")!;
        string secret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var platformKey = secret();
        var userKey = secret();
        await using var network = new NetworkBuilder().Build();
        await network.CreateAsync(ct);
        ContainerBuilder Service() => new ContainerBuilder(image).WithNetwork(network).WithPortBinding(8080, true)
            .WithEnvironment("PLATFORM_TOKEN", platformKey)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8080).ForPath("/health")));
        await using var platform = Service().WithNetworkAliases("core")
            .WithEnvironment("SERVICE_ROLE", "platform").WithEnvironment("DB_PATH", "/data/core.sqlite").Build();
        await using var api = Service()
            .WithEnvironment("PLATFORM_URL", "http://core:8080/v1")
            .WithEnvironment("DB_PATH", "/data/agents.sqlite")
            .WithEnvironment("ALICE_TOKEN", userKey).WithEnvironment("BOB_TOKEN", secret()).Build();
        await platform.StartAsync(ct);
        await api.StartAsync(ct);
        using var client = new HttpClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", userKey);
        Uri Endpoint(string route) => new UriBuilder("http", api.Hostname, api.GetMappedPublicPort(8080), "/v1/" + route).Uri;
        async Task<T> Post<T>(string route, object input)
        {
            using var res = await client.PostAsJsonAsync(Endpoint(route), input, ct);
            res.EnsureSuccessStatusCode();
            return (await res.Content.ReadFromJsonAsync<T>(ct))!;
        }
        async Task<Node> Card() => (await client.GetFromJsonAsync<Node>(Endpoint("objects/P-17"), ct))!;
        const string runs = "agents/project-editor/runs";
        var proposalRun = await Post<Run>(runs, new RunInput("first", "verify", "Найди руководителя P-17 по протоколу."));
        Assert.Equal("Completed", proposalRun.Status);
        Assert.NotNull(proposalRun.ProposalId);
        var initial = await Card();
        Assert.Equal(1, initial.Version);
        Assert.Null(initial.SupervisorId);
        var decision = "proposals/" + proposalRun.ProposalId + "/decision";
        var applied = await Post<Proposal>(decision, new Decision("approve"));
        Assert.Equal(("Applied", "D-9", "alice", 2), (applied.Status, applied.SourceId, applied.DecidedBy, applied.AppliedVersion));

        await api.StopAsync(ct);
        await platform.StopAsync(ct);
        await platform.StartAsync(ct);
        await api.StartAsync(ct);
        var replay = await Post<Proposal>(decision, new Decision("approve"));
        Assert.Equal(applied, replay);
        var current = await Card();
        Assert.Equal(("T-3", 2), (current.SupervisorId, current.Version));
        var answer = await Post<Run>(runs, new RunInput("second", "lookup", "Кто руководит P-17?", "recall"));
        Assert.Equal("Completed", answer.Status);
        Assert.Equal(1, answer.ContextRecords);
        Assert.Equal("D-9", Assert.Single(answer.Answer!.ContextSources));
        Assert.Contains("T-3", answer.Answer.Text);
    }
}
