namespace Metagraph;

public class Fault(int status, string code) : Exception(code)
{
    public int Status { get; } = status;
    public static void Require([System.Diagnostics.CodeAnalysis.DoesNotReturnIf(false)] bool ok, int status, string code)
    {
        if (!ok) throw new Fault(status, code);
    }
}
public static class Policy
{
    public static readonly string[] Tools = ["QueryProtocols", "GetObject", "GetFragment", "GetRelated", "CreateProposal", "StartProcess"];
    public const string QueryText = "for $d in related($project, 'protocol') return $d";
    public static bool Identifier(string? value) => value is { Length: > 0 and <= 90 }
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
    public static bool Allowed(Agent agent, string user) => agent.Owner == user || agent.Settings.AllowedUsers.Contains(user);
    public static void Validate(AgentSettings s)
    {
        Fault.Require(s.Name?.Trim().Length is > 0 and <= 100 && s.Purpose?.Trim().Length is > 0 and <= 500
            && s.Instructions?.Trim().Length is > 0 and <= 3000 && s.Provider is "demo" or "local" or "cloud" or "qwen"
            && s.Model?.Length is > 0 and <= 100 && s.MemoryLimit is >= 0 and <= 20
            && s.Tools is { Length: > 0 } && s.Tools.All(Tools.Contains) && s.Tools.Distinct().Count() == s.Tools.Length
            && s.AllowedUsers is not null && s.AllowedUsers.All(Identifier), 400, "invalid_agent");
    }
    public static bool Visible(MemoryRecord r, Scope s) => r.Origin.UserId == s.UserId && r.Origin.AgentId == s.AgentId
        && (r.Kind == "semantic" || (r.Origin.SessionId == s.SessionId && (r.Kind == "episode" || r.Origin.TaskId == s.TaskId)));
}
