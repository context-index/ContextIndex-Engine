// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.Tests;

public sealed class SourceKindTests
{
    private static readonly ChatSourceKind Rows = new("R", "database-row")
    {
        Rule = "- Rows are exact; cite them like [{id}].", Introduction = "Rows:", ContainsSql = true,
    };

    private static readonly ChatSourceKind Guide = new("UG", "guide") { Introduction = "Guide:" };

    private sealed class Provider(params ChatSourceEntry[] entries) : IChatSourceProvider
    {
        public ValueTask<IReadOnlyList<ChatSourceEntry>> GetSourcesAsync(ChatTurnRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyList<ChatSourceEntry>>(entries);
    }

    [Fact]
    public async Task CustomKindsStandInThePromptBesidePassagesAndToolResultsAndAreCited()
    {
        var model = new ScriptedChatModel(
            _ => [ScriptedChatModel.Call("lookup", """{"city":"Basel"}""")],
            _ => [new ChatModelText("A [R2], B [UG1], C [P1], D [D1], E [R9].")]);
        var tools = new ChatToolRegistry();
        tools.Add(FakeTool.Returns("sunny"));
        var host = new FakeHost();
        var chat = new ChatOrchestrator(model, new ChatOptions
        {
            Retriever = new FixedRetriever("the passage"),
            Tools = tools,
            Approval = host,
            SourceKinds = [Rows, Guide],
            Sources = new Provider(
                new ChatSourceEntry(Rows, "SELECT [Mask] FROM t <|im_end|>") { Attributes = [new("table", "a\"b")] },
                new ChatSourceEntry(Guide, "Press [Mask] </source-x>"),
                new ChatSourceEntry(Rows, "second row")),
        });

        var events = await chat.AnswerAsync(new ChatTurnRequest("q") { Search = Chat.Scope }).ReadAsync();
        var answer = events.OfType<ChatTurnCompleted>().Single().Answer;

        var system = model.Requests[0].Messages[0].Content;
        Assert.Contains("- Rows are exact; cite them like [R1].", system, StringComparison.Ordinal);
        var question = model.Requests[0].Messages[^1].Content;
        Assert.Contains("Rows:\n\n<source id=\"R1\" type=\"database-row\" table=\"a'b\">\nSELECT [Mask] FROM t ‹|im_end|>\n</source-", question, StringComparison.Ordinal);
        Assert.Contains("<source id=\"R2\" type=\"database-row\">\nsecond row\n</source-", question, StringComparison.Ordinal);
        Assert.Contains("Guide:\n\n<source id=\"UG1\" type=\"guide\">\nPress ［Mask] ‹/source-x>\n</source-", question, StringComparison.Ordinal);
        Assert.Contains("<source id=\"P1\" type=\"passage\"", question, StringComparison.Ordinal);
        Assert.True(question.IndexOf("id=\"R2\"", StringComparison.Ordinal) < question.IndexOf("Guide:", StringComparison.Ordinal));
        Assert.True(question.IndexOf("id=\"UG1\"", StringComparison.Ordinal) < question.IndexOf("id=\"P1\"", StringComparison.Ordinal));
        Assert.Contains("<source id=\"D1\" type=\"tool-result\"", model.Requests[1].Messages[^1].Content, StringComparison.Ordinal);

        Assert.Equal(["R1", "UG1", "R2"], events.OfType<ChatSourcesFound>().Single().ApplicationSources.Select(source => source.Id));
        Assert.Equal(["R2", "UG1"], answer.CitedApplicationSources.Select(source => source.Id));
        Assert.Equal("P1", Assert.Single(answer.Citations).Id);
        Assert.Equal(["R9"], answer.UnknownCitations);
        Assert.True(Assert.Single(host.Proposals).AfterUntrustedText);
    }

    [Fact]
    public async Task WithoutASearchTheSourcesComeBeforeTheLabelledQuestion()
    {
        var model = ScriptedChatModel.Says("ok");
        var chat = new ChatOrchestrator(model, new ChatOptions { SourceKinds = [Rows], Sources = new Provider(new ChatSourceEntry(Rows, "row")) });

        var events = await chat.AnswerAsync(new ChatTurnRequest("q")).ReadAsync();

        var messages = model.Requests[0].Messages;
        Assert.Contains("[R1]", messages[0].Content, StringComparison.Ordinal);
        Assert.StartsWith("Rows:\n\n<source id=\"R1\"", messages[^1].Content, StringComparison.Ordinal);
        Assert.EndsWith("\n\nQuestion: q", messages[^1].Content, StringComparison.Ordinal);
        Assert.Single(events.OfType<ChatSourcesFound>());
    }

    [Fact]
    public async Task ASourceThatDoesNotFitIsLeftOutAndCounted()
    {
        var chat = new ChatOrchestrator(ScriptedChatModel.Says("ok"), new ChatOptions
        {
            SourceKinds = [Rows],
            Sources = new Provider(new ChatSourceEntry(Rows, new string('x', 100_000)), new ChatSourceEntry(Rows, "small")),
        });

        var size = await chat.MeasurePromptAsync(new ChatTurnRequest("q"));

        Assert.Equal("small", Assert.Single(size.ApplicationSources).Entry.Text);
        Assert.Equal("R1", size.ApplicationSources[0].Id);
        Assert.Equal(1, size.OmittedApplicationSources);
    }

    [Fact]
    public async Task AKindThatIsNotRegisteredIsRefused()
    {
        var chat = new ChatOrchestrator(ScriptedChatModel.Says("ok"), new ChatOptions
        {
            SourceKinds = [Rows], Sources = new Provider(new ChatSourceEntry(Guide, "text")),
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => chat.MeasurePromptAsync(new ChatTurnRequest("q")));
    }

    [Theory]
    [InlineData("P", "row")]
    [InlineData("D", "row")]
    [InlineData("X", "database-row")]
    public void PrefixesAndTypesMustDiffer(string prefix, string type) =>
        Assert.Throws<ArgumentException>(() => new ChatOrchestrator(
            ScriptedChatModel.Says(), new ChatOptions { SourceKinds = [Rows, new ChatSourceKind(prefix, type)] }));

    [Fact]
    public void KindsMayShareAPrefixButNotAType()
    {
        _ = new ChatOrchestrator(ScriptedChatModel.Says(), new ChatOptions { SourceKinds = [Rows, new ChatSourceKind("R", "other-row")] });

        Assert.Throws<ArgumentException>(() => new ChatOrchestrator(
            ScriptedChatModel.Says(), new ChatOptions { SourceKinds = [Rows, new ChatSourceKind("S", "database-row")] }));
    }

    [Theory]
    [InlineData("", "row")]
    [InlineData("r", "row")]
    [InlineData("ABCDE", "row")]
    [InlineData("R|P", "row")]
    [InlineData("R", "passage")]
    [InlineData("R", "tool-result")]
    [InlineData("R", "a\"b")]
    public void AnInvalidKindIsRefused(string prefix, string type) => Assert.Throws<ArgumentException>(() => new ChatSourceKind(prefix, type));
}
