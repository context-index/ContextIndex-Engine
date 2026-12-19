// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// A device ONNX Runtime can run a model on. Hosts implement it for execution providers the package does not know; the native library of
/// the provider comes from the host.
/// </summary>
public interface IExecutionProviderModule
{
    /// <summary>A stable id, for example <c>cpu</c> or <c>directml:0</c>.</summary>
    string DeviceId { get; }

    /// <summary>
    /// True: texts of similar length go to the device as one padded batch. False: one text per inference, several at the same time.
    /// </summary>
    bool UsesBatches { get; }

    /// <summary>Adds the execution provider to the options of a session. An exception means that the device is not available.</summary>
    void Configure(SessionOptions options);
}

/// <summary>The execution providers the package can configure.</summary>
public static class ExecutionProviders
{
    /// <summary>The processor. It works with every native ONNX Runtime package.</summary>
    public static IExecutionProviderModule Cpu { get; } = new Module("cpu", false, static _ => { });

    /// <summary>A GPU through DirectML; needs <c>Microsoft.ML.OnnxRuntime.DirectML</c> and Windows.</summary>
    public static IExecutionProviderModule DirectMl(int deviceIndex = 0) => new Module(Id("directml", deviceIndex), true, options =>
    {
        // DirectML supports neither memory patterns nor parallel execution.
        options.EnableMemoryPattern = false;
        options.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
        options.AppendExecutionProvider_DML(deviceIndex);
    });

    /// <summary>An NVIDIA GPU through CUDA; needs <c>Microsoft.ML.OnnxRuntime.Gpu.*</c> and the CUDA libraries.</summary>
    public static IExecutionProviderModule Cuda(int deviceIndex = 0) =>
        new Module(Id("cuda", deviceIndex), true, options => options.AppendExecutionProvider_CUDA(deviceIndex));

    private static string Id(string name, int deviceIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(deviceIndex);
        return string.Create(CultureInfo.InvariantCulture, $"{name}:{deviceIndex}");
    }

    private sealed class Module(string deviceId, bool usesBatches, Action<SessionOptions> configure) : IExecutionProviderModule
    {
        public string DeviceId => deviceId;

        public bool UsesBatches => usesBatches;

        public void Configure(SessionOptions options) => configure(options);
    }
}
