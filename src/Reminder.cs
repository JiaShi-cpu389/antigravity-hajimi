using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Hajimi
{
    internal sealed class Reminder
    {
        internal const string QuestionText = "向你提问了一个问题";
        internal readonly bool Question;
        internal readonly Guid Conversation;

        internal Reminder(bool question, Guid conversation)
        {
            Question = question;
            Conversation = conversation;
        }

        internal string Message(string title)
        {
            if (!Question) return "Antigravity 有新的回答";
            if (string.IsNullOrWhiteSpace(title)) title = Conversation.ToString("N").Substring(0, 8);
            var text = new System.Globalization.StringInfo(title);
            if (text.LengthInTextElements > 20) title = text.SubstringByTextElements(0, 19) + "…";
            return "「" + title + "」会话" + QuestionText;
        }

        private sealed class Tool { public string name { get; set; } }
        // Only these metadata fields are needed. Do not forward the hook payload,
        // the prompt, tool arguments or any transcript to the desktop companion.
        private sealed class Input
        {
            public string hookEventName { get; set; }
            public string conversationId { get; set; }
            public string rootConversationId { get; set; }
            public string parentConversationId { get; set; }
            public string artifactDirectoryPath { get; set; }
            public string terminationReason { get; set; }
            public bool fullyIdle { get; set; }
            public string error { get; set; }
            public Tool toolCall { get; set; }
        }

        internal static Reminder Parse(string json)
        {
            var input = new JavaScriptSerializer().Deserialize<Input>(json);
            Guid id, root;
            if (input == null || !Guid.TryParseExact(input.conversationId, "D", out id) || id == Guid.Empty ||
                !string.IsNullOrEmpty(input.parentConversationId) ||
                (!string.IsNullOrEmpty(input.rootConversationId) &&
                 (!Guid.TryParse(input.rootConversationId, out root) || root != id))) return null;
            string path = (input.artifactDirectoryPath ?? "").Replace('\\', '/');
            if (path.IndexOf("/antigravity-cli/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                path.IndexOf("/antigravity-ide/", StringComparison.OrdinalIgnoreCase) >= 0) return null;
            if (input.hookEventName == "PreToolUse" && input.toolCall != null && input.toolCall.name == "ask_question")
                return new Reminder(true, id);
            if (input.hookEventName == "Stop" && input.fullyIdle && string.IsNullOrEmpty(input.error) &&
                (input.terminationReason == "NO_TOOL_CALL" || input.terminationReason == "TERMINAL_STEP_TYPE" ||
                 input.terminationReason == "INJECTED_RESPONSE")) return new Reminder(false, id);
            return null;
        }

        // Executed once by Antigravity. Always leave the agent's decision alone.
        internal static int Hook(string root)
        {
            try
            {
                string data, unused;
                Desktop.ReadInstall(root, out data, out unused);
                if (Desktop.Signal(data, "Status"))
                {
                    using (var reader = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8))
                    {
                        var value = Parse(reader.ReadToEnd());
                        if (value != null) value.Send(data);
                    }
                }
            }
            catch (Exception) { /* Notification failures must never block a turn. */ }
            try
            {
                using (var output = Console.OpenStandardOutput())
                {
                    byte[] ok = Encoding.ASCII.GetBytes("{}\n");
                    output.Write(ok, 0, ok.Length);
                }
            }
            catch (IOException) { }
            return 0;
        }

        internal static string Pipe(string data)
        {
            return Desktop.Channel(data, "Reminder").Replace('\\', '.');
        }

        internal void Send(string data)
        {
            using (var pipe = new NamedPipeClientStream(".", Pipe(data), PipeDirection.Out,
                PipeOptions.None, TokenImpersonationLevel.Identification))
            {
                pipe.Connect(150);
                byte[] bytes = new byte[17];
                bytes[0] = (byte)(Question ? 1 : 0);
                Conversation.ToByteArray().CopyTo(bytes, 1);
                pipe.Write(bytes, 0, bytes.Length);
            }
        }
    }

    // A single local, same-user pipe. No temporary files or polling the chat DB.
    internal sealed class ReminderReceiver : IDisposable
    {
        private readonly NamedPipeServerStream pipe;
        private volatile bool closed;

        internal ReminderReceiver(string data, Action<Reminder> receive)
        {
            var security = new PipeSecurity();
            using (var identity = WindowsIdentity.GetCurrent())
                security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            pipe = new NamedPipeServerStream(Reminder.Pipe(data), PipeDirection.In, 1, PipeTransmissionMode.Message,
                PipeOptions.Asynchronous, 256, 256, security);
            Listen(receive);
        }

        private async void Listen(Action<Reminder> receive)
        {
            while (!closed)
            {
                try
                {
                    await pipe.WaitForConnectionAsync().ConfigureAwait(false);
                    var message = new byte[17];
                    var read = pipe.ReadAsync(message, 0, message.Length);
                    if (await Task.WhenAny(read, Task.Delay(800)).ConfigureAwait(false) == read &&
                        await read.ConfigureAwait(false) == message.Length && pipe.IsMessageComplete && message[0] <= 1)
                    {
                        byte[] id = new byte[16];
                        Array.Copy(message, 1, id, 0, id.Length);
                        if (!closed) receive(new Reminder(message[0] == 1, new Guid(id)));
                    }
                }
                catch (IOException) { }
                catch (InvalidOperationException) { return; }
                catch (OperationCanceledException) { return; }
                finally
                {
                    if (!closed)
                    {
                        try { pipe.Disconnect(); }
                        catch (IOException) { }
                        catch (InvalidOperationException) { }
                    }
                }
            }
        }

        public void Dispose()
        {
            closed = true;
            pipe.Dispose();
        }
    }
}
