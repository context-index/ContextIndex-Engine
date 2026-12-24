// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Resources;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// A stand-in for a GPU that can be lost: it runs on the processor, and <see cref="Broken"/> makes every inference of its open sessions fail,
/// with a real error of ONNX Runtime, until it is set back. It needs the graph <see cref="TestGraph.Switchable"/>: its sessions read the row
/// numbers of the tokens from memory that belongs to the test. Dispose it after the provider.
/// </summary>
internal sealed class SwitchDevice(string id = "gpu:0", bool batches = true, bool concurrent = true) : IExecutionProviderModule, IDisposable
{
    private readonly long[] _rows = [.. Enumerable.Range(0, TestModel.TokenCount).Select(row => (long)row)];
    private OrtValue? _shared;
    private int _opened;
    private bool _broken;

    public string DeviceId => id;

    public bool UsesBatches => batches;

    public bool AllowsConcurrentRuns => concurrent;

    public EmbeddingDeviceInfo Info { get; init; } = new(EmbeddingDeviceKind.Unknown);

    public EmbeddingDeviceTuning? Tuning { get; init; }

    /// <summary>A folder of its own for the profiles of its sessions, so that <see cref="Runs"/> and <see cref="Freed"/> work.</summary>
    public string? Profiles { get; init; }

    /// <summary>The inferences of each session that was freed.</summary>
    public List<List<(long Start, long End)>> Runs => Directory.Exists(Profiles) ? ProfiledDevice.FreedSessions(Profiles) : [];

    /// <summary>The sessions that were freed.</summary>
    public int Freed => Runs.Count;

    /// <summary>Runs before a session is opened.</summary>
    public Action? Opening { get; set; }

    /// <summary>The sessions that were asked for.</summary>
    public int Opened => Volatile.Read(ref _opened);

    /// <summary>Set it only while no inference of the device runs.</summary>
    public bool Broken
    {
        get => _broken;
        set
        {
            _broken = value;
            for (var row = 0; row < _rows.Length; row++)
            {
                _rows[row] = value ? 1_000_000 : row;
            }
        }
    }

    public void Configure(SessionOptions options)
    {
        var number = Interlocked.Increment(ref _opened);
        Opening?.Invoke();
        if (Profiles is not null)
        {
            ProfiledDevice.WriteProfile(options, Directory.CreateDirectory(Profiles).FullName, number);
        }
        Connect(options);
    }

    /// <summary>Lets a session read the row numbers of this device.</summary>
    public void Connect(SessionOptions options) =>
        options.AddInitializer(TestModel.RowsName, _shared ??= OrtValue.CreateTensorValueFromMemory(_rows, [_rows.Length]));

    public void Dispose() => _shared?.Dispose();
}

/// <summary>A budget without limits. Passages ask it before every inference, so a test can act between two inferences.</summary>
internal sealed class StepBudget(Func<int, Task> beforeInference) : IResourceBudget
{
    private int _asked;

    public ResourceLimits GetLimits(WorkKind kind) => ResourceLimits.None;

    /// <summary>Calls the test with 1 for the first question, 2 for the next one, and so on.</summary>
    public ValueTask WaitAsync(WorkKind kind, CancellationToken cancellationToken = default) =>
        new(beforeInference(Interlocked.Increment(ref _asked)));
}
