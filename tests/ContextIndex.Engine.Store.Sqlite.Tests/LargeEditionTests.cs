// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Globalization;
using ContextIndex.Engine.Testing;
using SQLitePCL;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>
/// The memory and the cancellation of a check over a large edition. <c>CONTEXTINDEX_TEST_EDITION_MB</c> sets another size of the
/// file, for a measurement by hand (docs/MEASUREMENTS.md).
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
            Environment.GetEnvironmentVariable("CONTEXTINDEX_TEST_EDITION_MB") ?? "100", CultureInfo.InvariantCulture);
        var path = _fixture.EditionPath("large");
        var clock = Stopwatch.StartNew();
        await using (var store = await _fixture.CreateStoreAsync("large source"))
        {
            await store.UpsertDocumentsAsync([.. Enumerable.Range(0, 64).Select(i => Large($"large {i}"))], Ct);
            // Vectors of 16 KiB fill the file: 32 MiB for every model.
            await EditionFixture.ExecuteAsync(
                store.DatabasePath,
                "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < @models) " +
                "INSERT INTO embeddings SELECT c.id, printf('large %05d', n.i), 4096, randomblob(16384) FROM chunks c CROSS JOIN n;",
                ("@models", (megabytes + 31) / 32));
            TestContext.Current.TestOutputHelper?.WriteLine($"Index written in {clock.Elapsed.TotalSeconds:F1} s.");
            clock.Restart();
            await store.SealSignedAsync(path, _fixture.Signing(), Ct);
            TestContext.Current.TestOutputHelper?.WriteLine($"Sealed, signed and checked in {clock.Elapsed.TotalSeconds:F1} s.");
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var size = new FileInfo(path).Length;
        Assert.True(size > (long)megabytes * Megabyte, $"The file has only {size:N0} bytes.");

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
        // Long before the end, also when the file is now in the cache of the system.
        cancelled.CancelAfter(elapsed / 20);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => EditionVerifier.VerifyAsync(path, [_fixture.Trusted], cancellationToken: cancelled.Token));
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
