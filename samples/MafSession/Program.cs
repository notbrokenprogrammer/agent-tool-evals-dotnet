using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OllamaSharp;
using System.Security.Cryptography;

// One typed tool and two user turns in the same MAF session, as in the team's introductory exercise.
var model = Environment.GetEnvironmentVariable("LIVE_MODEL") ?? "qwen3:4b-instruct-2507-q4_K_M";
var provider = Environment.GetEnvironmentVariable("LIVE_PROVIDER") ?? "local";
using var http = new HttpClient();
if (provider == "cloud")
{
    http.BaseAddress = new Uri("https://ollama.com");
    var key = Environment.GetEnvironmentVariable("OLLAMA_API_KEY") ?? throw new InvalidOperationException("Set OLLAMA_API_KEY.");
    http.DefaultRequestHeaders.Authorization = new("Bearer", key);
}
else if (provider == "local")
    http.BaseAddress = new Uri(Environment.GetEnvironmentVariable("OLLAMA_URL") ?? "http://127.0.0.1:11434");
else throw new ArgumentException("LIVE_PROVIDER must be local or cloud.");

var receipt = Convert.ToHexString(RandomNumberGenerator.GetBytes(3));
var calls = 0;
string ReadProtocol(string id)
{
    if (id != "D-9") throw new ArgumentException("Unknown protocol.");
    calls++;
    return $"Протокол D-9. Квитанция {receipt}.";
}
using var modelClient = new OllamaApiClient(http, model);
var agent = new ChatClientAgent(modelClient,
    instructions: "On the first turn always call ReadProtocol. In a follow-up use the preceding conversation. Copy receipt codes exactly.",
    tools: [AIFunctionFactory.Create(ReadProtocol, name: "ReadProtocol", description: "Read a protocol by its document ID.")]);
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
var session = await agent.CreateSessionAsync(timeout.Token);
var first = await agent.RunAsync("Прочитай D-9 через инструмент. Напиши код квитанции.", session, cancellationToken: timeout.Token);
if (calls == 0 || !first.Text.Contains(receipt, StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("First turn failed to retrieve the tool result.");
var initialCalls = calls;
var second = await agent.RunAsync("Повтори только код квитанции из предыдущего ответа. Инструмент уже не нужен.", session, cancellationToken: timeout.Token);
if (calls != initialCalls || !second.Text.Contains(receipt, StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("Second turn failed to recall the tool result from the same session.");
Console.WriteLine($"{provider} / {model} · {initialCalls} tool call(s), 2 turns, verified receipt {receipt}");
