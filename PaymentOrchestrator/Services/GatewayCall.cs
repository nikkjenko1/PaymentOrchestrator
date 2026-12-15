using System.Text.Json;
using System.Text.Json.Nodes;

namespace PaymentOrchestrator.Services;

public enum CallOutcome { Answered, Rejected, Unknown }

public sealed record GatewayCall(CallOutcome Outcome, string Content, JsonNode? Answer, string? Error)
{
    public static GatewayCall FakeAnswer(object answer)
    {
        string content = JsonSerializer.Serialize(answer);
        return new GatewayCall(CallOutcome.Answered, content, JsonNode.Parse(content), null);
    }
}
