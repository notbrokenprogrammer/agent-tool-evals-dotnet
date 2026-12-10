using System.Security.Cryptography;
using System.Text;
using Metagraph;
using MassTransit;
using Fault = Metagraph.Fault;
using Microsoft.OpenApi;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
bool fixture = config["SERVICE_ROLE"] == "platform";
string serviceKey = config["PLATFORM_TOKEN"] ?? throw new InvalidOperationException("Set PLATFORM_TOKEN");
string baseUrl = (config["PLATFORM_URL"] ?? "http://127.0.0.1:5281/v1").TrimEnd('/') + "/";
string alice = config["ALICE_TOKEN"] ?? "", bob = config["BOB_TOKEN"] ?? "";
if (serviceKey.Length < 16 || !fixture && (alice.Length < 16 || bob.Length < 16 || alice == bob || alice == serviceKey || bob == serviceKey))
    throw new InvalidOperationException("Configure distinct service and user tokens, minimum 16 characters each.");
var db = new Store(config["DB_PATH"] ?? (fixture ? ".data/platform.sqlite" : ".data/agents.sqlite"));
builder.Services.AddSingleton(db);
builder.Services.AddOpenApi(o => o.AddDocumentTransformer((document, _, _) =>
{
    document.Info.Title = fixture ? "Metagraph platform fixture" : "Metagraph Agent API";
    document.Components ??= new OpenApiComponents();
    document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
    document.Components.SecuritySchemes["bearer"] = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer" };
    foreach (var path in document.Paths.Where(p => p.Key.StartsWith("/v1/")))
        foreach (var operation in path.Value.Operations!.Values)
            operation.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("bearer", document)] = [] }];
    return Task.CompletedTask;
}));
builder.Services.AddOpenTelemetry().ConfigureResource(r => r.AddService(fixture ? "metagraph.fixture" : "metagraph.agent"))
    .WithTracing(t =>
    {
        t.AddSource("Metagraph.Agents", "Microsoft.AspNetCore", "System.Net.Http");
        if (!string.IsNullOrWhiteSpace(config["OTEL_EXPORTER_OTLP_ENDPOINT"])) t.AddOtlpExporter();
    });
void ServiceClient(HttpClient h, string url, string? token = null)
{
    h.BaseAddress = new Uri(url.TrimEnd('/') + "/");
    h.DefaultRequestHeaders.Authorization = new("Bearer", string.IsNullOrEmpty(token) ? serviceKey : token);
    h.Timeout = TimeSpan.FromSeconds(15);
}
builder.Services.AddHttpClient<PlatformClient>(h => ServiceClient(h, baseUrl));
string ServiceUrl(string name) => string.IsNullOrWhiteSpace(config[name]) ? baseUrl : config[name]!;
builder.Services.AddHttpClient("metaquery", h => ServiceClient(h, ServiceUrl("METAQUERY_URL"), config["METAQUERY_TOKEN"]));
builder.Services.AddHttpClient("process", h => ServiceClient(h, ServiceUrl("PROCESS_URL"), config["PROCESS_TOKEN"]));
builder.Services.AddHttpClient("bus", h => ServiceClient(h, ServiceUrl("BUS_URL"), config["BUS_TOKEN"]));
builder.Services.AddHttpClient("local", h => h.BaseAddress = new Uri(config["OLLAMA_URL"] ?? "http://127.0.0.1:11434"));
builder.Services.AddHttpClient("cloud", h => h.BaseAddress = new Uri("https://ollama.com"));
builder.Services.AddSingleton<Telemetry>();
builder.Services.AddTransient<Proposals>();
builder.Services.AddTransient<Runtime>();
if (!fixture)
{
    if (!string.IsNullOrWhiteSpace(config["Broker:Host"]))
    {
        builder.Services.AddMassTransit(x => x.UsingRabbitMq((_, rabbit) =>
        {
            rabbit.Host(config["Broker:Host"]!, config["Broker:VirtualHost"] ?? "/", host =>
            {
                host.Username(config["Broker:User"] ?? throw new InvalidOperationException("Set Broker__User"));
                host.Password(config["Broker:Password"] ?? throw new InvalidOperationException("Set Broker__Password"));
            });
            rabbit.Message<TraceEvent>(m => m.SetEntityName(RabbitEventBus.Exchange));
        }));
        builder.Services.AddSingleton<IEventBus, RabbitEventBus>();
    }
    else if (!string.IsNullOrWhiteSpace(config["NATS_URL"])) builder.Services.AddSingleton<IEventBus, JetStreamEventBus>();
    else builder.Services.AddSingleton<IEventBus, HttpEventBus>();
    builder.Services.AddHostedService<EventPublisher>();
}
var app = builder.Build();
app.Use(async (c, next) =>
{
    try
    {
        if (c.Request.Path.StartsWithSegments("/v1"))
        {
            var auth = c.Request.Headers.Authorization.ToString();
            bool Match(string key) => CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(auth), Encoding.UTF8.GetBytes("Bearer " + key));
            if (fixture) Fault.Require(Match(serviceKey), 401, "service_auth_required");
            else c.Items["user"] = Match(alice) ? "alice" : Match(bob) ? "bob" : throw new Fault(401, "authentication_required");
        }
        await next();
    }
    catch (Fault f) { c.Response.StatusCode = f.Status; await c.Response.WriteAsJsonAsync(new ErrorDto(f.Message)); }
    catch (HttpRequestException) { c.Response.StatusCode = 502; await c.Response.WriteAsJsonAsync(new ErrorDto("platform_unavailable")); }
    catch (OperationCanceledException) when (!c.RequestAborted.IsCancellationRequested)
    { c.Response.StatusCode = 504; await c.Response.WriteAsJsonAsync(new ErrorDto("upstream_timeout")); }
});
app.MapGet("/health", () => new { status = "ok", service = fixture ? "platform" : "agents" });
app.MapOpenApi();
if (fixture) Platform.Map(app, db);
else
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
    Catalog.Map(app, db);
}
app.Run();
