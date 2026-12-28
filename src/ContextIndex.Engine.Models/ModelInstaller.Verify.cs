// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;

namespace ContextIndex.Engine.Models;

// Looking at files without installing them.
public sealed partial class ModelInstaller
{
    /// <summary>
    /// The folders in the models folder that have model files (GGUF or ONNX) and no readable record, for example copied there by hand, sorted
    /// by name; also folders whose names are not ids. <see cref="ListModelsAsync"/> does not have them: nothing pins their content.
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
                return new ModelVerification(model, location.Folder, files);
            },
            requiredBytes: 0);
    }

    /// <summary>
    /// Computes the checksum of one file, anywhere, and says which file of a catalog model it is, whatever its name: for a file a user copied
    /// by hand.
    /// </summary>
    /// <exception cref="ModelException">The file cannot be read (<see cref="EngineMessageCodes.ModelFolderAccessFailed"/>).</exception>
    public ValueTask<ModelFileIdentification> IdentifyFileAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return GuardAsync(
            async () =>
            {
                var sha256 = await Sha256OfAsync(path, cancellationToken);
                var size = new FileInfo(path).Length;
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

    private static async ValueTask<string> Sha256OfAsync(string path, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await HashAsync(path, hash, cancellationToken);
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
