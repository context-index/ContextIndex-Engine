// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>SQLite stores whose keyword index is in memory, and which use the other options too.</summary>
public sealed class MemoryKeywordSqliteStoreFactory : IMemoryKeywordStoreFactory
{
    public SqliteStoreFactory Files { get; } = new();

    public IndexStoreBase Create(string storage) => new SqliteIndexStore(Files.PathOf(storage))
    {
        KeywordIndex = SqliteKeywordIndexLocation.Memory, SecureDelete = true, TrustedSchema = false,
    };

    public ValueTask<bool> MarkSchemaOutdatedAsync(string storage, CancellationToken cancellationToken) =>
        Files.MarkSchemaOutdatedAsync(storage, cancellationToken);

    public ValueTask DisposeAsync() => Files.DisposeAsync();
}

[RequiresNative("SQLite")]
public sealed class MemoryKeywordSqliteRequiredContractTests : RequiredStoreContractTests<MemoryKeywordSqliteStoreFactory>;

[RequiresNative("SQLite")]
[Collection(nameof(MemoryMeasurement))]
public sealed class MemoryKeywordSqliteOptionalContractTests : OptionalStoreContractTests<MemoryKeywordSqliteStoreFactory>;

[RequiresNative("SQLite")]
public sealed class MemoryKeywordSqliteHybridSearchTests : HybridSearchTests<MemoryKeywordSqliteStoreFactory>;

/// <summary>Everything protected and the keyword index in memory: what a host uses that wants nothing readable in the file.</summary>
[RequiresNative("SQLite")]
public sealed class FullyProtectedSqliteRequiredContractTests : RequiredStoreContractTests<FullyProtectedStoreFactory<MemoryKeywordSqliteStoreFactory>>;

[RequiresNative("SQLite")]
[Collection(nameof(MemoryMeasurement))]
public sealed class FullyProtectedSqliteOptionalContractTests : OptionalStoreContractTests<FullyProtectedStoreFactory<MemoryKeywordSqliteStoreFactory>>;

[RequiresNative("SQLite")]
public sealed class FullyProtectedSqliteHybridSearchTests : HybridSearchTests<FullyProtectedStoreFactory<MemoryKeywordSqliteStoreFactory>>;

[RequiresNative("SQLite")]
public sealed class FullyProtectedSqliteIndexPipelineTests : IndexPipelineTests<FullyProtectedStoreFactory<MemoryKeywordSqliteStoreFactory>>;

[RequiresNative("SQLite")]
public sealed class FullyProtectedSqliteRebuildTests : RebuildTests<FullyProtectedStoreFactory<MemoryKeywordSqliteStoreFactory>>;

/// <summary><see cref="SqliteIndexStore.KeywordIndex"/> in memory.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteMemoryKeywordTests : StoreTestBase<MemoryKeywordSqliteStoreFactory>
{
    private static readonly string[] Words = ["amber", "birch", "cedar", "dune", "ember", "fjord", "grove", "haze"];

    [Fact]
    public async Task Hits_order_and_scores_are_those_of_an_index_in_the_file()
    {
        await using var inFile = Factory.Files.Create("file");
        await inFile.OpenAsync(cancellationToken: Ct);
        var inMemory = await OpenStoreAsync();
        await using var isProtected = Protect("protected");
        await isProtected.OpenAsync(cancellationToken: Ct);
        IndexStoreBase[] stores = [inFile, inMemory, isProtected];

        // Written, changed and deleted between the searches: the statistics of the ranking must follow too.
        foreach (var step in Enumerable.Range(0, 4))
        {
            foreach (var store in stores)
            {
                await store.UpsertDocumentsAsync([.. Enumerable.Range(step * 40, 60).Select(i => RandomDocument(i, step))], Ct);
                await store.DeleteDocumentsAsync(CollectionA, SourceA, [.. Enumerable.Range(step * 40, 10).Select(i => $"doc {i}")], Ct);
            }
            foreach (var filter in new SearchFilter[]
            {
                new([CollectionA]), new([CollectionA, "missing"]) { SourceIds = [SourceA] }, new([CollectionA]) { Kinds = ["even"] },
                new([CollectionA]) { Languages = ["de"], Kinds = ["odd", "even"] }, new([CollectionA]) { SourceIds = [Guid.NewGuid()] },
            })
            {
                foreach (var leaveOut in new[] { false, true })
                {
                    var query = new KeywordQuery("amber fjord", ["amber", "fjord", "haze"], filter) { Limit = 25, LeaveOutCommonTerms = leaveOut };
                    var expected = await inFile.KeywordSearchAsync(query, Ct);
                    Assert.Equal(expected, await inMemory.KeywordSearchAsync(query, Ct));
                    Assert.Equal(expected, await isProtected.KeywordSearchAsync(query, Ct));
                }
            }
        }
        Assert.NotEmpty(await inFile.KeywordSearchAsync(new KeywordQuery("amber", ["amber"], new SearchFilter([CollectionA])), Ct));
    }

    [Fact]
    public async Task The_index_is_there_after_the_next_open_and_follows_other_stores()
    {
        await using (var first = Factory.Create("shared"))
        {
            await first.OpenAsync(cancellationToken: Ct);
            await WriteAsync(first, Doc("a", "amber"), Doc("b", "birch"));
        }
        var store = await OpenStoreAsync("shared");
        Assert.Equal(["a"], await KeysAsync(store, "amber"));
        await using var other = Factory.Create("shared");
        await other.OpenAsync(cancellationToken: Ct);
        await WriteAsync(other, Doc("c", "amber cedar"));
        Assert.Equal(["a", "c"], (await KeysAsync(store, "amber")).Order());
        await other.DeleteDocumentsAsync(CollectionA, SourceA, ["a"], Ct);
        await WriteAsync(other, Doc("b", "dune"));
        Assert.Equal(["c"], await KeysAsync(store, "amber"));
        Assert.Empty(await KeysAsync(store, "birch"));
        Assert.Equal(["b"], await KeysAsync(store, "dune"));
        await other.DeleteCollectionAsync(CollectionA, Ct);
        Assert.Empty(await KeysAsync(store, "amber"));
    }

    [Fact]
    public async Task A_snapshot_finds_its_own_state_before_and_after_later_writes()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", "amber"));
        await using var early = await store.BeginReadSnapshotAsync(CollectionA, Ct);
        await WriteAsync(store, Doc("b", "amber"));
        await store.DeleteDocumentsAsync(CollectionA, SourceA, ["a"], Ct);
        await using var late = await store.BeginReadSnapshotAsync(CollectionA, Ct);
        // The live index has not seen the writes yet, then it has: both snapshots answer the same.
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(["a"], await KeysAsync(early.Reader, "amber"));
            Assert.Equal(["b"], await KeysAsync(late.Reader, "amber"));
            Assert.Equal(["b"], await KeysAsync(store, "amber"));
        }
    }

    [Fact]
    public async Task Searches_and_writes_at_the_same_time_are_consistent()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("fixed", "amber"));
        var writer = Task.Run(async () =>
        {
            for (var i = 0; i < 40; i++)
            {
                await WriteAsync(store, Doc("moving", $"birch {i}"));
            }
        }, Ct);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            while (!writer.IsCompleted)
            {
                Assert.Equal(["fixed"], await KeysAsync(store, "amber"));
                Assert.InRange((await KeysAsync(store, "birch")).Count, 0, 1);
            }
        }, Ct)));
        await writer;
        Assert.Equal(["moving"], await KeysAsync(store, "39"));
    }

    [Fact]
    public async Task A_cancelled_update_leaves_an_index_that_the_next_search_completes()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", "amber"));
        Assert.Equal(["a"], await KeysAsync(store, "amber"));
        await WriteAsync(store, [.. Enumerable.Range(0, 300).Select(i => Doc($"n {i}", "amber"))]);
        using var cancelled = new CancellationTokenSource(TimeSpan.FromMilliseconds(1));
        try
        {
            await store.KeywordSearchAsync(new KeywordQuery("amber", ["amber"], new SearchFilter([CollectionA])), cancelled.Token);
        }
        catch (OperationCanceledException)
        {
        }
        var all = await store.KeywordSearchAsync(new KeywordQuery("amber", ["amber"], new SearchFilter([CollectionA])) { Limit = 1_000 }, Ct);
        Assert.Equal(301, all.Count);
    }

    [Fact]
    public async Task The_file_has_no_table_for_words_and_opens_only_with_the_same_setting()
    {
        await using (var store = Factory.Create("memory"))
        {
            await store.OpenAsync(cancellationToken: Ct);
            await WriteAsync(store, Doc("a", "amber"));
        }
        Assert.Equal(0, await ScalarAsync("memory", "SELECT count(*) FROM sqlite_master WHERE name LIKE 'chunks_fts%'"));
        foreach (var mode in Enum.GetValues<StoreOpenMode>())
        {
            await using var wrong = Factory.Files.Create("memory");
            Assert.Equal(EngineMessageCodes.StoreKeywordIndexMismatch, await OpenErrorAsync(wrong, mode));
        }

        await using (var store = Factory.Files.Create("file"))
        {
            await store.OpenAsync(cancellationToken: Ct);
            await WriteAsync(store, Doc("a", "amber"));
        }
        await using (var wrong = Factory.Create("file"))
        {
            Assert.Equal(EngineMessageCodes.StoreKeywordIndexMismatch, await OpenErrorAsync(wrong, StoreOpenMode.ReadWrite));
        }
        // Read-only nothing is written: the index is built beside the one of the file.
        await using var reader = Factory.Create("file");
        await reader.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
        Assert.Equal(["a"], await KeysAsync(reader, "amber"));
        Assert.Equal(1, await ScalarAsync("file", "SELECT count(*) FROM sqlite_master WHERE name = 'chunks_fts'"));
    }

    [Fact]
    public async Task An_index_without_passages_changes_its_place()
    {
        await using (var store = Factory.Files.Create("empty"))
        {
            await store.OpenAsync(cancellationToken: Ct);
            await WriteAsync(store, Doc("a", "quokkalumen"));
            await store.DeleteCollectionAsync(CollectionA, Ct);
        }
        await using (var strict = Factory.Create("empty"))
        {
            var error = await Assert.ThrowsAsync<StoreUnavailableException>(async () =>
                await strict.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.NoUpgrades, Ct));
            Assert.Equal(EngineMessageCodes.StoreKeywordIndexMismatch, error.ErrorCode);
        }
        await using (var store = Factory.Create("empty"))
        {
            await store.OpenAsync(cancellationToken: Ct);
        }
        SqliteConnection.ClearAllPools();
        Assert.False(FileText.Contains(Factory.Files.PathOf("empty"), "quokkalumen"));
        await using var back = Factory.Files.Create("empty");
        await back.OpenAsync(cancellationToken: Ct);
        await WriteAsync(back, Doc("a", "amber"));
        Assert.Equal(["a"], await KeysAsync(back, "amber"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_sealed_edition_has_no_words_either_and_is_searched_from_memory(bool signed)
    {
        await using var store = (SqliteIndexStore)Factory.Create("work");
        await store.OpenAsync(cancellationToken: Ct);
        await WriteAsync(store, Doc("a", "amber"));
        var edition = Factory.Files.PathOf("edition");
        if (signed)
        {
            using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
            var signer = new EcdsaEditionSigner(key);
            await store.SealSignedAsync(edition, new EditionSigningOptions("Example", signer), Ct);
            Assert.True((await EditionVerifier.VerifyAsync(edition, [new TrustedEditionKey(signer.PublicKey, "Example")], cancellationToken: Ct)).IsValid);
        }
        else
        {
            await store.SealAsync(edition, Ct);
        }
        await using var reader = Factory.Create("edition");
        Assert.True((await reader.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct)).IsSealed);
        Assert.Equal(["a"], await KeysAsync(reader, "amber"));
        await using var fromStream = new SqliteIndexStore(_ => ValueTask.FromResult<Stream>(File.OpenRead(edition)))
        {
            KeywordIndex = SqliteKeywordIndexLocation.Memory,
        };
        await fromStream.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
        Assert.Equal(["a"], await KeysAsync(fromStream, "amber"));
        await using var snapshot = await fromStream.BeginReadSnapshotAsync(CollectionA, Ct);
        Assert.Equal(["a"], await KeysAsync(snapshot.Reader, "amber"));
    }

    [Fact]
    public async Task Another_key_is_reported_as_one_before_the_index_is_built()
    {
        await using (var store = Protect("keyed"))
        {
            await store.OpenAsync(cancellationToken: Ct);
            await WriteAsync(store, Doc("a", "amber"));
        }
        using var otherCodec = new AesGcmStoreValueCodec(ProtectedStoreFactory<MemoryKeywordSqliteStoreFactory>.OtherKey);
        await using var other = new ValueProtectingIndexStore(Factory.Create("keyed"), otherCodec);
        Assert.Equal(EngineMessageCodes.StoreKeyMismatch, await OpenErrorAsync(other, StoreOpenMode.ReadWrite));
        // Also through a decorator between the two.
        using var codec = new AesGcmStoreValueCodec(ProtectedStoreFactory<MemoryKeywordSqliteStoreFactory>.TestKey);
        await using var between = new ValueProtectingIndexStore(new CallCountingIndexStore(Factory.Create("keyed")), codec);
        await between.OpenAsync(cancellationToken: Ct);
        Assert.Equal(["a"], await KeysAsync(between, "amber"));
    }

    [Fact]
    public async Task A_damaged_passage_fails_the_open_with_a_code()
    {
        await using (var store = Protect("damaged"))
        {
            await store.OpenAsync(cancellationToken: Ct);
            await WriteAsync(store, Doc("a", "amber"));
        }
        await EditionFixture.ExecuteAsync(Factory.Files.PathOf("damaged"), "UPDATE chunks SET text = 'amber';");
        await using var reader = Protect("damaged");
        Assert.Equal(EngineMessageCodes.StoreValueUnreadable, await OpenErrorAsync(reader, StoreOpenMode.ReadWrite));
    }

    private readonly AesGcmStoreValueCodec _codec = new(ProtectedStoreFactory<MemoryKeywordSqliteStoreFactory>.TestKey);

    private ValueProtectingIndexStore Protect(string storage) => new(Factory.Create(storage), _codec);

    private static IndexDocument RandomDocument(int number, int step)
    {
        var random = new Random(number * 31 + step);
        string Text() => string.Join(' ', Enumerable.Range(0, random.Next(3, 30)).Select(_ => Words[random.Next(random.Next(1, Words.Length + 1))]));
        return Doc($"doc {number}", [Text(), Text()], language: number % 3 == 0 ? "de" : "en") with { Kind = number % 2 == 0 ? "even" : "odd" };
    }

    private static async Task<List<string>> KeysAsync(IndexStoreBase store, string word) =>
        [.. (await store.KeywordSearchAsync(new KeywordQuery(word, [word], new SearchFilter([CollectionA])), Ct)).Select(hit => hit.DocumentKey)];

    private static async Task<string> OpenErrorAsync(IndexStoreBase store, StoreOpenMode mode) =>
        (await Assert.ThrowsAsync<StoreUnavailableException>(async () => await store.OpenAsync(mode, cancellationToken: Ct))).ErrorCode;

    private async Task<long> ScalarAsync(string storage, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={Factory.Files.PathOf(storage)};Pooling=False");
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }
}
