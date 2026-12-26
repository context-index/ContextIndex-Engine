// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using System.Text.Json;
using ContextIndex.Engine.Embeddings;

namespace ContextIndex.Engine.Models;

/// <summary>
/// Installs models into one folder and reports their state. Downloads and local folders take the same path: the files are collected in
/// <c>.engine-staging/&lt;id&gt;</c>, every checksum is verified, <c>model.json</c> is written, and one rename makes the model visible as
/// <c>&lt;id&gt;</c>. What a process that dies in between leaves behind is removed by <see cref="OpenAsync(ModelInstallerOptions, CancellationToken)"/>.
/// Nothing is transferred unless the host calls an install method. Thread-safe; several applications can share the folder: a model in use is
/// not replaced, and files another application put there are replaced only after <see cref="ModelInstallerOptions.ConfirmReplaceAsync"/>.
/// </summary>
public sealed class ModelInstaller : IEmbeddingModelSource
{
    private const int BufferSize = 128 * 1024;
    private static readonly TimeSpan LockRetry = TimeSpan.FromMilliseconds(100);

    private static readonly StringComparer FileNames = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    private readonly ModelInstallerOptions _options;
    private readonly ModelDisk _disk;
    private readonly string _root;

    private ModelInstaller(ModelInstallerOptions options, ModelDisk disk)
    {
        _options = options;
        _disk = disk;
        _root = Path.GetFullPath(options.ModelsFolder);
    }

    // Names of its own: ".staging" and ".downloads" are taken by applications that share the folder without this installer.
    private string Staging => Path.Combine(_root, ".engine-staging");

    // The previous version of a model while the new one takes its place.
    private string Replaced => Path.Combine(_root, ".replaced");

    private string Downloads => Path.Combine(_root, ".engine-downloads");

    private string Locks => Path.Combine(_root, ".locks");

    /// <summary>
    /// Opens the models folder and removes what an interrupted installation left. Partial downloads stay, so that they can be continued
    /// (<see cref="ModelInstallerOptions.PartialDownloadLifetime"/>). Uses no network.
    /// </summary>
    public static ValueTask<ModelInstaller> OpenAsync(ModelInstallerOptions options, CancellationToken cancellationToken = default) =>
        OpenAsync(options, new ModelDisk(), cancellationToken);

    internal static async ValueTask<ModelInstaller> OpenAsync(ModelInstallerOptions options, ModelDisk disk, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ModelsFolder, nameof(options));
        if (options.Application is not null && !ManifestRules.IsValidApplication(options.Application))
        {
            throw new ArgumentException("The name of the application is not allowed.", nameof(options));
        }
        var installer = new ModelInstaller(options, disk);
        await GuardAsync(
            async () =>
            {
                await installer.CleanUpAsync(cancellationToken);
                return true;
            },
            requiredBytes: 0);
        return installer;
    }

    /// <summary>The state of the model for search by meaning (<see cref="ModelInstallerOptions.SearchModelId"/>).</summary>
    /// <param name="verifyContent">See <see cref="GetStatusAsync"/>.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public ValueTask<ModelStatus> GetSearchModelStatusAsync(bool verifyContent = false, CancellationToken cancellationToken = default) =>
        GetStatusAsync(_options.SearchModelId, verifyContent, cancellationToken);

    /// <summary>The state of a model.</summary>
    /// <param name="modelId">The model. An unknown id is <see cref="ModelState.Missing"/>.</param>
    /// <param name="verifyContent">
    /// Also computes the checksum of every file, which reads the whole model. Without it, only the names and sizes are compared.
    /// </param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public ValueTask<ModelStatus> GetStatusAsync(string modelId, bool verifyContent = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modelId);
        return GuardAsync(
            async () =>
            {
                using var use = await UseAsync(modelId, cancellationToken);
                return (await InspectAsync(modelId, file => IsIntactAsync(FolderOf(modelId), file, verifyContent, cancellationToken), cancellationToken)).Status;
            },
            requiredBytes: 0);
    }

    /// <summary>
    /// Opens an installed model for loading: compares the checksum of every file, for a model of the catalog with the one the catalog pins, and
    /// keeps the model from being replaced until the result is disposed.
    /// <para>The contract of the result (the lease), while files are checked, loaded or mapped:</para>
    /// <list type="bullet">
    /// <item>Hold it as long as the files are read or stay open or mapped. A chat model that loads its weights again after a time without use
    /// needs it as long as the model object lives.</item>
    /// <item>Do not write, rename or delete anything in the model folder or in <c>.locks</c>. On Windows the open files refuse it; on Linux
    /// and macOS only installers of this package wait, so any other program must be kept away by the host.</item>
    /// <item>Other readers, also in other processes, can open the same model at the same time.</item>
    /// <item>An installation that would replace the model, and <see cref="RemoveAsync"/>, wait for a while and then fail with
    /// <see cref="EngineMessageCodes.ModelInUse"/>. Do not call them from code that holds the lease of the same model.</item>
    /// </list>
    /// With <see cref="ModelInstallerOptions.VerifyContentOnOpen"/> false, files that were not written since they were verified are not read.
    /// </summary>
    /// <returns>Null when the model is not installed or cannot be used (<see cref="GetStatusAsync"/> says why).</returns>
    /// <exception cref="ModelException">A file is missing or changed (<see cref="EngineMessageCodes.ModelFileCorrupt"/>).</exception>
    public ValueTask<ModelFolderLease?> OpenModelAsync(string modelId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modelId);
        return GuardAsync(
            async () =>
            {
                var use = await UseAsync(modelId, cancellationToken);
                ModelFolderLease? lease = null;
                try
                {
                    // The record is written after every checksum was compared: a file that is not newer than it is the verified one.
                    DateTime? verified = _options.VerifyContentOnOpen
                        ? null
                        : new FileInfo(Path.Combine(FolderOf(modelId), ManifestRules.RecordFileName)) is { Exists: true } info ? info.LastWriteTimeUtc : null;
                    var (status, model, corrupt) = await InspectAsync(
                        modelId,
                        async file =>
                        {
                            if (use is null)
                            {
                                return false;
                            }
                            var path = Path.Combine(FolderOf(modelId), file.Path);
                            return verified is { } time && File.Exists(path) && File.GetLastWriteTimeUtc(path) <= time
                                ? use.AddUnread(path, file.SizeBytes)
                                : await use.AddAsync(path, file.Sha256, file.SizeBytes, cancellationToken);
                        },
                        cancellationToken);
                    if (status.State == ModelState.Corrupt)
                    {
                        throw new ModelException(EngineMessage.Create(EngineMessageCodes.ModelFileCorrupt, ("File", corrupt ?? ManifestRules.RecordFileName)));
                    }
                    return lease = status.Folder is { } folder
                        ? new ModelFolderLease(folder, model!.Files.Select(file => file.Path).ToHashSet(StringComparer.Ordinal), use)
                        : null;
                }
                finally
                {
                    if (lease is null)
                    {
                        use?.Dispose();
                    }
                }
            },
            requiredBytes: 0);
    }

    /// <summary>
    /// The models in the folder that have a readable record, sorted by id; also those of other applications and those that are not in the
    /// catalog. It reads no model file: <see cref="GetStatusAsync"/> says whether one can be used.
    /// </summary>
    public ValueTask<IReadOnlyList<InstalledModelEntry>> ListModelsAsync(CancellationToken cancellationToken = default) =>
        GuardAsync<IReadOnlyList<InstalledModelEntry>>(
            async () =>
            {
                var found = new List<InstalledModelEntry>();
                foreach (var id in ModelIdsIn(_root))
                {
                    using var use = await UseAsync(id, cancellationToken);
                    if (await ReadRecordAsync(id, cancellationToken) is { } record)
                    {
                        found.Add(new InstalledModelEntry(record.Model, FolderOf(id)) { InstalledBy = record.InstalledBy, Adopted = record.Found });
                    }
                }
                return found;
            },
            requiredBytes: 0);

    /// <summary>
    /// Deletes an installed model and its partial download. The folder disappears in one step. Files this application did not install,
    /// also files that were copied there and adopted (<see cref="InstalledModelEntry.Adopted"/>), are deleted only after
    /// <see cref="ModelInstallerOptions.ConfirmReplaceAsync"/>. A folder with files that has neither a readable record nor an entry in the
    /// catalog is never deleted.
    /// </summary>
    /// <returns>Whether there was a model folder or a partial download to delete.</returns>
    /// <exception cref="ModelException">
    /// With <see cref="EngineMessageCodes.ModelInUse"/> while the model is open or being installed, or
    /// <see cref="EngineMessageCodes.ModelFolderHasOtherFiles"/>. Nothing was deleted.
    /// </exception>
    public ValueTask<bool> RemoveAsync(string modelId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modelId);
        return GuardAsync(
            async () =>
            {
                if (!ManifestRules.IsValidId(modelId))
                {
                    return false;
                }
                var target = FolderOf(modelId);
                var downloads = Path.Combine(Downloads, modelId);
                if (!Directory.Exists(target) && !Directory.Exists(downloads) && !Directory.Exists(Path.Combine(Replaced, modelId)))
                {
                    return false;
                }
                CreateFolder(Locks);
                CreateFolder(ModelFolderUse.LocksOf(_root));
                using var installing = ModelFolderUse.TryLock(LockOf(modelId))
                    ?? throw new ModelException(new EngineMessage(EngineMessageCodes.ModelInUse));
                await CleanUpAsync(modelId);
                var removed = false;
                if (Directory.Exists(target))
                {
                    await RemoveFolderAsync(modelId, cancellationToken);
                    removed = true;
                }
                if (Directory.Exists(downloads))
                {
                    EnsureNoLink(Downloads);
                    await ModelDisk.TryDeleteFolderAsync(downloads);
                    removed = true;
                }
                return removed;
            },
            requiredBytes: 0);
    }

    private async ValueTask RemoveFolderAsync(string id, CancellationToken cancellationToken)
    {
        var target = FolderOf(id);
        EnsureNoLink(target);
        var files = ListFiles(target);
        var record = await ReadRecordAsync(id, cancellationToken);
        var own = record is { Found: false } && record.InstalledBy == _options.Application
            ? new HashSet<string>(record.Model.Files.Select(file => file.Path).Append(ManifestRules.RecordFileName), FileNames)
            : [];
        List<OtherFile> others = [.. files.Where(file => !own.Contains(file.Path))];
        if (others.Count > 0)
        {
            var model = _options.Catalog.Find(id) ?? record?.Model;
            if (model is null || !(_options.ConfirmReplaceAsync is { } confirm
                && await confirm(new ModelReplacement(model, [.. others.Select(file => file.Path)], record?.InstalledBy), cancellationToken)))
            {
                throw HasOtherFiles();
            }
        }
        var removal = Path.Combine(Staging, id);
        CreateFolder(Staging);
        using var alone = await WaitUntilUnusedAsync(id, cancellationToken);
        if (!files.SequenceEqual(ListFiles(target)))
        {
            throw HasOtherFiles();
        }
        try
        {
            // Into the staging folder, not the folder of replaced versions: an interrupted removal must not be undone at the next start.
            await _disk.MoveFolderAsync(target, removal);
        }
        catch (Exception exception) when (OperatingSystem.IsWindows() && exception is IOException or UnauthorizedAccessException && Directory.Exists(target))
        {
            throw new ModelException(new EngineMessage(EngineMessageCodes.ModelInUse), exception);
        }
        await ModelDisk.TryDeleteFolderAsync(removal);
    }

    /// <summary>
    /// The downloads that did not finish, sorted by id: paused, cancelled, failed or running now. They are kept so that the next installation
    /// continues them, until <see cref="ModelInstallerOptions.PartialDownloadLifetime"/> has passed.
    /// </summary>
    public ValueTask<IReadOnlyList<PartialModelDownload>> ListPartialDownloadsAsync(CancellationToken cancellationToken = default) =>
        GuardAsync<IReadOnlyList<PartialModelDownload>>(
            () =>
            {
                var found = new List<PartialModelDownload>();
                foreach (var id in ModelIdsIn(Downloads))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var files = new DirectoryInfo(Path.Combine(Downloads, id)).GetFiles("*.partial");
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
                    found.Add(new PartialModelDownload(
                        id, files.Sum(file => file.Exists ? file.Length : 0), new DateTimeOffset(files.Max(file => file.LastWriteTimeUtc)))
                    {
                        TotalBytes = _options.Catalog.Find(id)?.TotalBytes,
                        IsInstalling = installing,
                    });
                }
                return ValueTask.FromResult<IReadOnlyList<PartialModelDownload>>(found);
            },
            requiredBytes: 0);

    /// <summary>Deletes the partial download of a model; the next installation starts from the beginning. The installed model stays.</summary>
    /// <returns>Whether there was one.</returns>
    /// <exception cref="ModelException">
    /// With <see cref="EngineMessageCodes.ModelInUse"/> while the model is being installed: cancel that installation first.
    /// </exception>
    public ValueTask<bool> DiscardPartialDownloadAsync(string modelId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modelId);
        return GuardAsync(
            async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var downloads = Path.Combine(Downloads, modelId);
                if (!ManifestRules.IsValidId(modelId) || !Directory.Exists(downloads))
                {
                    return false;
                }
                EnsureNoLink(Downloads);
                CreateFolder(Locks);
                using var installing = ModelFolderUse.TryLock(LockOf(modelId))
                    ?? throw new ModelException(new EngineMessage(EngineMessageCodes.ModelInUse));
                await ModelDisk.TryDeleteFolderAsync(downloads);
                return true;
            },
            requiredBytes: 0);
    }

    /// <summary>The folders below a folder whose names are model ids, sorted; links are left out.</summary>
    private static IEnumerable<string> ModelIdsIn(string folder) =>
        Directory.Exists(folder)
            ? new DirectoryInfo(folder).GetDirectories()
                .Where(child => child.LinkTarget is null && ManifestRules.IsValidId(child.Name))
                .Select(child => child.Name)
                .Order(StringComparer.Ordinal)
                .ToArray()
            : [];

    async ValueTask<string?> IEmbeddingModelSource.FindModelFolderAsync(string modelId, CancellationToken cancellationToken) =>
        (await GetStatusAsync(modelId, verifyContent: false, cancellationToken)).Folder;

    /// <summary>
    /// Installs a model of the catalog, or repairs it: files that are intact are kept, only the others are transferred. A complete model
    /// is checked and not changed. While another installation of the same model runs, also in another process, this one waits for it.
    /// </summary>
    /// <exception cref="ModelException">The installation failed. What was installed before is unchanged.</exception>
    /// <exception cref="OperationCanceledException">It was cancelled. What was installed before is unchanged.</exception>
    public ValueTask<ModelInstallResult> InstallAsync(
        string modelId, IModelSource source, IProgress<ModelInstallProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modelId);
        ArgumentNullException.ThrowIfNull(source);
        var model = _options.Catalog.Find(modelId) ?? throw new ModelException(new EngineMessage(EngineMessageCodes.ModelUnknown));
        return InstallModelAsync(model, source, progress, cancellationToken);
    }

    /// <summary>
    /// Installs or repairs a model from a folder, for example one shipped with the application. Otherwise like
    /// <see cref="InstallAsync"/>. The manifest need not be in the catalog, but it must not contradict it.
    /// </summary>
    /// <exception cref="ModelException">The installation failed. What was installed before is unchanged.</exception>
    /// <exception cref="OperationCanceledException">It was cancelled. What was installed before is unchanged.</exception>
    public ValueTask<ModelInstallResult> InstallFromDirectoryAsync(
        string folder, ModelManifest manifest, IProgress<ModelInstallProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return InstallModelAsync(manifest, IModelSource.FromDirectory(folder), progress, cancellationToken);
    }

    private async ValueTask<ModelInstallResult> InstallModelAsync(
        ModelManifest model, IModelSource source, IProgress<ModelInstallProgress>? progress, CancellationToken cancellationToken)
    {
        ManifestRules.Check(model);
        if (_options.Catalog.Find(model.Id) is { } pinned)
        {
            if (!ManifestRules.SameFiles(pinned, model))
            {
                throw ModelException.InvalidManifest("the catalog pins other files for this id");
            }
            // The catalog decides about the licence and the format too.
            model = pinned;
        }
        if (!IsSupported(model))
        {
            throw new ModelException(EngineMessage.Create(EngineMessageCodes.ModelFormatUnsupported, ("EngineFormat", model.EngineFormat)));
        }
        var run = new InstallRun(model, source, progress);
        try
        {
            var result = await GuardAsync(() => RunInstallAsync(run, cancellationToken), model.TotalBytes + _options.FreeSpaceReserveBytes);
            if (!result.AlreadyInstalled)
            {
                Publish(run, ModelInstallOutcome.Installed);
            }
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Publish(run, ModelInstallOutcome.Cancelled);
            throw;
        }
        catch (Exception exception)
        {
            Publish(run, ModelInstallOutcome.Failed, (exception as IEngineMessageException)?.ErrorCode);
            throw;
        }
    }

    private async ValueTask<ModelInstallResult> RunInstallAsync(InstallRun run, CancellationToken cancellationToken)
    {
        var model = run.Model;
        var target = FolderOf(model.Id);
        var staging = Path.Combine(Staging, model.Id);
        CreateFolder(Locks);
        CreateFolder(ModelFolderUse.LocksOf(_root));
        using var installing = await LockAsync(model.Id, cancellationToken);
        await CleanUpAsync(model.Id);
        if (Directory.Exists(target))
        {
            EnsureNoLink(target);
        }

        var before = ListFiles(target);
        var record = await ReadRecordAsync(model.Id, cancellationToken);
        var intact = await FindIntactFilesAsync(run, target, cancellationToken);
        var accepted = IsAccepted(model, record);
        // With a record of other files, the folder is replaced, so that the files of the previous version do not stay.
        var complete = intact.Count == model.Files.Count && (record is null || ManifestRules.SameFiles(model, record.Model));
        if (complete && accepted && record is not null)
        {
            run.Report(ModelInstallStep.Finished, model.TotalBytes);
            return new ModelInstallResult(model, target, AlreadyInstalled: true);
        }
        if (!accepted && !(_options.AcceptLicenceAsync is { } accept && await accept(model, cancellationToken)))
        {
            throw new ModelException(new EngineMessage(EngineMessageCodes.ModelLicenceNotAccepted));
        }
        var others = FindOtherFiles(before, model, record, intact, complete);
        if (others.Count > 0 && !(_options.ConfirmReplaceAsync is { } confirm
            && await confirm(new ModelReplacement(model, [.. others.Select(file => file.Path)], record?.InstalledBy), cancellationToken)))
        {
            throw HasOtherFiles();
        }

        run.Started = _options.Time.GetTimestamp();
        var downloads = run.Source.SupportsResume ? Path.Combine(Downloads, model.Id) : null;
        try
        {
            CreateFolder(Staging);
            CreateFolder(staging);
            if (!complete)
            {
                EnsureFreeSpace(model, intact, downloads);
                await CollectFilesAsync(run, intact, target, staging, downloads, cancellationToken);
            }
            var recordFile = Path.Combine(staging, ManifestRules.RecordFileName);
            // A repair does not change whose files they are, and files that were found complete belong to whoever put them there.
            var repaired = record is not null && ManifestRules.SameFiles(model, record.Model) ? record : null;
            var installed = new InstalledModel(model, model.Licence.RequiresAcceptance)
            {
                InstalledBy = repaired is not null ? repaired.InstalledBy : complete ? null : _options.Application,
                Found = repaired?.Found ?? complete,
            };
            await WriteRecordAsync(recordFile, installed, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (complete)
            {
                // Only the record was missing or out of date: replacing it is one step as well.
                File.Move(recordFile, Path.Combine(target, ManifestRules.RecordFileName), overwrite: true);
            }
            else
            {
                await ActivateAsync(model.Id, staging, target, before, cancellationToken);
            }
        }
        catch when (downloads is not null)
        {
            KeepDownloads(model, intact, staging, downloads);
            throw;
        }
        finally
        {
            await ModelDisk.TryDeleteFolderAsync(staging);
        }
        await ModelDisk.TryDeleteFolderAsync(Path.Combine(Downloads, model.Id));
        run.Report(ModelInstallStep.Finished, model.TotalBytes);
        return new ModelInstallResult(model, target, AlreadyInstalled: false);
    }

    /// <summary>
    /// The files that would be lost and that this application did not install: they need a confirmation. Files that are carried over are not
    /// lost. A changed file the record lists is a damaged one when the record pins the same content as before.
    /// </summary>
    private List<OtherFile> FindOtherFiles(
        List<OtherFile> files, ModelManifest model, InstalledModel? record, HashSet<ModelFile> intact, bool complete)
    {
        var known = new HashSet<string>(intact.Select(file => file.Path), FileNames);
        if (record is not null && (ManifestRules.SameFiles(model, record.Model) || (!record.Found && record.InstalledBy == _options.Application)))
        {
            known.UnionWith(record.Model.Files.Select(file => file.Path));
        }
        if (record is not null || !IsFileOfAnotherApplication(Path.Combine(FolderOf(model.Id), ManifestRules.RecordFileName)))
        {
            known.Add(ManifestRules.RecordFileName);
        }
        return [.. files.Where(file => !known.Contains(file.Path) && (!complete || FileNames.Equals(file.Path, ManifestRules.RecordFileName)))];
    }

    private static List<OtherFile> ListFiles(string folder) =>
        Directory.Exists(folder) ? [.. ModelDisk.ListFiles(new DirectoryInfo(folder)).OrderBy(file => file.Path, StringComparer.Ordinal)] : [];

    /// <summary>A <c>model.json</c> that is valid JSON but not a record. A damaged record is not valid JSON or has parts of one.</summary>
    private static bool IsFileOfAnotherApplication(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }
        try
        {
            using var content = JsonDocument.Parse(File.ReadAllBytes(path));
            return content.RootElement.ValueKind == JsonValueKind.Object && !content.RootElement.TryGetProperty("model", out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static ModelException HasOtherFiles() => new(new EngineMessage(EngineMessageCodes.ModelFolderHasOtherFiles));

    private static async ValueTask<HashSet<ModelFile>> FindIntactFilesAsync(InstallRun run, string target, CancellationToken cancellationToken)
    {
        var intact = new HashSet<ModelFile>();
        if (!Directory.Exists(target))
        {
            return intact;
        }
        long done = 0;
        foreach (var file in run.Model.Files)
        {
            var before = done;
            if (await IsIntactAsync(
                target, file, verifyContent: true, cancellationToken, read => run.Report(ModelInstallStep.Checking, before + read)))
            {
                intact.Add(file);
            }
            done += file.SizeBytes;
        }
        return intact;
    }

    private async ValueTask CollectFilesAsync(
        InstallRun run, HashSet<ModelFile> intact, string target, string staging, string? downloads, CancellationToken cancellationToken)
    {
        if (downloads is not null)
        {
            CreateFolder(Downloads);
            CreateFolder(downloads);
        }
        var installed = IModelSource.FromDirectory(target);
        long done = 0;
        foreach (var file in run.Model.Files)
        {
            var staged = Path.Combine(staging, file.Path);
            CreateFolder(Path.GetDirectoryName(staged)!);
            if (intact.Contains(file))
            {
                await TransferAsync(run, installed, file, staged, done, cancellationToken);
            }
            else
            {
                await TransferAsync(run, run.Source, file, downloads is null ? staged : PartialOf(downloads, file), done, cancellationToken);
            }
            done += file.SizeBytes;
        }
        if (downloads is not null)
        {
            // Only now: until every file is complete, the next installation can continue from the downloads.
            foreach (var file in run.Model.Files.Where(file => !intact.Contains(file)))
            {
                File.Move(PartialOf(downloads, file), Path.Combine(staging, file.Path));
            }
        }
    }

    /// <summary>Puts downloaded files back when the model could not be activated, so that they need not be downloaded again.</summary>
    private static void KeepDownloads(ModelManifest model, HashSet<ModelFile> intact, string staging, string downloads)
    {
        foreach (var file in model.Files.Where(file => !intact.Contains(file)))
        {
            try
            {
                var staged = Path.Combine(staging, file.Path);
                if (File.Exists(staged))
                {
                    File.Move(staged, PartialOf(downloads, file));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Downloaded again next time.
            }
        }
    }

    /// <summary>Brings a file to <paramref name="path"/>, continuing what is there, and checks its size and checksum.</summary>
    private async ValueTask TransferAsync(
        InstallRun run, IModelSource source, ModelFile file, string path, long doneBefore, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var length = File.Exists(path) ? new FileInfo(path).Length : 0;
        if (length > file.SizeBytes)
        {
            File.Delete(path);
            length = 0;
        }
        if (length > 0)
        {
            await HashAsync(path, hash, cancellationToken);
        }
        run.Report(ModelInstallStep.Transferring, doneBefore + length);
        if (length < file.SizeBytes)
        {
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var offset = length;
            await using var content = await ReadSourceAsync(
                file, stall, () => source.OpenAsync(run.Model, file, offset, stall.Token), cancellationToken);
            if (content.Offset != length)
            {
                if (content.Offset != 0)
                {
                    throw ModelException.OfFile(EngineMessageCodes.ModelTransferInterrupted, file);
                }
                File.Delete(path);
                hash.GetHashAndReset();
                length = 0;
            }
            var tooLong = false;
            await using (var output = _disk.Append(path))
            {
                var buffer = new byte[BufferSize];
                int read;
                while ((read = await ReadSourceAsync(file, stall, () => content.Stream.ReadAsync(buffer, stall.Token), cancellationToken)) > 0)
                {
                    tooLong = read > file.SizeBytes - length;
                    if (tooLong)
                    {
                        break;
                    }
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    hash.AppendData(buffer, 0, read);
                    length += read;
                    if (source == run.Source)
                    {
                        run.TransferredBytes += read;
                    }
                    run.Report(ModelInstallStep.Transferring, doneBefore + length);
                }
                // On the disk before the rename that makes it visible.
                (output as FileStream)?.Flush(flushToDisk: true);
            }
            if (!tooLong && length < file.SizeBytes)
            {
                throw ModelException.OfFile(EngineMessageCodes.ModelTransferInterrupted, file);
            }
            if (tooLong)
            {
                File.Delete(path);
                throw ModelException.OfFile(EngineMessageCodes.ModelFileCorrupt, file);
            }
        }
        if (!Matches(hash, file))
        {
            // Continuing this file would fail again.
            File.Delete(path);
            throw ModelException.OfFile(EngineMessageCodes.ModelFileCorrupt, file);
        }
    }

    /// <summary>Runs a step of the source. Its read errors and a stall are an interrupted transfer, not an error of the models folder.</summary>
    private async ValueTask<T> ReadSourceAsync<T>(
        ModelFile file, CancellationTokenSource stall, Func<ValueTask<T>> step, CancellationToken cancellationToken)
    {
        stall.CancelAfter(_options.StallTimeout);
        try
        {
            return await step();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or HttpRequestException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw ModelException.OfFile(EngineMessageCodes.ModelTransferInterrupted, file, exception);
        }
        finally
        {
            stall.CancelAfter(Timeout.InfiniteTimeSpan);
        }
    }

    // before: the files that were there when it was decided what may be replaced. The transfer can take hours.
    private async ValueTask ActivateAsync(string id, string staging, string target, List<OtherFile> before, CancellationToken cancellationToken)
    {
        var replaced = Path.Combine(Replaced, id);
        using var alone = await WaitUntilUnusedAsync(id, cancellationToken);
        if (!before.SequenceEqual(ListFiles(target)))
        {
            throw HasOtherFiles();
        }
        if (Directory.Exists(target))
        {
            CreateFolder(Replaced);
            try
            {
                await _disk.MoveFolderAsync(target, replaced);
            }
            catch (Exception exception) when (OperatingSystem.IsWindows() && exception is IOException or UnauthorizedAccessException && Directory.Exists(target))
            {
                // A program that does not take part in the locks has a file open.
                throw new ModelException(new EngineMessage(EngineMessageCodes.ModelInUse), exception);
            }
        }
        try
        {
            await _disk.MoveFolderAsync(staging, target);
        }
        catch when (Directory.Exists(replaced) && !Path.Exists(target))
        {
            await _disk.MoveFolderAsync(replaced, target);
            throw;
        }
        await ModelDisk.TryDeleteFolderAsync(replaced);
    }

    /// <summary>Waits until no application uses the model any more, but not for ever: a chat model can stay open for days.</summary>
    private async ValueTask<IDisposable> WaitUntilUnusedAsync(string id, CancellationToken cancellationToken)
    {
        var started = _options.Time.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ModelFolderUse.TryBeginAlone(_root, id) is { } alone)
            {
                return alone;
            }
            if (_options.Time.GetElapsedTime(started) >= _options.InUseTimeout)
            {
                throw new ModelException(new EngineMessage(EngineMessageCodes.ModelInUse));
            }
            await Task.Delay(LockRetry, cancellationToken);
        }
    }

    private async ValueTask<ModelFolderUse?> UseAsync(string id, CancellationToken cancellationToken) =>
        ManifestRules.IsValidId(id) ? await ModelFolderUse.BeginAsync(_root, id, cancellationToken) : null;

    private async ValueTask<(ModelStatus Status, ModelManifest? Model, string? CorruptFile)> InspectAsync(
        string modelId, Func<ModelFile, ValueTask<bool>> isIntact, CancellationToken cancellationToken)
    {
        var known = _options.Catalog.Find(modelId);
        var status = new ModelStatus(modelId, ModelState.Missing) { EngineFormat = known?.EngineFormat };
        if (known is not null && !IsSupported(known))
        {
            return (status with { State = ModelState.Incompatible }, null, null);
        }
        if (!ManifestRules.IsValidId(modelId) || !Directory.Exists(FolderOf(modelId)))
        {
            return (status, null, null);
        }
        if (await ReadRecordAsync(modelId, cancellationToken) is not { } record)
        {
            return (status with { State = ModelState.Corrupt }, null, null);
        }
        var model = known ?? record.Model;
        status = status with { EngineFormat = model.EngineFormat };
        if (!IsSupported(model))
        {
            return (status with { State = ModelState.Incompatible }, model, null);
        }
        if (!ManifestRules.SameFiles(model, record.Model))
        {
            return (status, model, null);
        }
        foreach (var file in model.Files)
        {
            if (!await isIntact(file))
            {
                return (status with { State = ModelState.Corrupt }, model, file.Path);
            }
        }
        return IsAccepted(model, record)
            ? (status with { State = ModelState.Usable, Folder = FolderOf(modelId) }, model, null)
            : (status with { State = ModelState.NeedsLicenceAcceptance }, model, null);
    }

    private bool IsSupported(ModelManifest model) => _options.SupportedEngineFormats.Contains(model.EngineFormat, StringComparer.Ordinal);

    private static bool IsAccepted(ModelManifest model, InstalledModel? record) =>
        !model.Licence.RequiresAcceptance || (record is { LicenceAccepted: true } && record.Model.Licence == model.Licence);

    private static async ValueTask<bool> IsIntactAsync(
        string folder, ModelFile file, bool verifyContent, CancellationToken cancellationToken, Action<long>? progress = null)
    {
        var info = new FileInfo(Path.Combine(folder, file.Path));
        if (!info.Exists || info.Length != file.SizeBytes)
        {
            return false;
        }
        if (!verifyContent)
        {
            return true;
        }
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await HashAsync(info.FullName, hash, cancellationToken, progress);
        return Matches(hash, file);
    }

    private static async ValueTask HashAsync(string path, IncrementalHash hash, CancellationToken cancellationToken, Action<long>? progress = null)
    {
        await using var stream = new FileStream(path, ModelDisk.Reading);
        var buffer = new byte[BufferSize];
        long done = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            done += read;
            progress?.Invoke(done);
        }
    }

    private static bool Matches(IncrementalHash hash, ModelFile file) =>
        string.Equals(Convert.ToHexString(hash.GetHashAndReset()), file.Sha256, StringComparison.OrdinalIgnoreCase);

    /// <summary>The record of an installed model; null when it is missing, unreadable or of another model.</summary>
    private async ValueTask<InstalledModel?> ReadRecordAsync(string id, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(Path.Combine(FolderOf(id), ManifestRules.RecordFileName), ModelDisk.Reading);
            var record = await JsonSerializer.DeserializeAsync(stream, ModelJson.Default.InstalledModel, cancellationToken);
            if (record is null || record.Model.Id != id || (record.InstalledBy is not null && !ManifestRules.IsValidApplication(record.InstalledBy)))
            {
                return null;
            }
            ManifestRules.Check(record.Model);
            return record;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException or JsonException or ModelException)
        {
            return null;
        }
    }

    private static async ValueTask WriteRecordAsync(string path, InstalledModel record, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(stream, record, ModelJson.Default.InstalledModel, cancellationToken);
        stream.Flush(flushToDisk: true);
    }

    private void EnsureFreeSpace(ModelManifest model, HashSet<ModelFile> intact, string? downloads)
    {
        var needed = model.TotalBytes + _options.FreeSpaceReserveBytes;
        if (downloads is not null)
        {
            needed -= model.Files.Where(file => !intact.Contains(file)).Sum(file =>
                new FileInfo(PartialOf(downloads, file)) is { Exists: true } partial ? Math.Min(partial.Length, file.SizeBytes) : 0);
        }
        if (_disk.GetFreeBytes(_root) is { } free && free < needed)
        {
            throw DiskFull(needed);
        }
    }

    private static ModelException DiskFull(long requiredBytes, Exception? innerException = null) =>
        new(EngineMessage.Create(EngineMessageCodes.ModelDiskFull, ("RequiredBytes", requiredBytes)), innerException);

    /// <summary>Waits until no other installation of the model runs. The operating system frees the lock of a process that dies.</summary>
    private async ValueTask<IDisposable> LockAsync(string id, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ModelFolderUse.TryLock(LockOf(id)) is { } held)
            {
                return held;
            }
            await Task.Delay(LockRetry, cancellationToken);
        }
    }

    private string LockOf(string id) => Path.Combine(Locks, id + ".lock");

    private async ValueTask CleanUpAsync(CancellationToken cancellationToken)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var folder in new[] { Staging, Replaced, Downloads }.Where(Directory.Exists))
        {
            EnsureNoLink(folder);
            ids.UnionWith(Directory.GetDirectories(folder).Select(path => Path.GetFileName(path)).Where(ManifestRules.IsValidId));
        }
        if (ids.Count == 0)
        {
            return;
        }
        CreateFolder(Locks);
        foreach (var id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var held = ModelFolderUse.TryLock(LockOf(id));
            if (held is null)
            {
                // The model is being installed right now, so nothing was left behind.
                continue;
            }
            await CleanUpAsync(id);
            var downloads = new DirectoryInfo(Path.Combine(Downloads, id));
            var oldest = (_options.Time.GetUtcNow() - _options.PartialDownloadLifetime).UtcDateTime;
            if (downloads.Exists && downloads.EnumerateFiles().All(file => file.LastWriteTimeUtc < oldest))
            {
                await ModelDisk.TryDeleteFolderAsync(downloads.FullName);
            }
        }
    }

    /// <summary>Removes what an interrupted installation of the model left; the caller holds its lock.</summary>
    private async ValueTask CleanUpAsync(string id)
    {
        await ModelDisk.TryDeleteFolderAsync(Path.Combine(Staging, id));
        var replaced = Path.Combine(Replaced, id);
        if (Directory.Exists(replaced) && !Path.Exists(FolderOf(id)))
        {
            // It ended between the two renames: the previous version goes back to its place.
            await _disk.MoveFolderAsync(replaced, FolderOf(id));
        }
        await ModelDisk.TryDeleteFolderAsync(replaced);
    }

    private string FolderOf(string id) => Path.Combine(_root, id);

    private static string PartialOf(string downloads, ModelFile file) =>
        // Two files of a model can have the same content, so the place is part of the name.
        Path.Combine(downloads, $"{file.Sha256.ToLowerInvariant()}-{Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(file.Path)))[..16]}.partial");

    private static void CreateFolder(string path)
    {
        Directory.CreateDirectory(path);
        EnsureNoLink(path);
    }

    /// <summary>A link in place of a folder would lead the installer out of the models folder.</summary>
    private static void EnsureNoLink(string path)
    {
        if (new DirectoryInfo(path).LinkTarget is not null)
        {
            throw new ModelException(new EngineMessage(EngineMessageCodes.ModelFolderAccessFailed));
        }
    }

    /// <summary>Gives the errors of the models folder a code.</summary>
    private static async ValueTask<T> GuardAsync<T>(Func<ValueTask<T>> action, long requiredBytes)
    {
        try
        {
            return await action();
        }
        catch (IOException exception) when (ModelDisk.IsDiskFull(exception))
        {
            throw DiskFull(requiredBytes, exception);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ModelException(new EngineMessage(EngineMessageCodes.ModelFolderAccessFailed), exception);
        }
    }

    private void Publish(InstallRun run, ModelInstallOutcome outcome, string? errorCode = null) =>
        _options.Events?.Publish(new ModelInstallFinished(
            run.Model.Id,
            outcome,
            run.Started is { } started ? _options.Time.GetElapsedTime(started) : TimeSpan.Zero,
            run.TransferredBytes)
        {
            ErrorCode = errorCode,
        });

    private sealed class InstallRun(ModelManifest model, IModelSource source, IProgress<ModelInstallProgress>? progress)
    {
        private readonly long _interval = Math.Max(1, model.TotalBytes / 200);
        private ModelInstallProgress? _last;

        public ModelManifest Model => model;

        public IModelSource Source => source;

        public long? Started { get; set; }

        public long TransferredBytes { get; set; }

        public void Report(ModelInstallStep step, long done)
        {
            if (progress is null
                || (_last is { } last && last.Step == step
                    && (done == last.DoneBytes || (Math.Abs(done - last.DoneBytes) < _interval && done != model.TotalBytes))))
            {
                return;
            }
            _last = new ModelInstallProgress(model.Id, step, done, model.TotalBytes);
            progress.Report(_last);
        }
    }
}
