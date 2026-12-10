using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OllamaSharp;

var provider = Environment.GetEnvironmentVariable("LIVE_PROVIDER") ?? "local";
var model = Environment.GetEnvironmentVariable("LIVE_MODEL")
    ?? (provider == "local" ? "qwen3:4b-instruct-2507-q4_K_M" : "gpt-oss:120b");
using var http = new HttpClient();
if (provider == "local")
    http.BaseAddress = new Uri(Environment.GetEnvironmentVariable("OLLAMA_URL") ?? "http://127.0.0.1:11434");
else if (provider == "cloud")
{
    var key = Environment.GetEnvironmentVariable("OLLAMA_API_KEY");
    if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("Set OLLAMA_API_KEY to use Ollama Cloud.");
    http.BaseAddress = new Uri("https://ollama.com");
    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
}
else throw new ArgumentException("LIVE_PROVIDER must be local or cloud.");

var receipt = Convert.ToHexString(RandomNumberGenerator.GetBytes(5));
var attempts = 0;
var validReads = 0;
string ReadProtocol(string id)
{
    Interlocked.Increment(ref attempts);
    if (id != "D-9") throw new ArgumentException("Unknown protocol.");
    Interlocked.Increment(ref validReads);
    return $"Протокол D-9. Код квитанции {receipt}.";
}

using var chat = new OllamaApiClient(http, model);
var agent = new ChatClientAgent(chat,
    instructions: "Use ReadProtocol when asked to read a document. Use conversation history for follow-up questions. Preserve receipt codes exactly.",
    tools: [AIFunctionFactory.Create(ReadProtocol, name: "ReadProtocol", description: "Read a protocol by its document ID.")]);
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
var session = await agent.CreateSessionAsync(timeout.Token);
var start = Stopwatch.StartNew();
var first = await agent.RunAsync("Прочитай протокол D-9 через инструмент и назови код квитанции.", session, cancellationToken: timeout.Token);
var firstMs = start.ElapsedMilliseconds;
var firstCalls = attempts;
var firstValidReads = validReads;
start.Restart();
var followup = await agent.RunAsync("Какой код был в предыдущем ответе? Верни только код из той же сессии, без повторного чтения протокола.", session, cancellationToken: timeout.Token);
var followupMs = start.ElapsedMilliseconds;
var retrieved = firstValidReads > 0 && first.Text.Contains(receipt, StringComparison.OrdinalIgnoreCase);
var recalled = followup.Text.Trim().Equals(receipt, StringComparison.OrdinalIgnoreCase);
var extraCalls = attempts - firstCalls;
bool passed = retrieved && recalled && extraCalls == 0;
Console.WriteLine(JsonSerializer.Serialize(new {
    provider, model, passed,
    first = new { calls = firstCalls, validReads = firstValidReads, retrieved, elapsedMs = firstMs,
        inputTokens = first.Usage?.InputTokenCount, outputTokens = first.Usage?.OutputTokenCount },
    followup = new { calls = extraCalls, recalled, elapsedMs = followupMs,
        inputTokens = followup.Usage?.InputTokenCount, outputTokens = followup.Usage?.OutputTokenCount }
}));
return passed ? 0 : 1;
