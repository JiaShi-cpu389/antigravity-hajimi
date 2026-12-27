using System.Threading.Channels;

namespace Hajimi;

internal static class SignalTests
{
    private static void Check(bool passed, string reason)
    {
        if (!passed) throw new InvalidOperationException(reason);
    }

    internal static async Task Run()
    {
        const string id = "ACED42F1-0101-4233-9034-010203040506";
        const string stop = """{"hookEventName":"Stop","fullyIdle":true,"terminationReason":"NO_TOOL_CALL","error":"","conversationId":"ACED42F1-0101-4233-9034-010203040506"}""";
        const string ask = """{"conversationId":"ACED42F1-0101-4233-9034-010203040506","hookEventName":"PreToolUse","toolCall":{"name":"ask_question","args":{"text":"private"}}}""";
        foreach (var reason in new[] { "NO_TOOL_CALL", "TERMINAL_STEP_TYPE", "INJECTED_RESPONSE" })
            Check(Reminder.Parse(stop.Replace("NO_TOOL_CALL", reason)) == "done", "Completion reminder");
        Check(Reminder.Parse(ask) == "ask:aced42f1", "Only the short conversation ID may leave the hook");
        foreach (var rejected in new[] {
            null, "{", "{}", "null", stop.Replace("true", "false"), stop.Replace("NO_TOOL_CALL", "CANCELED"),
            stop.Replace("\"error\":\"\"", "\"error\":\"failure\""),
            stop.Insert(1, "\"parentConversationId\":\"parent\","),
            stop.Insert(1, "\"rootConversationId\":\"" + Guid.NewGuid() + "\","),
            stop.Insert(1, "\"artifactDirectoryPath\":\"/example/antigravity-cli/brain\","),
            ask.Insert(1, "\"artifactDirectoryPath\":\"antigravity-ide/brain\","),
            ask.Replace("PreToolUse", "PostToolUse"), ask.Replace("ask_question", "other"),
            ask.Replace(id, Guid.Empty.ToString()), ask.Replace(id, "bad")
        }) Check(Reminder.Parse(rejected) == null, "Ignore unrelated or malformed hooks");

        var temp = Directory.CreateTempSubdirectory("hajimi-signals-");
        try
        {
            string path = Path.Combine(temp.FullName, new string('x', 95) + " 个人数据");
            var received = Channel.CreateUnbounded<string>();
            using var host = new Signals(path);
            using var other = new Signals(Path.Combine(path, "."));
            using var client = new Signals(path);
            using var different = new Signals(temp.FullName);
            Check(host.Start(command => received.Writer.TryWrite(command)), "Start owner");
            Check(!other.Start(_ => { }), "Duplicate rejected");
            Check(different.Start(_ => { }), "Separate data directories can run independently");
            foreach (string invalid in new[] { null, "", "SHOW", "show\n", "ask:1234567", "ask:1234567G",
                "ask:12345678more", "done:private", "ask:１２３４５６７８" })
                Check(!await client.SendAsync(invalid), "Reject invalid commands");
            foreach (string command in new[] { "show", "refresh", "status", "ask:aced42f1", "done", "exit" })
            {
                Check(await client.SendAsync(command), "No acknowledgement for " + command);
                var echo = await received.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
                Check(echo == command, "Deliver exact signal in order");
            }
            host.Dispose();
            Check(other.Start(_ => { }), "Owner can restart immediately");
            using var output = new StringWriter();
            Check(Program.SendCommand(client, "--status", output) == 0 &&
                output.ToString().Trim() == "哈基米正在运行。", "Restarted listener is ready");
            other.Dispose();
            // A separate instance (like --demo) is still running in the other directory.
            output.GetStringBuilder().Clear();
            Check(Program.SendCommand(client, "--status", output) == 1 &&
                output.ToString().Contains("--demo") && !output.ToString().Contains("正在运行"),
                "Status only checks the regular instance and explains demo isolation");
        }
        finally { temp.Delete(true); }
    }
}
