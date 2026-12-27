// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using System.Text.Json;

namespace ContextIndex.Engine.Models;

// Models used where they lie: the installer keeps its own record of them and writes nothing into their folder.
public sealed partial class ModelInstaller
{
    private string References => _options.ReferencesFolder is { } folder ? Path.GetFullPath(folder) : Path.Combine(_root, ".engine-references");

    private string ReferenceOf(string id) => Path.Combine(References, id + ".json");

    // Beside the record it guards: the models folder can be one this process must not write into.
    private string ReferenceLockOf(string id) => Path.Combine(References, id + ".lock");

    private IDisposable? TryLockReference(string id)
    {
        CreateFolder(References);
        return ModelFolderUse.TryLock(ReferenceLockOf(id));
    }

    private async ValueTask<IDisposable> LockReferenceAsync(string id, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryLockReference(id) is { } held)
            {
                return held;
            }
            await Task.Delay(LockRetry, cancellationToken);
        }
    }

    /// <summary>
    /// Uses a model where it lies, for example in a folder shared with others or without write access: every file is compared with its
    /// checksum, and the record is written to <see cref="ModelInstallerOptions.ReferencesFolder"/>, not into the folder. The model is then
    /// listed, opened and queried like an installed one; <see cref="RemoveAsync"/> deletes only the record. A model installed in the models
    /// folder under the same id comes first.
    /// </summary>
    /// <param name="manifest">The files the folder must have. It must not contradict the catalog.</param>
    /// <param name="folder">The folder with the files at their <see cref="ModelFile.Path"/>. It can have other files.</param>
    /// <param name="progress">Reports the checking.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns><see cref="ModelInstallResult.Folder"/> is <paramref name="folder"/>.</returns>
    /// <exception cref="ModelException">
    /// A file is missing (<see cref="EngineMessageCodes.ModelFileMissing"/>) or changed (<see cref="EngineMessageCodes.ModelFileCorrupt"/>),
    /// a changed <c>.gguf</c> file is no GGUF file (<see cref="EngineMessageCodes.ModelFileNotGguf"/>),
    /// or the licence was not accepted. Nothing was recorded.
    /// </exception>
    public ValueTask<ModelInstallResult> AdoptInPlaceAsync(
        ModelManifest manifest, string folder, IProgress<ModelInstallProgress>? progress = null, CancellationToken cancellationToken = default) =>
        AdoptAsync(manifest, folder, verifyContent: true, progress, cancellationToken);

    /// <summary>
    /// Like <see cref="AdoptInPlaceAsync"/>, for files the caller has itself compared with the checksums of <paramref name="manifest"/>, for
    /// example while it downloaded them: it reads no file. It compares only the names and sizes, and records the identity of each file
    /// (volume and file id or device and inode, size, time of writing and change time) as verified.
    /// <para><see cref="OpenModelAsync"/> trusts that record only with <see cref="ModelInstallerOptions.VerifyContentOnOpen"/> false, and only
    /// while a file keeps its identity; with the default, true, it computes every checksum before every load anyway. A file on a system that
    /// does not tell these values is read at the first load.</para>
    /// <para>The caller vouches for the content: a wrong or changed file is recorded as verified and is loaded without a check. So call this
    /// when the files are in their final place, right after checking them, and while nobody else can write them.
    /// <see cref="VerifyAsync"/> still reads every file.</para>
    /// </summary>
    /// <param name="manifest">The files the folder must have. It must not contradict the catalog.</param>
    /// <param name="folder">The folder with the files at their <see cref="ModelFile.Path"/>. It can have other files.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns><see cref="ModelInstallResult.Folder"/> is <paramref name="folder"/>.</returns>
    /// <exception cref="ModelException">
    /// A file is missing (<see cref="EngineMessageCodes.ModelFileMissing"/>) or has another size
    /// (<see cref="EngineMessageCodes.ModelFileCorrupt"/>, or <see cref="EngineMessageCodes.ModelFileNotGguf"/> for a <c>.gguf</c> file that
    /// is none), or the licence was not accepted. Nothing was recorded.
    /// </exception>
    public ValueTask<ModelInstallResult> AdoptVerifiedInPlaceAsync(
        ModelManifest manifest, string folder, CancellationToken cancellationToken = default) =>
        AdoptAsync(manifest, folder, verifyContent: false, progress: null, cancellationToken);

    private ValueTask<ModelInstallResult> AdoptAsync(
        ModelManifest manifest, string folder, bool verifyContent, IProgress<ModelInstallProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        var model = Pinned(manifest);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var run = new InstallRun(model, IModelSource.FromDirectory(full), progress);
        return GuardAsync(
            async () =>
            {
                using var recording = await LockReferenceAsync(model.Id, cancellationToken);
                if (!model.Licence.RequiresAcceptance || (_options.AcceptLicenceAsync is { } accept && await accept(model, cancellationToken)))
                {
                    var stamps = new Dictionary<string, string>(StringComparer.Ordinal);
                    long done = 0;
                    foreach (var file in model.Files)
                    {
                        var path = Path.Combine(full, file.Path);
                        if (!File.Exists(path))
                        {
                            throw ModelException.OfFile(EngineMessageCodes.ModelFileMissing, file);
                        }
                        // Before reading: a change from now on gives the file another identity.
                        if (FileIdentity.Of(path) is { } stamp)
                        {
                            stamps[file.Path] = stamp;
                        }
                        var before = done;
                        if (!await IsIntactAsync(full, file, verifyContent, cancellationToken, read => run.Report(ModelInstallStep.Checking, before + read)))
                        {
                            throw ModelException.OfFile(ChangedFileCode(full, file.Path), file);
                        }
                        done += file.SizeBytes;
                    }
                    var record = new InstalledModel(model, model.Licence.RequiresAcceptance)
                    {
                        InstalledBy = _options.Application,
                        Found = true,
                        Folder = full,
                        Verified = stamps,
                    };
                    await ReplaceRecordAsync(ReferenceOf(model.Id), record, cancellationToken);
                    run.Report(ModelInstallStep.Finished, model.TotalBytes);
                    return new ModelInstallResult(model, full, AlreadyInstalled: false);
                }
                throw new ModelException(new EngineMessage(EngineMessageCodes.ModelLicenceNotAccepted));
            },
            requiredBytes: 0);
    }

    /// <summary>Where a model is and what is recorded of it: installed, else referenced, else a folder without a record.</summary>
    private async ValueTask<Location?> LocateAsync(string id, CancellationToken cancellationToken)
    {
        var folder = FolderOf(id);
        var exists = Directory.Exists(folder);
        if (exists && await ReadRecordAsync(id, cancellationToken) is { } record)
        {
            return new Location(folder, record, IsReference: false);
        }
        if (await ReadReferenceAsync(id, cancellationToken) is { } reference && Directory.Exists(reference.Folder))
        {
            return new Location(reference.Folder, reference, IsReference: true);
        }
        return exists ? new Location(folder, null, IsReference: false) : null;
    }

    private async ValueTask<InstalledModel?> ReadReferenceAsync(string id, CancellationToken cancellationToken)
    {
        var record = await ReadRecordFileAsync(ReferenceOf(id), id, cancellationToken);
        return record?.Folder is { } folder && Path.IsPathFullyQualified(folder) ? record : null;
    }

    private IEnumerable<string> ReferencedIds() =>
        Directory.Exists(References)
            ? Directory.EnumerateFiles(References, "*.json").Select(path => Path.GetFileNameWithoutExtension(path)).Where(ManifestRules.IsValidId).ToArray()
            : [];

    private async ValueTask ForgetAsync(string id, CancellationToken cancellationToken)
    {
        if (File.Exists(ReferenceOf(id)))
        {
            using var recording = await LockReferenceAsync(id, cancellationToken);
            File.Delete(ReferenceOf(id));
        }
    }

    private static async ValueTask ReplaceRecordAsync(string path, InstalledModel record, CancellationToken cancellationToken)
    {
        var temporary = path + ".new";
        try
        {
            await WriteRecordAsync(temporary, record, cancellationToken);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <summary>
    /// Records the identities of files that were read again, so that they are not read at the next load. Only when no installation of the
    /// model runs; a folder that cannot be written is read every time.
    /// </summary>
    private async ValueTask RememberVerifiedAsync(string id, Location location, Dictionary<string, string> stamps, CancellationToken cancellationToken)
    {
        try
        {
            if (!location.IsReference)
            {
                CreateFolder(Locks);
            }
            using var held = location.IsReference ? TryLockReference(id) : ModelFolderUse.TryLock(LockOf(id));
            if (held is null || location.Record is not { } record)
            {
                return;
            }
            var path = location.IsReference ? ReferenceOf(id) : Path.Combine(location.Folder, ManifestRules.RecordFileName);
            await ReplaceRecordAsync(path, record with { Verified = stamps }, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ModelException)
        {
            // The files are read again next time.
        }
    }

    private sealed record Location(string Folder, InstalledModel? Record, bool IsReference);

    private sealed class Holds(params IDisposable?[] holds) : IDisposable
    {
        public void Dispose()
        {
            foreach (var hold in holds)
            {
                hold?.Dispose();
            }
        }
    }
}
