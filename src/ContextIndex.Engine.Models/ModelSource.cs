// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Models;

/// <summary>
/// Where the files of a model come from: a folder (<see cref="FromDirectory"/>) or a download (<see cref="HuggingFaceClient"/>). The
/// installer checks what it gets, so a source needs no checks of its own.
/// </summary>
public interface IModelSource
{
    /// <summary>
    /// Whether a partial transfer is worth keeping: the installer then keeps it after a failure and asks for the rest next time.
    /// </summary>
    bool SupportsResume { get; }

    /// <summary>
    /// Opens a file of a model at <paramref name="offset"/>. A source that cannot start there returns the whole file
    /// (<see cref="ModelContent.Offset"/> 0).
    /// </summary>
    /// <exception cref="ModelException">The source does not have the file or refuses it.</exception>
    /// <exception cref="IOException">The file cannot be read; the installer reports an interrupted transfer.</exception>
    ValueTask<ModelContent> OpenAsync(ModelManifest model, ModelFile file, long offset, CancellationToken cancellationToken);

    /// <summary>A folder with the files of one model at their <see cref="ModelFile.Path"/>, for example one shipped with the application.</summary>
    static IModelSource FromDirectory(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        return new DirectoryModelSource(Path.GetFullPath(folder));
    }
}

/// <summary>The content of a model file from <paramref name="offset"/> to its end.</summary>
/// <param name="stream">The content; disposed with this object.</param>
/// <param name="offset">The position in the file where the stream starts.</param>
/// <param name="owner">Something else to dispose with the stream, for example the response it belongs to.</param>
public sealed class ModelContent(Stream stream, long offset = 0, IDisposable? owner = null) : IAsyncDisposable
{
    /// <summary>The content from <see cref="Offset"/> on.</summary>
    public Stream Stream { get; } = stream;

    /// <summary>The position in the file where <see cref="Stream"/> starts.</summary>
    public long Offset { get; } = offset;

    /// <summary>Closes the stream and its owner.</summary>
    public async ValueTask DisposeAsync()
    {
        await Stream.DisposeAsync();
        owner?.Dispose();
    }
}

internal sealed class DirectoryModelSource(string folder) : IModelSource
{
    public bool SupportsResume => false;

    public ValueTask<ModelContent> OpenAsync(ModelManifest model, ModelFile file, long offset, CancellationToken cancellationToken)
    {
        try
        {
            var stream = new FileStream(Path.Combine(folder, file.Path), ModelDisk.Reading);
            stream.Position = offset;
            return ValueTask.FromResult(new ModelContent(stream, offset));
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            throw ModelException.OfFile(EngineMessageCodes.ModelFileMissing, file, exception);
        }
    }
}
