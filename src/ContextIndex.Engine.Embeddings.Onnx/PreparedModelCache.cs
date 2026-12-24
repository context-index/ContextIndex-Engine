// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using System.Text.Json;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>What is known about a prepared model. Dispose <see cref="Files"/>.</summary>
/// <param name="Missing">Why it cannot be loaded: <c>missing</c>, <c>changed</c> or <c>unsuitable</c>; null when it can.</param>
internal sealed record PreparedLookup(string? Missing)
{
    /// <summary>The result of the preparation; null when there is none that counts.</summary>
    public ModelPreparation? Preparation { get; init; }

    public PreparedFiles? Files { get; init; }
}

/// <summary>
/// The folder with prepared models. A model has the folder of its key, with a record and one folder per run:
/// <code>
/// &lt;key&gt;/preparation.json     what was found, the run that counts and the checksums of its files
/// &lt;key&gt;/&lt;run&gt;/s0, s1, …     the files of each shape
/// &lt;key&gt;/&lt;run&gt;.lock           held alone while the run is made or deleted, and shared while it is loaded
/// </code>
/// The record is replaced in one step, so a crash leaves the old result or the new one. A run no record names is deleted by the next
/// preparation of the same key.
/// </summary>
internal sealed class PreparedModelCache(string root)
{
    private const string RecordFile = "preparation.json";
    private const string LockExtension = ".lock";
    private const int CurrentFormat = 1;
    private const int MaxFiles = 10_000;
    private const int LockTries = 40;

    private static readonly TimeSpan LockWait = TimeSpan.FromMilliseconds(50);

    /// <summary>A path that does not depend on the working directory.</summary>
    public static string FullPath(string path, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path, parameter);
        return Path.IsPathFullyQualified(path)
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))
            : throw new ArgumentException("A full path to the folder is needed.", parameter);
    }

    /// <summary>
    /// The name for a prepared model: the hash of everything a compiled model depends on. When the model, the library, ONNX Runtime, a setting
    /// or a shape is another one, so is the name, and nothing is found. Settings appear nowhere else: they can contain paths.
    /// </summary>
    /// <exception cref="EmbeddingException">The library or the graph cannot be read, or there is no native ONNX Runtime.</exception>
    public static string KeyOf(
        OnnxProviderTarget target, ProviderLibraryRegistry libraries, string graphPath, EmbeddingInputShape[] shapes, CancellationToken cancellationToken)
    {
        string? library = null;
        if (target.LibraryPath is { } path)
        {
            using var file = ProviderLibraryRegistry.Open(path);
            library = Hash(file, cancellationToken);
        }
        var parts = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Format = CurrentFormat,
            Graph = HashGraph(graphPath, cancellationToken),
            Library = library,
            Runtime = libraries.RuntimeVersion(),
            target.ProviderName,
            Kind = (int)target.Kind,
            target.VendorId,
            target.HardwareId,
            target.CacheFolderOption,
            ProviderOptions = new SortedDictionary<string, string>(target.ProviderOptions.ToDictionary(), StringComparer.Ordinal),
            SessionConfig = new SortedDictionary<string, string>(target.SessionConfig.ToDictionary(), StringComparer.Ordinal),
            Shapes = shapes.Select(shape => new[] { shape.Texts, shape.Tokens }),
        });
        // 128 bits: a full hash would make the paths of the files long.
        return Convert.ToHexStringLower(SHA256.HashData(parts))[..32];
    }

    /// <exception cref="EmbeddingException">As in <see cref="KeyOf"/>.</exception>
    public PreparedLookup Find(
        OnnxProviderTarget target, ProviderLibraryRegistry libraries, string graphPath, EmbeddingInputShape[] shapes, CancellationToken cancellationToken) =>
        Directory.Exists(root)
            ? Find(KeyOf(target, libraries, graphPath, shapes, cancellationToken), shapes, holdFiles: target.CacheFolderOption is null, cancellationToken)
            : new("missing");

    /// <param name="key">The name of the model.</param>
    /// <param name="shapes">Its shapes.</param>
    /// <param name="holdFiles">Keeps the files open, so that on Windows nobody can change them. A cache of a provider may need to be written.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    public PreparedLookup Find(string key, EmbeddingInputShape[] shapes, bool holdFiles, CancellationToken cancellationToken)
    {
        for (var tries = 0; ; tries++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ReadRecord(key) is not { } record)
            {
                return new("missing");
            }
            if (record.ToPreparation(shapes) is not { } preparation)
            {
                return new("changed");
            }
            if (preparation.State != ModelPreparationState.Ready)
            {
                return new("unsuitable") { Preparation = preparation };
            }
            var hold = new List<IDisposable>();
            var complete = false;
            try
            {
                hold.Add(new FileStream(LockPath(key, record.Run), FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0));
                complete = Check(record, Path.Combine(root, key, record.Run), holdFiles ? hold : null, cancellationToken);
                if (complete)
                {
                    return new((string?)null) { Preparation = preparation, Files = new PreparedFiles(Path.Combine(root, key, record.Run), hold) };
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Another process has just made it, or deletes it after it has made a newer one.
            }
            finally
            {
                if (!complete)
                {
                    hold.ForEach(held => held.Dispose());
                }
            }
            if (tries >= LockTries || (hold.Count > 0 && ReadRecord(key)?.Run == record.Run))
            {
                return new("changed");
            }
            Thread.Sleep(LockWait);
        }
    }

    /// <summary>Begins a new run: an empty folder that no other process takes for a rest.</summary>
    public PreparationRun Begin(string key)
    {
        Directory.CreateDirectory(Path.Combine(root, key));
        var run = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        // The name is new, so nobody else has the lock.
        var alone = ModelFolderUse.TryLock(LockPath(key, run))!;
        return new PreparationRun(this, key, run, Directory.CreateDirectory(Path.Combine(root, key, run)).FullName, alone);
    }

    /// <summary>Makes the result of a run the one that counts.</summary>
    /// <exception cref="InvalidDataException">A file has a name that cannot be recorded, is a link, or there are too many or none.</exception>
    public void Save(PreparationRun run, ModelPreparation preparation, IReadOnlyList<PreparedShapeFindings> findings, CancellationToken cancellationToken)
    {
        ModelFileRecord[] files = preparation.State == ModelPreparationState.Ready ? [.. Record(run.Folder, cancellationToken)] : [];
        if (preparation.State == ModelPreparationState.Ready && !Enumerable.Range(0, findings.Count).Select(PreparationRequest.ShapeFolder)
            .All(folder => files.Any(file => file.Path.StartsWith(folder + "/", StringComparison.Ordinal))))
        {
            throw new InvalidDataException("A shape has no file.");
        }
        var record = new PreparationRecord
        {
            Format = CurrentFormat,
            Run = run.Name,
            State = preparation.State.ToString(),
            Shapes = [.. findings],
            Problem = preparation.Problem is { } problem ? StoredProblem.Of(problem) : null,
            Files = files,
        };
        var path = Path.Combine(root, run.Key, RecordFile);
        var temporary = Path.Combine(root, run.Key, run.Name + ".tmp");
        File.WriteAllBytes(temporary, PreparationAnswer.Write(record));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Deletes the runs of a key that no record names and nobody uses: older ones, and those of a process that ended too early.</summary>
    public void Clean(string key)
    {
        var folder = Path.Combine(root, key);
        foreach (var run in Directory.EnumerateDirectories(folder).Select(path => Path.GetFileName(path)).Where(IsRunName).ToList())
        {
            using var alone = TryLock(LockPath(key, run));
            // Read under the lock: the record names a run before its lock is let go.
            if (alone is not null && !(ReadRecord(key) is { } record && record.Run == run))
            {
                Delete(key, run);
            }
        }
    }

    private static IDisposable? TryLock(string path)
    {
        try
        {
            return ModelFolderUse.TryLock(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Deletes a run whose lock is held. What cannot be deleted, for example a file a session still uses, stays for the next time.</summary>
    internal void Delete(string key, string run)
    {
        try
        {
            Directory.Delete(Path.Combine(root, key, run), recursive: true);
            if (!OperatingSystem.IsWindows())
            {
                // No other run ever gets this name, so nobody can hold a second lock of it. Windows deletes it after the lock.
                File.Delete(LockPath(key, run));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // See above.
        }
    }

    internal string LockPath(string key, string run) => Path.Combine(root, key, run + LockExtension);

    /// <summary>The record of a key; null when there is none or it is damaged.</summary>
    private PreparationRecord? ReadRecord(string key)
    {
        try
        {
            return PreparationAnswer.Read<PreparationRecord>(Path.Combine(root, key, RecordFile)) is { Format: CurrentFormat } record && IsRunName(record.Run)
                ? record
                : null;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsRunName(string name) => name.Length == 32 && name.All(char.IsAsciiHexDigitLower);

    /// <summary>Compares the files with the record. Files the record does not name are ignored: a provider can add some to its cache.</summary>
    private static bool Check(PreparationRecord record, string folder, List<IDisposable>? hold, CancellationToken cancellationToken)
    {
        foreach (var (name, sha256, sizeBytes) in record.Files)
        {
            var file = new FileStream(Path.Combine(folder, name), FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0, FileOptions.SequentialScan);
            hold?.Add(file);
            var same = file.Length == sizeBytes && Hash(file, cancellationToken) == sha256;
            if (hold is null)
            {
                file.Dispose();
            }
            if (!same)
            {
                return false;
            }
        }
        return true;
    }

    private static List<ModelFileRecord> Record(string folder, CancellationToken cancellationToken)
    {
        var files = new List<ModelFileRecord>();
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) || files.Count == MaxFiles)
            {
                throw new InvalidDataException("The provider has made a link or too many files.");
            }
            if (entry is not FileInfo file)
            {
                continue;
            }
            var name = Path.GetRelativePath(folder, file.FullName).Replace(Path.DirectorySeparatorChar, '/');
            if (!PreparationRecord.IsFileName(name))
            {
                throw new InvalidDataException("The provider has made a file with a name that cannot be recorded.");
            }
            using var content = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0, FileOptions.SequentialScan);
            files.Add(new ModelFileRecord(name, Hash(content, cancellationToken), content.Length));
        }
        return files;
    }

    /// <summary>The hash of a graph and of the files it takes weights from.</summary>
    /// <exception cref="EmbeddingException">The graph is damaged, or a weight file is missing or outside its folder.</exception>
    private static string HashGraph(string path, CancellationToken cancellationToken)
    {
        try
        {
            var folder = Path.GetDirectoryName(path)!;
            var hashes = new List<string>();
            using (var graph = OpenPart(path))
            {
                hashes.Add(Hash(graph, cancellationToken));
            }
            foreach (var name in OnnxGraphFile.Read(path, cancellationToken).WeightFiles)
            {
                using var weights = PreparationRecord.IsFileName(name.Replace('\\', '/'))
                    ? OpenPart(Path.Combine(folder, name)) : throw new InvalidDataException("The graph takes weights from outside its folder.");
                hashes.Add(name);
                hashes.Add(Hash(weights, cancellationToken));
            }
            return string.Join('\n', hashes);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            throw new EmbeddingException(EngineMessage.Create(EngineMessageCodes.EmbeddingModelInvalid, ("Reason", "model")), exception);
        }

        static FileStream OpenPart(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0, FileOptions.SequentialScan);
    }

    private static string Hash(FileStream file, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1024 * 1024];
        int read;
        while ((read = file.Read(buffer)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}

/// <summary>One preparation in the cache. Disposed without <see cref="Keep"/>, it leaves nothing behind.</summary>
internal sealed class PreparationRun(PreparedModelCache cache, string key, string name, string folder, IDisposable alone) : IDisposable
{
    private bool _keep;

    public string Key => key;

    public string Name => name;

    public string Folder => folder;

    /// <summary>The record names this run now.</summary>
    public void Keep() => _keep = true;

    public void Dispose()
    {
        if (!_keep)
        {
            cache.Delete(key, name);
        }
        alone.Dispose();
        if (!_keep && OperatingSystem.IsWindows())
        {
            try
            {
                File.Delete(cache.LockPath(key, name));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // An empty file.
            }
        }
    }
}

/// <summary>The file with the result of a preparation.</summary>
internal sealed record PreparationRecord
{
    public required int Format { get; init; }

    /// <summary>The run the files belong to.</summary>
    public required string Run { get; init; }

    /// <summary><see cref="ModelPreparationState.Ready"/> or <see cref="ModelPreparationState.Unsuitable"/>; a failure is not kept.</summary>
    public required string State { get; init; }

    public required PreparedShapeFindings[] Shapes { get; init; }

    public required StoredProblem? Problem { get; init; }

    public required ModelFileRecord[] Files { get; init; }

    /// <summary>The result; null when the record cannot be right.</summary>
    public ModelPreparation? ToPreparation(EmbeddingInputShape[] shapes)
    {
        ModelPreparationState? state = State switch
        {
            nameof(ModelPreparationState.Ready) when Problem is null && Shapes.Length == shapes.Length && Files.Length > 0 => ModelPreparationState.Ready,
            nameof(ModelPreparationState.Unsuitable) when Problem is not null && Shapes.Length <= shapes.Length => ModelPreparationState.Unsuitable,
            _ => null,
        };
        try
        {
            return state is { } known && Files.All(file => IsFileName(file.Path) && file.SizeBytes >= 0)
                ? new ModelPreparation(known, PreparationAnswer.ToShapes(Shapes, shapes), Problem?.ToMessage())
                : null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>A path inside the folder on every system: no "..", no drive, no absolute path. Windows drops a dot or a space at the end of a name.</summary>
    public static bool IsFileName(string path) => path.Split('/').All(part =>
        part.Length > 0 && part[^1] is not ('.' or ' ') && !part.Any(c => c is '\\' or ':' || char.IsControl(c)));
}
