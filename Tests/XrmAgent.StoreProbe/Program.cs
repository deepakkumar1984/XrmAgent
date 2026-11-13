using XrmAgent.Core.Models;
using XrmAgent.Infrastructure.Persistence;

if (args.Length != 1) return 2;
var store = new SqliteConversationStore(args[0], TimeSpan.FromMilliseconds(600));
var context = new PluginExecutionContext("tenant", "owner", "env", "correlation");
await store.SaveAsync(new ConversationRecord("process-chat", "tenant", "owner", "env", "{}", 1, 0,
    nextMessageSequence: 0, transcriptSchemaVersion: 2), -1);
var lease = await store.TryAcquireTurnLeaseAsync("process-chat", context) ?? throw new InvalidOperationException("Could not acquire lease.");
await store.BeginTurnAsync("process-chat", "process-turn", "question", 0, context, lease);
await store.RecordToolEvidenceAsync("process-chat", "process-turn",
    new ToolExecutionEvidence(Guid.Parse("95fe12e3-f039-47a1-9fbf-1055333573e1"), "safe_tool", ToolResultStatus.Success, providerCallId: "provider-call-1"), context, lease);
Console.WriteLine("READY");
Console.Out.Flush();
await Task.Delay(Timeout.InfiniteTimeSpan);
return 0;

public static class ProbeMarker;
