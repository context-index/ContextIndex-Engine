// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Store.Sqlite;
using Microsoft.Data.Sqlite;
using OldFormatFixtures;

// sqlite <file> [plain|memory|protected]   or   postgres <schema>  (connection string in CONTEXTINDEX_TEST_POSTGRES)
if (args is ["sqlite", var path, .. var rest])
{
    var variant = rest is [var named] ? named : "plain";
    File.Delete(path);
    await using (var store = Open(path, variant))
    {
        await store.OpenAsync();
        await Content.FillAsync(store);
    }
#if FACTS
    // Conversations exist since preview.5; they share the file.
    await using (var conversations = new SqliteConversationStore(path, "fixture-user"))
    {
        await conversations.AppendAsync("c1", new("Where is the order form?", "In the second folder.") { FinishedAt = Content.Time });
        await conversations.AppendAsync("c1", new("And the invoice?", "Beside it.") { FinishedAt = Content.Time.AddMinutes(1) });
    }
#endif
    SqliteConnection.ClearAllPools();
    Console.WriteLine($"{path}: {new FileInfo(path).Length} bytes, side files: {File.Exists(path + "-wal")}");
    return 0;
}
#if !SOURCES
if (args is ["postgres", var schema])
{
    await PostgreSqlFixture.FillAsync(schema);
    return 0;
}
#endif
Console.Error.WriteLine("usage: sqlite <file> [plain|memory|protected] | postgres <schema>");
return 1;

static IndexStoreBase Open(string path, string variant)
{
#if OPTIONS_OF_PREVIEW6
    if (variant == "memory")
    {
        return new SqliteIndexStore(path) { KeywordIndex = SqliteKeywordIndexLocation.Memory };
    }
    if (variant == "protected")
    {
        // A key of the tests, not a secret: the bytes 0 to 31.
        var codec = new AesGcmStoreValueCodec(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray());
        return new ValueProtectingIndexStore(new SqliteIndexStore(path), codec);
    }
#endif
    return variant == "plain" ? new SqliteIndexStore(path) : throw new ArgumentException("This engine has no such variant.");
}
