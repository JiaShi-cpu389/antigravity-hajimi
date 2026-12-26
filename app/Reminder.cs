using System.Text.Json;

namespace Hajimi;

internal static class Reminder
{
    // Ignore prompt text, tool arguments and all other unrelated hook fields.
    private sealed record Tool(string name);
    private sealed record Event(string hookEventName, string conversationId, string rootConversationId,
        string parentConversationId, string artifactDirectoryPath, string terminationReason,
        bool fullyIdle, string error, Tool toolCall);

    internal static string Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        Event input;
        try { input = JsonSerializer.Deserialize<Event>(json); }
        catch (JsonException) { return null; }
        if (input == null || !Guid.TryParseExact(input.conversationId, "D", out var id) || id == Guid.Empty ||
            !string.IsNullOrEmpty(input.parentConversationId) ||
            (!string.IsNullOrEmpty(input.rootConversationId) &&
                (!Guid.TryParse(input.rootConversationId, out var root) || root != id))) return null;
        var path = "/" + input.artifactDirectoryPath?.Replace('\\', '/') + "/";
        if (path.Contains("/antigravity-cli/", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("/antigravity-ide/", StringComparison.OrdinalIgnoreCase)) return null;

        if (input.hookEventName == "PreToolUse" && input.toolCall?.name == "ask_question")
            return "ask:" + id.ToString("N")[..8];
        if (input.hookEventName == "Stop" && input.fullyIdle && string.IsNullOrEmpty(input.error) &&
            input.terminationReason is "NO_TOOL_CALL" or "TERMINAL_STEP_TYPE" or "INJECTED_RESPONSE")
            return "done";
        return null;
    }
}
