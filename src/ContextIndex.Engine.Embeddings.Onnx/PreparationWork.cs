// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>The work of the helper: it compiles the model for each shape, loads the result again and tries it out.</summary>
internal static class PreparationWork
{
    /// <summary>
    /// Weights from this size on go to a file of their own, because a protocol buffer cannot have more than 2 GB. The small values stay: they can
    /// be sizes that ONNX Runtime needs to know in the graph.
    /// </summary>
    private const ulong ExternalWeightBytes = 128;

    /// <param name="request">The model, the device and the shapes.</param>
    /// <param name="progress">Gets the place of each shape when it begins.</param>
    public static PreparationAnswer Run(PreparationRequest request, Action<int> progress)
    {
        var findings = new List<PreparedShapeFindings>();
        try
        {
            Directory.CreateDirectory(request.WorkFolder);
            return Prepare(request, findings, progress);
        }
        catch (Exception exception)
        {
            return new PreparationAnswer
            {
                Shapes = [.. findings], ShapeCosine = null, Problem = StoredProblem.Of(OnnxEmbeddingProvider.Unusable(exception).EngineMessage),
            };
        }
    }

    private static PreparationAnswer Prepare(PreparationRequest request, List<PreparedShapeFindings> findings, Action<int> progress)
    {
        var model = OnnxEmbeddingModel.Parse(System.Text.Encoding.UTF8.GetBytes(request.Model));
        var tokenizer = EmbeddingTokenizer.Load(Path.Combine(request.ModelFolder, model.TokenizerFile), model.TokenizerIds);
        using var graph = DeviceGraph.File(Path.Combine(request.ModelFolder, model.ModelFile));
        var encoded = EmbeddingProbes.Encode(tokenizer, model.MaxInputTokens);
        var probes = encoded.Texts;
        if (probes.Length == 0)
        {
            // Nothing could tell that the vectors of the device are wrong.
            throw new EmbeddingException(encoded.Problem!);
        }
        // A shape that is shorter than a probe text gets its beginning.
        int[][][] texts =
        [
            .. request.Shapes.Select(shape => EmbeddingProbes.Encode(tokenizer, Math.Min(shape.Tokens, model.MaxInputTokens)).Texts),
        ];
        float[]?[][] expected;
        // Closed before the device gets the model, so its weights are not in memory twice.
        using (var processor = Open(ExecutionProviders.Cpu, null, graph))
        {
            expected = [.. texts.Select(ofShape => Vectors(processor, ofShape))];
        }

        var vectors = new List<float[]?[]>();
        for (var place = 0; place < request.Shapes.Length; place++)
        {
            progress(place);
            var shape = request.Shapes[place];
            var folder = Directory.CreateDirectory(Path.Combine(request.OutputFolder, PreparationRequest.ShapeFolder(place))).FullName;
            var device = new ProviderModule(PreparedModel.ForFolder(request.Target, folder), null, OnnxProviderLibraries.Registry);
            var watch = Stopwatch.StartNew();
            using var compiled = Compile(request.Target, device, shape, graph, folder);
            var compileSeconds = watch.Elapsed.TotalSeconds;
            if (compiled is null)
            {
                findings.Add(new PreparedShapeFindings { Compiled = false, CompileSeconds = compileSeconds, RunSeconds = 0, MinCosine = 0, ProviderShare = null });
                return Answer(null);
            }

            var profiled = new ProfiledSession(device, Path.Combine(request.WorkFolder, "profile"));
            using (var session = Open(profiled, shape, compiled))
            {
                var actual = Vectors(session, texts[place]);
                vectors.Add(actual);
                // As long as the shape allows, so nothing of it is padding.
                var longest = probes.MaxBy(probe => probe.Length)!;
                int[] full = [.. Enumerable.Range(0, Math.Min(shape.Tokens, model.MaxInputTokens)).Select(i => longest[i % longest.Length])];
                int[][] batch = [.. Enumerable.Repeat(full, shape.Texts)];
                session.Run(batch, full.Length, CancellationToken.None);
                watch.Restart();
                session.Run(batch, full.Length, CancellationToken.None);
                findings.Add(new PreparedShapeFindings
                {
                    Compiled = true, CompileSeconds = compileSeconds, RunSeconds = watch.Elapsed.TotalSeconds,
                    MinCosine = expected[place].Zip(actual, Cosine).Min(), ProviderShare = profiled.ProviderShare(request.Target.ProviderName),
                });
            }
            if (PreparationAnswer.Refusal(findings[^1], request.MinProviderShare, request.MinCosine) is not null)
            {
                return Answer(null);
            }
        }
        // The comparison every load makes (ModelSession.CheckShapes): what fails there must not be called ready.
        return Answer(request.Shapes.SkipLast(1).Select((shape, place) =>
        {
            var probe = Enumerable.Range(0, probes.Length).Where(i => probes[i].Length <= shape.Tokens).DefaultIfEmpty(-1).MaxBy(i => i < 0 ? 0 : probes[i].Length);
            return probe < 0 ? 1 : Cosine(vectors[^1][probe], vectors[place][probe]);
        }).Append(1).Min());

        PreparationAnswer Answer(double? shapeCosine) => new() { Shapes = [.. findings], ShapeCosine = shapeCosine, Problem = null };

        ModelSession Open(IExecutionProviderModule device, EmbeddingInputShape? shape, DeviceGraph opened) => ModelSession.Open(
            (module, file) =>
            {
                var session = OnnxEmbeddingProvider.OpenSession(module, file.Path, CancellationToken.None);
                (device as ProfiledSession)?.Opened(session);
                return session;
            },
            device, shape is null ? null : [shape], opened, model, tokenizer.PadId, CancellationToken.None);

        // Null: the provider has compiled nothing.
        DeviceGraph? Compile(OnnxProviderTarget target, ProviderModule device, EmbeddingInputShape shape, DeviceGraph original, string folder)
        {
            if (target.CacheFolderOption is not null)
            {
                // The provider compiles when the session is opened, and keeps the result.
                Open(device, shape, original).Dispose();
                return Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any() ? DeviceGraph.File(original.Path) : null;
            }
            var path = Path.Combine(folder, PreparedModel.GraphFile);
            using (var options = OnnxEmbeddingProvider.CreateOptions(GraphOptimizationLevel.ORT_ENABLE_ALL))
            {
                FixedShapes.Device(device, GraphInputs.Read(original), shape).Configure(options);
                OnnxTelemetry.Compile(original.Path, path, PreparedModel.WeightFile, ExternalWeightBytes, options);
            }
            // Without a compiled part, the provider would compile in the process of the application. The processor compiles nothing.
            return target.Kind == EmbeddingDeviceKind.Cpu || OnnxGraphFile.Read(path, CancellationToken.None).IsCompiled ? DeviceGraph.File(path) : null;
        }
    }

    /// <summary>Each text alone, as the device check of the provider computes them.</summary>
    private static float[]?[] Vectors(ModelSession session, int[][] texts) =>
        [.. texts.Select(text => session.Run([text], text.Length, CancellationToken.None)[0])];

    /// <summary>0 when one of the vectors cannot be used, or both: the probe texts have a vector on a device that works.</summary>
    private static double Cosine(float[]? a, float[]? b) =>
        a is null || b is null || PoolingMath.Cosine(a, b) is not (>= -1.001 and <= 1.001 and var cosine) ? 0 : cosine;

    /// <summary>A device whose session writes the profile of ONNX Runtime.</summary>
    private sealed class ProfiledSession(IExecutionProviderModule device, string path) : IExecutionProviderModule
    {
        private InferenceSession? _session;

        public string DeviceId => device.DeviceId;

        public EmbeddingDeviceInfo Info => device.Info;

        public bool UsesBatches => device.UsesBatches;

        public bool AllowsConcurrentRuns => device.AllowsConcurrentRuns;

        public void Configure(SessionOptions options)
        {
            device.Configure(options);
            options.ProfileOutputPathPrefix = path;
            options.EnableProfiling = true;
        }

        public void Opened(InferenceSession session) => _session = session;

        /// <summary>Ends the profile.</summary>
        public double? ProviderShare(string provider)
        {
            var file = _session!.EndProfiling();
            using var profile = File.OpenRead(file);
            return RuntimeProfile.ShareOf(profile, provider);
        }
    }
}
