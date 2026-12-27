// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>The guard of a session that is used without the provider. The other model stands for a device with another vector space.</summary>
public sealed class SessionVectorPolicyTests : IDisposable
{
    private readonly TestModel _files = new(TestGraph.Switchable);
    private readonly TestModel _other = new(seed: 2);
    private readonly SwitchDevice _device = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _device.Dispose();
        _files.Dispose();
        _other.Dispose();
    }

    private sealed class Policy(Func<DeviceVectorComparison, DeviceVectorDecision> decide) : IDeviceVectorPolicy
    {
        public List<DeviceVectorComparison> Asked { get; } = [];

        public ValueTask<DeviceVectorDecision> DecideAsync(DeviceVectorComparison comparison, CancellationToken cancellationToken = default)
        {
            Asked.Add(comparison);
            return ValueTask.FromResult(decide(comparison));
        }
    }

    private Task<OnnxEmbeddingSession> OpenAsync(TestModel files, IExecutionProviderModule? device = null) => OnnxEmbeddingSession.OpenAsync(
        TestModel.Definition, new ModelFolderLease(files.Folder), device ?? _device,
        EmbeddingTokenizer.Load(Path.Combine(files.Folder, "tokenizer.json")), Ct);

    private async Task<IReadOnlyList<ReadOnlyMemory<float>>> StoredAsync(TestModel files)
    {
        using var session = await OpenAsync(files, ExecutionProviders.Cpu);
        return session.ComputeProbes(Ct)!;
    }

    private static int[][] Text => [[2, 4, 3]];

    private static void AssertMismatch(Action run) =>
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceMismatch, Assert.Throws<EmbeddingException>(run).ErrorCode);

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_with_the_stored_vectors_computes_everything()
    {
        using var session = await OpenAsync(_files);
        Assert.Null(session.VectorStatus);

        var status = await session.ApplyVectorPolicyAsync(await StoredAsync(_files), cancellationToken: Ct);

        Assert.Equal(DeviceVectorDecision.Use, status.Decision);
        Assert.Equal(EmbeddingDeviceState.Active, status.State);
        Assert.Equal(1, status.StoredCosine!.Value, tolerance: 1e-6);
        Assert.Same(status, session.VectorStatus);
        Assert.Single(session.Run(Text, 3, Ct));
        Assert.Single(session.RunQueries(Text, 3, Ct));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_default_policy_refuses_a_device_with_other_vectors()
    {
        using var session = await OpenAsync(_files);

        var status = await session.ApplyVectorPolicyAsync(await StoredAsync(_other), cancellationToken: Ct);

        Assert.Equal(DeviceVectorDecision.Refuse, status.Decision);
        Assert.Equal(EmbeddingDeviceState.Inconsistent, status.State);
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceMismatch, status.Error);
        AssertMismatch(() => session.Run(Text, 3, Ct));
        AssertMismatch(() => session.RunQueries(Text, 3, Ct));
        // Diagnostics stay: the application can still see what the device computes.
        Assert.NotNull(session.ComputeProbes(Ct));
    }

    [Theory]
    [InlineData(DeviceVectorDecision.QueriesOnly)]
    [InlineData(DeviceVectorDecision.UseAndMark)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_policy_can_keep_a_deviating_device(DeviceVectorDecision decision)
    {
        using var session = await OpenAsync(_files);
        var policy = new Policy(_ => decision);

        var status = await session.ApplyVectorPolicyAsync(await StoredAsync(_other), policy, DeviceVectorReference.LostDevice, Ct);

        var asked = Assert.Single(policy.Asked);
        Assert.Equal((_device.DeviceId, TestModel.Definition.Space.Id, DeviceVectorReference.LostDevice), (asked.DeviceId, asked.SpaceId, asked.Reference));
        Assert.Equal(decision, status.Decision);
        Assert.Equal(EmbeddingDeviceState.Active, status.State);
        Assert.Single(session.RunQueries(Text, 3, Ct));
        if (decision == DeviceVectorDecision.QueriesOnly)
        {
            AssertMismatch(() => session.Run(Text, 3, Ct));
        }
        else
        {
            Assert.Single(session.Run(Text, 3, Ct));
        }
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_policy_that_fails_refuses_and_a_later_check_decides_again()
    {
        using var session = await OpenAsync(_files);
        var stored = await StoredAsync(_files);

        var status = await session.ApplyVectorPolicyAsync(stored, new Policy(_ => throw new InvalidOperationException()), cancellationToken: Ct);
        Assert.Equal(DeviceVectorDecision.Refuse, status.Decision);
        AssertMismatch(() => session.Run(Text, 3, Ct));

        await session.ApplyVectorPolicyAsync(stored, cancellationToken: Ct);
        Assert.Single(session.Run(Text, 3, Ct));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_check_that_cannot_compute_leaves_the_session_refusing()
    {
        using var session = await OpenAsync(_files);
        var stored = await StoredAsync(_files);
        await session.ApplyVectorPolicyAsync(stored, cancellationToken: Ct);

        _device.Broken = true;
        var failure = await Assert.ThrowsAsync<EmbeddingException>(() => session.ApplyVectorPolicyAsync(stored, cancellationToken: Ct));
        _device.Broken = false;

        Assert.Equal(EngineMessageCodes.EmbeddingTextFailed, failure.ErrorCode);
        Assert.Equal(DeviceVectorDecision.Refuse, session.VectorStatus!.Decision);
        AssertMismatch(() => session.Run(Text, 3, Ct));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_cancelled_first_check_leaves_the_session_refusing()
    {
        using var session = await OpenAsync(_files);
        var stored = await StoredAsync(_files);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var policy = new Policy(_ =>
        {
            stop.Cancel();
            throw new OperationCanceledException(stop.Token);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.ApplyVectorPolicyAsync(stored, policy, cancellationToken: stop.Token));

        AssertMismatch(() => session.Run(Text, 3, Ct));
    }

    private static readonly string[] OwnTexts = ["query : red", "green green blue", "red blue"];

    private async Task<EmbeddingProbeRecord> RecordAsync(TestModel files)
    {
        using var session = await OpenAsync(files, ExecutionProviders.Cpu);
        return session.CheckDevice(OwnTexts, cancellationToken: Ct).Current!;
    }

    [Theory]
    [InlineData(false, DeviceVectorDecision.Use)]
    [InlineData(true, DeviceVectorDecision.Refuse)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_is_compared_with_the_record_of_the_application(bool otherVectors, DeviceVectorDecision expected)
    {
        using var session = await OpenAsync(_files);
        var record = await RecordAsync(otherVectors ? _other : _files);
        var policy = new Policy(comparison => comparison.MinCosine < 0.999 ? DeviceVectorDecision.Refuse : DeviceVectorDecision.Use);

        var status = await session.ApplyVectorPolicyAsync(record, policy, Ct);

        Assert.Equal(expected, status.Decision);
        Assert.Equal(DeviceVectorReference.Imported, Assert.Single(policy.Asked).Reference);
        Assert.Same(status, session.VectorStatus);
        if (expected == DeviceVectorDecision.Use)
        {
            Assert.Equal(1, status.StoredCosine!.Value, tolerance: 1e-6);
            Assert.Single(session.Run(Text, 3, Ct));
        }
        else
        {
            AssertMismatch(() => session.Run(Text, 3, Ct));
        }
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_record_with_vectors_of_another_length_is_refused_before_anything_is_decided()
    {
        using var session = await OpenAsync(_files);
        var record = new EmbeddingProbeRecord(["red"], [new float[] { 1, 0 }]);

        await Assert.ThrowsAsync<ArgumentException>(() => session.ApplyVectorPolicyAsync(record, null, Ct));

        Assert.Null(session.VectorStatus);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_check_needs_stored_vectors_and_an_open_session()
    {
        var session = await OpenAsync(_files);
        await Assert.ThrowsAsync<ArgumentException>(() => session.ApplyVectorPolicyAsync([], cancellationToken: Ct));
        Assert.Null(session.VectorStatus);

        session.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.ApplyVectorPolicyAsync([new float[4]], cancellationToken: Ct));
    }
}
