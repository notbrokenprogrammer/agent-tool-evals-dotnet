using System.Diagnostics;
using Microsoft.Extensions.AI;

namespace Metagraph;

// Test double only. MAF still dispatches each actual tool call through the HTTP adapter.
public class ScriptedClient(string? recallText = null) : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (recallText is not null)
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, recallText)));
        int step = messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Count();
        var sequence = new (string Name, Dictionary<string, object?> Args)[] {
            ("GetObject",new(){["id"]="P-17"}),
            ("QueryProtocols",new(){["projectId"]="P-17"}),
            ("GetFragment",new(){["id"]="D-9"}),
            ("CreateProposal",new(){["teacherId"]="T-3",["reason"]="В решении 4 протокола D-9 указан преподаватель T-3."}) };
        var msg = new ChatMessage(ChatRole.Assistant, "Предложение передано на проверку.");
        if (step < sequence.Length)
        {
            var (name, args) = sequence[step];
            msg = new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("call-" + step, name, args)]);
        }
        return Task.FromResult(new ChatResponse(msg));
    }
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    public object? GetService(Type serviceType, object? serviceKey = null) => serviceKey == null && serviceType.IsInstanceOfType(this) ? this : null;
    public void Dispose() { }
}
public class MeteredClient(IChatClient inner, Telemetry telemetry, Scope scope, AgentSettings settings, IConfiguration config) : DelegatingChatClient(inner)
{
    private int calls;
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Fault.Require(++calls <= 12, 422, "model_call_limit");
        using var span = Telemetry.Source.StartActivity("llm.chat");
        var timer = Stopwatch.StartNew();
        ChatResponse reply;
        try
        {
            reply = await base.GetResponseAsync(messages, options, cancellationToken);
        }
        catch (Exception ex)
        {
            var code = ex is OperationCanceledException ? "cancelled_or_timed_out" : "provider_call_failed";
            span?.SetStatus(ActivityStatusCode.Error, code);
            telemetry.Emit(scope, "ModelFailed", new { settings.Model, settings.Provider, code, elapsedMs = timer.ElapsedMilliseconds });
            throw;
        }
        var input = reply.Usage?.InputTokenCount;
        var output = reply.Usage?.OutputTokenCount;
        var rates = config.GetSection("Rates:" + settings.Provider + ":" + settings.Model.Replace(':', '_'));
        var inPrice = rates.GetValue<decimal?>("InputPerMillionUsd");
        var outPrice = rates.GetValue<decimal?>("OutputPerMillionUsd");
        decimal? cost = (input * inPrice + output * outPrice) / 1_000_000m;
        telemetry.Emit(scope, "ModelResponded", new
        {
            settings.Model,
            settings.Provider,
            elapsedMs = timer.ElapsedMilliseconds,
            inputTokens = input,
            outputTokens = output,
            estimatedUsd = cost,
            inputPerMillionUsd = inPrice,
            outputPerMillionUsd = outPrice
        });
        return reply;
    }
}
