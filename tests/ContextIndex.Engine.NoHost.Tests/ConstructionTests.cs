// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.CompilerServices;
using ContextIndex.Engine.Analyzers.Code;
using ContextIndex.Engine.Analyzers.Documents;
using ContextIndex.Engine.Analyzers.Pdf;
using ContextIndex.Engine.Chat;
using ContextIndex.Engine.Chat.LlamaCpp;
using ContextIndex.Engine.Chat.OpenAICompatible;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Embeddings.Onnx;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Models;
using ContextIndex.Engine.Scheduling;
using ContextIndex.Engine.Store.PostgreSql;
using ContextIndex.Engine.Store.Sqlite;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.WebSearch;
using Npgsql;

namespace ContextIndex.Engine.NoHost.Tests;

/// <summary>
/// The main objects of every package except Hosting, made with <c>new</c> or a static factory: no service container, no generic host. No
/// model, native library, server or network is needed.
/// </summary>
public sealed class ConstructionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("contextindex-nohost-").FullName;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // A file that is still open is left to the temporary folder cleanup.
        }
    }

    /// <summary>Abstractions, Engine, Store.Sqlite, the three analyzer packages, Scheduling and Chat in one application.</summary>
    [Fact(Timeout = 120_000)]
    public async Task An_index_is_built_by_the_scheduler_searched_and_asked()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var files = Directory.CreateDirectory(Path.Combine(_folder, "files")).FullName;
        await File.WriteAllTextAsync(Path.Combine(files, "travel.md"), "# Travel\n\nThe travel budget is 4200 francs.", cancellation);
        await File.WriteAllTextAsync(Path.Combine(files, "Invoice.cs"), "public sealed class Invoice { public int Surcharge() => 7; }", cancellation);

        await using var engine = await EngineBuilder.Create()
            .UseStore(new SqliteIndexStore(Path.Combine(_folder, "index.db")))
            .AddAnalyzers(DocumentAnalyzers.Create())
            .AddAnalyzers(CodeAnalyzers.Create())
            .AddAnalyzers(PdfAnalyzers.Create())
            .OpenAsync(cancellation);
        engine.SetCollection(new CollectionSpec("files", [FileSource.Create(Guid.NewGuid(), files, ScanPolicy.Code)]));

        var events = new RecordingEventSink();
        var scheduler = new RunScheduler(new EngineRunExecutor(engine), new SchedulerOptions { Events = events });
        var collection = new CollectionRef("files");
        scheduler.SetSchedule(new CollectionSchedule(collection));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var running = scheduler.RunAsync(stop.Token);
        scheduler.RequestRun(collection);
        while (!events.Events.OfType<RunEnded>().Any())
        {
            await Task.Delay(20, cancellation);
        }
        await stop.CancelAsync();
        await running;
        Assert.Equal(RunOutcome.Completed, events.Events.OfType<RunEnded>().First().Outcome);

        var hits = await engine.SearchAsync(new SearchQuery("Surcharge", ["files"], SearchMode.Keyword), cancellation);
        Assert.Equal("Invoice.cs", Assert.Single(hits.Hits).Citation.Passage.DocumentKey.ToString());

        var chat = new ChatOrchestrator(new CitingModel(), new ChatOptions { Retriever = new EngineChatRetriever(engine) });
        ChatAnswer? answer = null;
        await foreach (var update in chat.AnswerAsync(
            new ChatTurnRequest("travel budget") { Search = new ChatSearchScope(["files"]) }, cancellation))
        {
            answer = (update as ChatTurnCompleted)?.Answer ?? answer;
        }
        Assert.NotNull(answer);
        Assert.NotEmpty(answer.Citations);
    }

    [Fact]
    public async Task Testing_the_in_memory_store()
    {
        await using var engine = await EngineBuilder.Create().UseStore(new InMemoryIndexStore()).OpenAsync(Cancellation);
        Assert.NotNull(engine);
    }

    [Fact]
    public async Task Store_PostgreSql_without_a_server()
    {
        await using var source = NpgsqlDataSource.Create("Host=localhost;Database=none");
        await using var store = new PostgreSqlIndexStore(source);
        Assert.NotNull(store);
        Assert.NotNull(new PostgreSqlRunJournal(source));
        Assert.NotNull(new PostgreSqlWriteLease(source));
    }

    [Fact]
    public async Task Models_an_installer_on_an_empty_folder()
    {
        var installer = await ModelInstaller.OpenAsync(new ModelInstallerOptions { ModelsFolder = Path.Combine(_folder, "models") }, Cancellation);
        Assert.Equal(ModelState.Missing, (await installer.GetSearchModelStatusAsync(cancellationToken: Cancellation)).State);
        using var http = new HttpClient();
        Assert.NotNull(new HuggingFaceClient(http));
    }

    [Fact]
    public async Task Embeddings_Onnx_reports_the_missing_model()
    {
        await using var embedder = new OnnxEmbeddingProvider(OnnxEmbeddingModels.Find("multilingual-e5-small")!, new FolderModelSource(_folder));
        Assert.False(embedder.IsLoaded);
        var failure = await Assert.ThrowsAsync<EmbeddingException>(() => embedder.LoadAsync(Cancellation));
        Assert.Equal(EngineMessageCodes.EmbeddingModelMissing, failure.ErrorCode);
    }

    [Fact]
    public async Task Chat_LlamaCpp_reports_the_missing_model()
    {
        var failure = await Assert.ThrowsAsync<ChatFailureException>(
            () => LlamaCppChatModel.OpenAsync(new LlamaCppModelOptions(Path.Combine(_folder, "none.gguf")), Cancellation));
        Assert.Equal(EngineMessageCodes.ChatModelNotFound, failure.ErrorCode);
    }

    [Fact]
    public void Chat_OpenAICompatible_without_a_request()
    {
        using var model = new OpenAICompatibleChatModel(new OpenAICompatibleChatOptions(new Uri("https://llm.example/v1"), "model", 8000));
        using var ollama = new OllamaChatModel(new OllamaChatOptions(new Uri("http://localhost:11434"), "model", 8000));
        Assert.Equal(model.Info, ollama.Info);
    }

    [Fact]
    public void WebSearch_without_a_request()
    {
        const string userAgent = "ContextIndexEngineTests/1.0";
        using var provider = new SearxngSearchProvider(new SearxngOptions(new Uri("https://search.example"), userAgent));
        using var fetcher = new WebPageFetcher(new WebPageFetcherOptions(userAgent));
        Assert.NotNull(new WebSearchService(provider, fetcher));
    }

    /// <summary>Cites the first passage it was given.</summary>
    private sealed class CitingModel : IChatModel
    {
        public ChatModelInfo Info { get; } = new(8000);

        public int CountTokens(string text) => (text.Length + 3) / 4;

        public async IAsyncEnumerable<ChatModelUpdate> GenerateAsync(
            ChatModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new ChatModelText("4200 francs [P1].");
        }
    }
}
