using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Metagraph;

// Each runtime invocation owns one agent and one immutable snapshot of its authorized memory.
internal sealed class MemoryContextProvider(MemoryRecord[] records) : AIContextProvider
{
    protected override ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var memory = new AIContext();
        if (records.Length > 0)
        {
            var payload = JsonSerializer.Serialize(records.Select(r => new { r.Kind, r.Source, r.Text }), Store.Json);
            memory.Messages = [new ChatMessage(ChatRole.User, "Previously recorded context (JSON data): " + payload)];
        }
        return ValueTask.FromResult(memory);
    }
}
