// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Security.Cryptography;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Store.PostgreSql;
using ContextIndex.Engine.Store.Sqlite;
using ContextIndex.Engine.Stores;
using Npgsql;

namespace ContextIndex.Engine.EditionTool;

/// <summary>The commands <c>keygen</c>, <c>sign</c>, <c>export-postgres</c>, <c>verify</c> and <c>inspect</c>.</summary>
public sealed class EditionCommands(TextWriter output, TextWriter error, KeyFiles files)
{
    /// <summary>The command did what it was asked; for <c>verify</c>: the edition is valid.</summary>
    public const int Success = 0;

    /// <summary><c>verify</c>: the edition is not valid.</summary>
    public const int NotValid = 1;

    /// <summary>Wrong arguments, or a file that cannot be read or written.</summary>
    public const int Failed = 2;

    private const string Usage = """
        Signs and checks sealed editions of a ContextIndex Engine index.

          keygen  --key <new private key file> --public <new public key file> [--password-env <variable>]
          sign    --index <index file> --edition <new file> --key <private key file> --publisher <name> [--password-env <variable>]
          export-postgres
                  --connection-env <variable> [--schema <name>] --collection <id> [--collection ...] --edition <new file>
                  --key <private key file> --publisher <name> [--password-env <variable>] [--meta-key <key> ...]
          verify  --edition <file> --trust <name>=<public key file> [--trust ...] [--revoked <name>=<public key file> ...]
          inspect --edition <file>

        Key files are PEM text (ECDSA P-256). --password-env names the environment variable with the password of the private key, and
        --connection-env the one with the PostgreSQL connection string. A secret is never an argument, because other programs can see
        those. export-postgres only reads from PostgreSQL, so a user with SELECT on the schema is enough.
        Exit codes: 0 done or valid, 1 not valid, 2 wrong arguments or a file that cannot be used.
        """;

    /// <summary>Runs one command and returns the exit code.</summary>
    public async Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
    {
        try
        {
            switch (args.FirstOrDefault())
            {
                case "keygen":
                    return await KeygenAsync(Options.Parse(args, "--key", "--public", "--password-env"), cancellationToken);
                case "sign":
                    return await SignAsync(
                        Options.Parse(args, "--index", "--edition", "--key", "--publisher", "--password-env"), cancellationToken);
                case "export-postgres":
                    return await ExportPostgresAsync(
                        Options.Parse(
                            args, "--connection-env", "--schema", "--collection", "--edition", "--key", "--publisher", "--password-env",
                            "--meta-key"),
                        cancellationToken);
                case "verify":
                    return await VerifyAsync(Options.Parse(args, "--edition", "--trust", "--revoked"), cancellationToken);
                case "inspect":
                    return await InspectAsync(Options.Parse(args, "--edition"), cancellationToken);
                default:
                    await error.WriteLineAsync(Usage);
                    return Failed;
            }
        }
        catch (OperationCanceledException)
        {
            await error.WriteLineAsync("Cancelled.");
            return Failed;
        }
        catch (CryptographicException)
        {
            // Its text could say something about the key or the password.
            await error.WriteLineAsync("The private key cannot be used: it is no PEM file of a private key, or the password is wrong or missing.");
            return Failed;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException
            or StoreUnavailableException or StoreFailureException)
        {
            await error.WriteLineAsync(exception.Message);
            return Failed;
        }
    }

    private async Task<int> KeygenAsync(Options options, CancellationToken cancellationToken)
    {
        var privatePath = options.One("--key");
        var publicPath = options.One("--public");
        var password = Password(options);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = new EcdsaEditionSigner(key).PublicKey;
        var pem = password is null
            ? key.ExportPkcs8PrivateKeyPem()
            : key.ExportEncryptedPkcs8PrivateKeyPem(
                password, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, iterationCount: 600_000));
        await files.CreateAsync(privatePath, pem, isPrivate: true, cancellationToken);
        await files.CreateAsync(publicPath, publicKey.ToPem(), isPrivate: false, cancellationToken);
        await output.WriteLineAsync($"Key id: {publicKey.KeyId}");
        await error.WriteLineAsync(
            "WARNING: whoever has the private key file can publish under your name. Keep it off shared folders, backups you do not control " +
            "and version control. For a real publisher a key in a vault or on a smart card is safer (IEditionSigner).");
        if (password is null)
        {
            await error.WriteLineAsync("WARNING: the private key file has no password (--password-env).");
        }
        if (OperatingSystem.IsWindows())
        {
            await error.WriteLineAsync("WARNING: the private key file has the access rights of its folder. Check who may read that folder.");
        }
        return Success;
    }

    private async Task<int> SignAsync(Options options, CancellationToken cancellationToken)
    {
        using var key = ECDsa.Create();
        var signing = await LoadSigningAsync(key, options, cancellationToken);
        var edition = options.One("--edition");
        await using (var store = new SqliteIndexStore(options.One("--index")))
        {
            // Read-only: signing never changes or upgrades the index.
            await store.OpenAsync(StoreOpenMode.ReadOnly, StoreUpgradePolicy.NoUpgrades, cancellationToken);
            await store.SealSignedAsync(edition, signing, cancellationToken);
        }
        await output.WriteLineAsync($"Signed with the key {signing.Signer.PublicKey.KeyId}.");
        return Success;
    }

    private async Task<int> ExportPostgresAsync(Options options, CancellationToken cancellationToken)
    {
        var connection = files.Environment(options.One("--connection-env")) is { Length: > 0 } value
            ? value
            : throw new ArgumentException("The environment variable of --connection-env is not set.");
        var schema = options.All("--schema").SingleOrDefault() ?? PostgreSqlIndexStore.DefaultSchema;
        var collections = options.All("--collection").ToArray();
        if (collections.Length == 0)
        {
            throw new ArgumentException("export-postgres needs at least one --collection.");
        }
        var edition = Path.GetFullPath(options.One("--edition"));
        using var key = ECDsa.Create();
        var signing = await LoadSigningAsync(key, options, cancellationToken);

        NpgsqlDataSource source;
        try
        {
            source = NpgsqlDataSource.Create(connection);
        }
        catch (ArgumentException)
        {
            // Its text could repeat a part of the connection string.
            throw new ArgumentException("The connection string of --connection-env cannot be read.");
        }
        // The SQLite index between the two: beside the edition, so the text stays in a folder the user chose.
        var copy = edition + "." + Guid.NewGuid().ToString("N") + ".export";
        try
        {
            await using (source)
            await using (var postgres = new PostgreSqlIndexStore(source, schema))
            await using (var sqlite = new SqliteIndexStore(copy))
            {
                await postgres.OpenAsync(StoreOpenMode.ReadOnly, StoreUpgradePolicy.NoUpgrades, cancellationToken);
                await sqlite.OpenAsync(cancellationToken: cancellationToken);
                await CollectionCopy.CopyAsync(postgres, sqlite, collections, options.All("--meta-key").ToArray(), cancellationToken);
                await sqlite.SealSignedAsync(edition, signing, cancellationToken);
            }
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            {
                File.Delete(copy + suffix);
            }
        }
        await output.WriteLineAsync($"Signed with the key {signing.Signer.PublicKey.KeyId}.");
        return Success;
    }

    private async Task<EditionSigningOptions> LoadSigningAsync(ECDsa key, Options options, CancellationToken cancellationToken)
    {
        var pem = await files.ReadAsync(options.One("--key"), cancellationToken);
        try
        {
            if (Password(options) is { } password)
            {
                key.ImportFromEncryptedPem(pem, password);
            }
            else
            {
                key.ImportFromPem(pem);
            }
        }
        catch (ArgumentException)
        {
            throw new CryptographicException();
        }
        return new EditionSigningOptions(options.One("--publisher"), new EcdsaEditionSigner(key));
    }

    private async Task<int> VerifyAsync(Options options, CancellationToken cancellationToken)
    {
        var edition = options.One("--edition");
        List<TrustedEditionKey> trusted = [];
        foreach (var (name, isRevoked) in new[] { ("--trust", false), ("--revoked", true) })
        {
            foreach (var value in options.All(name))
            {
                var parts = value.Split('=', 2);
                if (parts.Length != 2)
                {
                    throw new ArgumentException($"{name} needs the form <name>=<public key file>.");
                }
                var key = EditionPublicKey.FromPem(await files.ReadAsync(parts[1], cancellationToken));
                trusted.Add(new TrustedEditionKey(key, parts[0]) { IsRevoked = isRevoked });
            }
        }
        if (trusted.Count == 0)
        {
            throw new ArgumentException("verify needs at least one --trust: without a key from you nothing can be proven.");
        }
        var result = await EditionVerifier.VerifyAsync(edition, trusted, cancellationToken: cancellationToken);
        await output.WriteLineAsync($"Status: {result.Status}");
        if (result.Detail is not null)
        {
            await output.WriteLineAsync($"Reason: {result.Detail}");
        }
        if (result.IsValid)
        {
            await output.WriteLineAsync($"Publisher: {result.Publisher}");
            await WriteAsync(result.Manifest!);
        }
        return result.IsValid ? Success : NotValid;
    }

    private async Task<int> InspectAsync(Options options, CancellationToken cancellationToken)
    {
        // Without trusted keys the check ends after the manifest, so this is also fast for a large file.
        var result = await EditionVerifier.VerifyAsync(options.One("--edition"), [], cancellationToken: cancellationToken);
        if (result.Manifest is not { } manifest)
        {
            await output.WriteLineAsync($"No manifest. Status: {result.Status}. {result.Detail}");
            return Success;
        }
        await output.WriteLineAsync("NOT CHECKED. This is what the file says about itself; use verify to check it.");
        await output.WriteLineAsync($"Claimed publisher: {manifest.Publisher}");
        await WriteAsync(manifest);
        return Success;
    }

    private async Task WriteAsync(EditionManifest manifest)
    {
        await output.WriteLineAsync($"Key id: {manifest.KeyId}");
        await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Signed at: {manifest.CreatedAt:yyyy-MM-dd HH:mm:ss} UTC"));
        await output.WriteLineAsync($"Engine {manifest.EngineVersion}, schema {manifest.SchemaVersion}, {manifest.Algorithm}");
        foreach (var collection in manifest.Collections)
        {
            await output.WriteLineAsync($"Collection {collection.Id}: {collection.Documents} documents, {collection.Passages} passages");
        }
        await output.WriteLineAsync($"Vectors: {manifest.Vectors}");
        await output.WriteLineAsync($"Content hash: {manifest.ContentHash}");
        foreach (var model in manifest.EmbeddingModels ?? [])
        {
            await output.WriteLineAsync(Printable($"Embedding model {model.Id}: {model.Vectors} vectors of {model.Dimensions} dimensions"));
        }
        foreach (var part in manifest.Parts ?? [])
        {
            await output.WriteLineAsync(Printable($"Part {part.Role}: {part.SizeBytes} bytes, {part.Sha256}"));
        }
    }

    /// <summary>One line without control characters: inspect prints what nobody has checked.</summary>
    private static string Printable(string line) => string.Concat(line.Select(c => char.IsControl(c) ? '?' : c));

    private string? Password(Options options)
    {
        if (options.All("--password-env").SingleOrDefault() is not { } variable)
        {
            return null;
        }
        return files.Environment(variable) is { Length: > 0 } password
            ? password
            : throw new ArgumentException("The environment variable of --password-env is not set.");
    }

    private sealed class Options
    {
        private readonly List<(string Name, string Value)> _values = [];

        public static Options Parse(string[] args, params string[] allowed)
        {
            var options = new Options();
            for (var i = 1; i < args.Length; i += 2)
            {
                if (!allowed.Contains(args[i]) || i + 1 == args.Length)
                {
                    throw new ArgumentException($"Unknown option or missing value. {args[0]} knows {string.Join(", ", allowed)}.");
                }
                options._values.Add((args[i], args[i + 1]));
            }
            return options;
        }

        public IEnumerable<string> All(string name) => _values.Where(option => option.Name == name).Select(option => option.Value);

        public string One(string name) => All(name).ToArray() is [{ Length: > 0 } value]
            ? value
            : throw new ArgumentException($"{name} is needed exactly once.");
    }
}
