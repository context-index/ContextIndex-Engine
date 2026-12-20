// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Security.Cryptography;
using ContextIndex.Engine;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Store.Sqlite;

namespace ContextIndex.Samples.SignedEdition;

/// <summary>A publisher signs an index as one file; a reader checks who published it, searches it, and notices a changed copy.</summary>
public static class SignedEditionSample
{
    private static readonly Guid SourceId = Guid.Parse("0c8d7f52-41f5-4c43-a3c5-9d5f6b1e7a20");

    /// <summary>Runs the sample.</summary>
    public static async Task<int> RunAsync(TextWriter output, CancellationToken cancellationToken = default)
    {
        var work = Path.Combine(Path.GetTempPath(), "contextindex-sample-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            // ---- The publisher. This key exists only while the sample runs; a real one stays in a vault or on a smart card.
            using var privateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var signer = new EcdsaEditionSigner(privateKey);
            var edition = Path.Combine(work, "rivers.edition");
            await using (var store = new SqliteIndexStore(Path.Combine(work, "index.db")))
            {
                await IndexBuilder.Create("rivers")
                    .AddSource(FileSource.Create(SourceId, Path.Combine(AppContext.BaseDirectory, "SignedEdition-data"), ScanPolicy.Documents))
                    .UseStore(store)
                    .BuildAsync(cancellationToken: cancellationToken);
                await store.SealSignedAsync(edition, new EditionSigningOptions("Example University Press", signer), cancellationToken);
            }

            // ---- The reader. The public key comes with the application or from the publisher's site, never from the edition.
            TrustedEditionKey[] trusted =
                [new TrustedEditionKey(EditionPublicKey.FromPem(signer.PublicKey.ToPem()), "Example University Press")];
            var result = await EditionVerifier.VerifyAsync(edition, trusted, cancellationToken: cancellationToken);
            await output.WriteLineAsync($"The edition: {result.Status}, published by {result.Publisher}");
            if (result.IsValid)
            {
                await using var engine = await EngineBuilder.Create()
                    .UseStore(new SqliteIndexStore(edition), StoreOpenMode.ReadOnly).OpenAsync(cancellationToken);
                var found = await engine.SearchAsync(new SearchQuery("source of the Danube", ["rivers"]), cancellationToken);
                await output.WriteLineAsync($"Found in: {found.Hits[0].Citation.Passage.DocumentKey}");
            }

            // ---- Somebody changes one word and passes the file on.
            var copy = Path.Combine(work, "changed.edition");
            var bytes = await File.ReadAllBytesAsync(edition, cancellationToken);
            "Alpen"u8.CopyTo(bytes.AsSpan(bytes.AsSpan().IndexOf("Black Forest"u8)));
            await File.WriteAllBytesAsync(copy, bytes, cancellationToken);
            var changed = await EditionVerifier.VerifyAsync(copy, trusted, cancellationToken: cancellationToken);
            await output.WriteLineAsync($"The changed copy: {changed.Status}");
            return result.IsValid && !changed.IsValid ? 0 : 1;
        }
        finally
        {
            TryDelete(work);
        }
    }

    private static void TryDelete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A file that is still open is left to the temporary folder cleanup.
        }
    }
}
