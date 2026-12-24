// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>Options of <see cref="OnnxModelPreparation.RunAsync"/>.</summary>
/// <param name="CacheFolder">
/// The folder for prepared models, a full path outside the folder of the model; for the device, it is <see cref="OnnxProviderTarget.PreparedModelsFolder"/>.
/// It is created when it is missing. A compiled model is code that the device runs: only the application may be able to write there. Several
/// applications or processes of one user can share it. What is no longer needed is deleted by the application, while no model is loaded.
/// </param>
public sealed record ModelPreparationOptions(string CacheFolder)
{
    /// <summary>The time for all shapes together. Then the helper is ended, and the result is <see cref="ModelPreparationState.Failed"/>. Default: 60 minutes.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(60);

    /// <summary>
    /// The part of the computing time that the provider itself must have, 0 to 1. A provider can leave operators to the processor without an error; below
    /// this value the result is <see cref="ModelPreparationState.Unsuitable"/>. Default: 0.5.
    /// </summary>
    public double MinProviderShare { get; init; } = 0.5;

    /// <summary>
    /// The smallest cosine between the vectors of the device and of the processor. Below it the result is <see cref="ModelPreparationState.Unsuitable"/>.
    /// Lower it only when your <see cref="IDeviceVectorPolicy"/> accepts such a device. Default: 0.99, as in <see cref="DeviceVectorPolicies.Default"/>.
    /// </summary>
    public double MinCosine { get; init; } = 0.99;

    /// <summary>
    /// Starts the helper process. Null: the .NET host of the app runs this package. A self-contained or single-file app has none and uses
    /// <see cref="OnnxHelperCommand.ThisApplication"/>.
    /// </summary>
    public OnnxHelperCommand? Helper { get; init; }
}

/// <summary>How a preparation ended.</summary>
public enum ModelPreparationState
{
    /// <summary>The device can load the model.</summary>
    Ready = 0,

    /// <summary>The model does not fit the device; trying again gives the same result.</summary>
    Unsuitable = 1,

    /// <summary>It could not be found out, for example because the compiler has ended the helper or the device is missing.</summary>
    Failed = 2,
}

/// <summary>The result of a preparation.</summary>
/// <param name="State">How it ended.</param>
/// <param name="Shapes">What was found about each shape. After a problem, only the shapes up to it.</param>
/// <param name="Problem">
/// Why the model is not ready; null when it is. <see cref="EngineMessageCodes.EmbeddingPreparationFailed"/> with its reason, or an error of the device
/// or its library.
/// </param>
public sealed record ModelPreparation(ModelPreparationState State, IReadOnlyList<PreparedShape> Shapes, EngineMessage? Problem);

/// <summary>What was found about one shape of a device.</summary>
/// <param name="Shape">The shape.</param>
/// <param name="CompileTime">How long the provider needed to compile the model.</param>
/// <param name="RunTime">One inference with a full batch, after another one to warm up.</param>
/// <param name="MinCosine">The smallest cosine between the vectors of the device and of the processor over a few short texts.</param>
/// <param name="ProviderShare">
/// The part of the computing time that the provider had, by the profile of ONNX Runtime, 0 to 1; the rest ran on the processor. Null: the profile does
/// not tell.
/// </param>
public sealed record PreparedShape(EmbeddingInputShape Shape, TimeSpan CompileTime, TimeSpan RunTime, double MinCosine, double? ProviderShare);

/// <summary>How far a preparation is.</summary>
/// <param name="Finished">The shapes that are done.</param>
/// <param name="Total">All shapes.</param>
/// <param name="Current">The shape the helper works on; null at the end.</param>
public sealed record ModelPreparationProgress(int Finished, int Total, EmbeddingInputShape? Current);

/// <summary>
/// Compiles a model for a device with fixed shapes, above all an NPU, before it is used, and tries the result out. It runs in a helper process,
/// because the compiler of a vendor can end its process and can need minutes and much memory. The application decides when.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>The result is kept in a folder of the application, under a name made of the model file, the provider library, the version of ONNX
/// Runtime, the settings and the shapes. When one of them changes, the model has to be prepared again. An update of a driver, or of files the library
/// loads in turn, is not noticed here; the device check of every load compares the vectors.</item>
/// <item>To load it, set <see cref="OnnxProviderTarget.PreparedModelsFolder"/>. The checksums of its files are compared before each load.</item>
/// <item>A function that picks one of several equal devices is code of the application and does not reach the helper: the target must name one
/// device alone.</item>
/// </list>
/// </remarks>
public static class OnnxModelPreparation
{
    /// <summary>
    /// Prepares a model, also when it was prepared before: a new result replaces the old one, a failure leaves it. Nothing is downloaded. Two
    /// preparations at the same time do not harm each other, but need the memory of both.
    /// </summary>
    /// <param name="model">The definition of the model.</param>
    /// <param name="folder">The folder with the files, for example from <see cref="IEmbeddingModelSource.OpenModelAsync"/>. The caller keeps it until the
    /// task has ended and disposes it then.</param>
    /// <param name="target">
    /// The device, with <see cref="OnnxProviderTarget.Shapes"/> and, unless the provider is a part of ONNX Runtime, with its
    /// <see cref="OnnxProviderTarget.LibraryPath"/>. <see cref="OnnxProviderTarget.PreparedModelsFolder"/> is not read.
    /// </param>
    /// <param name="options">The folder for the result, and the limits.</param>
    /// <param name="progress">Told when a shape begins and at the end. An exception of it is ignored.</param>
    /// <param name="cancellationToken">Ends the helper. Nothing is kept then.</param>
    /// <returns>What was found. Problems of the device, the library and the helper are a result, not an exception.</returns>
    /// <exception cref="ArgumentException">The definition, the target or an option is wrong.</exception>
    /// <exception cref="EmbeddingException">
    /// <see cref="EngineMessageCodes.EmbeddingModelMissing"/>, <see cref="EngineMessageCodes.EmbeddingModelInvalid"/>,
    /// <see cref="EngineMessageCodes.EmbeddingRuntimeMissing"/> or <see cref="EngineMessageCodes.EmbeddingRuntimeTooOld"/>: no device could load the model.
    /// </exception>
    /// <exception cref="InvalidOperationException">The app needs <see cref="ModelPreparationOptions.Helper"/>: it does not run on an installed .NET host.</exception>
    /// <exception cref="IOException">The cache folder cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The cache folder cannot be written.</exception>
    public static Task<ModelPreparation> RunAsync(
        OnnxEmbeddingModel model, ModelFolderLease folder, OnnxProviderTarget target, ModelPreparationOptions options,
        IProgress<ModelPreparationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        Check(model, folder, target);
        var cacheFolder = PreparedModelCache.FullPath(options.CacheFolder, nameof(options));
        if (IsInside(cacheFolder, folder.Folder))
        {
            throw new ArgumentException("The cache folder must be outside the folder of the model.", nameof(options));
        }
        if (options.Timeout <= TimeSpan.Zero || options.Timeout > TimeSpan.FromDays(7))
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.Timeout, "The time must be above zero and at most 7 days.");
        }
        if (options.MinProviderShare is not (>= 0 and <= 1) || options.MinCosine is not (>= -1 and <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "A share is between 0 and 1, a cosine between -1 and 1.");
        }
        var device = new ProviderModule(target with { PreparedModelsFolder = null }, null, OnnxProviderLibraries.Registry);
        var helper = options.Helper ?? OnnxHelperCommand.DotnetHost();
        return Task.Run(
            () => PrepareAsync(model, folder, target, device, options with { CacheFolder = cacheFolder, Helper = helper }, progress, cancellationToken),
            cancellationToken);
    }

    /// <summary>
    /// The result of an earlier preparation: <see cref="ModelPreparationState.Ready"/> or <see cref="ModelPreparationState.Unsuitable"/>. Null: not
    /// prepared, or for another model file, library, version of ONNX Runtime, setting or shape, or a file was changed. It starts nothing, but reads
    /// the model, the library and the prepared files to compare them, so call it on a thread that may wait.
    /// </summary>
    /// <param name="model">The definition of the model.</param>
    /// <param name="folder">The folder with its files. The caller disposes it.</param>
    /// <param name="target">The device. <see cref="OnnxProviderTarget.PreparedModelsFolder"/> is not read.</param>
    /// <param name="cacheFolder"><see cref="ModelPreparationOptions.CacheFolder"/>.</param>
    /// <exception cref="ArgumentException">The definition or the target is wrong, or the path is not a full path.</exception>
    /// <exception cref="EmbeddingException">The model or ONNX Runtime cannot be used, as in <see cref="RunAsync"/>.</exception>
    public static ModelPreparation? Find(OnnxEmbeddingModel model, ModelFolderLease folder, OnnxProviderTarget target, string cacheFolder)
    {
        Check(model, folder, target);
        var cache = new PreparedModelCache(PreparedModelCache.FullPath(cacheFolder, nameof(cacheFolder)));
        var device = new ProviderModule(target with { PreparedModelsFolder = null }, null, OnnxProviderLibraries.Registry);
        var (modelPath, _) = ModelFiles.Check(model, folder);
        try
        {
            var found = cache.Find(target, OnnxProviderLibraries.Registry, modelPath, FixedShapes.Of(device, model)!, CancellationToken.None);
            found.Files?.Dispose();
            return found.Preparation;
        }
        catch (EmbeddingException exception) when (IsOfDevice(exception))
        {
            return null;
        }
    }

    private static void Check(OnnxEmbeddingModel model, ModelFolderLease folder, OnnxProviderTarget target)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(target);
        model.Validate();
        if (target.Shapes is null)
        {
            throw new ArgumentException("A model is prepared for fixed shapes; the target names none.", nameof(target));
        }
    }

    private static async Task<ModelPreparation> PrepareAsync(
        OnnxEmbeddingModel model, ModelFolderLease folder, OnnxProviderTarget target, ProviderModule device, ModelPreparationOptions options,
        IProgress<ModelPreparationProgress>? progress, CancellationToken cancellationToken)
    {
        var (modelPath, _) = ModelFiles.Check(model, folder);
        EmbeddingInputShape[] shapes;
        string key;
        try
        {
            shapes = FixedShapes.Of(device, model)!;
            var inputs = GraphInputs.Read(modelPath);
            foreach (var shape in shapes)
            {
                FixedShapes.Device(device, inputs, shape);
            }
            key = PreparedModelCache.KeyOf(target, OnnxProviderLibraries.Registry, modelPath, shapes, cancellationToken);
        }
        catch (EmbeddingException exception) when (IsOfDevice(exception))
        {
            var tooShort = exception.ErrorCode == EngineMessageCodes.EmbeddingDeviceShapesTooShort;
            return new(tooShort ? ModelPreparationState.Unsuitable : ModelPreparationState.Failed, [], exception.EngineMessage);
        }
        catch (NotSupportedException)
        {
            // Above all the key/value cache of a model that generates text: its length is not fixed.
            return new(ModelPreparationState.Unsuitable, [], PreparationAnswer.Failure("input"));
        }
        catch (InvalidDataException exception)
        {
            throw OnnxEmbeddingProvider.Unusable(exception);
        }

        var cache = new PreparedModelCache(options.CacheFolder);
        ModelPreparation result;
        using (var run = cache.Begin(key))
        {
            var request = new PreparationRequest
            {
                Marker = run.Name, Model = model.ToJson(), ModelFolder = Path.GetFullPath(folder.Folder), Target = target with { PreparedModelsFolder = null },
                Shapes = shapes, OutputFolder = run.Folder, MinProviderShare = options.MinProviderShare, MinCosine = options.MinCosine,
            };
            var (failure, answer) = await PreparationProcess.RunAsync(
                options.Helper!, request, options.Timeout, place => Report(progress, new(place, shapes.Length, shapes[place])), cancellationToken);
            result = answer is null ? new(ModelPreparationState.Failed, [], PreparationAnswer.Failure(failure!)) : Judge(answer, shapes, options);
            if (result.State != ModelPreparationState.Failed)
            {
                try
                {
                    Directory.Delete(request.WorkFolder, recursive: true);
                    cache.Save(run, result, answer!.Shapes, cancellationToken);
                    run.Keep();
                }
                catch (InvalidDataException)
                {
                    result = new(ModelPreparationState.Failed, result.Shapes, PreparationAnswer.Failure("answer"));
                }
            }
        }
        cache.Clean(key);
        Report(progress, new(shapes.Length, shapes.Length, null));
        return result;
    }

    private static ModelPreparation Judge(PreparationAnswer answer, EmbeddingInputShape[] shapes, ModelPreparationOptions options)
    {
        try
        {
            return answer.Judge(shapes, options.MinProviderShare, options.MinCosine);
        }
        catch (InvalidDataException)
        {
            return new(ModelPreparationState.Failed, [], PreparationAnswer.Failure("answer"));
        }
    }

    private static void Report(IProgress<ModelPreparationProgress>? progress, ModelPreparationProgress value)
    {
        try
        {
            progress?.Report(value);
        }
        catch (Exception)
        {
            // A display that fails does not cost an hour of compiling.
        }
    }

    private static bool IsOfDevice(EmbeddingException exception) =>
        exception.ErrorCode is EngineMessageCodes.EmbeddingDeviceShapesTooShort or EngineMessageCodes.EmbeddingProviderLibraryFailed;

    private static bool IsInside(string path, string folder)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(folder), path);
        return relative == "." || !(relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative));
    }
}
