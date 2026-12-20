// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Globalization;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using SQLitePCL;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>
/// The memory and the cancellation of a check over a large edition. <c>CONTEXTINDEX_TEST_EDITION_MB</c> sets another amount of text (the
/// file is about ten times larger because of the vectors), for a measurement by hand (docs/MEASUREMENTS.md).
/// </summary>
[RequiresNative("SQLite")]
[Collection(nameof(MemoryMeasurement))]
public sealed class LargeEditionTests : IAsyncDisposable
{
    private const int Megabyte = 1024 * 1024;
    private readonly EditionFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_memory_of_a_check_does_not_grow_with_the_file_and_it_can_be_cancelled()
    {
        var megabytes = int.Parse(
            Environment.GetEnvironmentVariable("CONTEXTINDEX_TEST_EDITION_MB") ?? "8", CultureInfo.InvariantCulture);
        var path = _fixture.EditionPath("large");
        var vector = new float[4096];
        Array.Fill(vector, 1);
        var clock = Stopwatch.StartNew();
        await using (var store = await _fixture.CreateStoreAsync("large source"))
        {
            for (var i = 0; i < megabytes; i++)
            {
                await store.UpsertDocumentsAsync([.. Enumerable.Range(0, 16).Select(part => Large($"{i}-{part}"))], Ct);
                var pending = (await store.GetPendingEmbeddingsPageAsync("c", "m2", null, 1_000, Ct)).Items;
                await store.StoreEmbeddingsAsync("c", "m2", [.. pending.Select(p => new ChunkEmbedding(p.ChunkId, vector))], Ct);
            }
            TestContext.Current.TestOutputHelper?.WriteLine($"Index written in {clock.Elapsed.TotalSeconds:F1} s.");
            clock.Restart();
            await store.SealSignedAsync(path, _fixture.Signing(), Ct);
            TestContext.Current.TestOutputHelper?.WriteLine($"Sealed, signed and checked in {clock.Elapsed.TotalSeconds:F1} s.");
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var size = new FileInfo(path).Length;
        Assert.True(size > 8L * megabytes * Megabyte, $"The file has only {size:N0} bytes.");

        var nativeBefore = raw.sqlite3_memory_used();
        raw.sqlite3_memory_highwater(1);
        var managedBefore = GC.GetTotalAllocatedBytes(precise: true);
        clock.Restart();
        var result = await EditionVerifier.VerifyAsync(path, [_fixture.Trusted], cancellationToken: Ct);
        var elapsed = clock.Elapsed;
        var managed = GC.GetTotalAllocatedBytes(precise: true) - managedBefore;
        var native = raw.sqlite3_memory_highwater(0) - nativeBefore;
        TestContext.Current.TestOutputHelper?.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{size / Megabyte:N0} MiB checked in {elapsed.TotalSeconds:F1} s; SQLite at most {native / 1024.0 / 1024:F1} MiB, " +
            $".NET allocated {managed / 1024.0 / 1024:F1} MiB in total."));
        Assert.True(result.IsValid, result.Detail);
        Assert.True(native < 32 * Megabyte, $"SQLite used {native:N0} bytes.");
        Assert.True(managed < 8 * Megabyte, $".NET allocated {managed:N0} bytes.");

        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cancelled.CancelAfter(elapsed / 4);
        clock.Restart();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => EditionVerifier.VerifyAsync(path, [_fixture.Trusted], cancellationToken: cancelled.Token));
        Assert.True(clock.Elapsed < elapsed * 0.9, $"Cancelled after {clock.Elapsed} of {elapsed}.");
    }

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    /// <summary>64 KiB of text in passages of 2 KiB, with words that differ.</summary>
    private static IndexDocument Large(string key)
    {
        var random = new Random(key.GetHashCode(StringComparison.Ordinal));
        var passages = Enumerable.Range(0, 32)
            .Select(_ => string.Create(2048, random, static (span, random) =>
            {
                for (var i = 0; i < span.Length; i++)
                {
                    span[i] = i % 8 == 7 ? ' ' : (char)('a' + random.Next(3));
                }
            }))
            .ToArray();
        return EditionFixture.Document(key, passages[0]) with
        {
            ContentHash = ContentHash.Compute(string.Concat(passages)),
            Chunks = [.. passages.Select((text, ordinal) => new DocumentChunk(ordinal, text))],
        };
    }
}
