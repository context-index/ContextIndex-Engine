// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using System.Text.Json;

namespace ContextIndex.Engine.Models;

// Partial downloads: where they lie, what is known about them and taking over one of the application.
public sealed partial class ModelInstaller
{
    /// <summary>
    /// Installs or repairs a model the application describes, from any source: also one that is not in the catalog, for example to continue
    /// a download from <see cref="PartialModelDownload.Manifest"/>. Otherwise like <see cref="InstallAsync"/>. The manifest must not
    /// contradict the catalog.
    /// </summary>
    /// <exception cref="ModelException">The installation failed. What was installed before is unchanged.</exception>
    /// <exception cref="OperationCanceledException">It was cancelled. What was installed before is unchanged.</exception>
    public ValueTask<ModelInstallResult> InstallManifestAsync(
        ModelManifest manifest, IModelSource source, IProgress<ModelInstallProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(source);
        return InstallModelAsync(manifest, source, progress, cancellationToken);
    }

    /// <summary>
    /// The downloads that did not finish, sorted by id: paused, cancelled, failed or running now. They are kept so that the next installation
    /// continues them, until <see cref="ModelInstallerOptions.PartialDownloadLifetime"/> has passed. Each says what it was downloading, so that
    /// an application can continue it with <see cref="InstallManifestAsync"/> without remembering it.
    /// </summary>
    public ValueTask<IReadOnlyList<PartialModelDownload>> ListPartialDownloadsAsync(CancellationToken cancellationToken = default) =>
        GuardAsync<IReadOnlyList<PartialModelDownload>>(
            async () =>
            {
                var found = new List<PartialModelDownload>();
                foreach (var id in ModelIdsIn(Downloads))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var folder = Path.Combine(Downloads, id);
                    var files = new DirectoryInfo(folder).GetFiles("*.partial");
                    if (files.Length == 0)
                    {
                        continue;
                    }
                    CreateFolder(Locks);
                    bool installing;
                    using (var held = ModelFolderUse.TryLock(LockOf(id)))
                    {
                        installing = held is null;
                    }
                    var manifest = await ReadPartialManifestAsync(id, cancellationToken) ?? _options.Catalog.Find(id);
                    found.Add(new PartialModelDownload(
                        id, files.Sum(file => file.Exists ? file.Length : 0), new DateTimeOffset(files.Max(file => file.LastWriteTimeUtc)))
                    {
                        TotalBytes = manifest?.TotalBytes,
                        IsInstalling = installing,
                        Manifest = manifest,
                        Files = manifest is null ? [] : [.. manifest.Files.Select(file => new PartialModelFile(
                            file.Path, file.Sha256, file.SizeBytes,
                            new FileInfo(PartialOf(folder, file)) is { Exists: true } partial ? partial.Length : 0))],
                    });
                }
                return found;
            },
            requiredBytes: 0);

    /// <summary>
    /// Takes over a partial file the application downloaded itself, so that the next installation continues it. A part of a file cannot be
    /// checked against a revision, so the application says which complete file it belongs to: when that is not the one the manifest pins now
    /// (an older version), nothing is taken and the installation downloads it from the start. The partial file is copied, not moved, and the
    /// complete file is compared with its checksum before it is installed, like every download.
    /// </summary>
    /// <param name="model">The model as it is wanted now.</param>
    /// <param name="filePath">The <see cref="ModelFile.Path"/> in <paramref name="model"/> the partial file belongs to.</param>
    /// <param name="partialFile">The partial file: the beginning of the file, without gaps.</param>
    /// <param name="sha256">The SHA-256 of the complete file the partial file was downloaded from.</param>
    /// <param name="cancellationToken">Cancels the copy.</param>
    /// <exception cref="ModelException">
    /// The manifest is invalid, or with <see cref="EngineMessageCodes.ModelInUse"/> the model is being installed.
    /// </exception>
    public ValueTask<PartialImportResult> ImportPartialDownloadAsync(
        ModelManifest model, string filePath, string partialFile, string sha256, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(partialFile);
        ArgumentNullException.ThrowIfNull(sha256);
        ManifestRules.Check(model);
        return GuardAsync(
            async () =>
            {
                var file = model.Files.FirstOrDefault(file => file.Path == filePath);
                if (file is null || !string.Equals(file.Sha256, sha256, StringComparison.OrdinalIgnoreCase))
                {
                    return PartialImportResult.OtherVersion;
                }
                var source = new FileInfo(partialFile);
                if (!source.Exists || source.Length == 0 || source.Length > file.SizeBytes)
                {
                    return PartialImportResult.Unusable;
                }
                CreateFolder(Locks);
                using var installing = ModelFolderUse.TryLock(LockOf(model.Id))
                    ?? throw new ModelException(new EngineMessage(EngineMessageCodes.ModelInUse));
                var folder = Path.Combine(Downloads, model.Id);
                CreateFolder(Downloads);
                CreateFolder(folder);
                var target = PartialOf(folder, file);
                if (new FileInfo(target) is { Exists: true } there && there.Length >= source.Length)
                {
                    return PartialImportResult.KeptExisting;
                }
                var copy = target + ".import";
                try
                {
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    await using (var input = new FileStream(source.FullName, ModelDisk.Reading))
                    await using (var output = new FileStream(copy, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        var buffer = new byte[BufferSize];
                        int read;
                        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
                        {
                            hash.AppendData(buffer, 0, read);
                            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                        }
                        output.Flush(flushToDisk: true);
                    }
                    var length = new FileInfo(copy).Length;
                    if (length > file.SizeBytes || (length == file.SizeBytes && !Matches(hash, file)))
                    {
                        return PartialImportResult.Unusable;
                    }
                    File.Move(copy, target, overwrite: true);
                    await WritePartialManifestAsync(model, cancellationToken);
                    return PartialImportResult.Imported;
                }
                finally
                {
                    File.Delete(copy);
                }
            },
            model.TotalBytes);
    }

    // Beside the folder of the downloads, which holds only the files; a name with a dot in front is no model id.
    private string PartialManifestOf(string id) => Path.Combine(Downloads, "." + id + ".json");

    private static bool IsDownloadFile(string path) =>
        path.EndsWith(".partial", StringComparison.Ordinal) || path.EndsWith(".import", StringComparison.Ordinal);

    /// <summary>A folder of the downloads that is empty or has some of them. A folder the host chose can have folders of others.</summary>
    private bool HasDownloads(string id)
    {
        var folder = Path.Combine(Downloads, id);
        return Directory.Exists(folder)
            && (Directory.EnumerateFiles(folder).Any(IsDownloadFile) || !Directory.EnumerateFileSystemEntries(folder).Any());
    }

    /// <summary>Deletes the partial download of a model. A folder with anything else in it keeps that.</summary>
    private async ValueTask DeleteDownloadsAsync(string id)
    {
        if (!HasDownloads(id))
        {
            return;
        }
        var folder = Path.Combine(Downloads, id);
        EnsureNoLink(folder);
        File.Delete(PartialManifestOf(id));
        if (Directory.EnumerateFileSystemEntries(folder).All(IsDownloadFile))
        {
            await ModelDisk.TryDeleteFolderAsync(folder);
            return;
        }
        foreach (var file in Directory.EnumerateFiles(folder).Where(IsDownloadFile).ToArray())
        {
            File.Delete(file);
        }
    }

    private async ValueTask WritePartialManifestAsync(ModelManifest model, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(PartialManifestOf(model.Id), FileMode.Create, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(stream, model, ModelJson.Default.ModelManifest, cancellationToken);
    }

    private async ValueTask<ModelManifest?> ReadPartialManifestAsync(string id, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(PartialManifestOf(id), ModelDisk.Reading);
            var manifest = await JsonSerializer.DeserializeAsync(stream, ModelJson.Default.ModelManifest, cancellationToken);
            if (manifest is null || manifest.Id != id)
            {
                return null;
            }
            ManifestRules.Check(manifest);
            return manifest;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ModelException)
        {
            // Running installations write it; an old download has none.
            return null;
        }
    }
}
