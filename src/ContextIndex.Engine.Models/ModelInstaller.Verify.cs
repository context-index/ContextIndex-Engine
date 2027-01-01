// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;

namespace ContextIndex.Engine.Models;

// Looking at files without installing them.
public sealed partial class ModelInstaller
{
    /// <summary>
    /// The folders in the models folder that have model files (GGUF or ONNX) and no readable record, for example copied there by hand, sorted
    /// by name; also folders whose names are not ids. <see cref="ListModelsAsync(CancellationToken)"/> does not have them: nothing pins their
    /// content.
    /// <see cref="InstallAsync"/> or <see cref="AdoptInPlaceAsync"/> takes one over. It reads no more than the first bytes of a file.
    /// A folder that cannot be read, or whose record cannot, is left out.
    /// </summary>
    public ValueTask<IReadOnlyList<UnrecordedModelFolder>> ListUnrecordedModelsAsync(CancellationToken cancellationToken = default) =>
        GuardAsync<IReadOnlyList<UnrecordedModelFolder>>(
            async () =>
            {
                var found = new List<UnrecordedModelFolder>();
                if (!Directory.Exists(_root))
                {
                    return found;
                }
                var referenced = new List<string>();
                foreach (var id in ReferencedIds())
                {
                    if (await ReadReferenceAsync(id, cancellationToken) is { Folder: { } folder })
                    {
                        referenced.Add(folder);
                    }
                }
                foreach (var folder in new DirectoryInfo(_root).GetDirectories().OrderBy(folder => folder.Name, StringComparer.Ordinal))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        if (folder.LinkTarget is not null || folder.Name.StartsWith('.') || referenced.Contains(folder.FullName, FileNames))
                        {
                            continue;
                        }
                        var id = folder.Name.ToLowerInvariant();
                        var isId = ManifestRules.IsValidId(id);
                        if (isId && await ReadRecordAsync(id, cancellationToken) is not null)
                        {
                            continue;
                        }
                        var files = ListFiles(folder.FullName).Where(file => IsModelFile(folder.FullName, file)).Select(file => file.Path).ToList();
                        if (files.Count > 0)
                        {
                            found.Add(new UnrecordedModelFolder(folder.Name, folder.FullName, files)
                            {
                                ModelId = isId ? id : null,
                                CatalogModel = isId ? _options.Catalog.Find(id) : null,
                            });
                        }
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        // Not readable now, for example while another program writes it: the other folders are still listed.
                    }
                }
                return found;
            },
            requiredBytes: 0);

    /// <summary>
    /// Computes the checksum of every file of a model, wherever it is (installed, referenced or a folder without a record), and compares it
    /// with the catalog, or else with the record. It changes nothing.
    /// <para>
    /// The folder is the one the installer uses for the id everywhere else: the exact id first, else a name that differs only in capitals.
    /// Of a model the catalog has, the files are always compared with the catalog's own manifest, never with a record: a record of another
    /// application sharing the folder, or one left over from an earlier catalog revision, cannot make a model the catalog does not pin as
    /// such report itself valid. A record is used only for a model the catalog does not have.
    /// </para>
    /// </summary>
    /// <returns>Null when nothing says which files the model has, or it has no folder.</returns>
    public ValueTask<ModelVerification?> VerifyAsync(string modelId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modelId);
        modelId = Canonical(modelId);
        return GuardAsync<ModelVerification?>(
            async () =>
            {
                if (!ManifestRules.IsValidId(modelId))
                {
                    return null;
                }
                using var use = await UseAsync(modelId, cancellationToken);
                if (await LocateAsync(modelId, cancellationToken) is not { } location
                    // Catalog first, always: a record never overrides what the catalog pins for an id it has.
                    || (_options.Catalog.Find(modelId) ?? location.Record?.Model) is not { } model)
                {
                    return null;
                }
                var files = new List<VerifiedModelFile>();
                foreach (var file in model.Files)
                {
                    var path = Path.Combine(location.Folder, file.Path);
                    files.Add(new VerifiedModelFile(
                        file.Path, file.Sha256, File.Exists(path) ? await Sha256OfAsync(path, cancellationToken) : null,
                        File.Exists(path) ? new FileInfo(path).Length : null)
                    {
                        ExpectedSizeBytes = file.SizeBytes,
                    });
                }
                return new ModelVerification(model, location.Folder, files) { UnpinnedFiles = UnpinnedProjectorFiles(location.Folder, model) };
            },
            requiredBytes: 0);
    }

    /// <summary>
    /// GGUF projector files (named with <c>mmproj</c>, the convention this package also uses to recognize one in a search result) in the
    /// folder that <paramref name="model"/> does not pin with a checksum of its own: a host that loads one has nothing to check it against.
    /// </summary>
    private static IReadOnlyList<string> UnpinnedProjectorFiles(string folder, ModelManifest model)
    {
        var pinned = new HashSet<string>(model.Files.Select(file => file.Path), FileNames);
        return [.. ListFiles(folder)
            .Where(file => !pinned.Contains(file.Path) && IsProjectorFileName(file.Path))
            .Select(file => file.Path)
            .OrderBy(path => path, StringComparer.Ordinal)];
    }

    private static bool IsProjectorFileName(string path) =>
        path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)
        && path[(path.LastIndexOf('/') + 1)..].Contains("mmproj", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Computes the checksum of one file, anywhere, and says which file of a catalog model it is, whatever its name: for a file a user copied
    /// by hand. <paramref name="progress"/> reports the share read so far (0 to 1), at most once per percent; called on the thread that reads
    /// the file: return at once.
    /// </summary>
    /// <exception cref="ModelException">The file cannot be read (<see cref="EngineMessageCodes.ModelFolderAccessFailed"/>).</exception>
    public ValueTask<ModelFileIdentification> IdentifyFileAsync(
        string path, CancellationToken cancellationToken = default, IProgress<double>? progress = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return GuardAsync(
            async () =>
            {
                var size = new FileInfo(path).Length;
                var reported = -1.0;
                var sha256 = await Sha256OfAsync(path, cancellationToken, done =>
                {
                    var share = size > 0 ? (double)done / size : 1;
                    if (progress is not null && share - reported >= 0.01)
                    {
                        reported = share;
                        progress.Report(share);
                    }
                });
                progress?.Report(1);
                foreach (var model in _options.Catalog.Models)
                {
                    if (model.Files.FirstOrDefault(file => file.SizeBytes == size && string.Equals(file.Sha256, sha256, StringComparison.OrdinalIgnoreCase))
                        is { } file)
                    {
                        return new ModelFileIdentification(sha256, size) { Model = model, File = file };
                    }
                }
                return new ModelFileIdentification(sha256, size);
            },
            requiredBytes: 0);
    }

    /// <summary>
    /// Adopts a model file found outside the models folder, whatever its name, into the installer: <see cref="IdentifyFileAsync(string, System.Threading.CancellationToken, System.IProgress{double}?)"/>
    /// says which catalog model it is, and it is then installed as <see cref="InstallFromDirectoryAsync"/> would. For a vision model,
    /// <paramref name="projectorFile"/> is its image projector (<see cref="ModelFileRoles.Projector"/>), identified the same way. Together,
    /// the two must be every file of the model: one with other files of its own (for example a tokenizer beside the weights) is not adopted
    /// this way; install it from a folder with all of them instead. Neither file is changed or deleted.
    /// </summary>
    /// <returns>
    /// Null when <paramref name="modelFile"/> is the image projector of a model, not a file of any model of the catalog, or the two together
    /// are not every file of the model they belong to.
    /// </returns>
    /// <exception cref="ModelException">As <see cref="InstallFromDirectoryAsync"/>.</exception>
    public async ValueTask<ModelInstallResult?> AdoptFileAsync(
        string modelFile, string? projectorFile = null, IProgress<ModelInstallProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelFile);
        if (await IdentifyFileAsync(modelFile, cancellationToken: cancellationToken) is not { Model: { } model, File: { } file }
            || file.Role == ModelFileRoles.Projector)
        {
            return null;
        }
        var files = new Dictionary<string, string>(StringComparer.Ordinal) { [file.Path] = modelFile };
        if (projectorFile is not null)
        {
            if (await IdentifyFileAsync(projectorFile, cancellationToken: cancellationToken) is not { Model.Id: var id, File: { } projector }
                || id != model.Id || projector.Path == file.Path)
            {
                return null;
            }
            files[projector.Path] = projectorFile;
        }
        if (files.Count != model.Files.Count)
        {
            return null;
        }
        var staging = Directory.CreateTempSubdirectory("ci-engine-adopt-");
        try
        {
            foreach (var (path, source) in files)
            {
                var target = Path.Combine(staging.FullName, path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                try
                {
                    File.CreateHardLink(target, source);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
                {
                    // Across drives, or a file system without hard links: a copy does as well, read once more by the install itself.
                    File.Copy(source, target);
                }
            }
            return await InstallFromDirectoryAsync(staging.FullName, model, progress, cancellationToken);
        }
        finally
        {
            await ModelDisk.TryDeleteFolderAsync(staging.FullName);
        }
    }

    private static async ValueTask<string> Sha256OfAsync(string path, CancellationToken cancellationToken, Action<long>? progress = null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await HashAsync(path, hash, cancellationToken, progress);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static bool IsModelFile(string folder, OtherFile file)
    {
        if (file.Path.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase))
        {
            return file.SizeBytes > 0;
        }
        try
        {
            return GgufFormat.IsGguf(file.Path) && GgufFormat.HasMagic(Path.Combine(folder, file.Path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
