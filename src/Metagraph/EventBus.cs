using System.Net.Http.Json;
using System.Text.Json;
using MassTransit;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

namespace Metagraph;

public interface IEventBus
{
    Task Publish(TraceEvent e, CancellationToken ct);
}

public sealed class RabbitEventBus(IBus bus) : IEventBus
{
    public const string Exchange = "metagraph.events.v1";

    public Task Publish(TraceEvent e, CancellationToken ct) => bus.Publish(e, context =>
    {
        context.MessageId = Guid.Parse(e.EventId);
        if (Guid.TryParse(e.Origin.RunId, out var id)) context.CorrelationId = id;
        if (e.TraceParent is not null) context.Headers.Set("traceparent", e.TraceParent);
    }, ct);
}

public sealed class HttpEventBus(IHttpClientFactory clients) : IEventBus
{
    public async Task Publish(TraceEvent e, CancellationToken ct)
    {
        using var http = clients.CreateClient("bus");
        using var request = new HttpRequestMessage(HttpMethod.Put, "events/" + e.EventId) { Content = JsonContent.Create(e) };
        if (e.TraceParent != null) request.Headers.TryAddWithoutValidation("traceparent", e.TraceParent);
        using var res = await http.SendAsync(request, ct);
        res.EnsureSuccessStatusCode();
    }
}

// One outbox worker owns the connection. JetStream acknowledges storage before the event is removed.
public sealed class JetStreamEventBus : IEventBus, IAsyncDisposable
{
    private readonly NatsConnection connection;
    private readonly NatsJSContext stream;
    private bool initialized;

    public JetStreamEventBus(IConfiguration config)
    {
        var options = NatsOpts.Default with
        {
            Url = config["NATS_URL"]!,
            AuthOpts = new NatsAuthOpts { Token = config["NATS_TOKEN"] },
            Name = "metagraph-agents"
        };
        connection = new NatsConnection(options);
        stream = new NatsJSContext(connection);
    }

    public async Task Publish(TraceEvent e, CancellationToken ct)
    {
        if (!initialized)
        {
            await stream.CreateStreamAsync(new StreamConfig("METAGRAPH_EVENTS", ["metagraph.runs.*"])
            {
                Storage = StreamConfigStorage.File,
                MaxAge = TimeSpan.FromDays(7)
            }, cancellationToken: ct);
            initialized = true;
        }
        var headers = new NatsHeaders();
        if (e.TraceParent != null) headers.Add("traceparent", e.TraceParent);
        var ack = await stream.PublishAsync("metagraph.runs." + e.Origin.RunId,
            JsonSerializer.SerializeToUtf8Bytes(e, Store.Json), opts: new NatsJSPubOpts { MsgId = e.EventId },
            headers: headers, cancellationToken: ct);
        ack.EnsureSuccess();
    }
    public ValueTask DisposeAsync() => connection.DisposeAsync();
}
