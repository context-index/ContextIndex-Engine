// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Runtime.CompilerServices;
using System.Text.Json;
using ContextIndex.Engine;
using ContextIndex.Engine.Chat;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Store.Sqlite;

namespace ContextIndex.Samples.ChatWithApproval;

/// <summary>
/// One chat turn with a made-up model, so that it runs offline: the engine finds passages, the model asks for two tools, the host
/// approves one and refuses the other, and every call is recorded.
/// </summary>
public static class ChatWithApprovalSample
{
    private static readonly Guid SourceId = Guid.Parse("4d2a7a3b-0c3e-4d61-9e0b-52a7a6d3f1c8");

    /// <summary>Runs the sample. The optional argument is the folder of the notes.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, CancellationToken cancellationToken = default)
    {
        var folder = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "ChatWithApproval-data"));
        var work = Path.Combine(Path.GetTempPath(), "contextindex-sample-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            await using var engine = await EngineBuilder.Create()
                .UseStore(new SqliteIndexStore(Path.Combine(work, "index.db")))
                .OpenAsync(cancellationToken);
            engine.SetCollection(new CollectionSpec("notes", [FileSource.Create(SourceId, folder, ScanPolicy.Documents)]));
            await engine.SyncAsync("notes", cancellationToken: cancellationToken);

            // The host's side of the tools: what exists, who decides, who records.
            var host = new ConsoleHost(output);
            var tools = new ChatToolRegistry()
                .Add(new ReadNoteTool(folder))
                .Add(new DeleteNoteTool());
            var chat = new ChatOrchestrator(new MadeUpModel(), new ChatOptions
            {
                Retriever = new EngineChatRetriever(engine),
                Tools = tools,
                Approval = host,
                Audit = host,
            });

            var request = new ChatTurnRequest("What is the travel budget?") { Search = new ChatSearchScope(["notes"]) };
            await foreach (var chatEvent in chat.AnswerAsync(request, cancellationToken))
            {
                switch (chatEvent)
                {
                    case ChatSourcesFound found:
                        await output.WriteLineAsync($"Sources: {string.Join(", ", found.Sources.Select(source => source.Id + " " + source.Citation.Passage.DocumentKey))}");
                        break;
                    case ChatToolCallFinished finished:
                        await output.WriteLineAsync($"Tool {finished.Result.ToolName}: {finished.Result.Outcome}");
                        break;
                    case ChatTurnCompleted done:
                        await output.WriteLineAsync($"Answer: {done.Answer.Text}");
                        await output.WriteLineAsync($"Cited: {string.Join(", ", done.Answer.Citations.Select(source => source.Id))}; unknown citations: {done.Answer.UnknownCitations.Count}");
                        break;
                }
            }
            return 0;
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}

/// <summary>
/// The approval and the audit of the host. A real application asks the user here and writes to its audit log; the sample applies a rule:
/// tools that read are approved, tools that change something are refused.
/// </summary>
internal sealed class ConsoleHost(TextWriter output) : IToolApproval, IToolAudit
{
    public async ValueTask<ToolApprovalDecision> ApproveAsync(ToolCallProposal proposal, CancellationToken cancellationToken = default)
    {
        var approve = proposal.Effect is ToolEffect.ReadIndex or ToolEffect.ReadExternal;
        await output.WriteLineAsync($"Approval: {proposal.ToolName} ({proposal.Effect}) {proposal.Arguments.GetRawText()} -> {(approve ? "approved" : "refused")}");
        return approve ? ToolApprovalDecision.Approve() : ToolApprovalDecision.Refuse();
    }

    // Called for every call, also for a refused one. Only a digest of the result is recorded, never the result itself.
    public async ValueTask RecordAsync(ToolAuditRecord record, CancellationToken cancellationToken = default) =>
        await output.WriteLineAsync($"Audit: {record.ToolName} {record.Outcome}, approved {record.WasApproved}");
}

/// <summary>Returns the text of a note of the folder.</summary>
internal sealed class ReadNoteTool(string folder) : IChatTool
{
    public ChatToolDefinition Definition { get; } = new(
        "read_note", "Returns the text of a note.",
        """{"type":"object","properties":{"name":{"type":"string","maxLength":100}},"required":["name"],"additionalProperties":false}""");

    public ToolEffect Effect => ToolEffect.ReadIndex;

    public async ValueTask<string> RunAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        // Path.GetFileName keeps the model inside the folder, whatever it asks for.
        var name = Path.GetFileName(arguments.GetProperty("name").GetString() ?? "");
        var path = Path.Combine(folder, name);
        return File.Exists(path) ? await File.ReadAllTextAsync(path, cancellationToken) : "No such note.";
    }
}

/// <summary>A tool that changes something. In this sample the host always refuses it, so it never runs.</summary>
internal sealed class DeleteNoteTool : IChatTool
{
    public ChatToolDefinition Definition { get; } = new(
        "delete_note", "Deletes a note.",
        """{"type":"object","properties":{"name":{"type":"string","maxLength":100}},"required":["name"],"additionalProperties":false}""");

    public ToolEffect Effect => ToolEffect.Write;

    public ValueTask<string> RunAsync(JsonElement arguments, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("The host refuses this tool.");
}

/// <summary>
/// A model that follows a script. Round one asks for two tools. Round two answers from the passages and the tool result. A real
/// <see cref="IChatModel"/> applies the chat template of its model and turns its tool-call format into <see cref="ChatModelToolCall"/>.
/// </summary>
internal sealed class MadeUpModel : IChatModel
{
    public ChatModelInfo Info { get; } = new(8000) { SupportsTools = true };

    public int CountTokens(string text) => (text.Length + 3) / 4;

    public async IAsyncEnumerable<ChatModelUpdate> GenerateAsync(
        ChatModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        if (request.Messages.All(message => message.Role != ChatRole.Tool))
        {
            yield return new ChatModelText("Let me read the note. ");
            yield return new ChatModelToolCall(new ChatToolCall("", "read_note", """{"name":"budget-notes.md"}"""));
            yield return new ChatModelToolCall(new ChatToolCall("", "delete_note", """{"name":"budget-notes.md"}"""));
        }
        else
        {
            yield return new ChatModelText("The approved travel budget is 12,000 euros [P1] [D1].");
        }
    }
}
