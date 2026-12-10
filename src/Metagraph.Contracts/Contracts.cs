namespace Metagraph;

public record AgentSettings(string Name, string Purpose, string Provider, string Model, string Instructions,
    string[] Tools, int MemoryLimit, string[] AllowedUsers);
public record Agent(string Id, string Owner, int Version, AgentSettings Settings);
public record RunInput(string SessionId, string TaskId, string Prompt, string Mode = "proposal");
public record Scope(string AgentId, string UserId, string SessionId, string TaskId, string RunId);
public record Run(Scope Scope, int ConfigVersion, string Provider, string Model, string Status,
    string? ProposalId = null, string? Error = null, int ContextRecords = 0, long ElapsedMs = 0, string? TraceParent = null, AgentAnswer? Answer = null);
public record AgentAnswer(string Text, string[] ContextSources);
public record Node(string Id, string Kind, int Version, string Text, string? SupervisorId = null);
public record Query(string Language, string Expression, string ProjectId);
public record Evidence(string ProjectId, string SourceId, string TeacherId);
public record MemoryRecord(string Id, string Kind, string Text, Scope Origin, string Source, string Author, DateTimeOffset Time);
public record Proposal(string Id, Scope Origin, string ProjectId, string TeacherId, string SourceId,
    int ExpectedVersion, int SourceVersion, string Reason, string Status, DateTimeOffset Created,
    string? DecidedBy = null, DateTimeOffset? DecidedAt = null, int? AppliedVersion = null);
public record Decision(string Action);
public record ProcessStart(string Name, string ProjectId, Scope Origin);
public record TraceEvent(string EventId, int SchemaVersion, DateTimeOffset Time, Scope Origin,
    string Type, string TraceId, string? TraceParent, object? Details);
public record MemorySearch(Scope Scope, string Prompt, int Limit, string? Kind = null);
public record ErrorDto(string Code);
