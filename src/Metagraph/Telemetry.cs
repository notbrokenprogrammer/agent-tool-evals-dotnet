using System.Diagnostics;

namespace Metagraph;

public class Telemetry(Store db)
{
    public static readonly ActivitySource Source = new("Metagraph.Agents");
    public void Emit(Scope s, string type, object? details = null) => db.Transaction(r => Record(r, s, type, details));
    public static TraceEvent Record(Rows r, Scope s, string type, object? details = null)
    {
        var a = Activity.Current;
        var e = new TraceEvent(Guid.NewGuid().ToString("N"), 1, DateTimeOffset.UtcNow, s, type,
            a?.TraceId.ToString() ?? "", a?.Id, details);
        r.Save("trace", e.EventId, e);
        return r.Save("outbox", e.EventId, e);
    }
}
public class EventPublisher(Store db, IEventBus bus, ILogger<EventPublisher> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                foreach (var e in db.All<TraceEvent>("outbox").Take(100))
                {
                    await bus.Publish(e, ct);
                    db.Transaction(r => r.Delete("outbox", e.EventId));
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            { log.LogWarning("Event delivery deferred ({ErrorType})", ex.GetType().Name); }
            await Task.Delay(500, ct);
        }
    }
}
