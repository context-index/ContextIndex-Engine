// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// Embedding speeds in a JSON file. Samples of the same model, device and thread count are added up; beyond 20,000 passages older ones
/// count less. A missing or damaged file counts as empty. Only one process may write the file.
/// </summary>
public sealed class JsonSpeedSampleStore : ISpeedSampleStore
{
    private const double Window = 20_000;

    private readonly JsonFile<SpeedMeasurement> _file;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates a store over a file, which need not exist yet.</summary>
    public JsonSpeedSampleStore(string path, TimeProvider? timeProvider = null)
    {
        _file = new JsonFile<SpeedMeasurement>(path);
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc/>
    public ValueTask RecordAsync(SpeedSample sample, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sample);
        return _file.UpdateAsync(measurements =>
        {
            var index = measurements.FindIndex(m => (m.ModelId, m.DeviceId, m.Threads) == (sample.ModelId, sample.DeviceId, sample.Threads));
            var old = index < 0 ? new SpeedMeasurement(sample.ModelId, sample.DeviceId, sample.Threads) : measurements[index];
            var weight = old.Chunks > 0 && old.Chunks + sample.Chunks > Window ? Math.Max(0, Window - sample.Chunks) / old.Chunks : 1;
            var updated = old with
            {
                Chunks = old.Chunks * weight + sample.Chunks,
                Tokens = old.Tokens * weight + sample.Tokens,
                Seconds = old.Seconds * weight + sample.Duration.TotalSeconds,
                UpdatedAt = _timeProvider.GetUtcNow(),
            };
            if (index < 0)
            {
                measurements.Add(updated);
            }
            else
            {
                measurements[index] = updated;
            }
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public ValueTask<IReadOnlyList<SpeedMeasurement>> ReadAsync(CancellationToken cancellationToken = default) =>
        _file.ReadAsync(cancellationToken);
}

/// <summary>
/// Hardware profiles in a JSON file. A missing or damaged file counts as empty. Only one process may write the file.
/// </summary>
public sealed class JsonHardwareProfileStore : IHardwareProfileStore
{
    private readonly JsonFile<HardwareProfile> _file;

    /// <summary>Creates a store over a file, which need not exist yet.</summary>
    public JsonHardwareProfileStore(string path) => _file = new JsonFile<HardwareProfile>(path);

    /// <inheritdoc/>
    public ValueTask SaveAsync(HardwareProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return _file.UpdateAsync(profiles =>
        {
            profiles.RemoveAll(existing => existing.ModelId == profile.ModelId);
            profiles.Add(profile);
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public ValueTask<IReadOnlyList<HardwareProfile>> ReadAsync(CancellationToken cancellationToken = default) =>
        _file.ReadAsync(cancellationToken);
}

/// <summary>
/// Results of comparisons (<see cref="EmbeddingCalibration"/>) in a JSON file: the newest one of each key, at most 100 keys. Beyond that the one that was
/// saved longest ago is dropped. A missing or damaged file counts as empty, and so does a damaged result. Only one process may write the file.
/// </summary>
public sealed class JsonCalibrationStore : IEmbeddingCalibrationStore
{
    internal const int MaxKeys = 100;

    private readonly JsonFile<Entry> _file;

    /// <summary>Creates a store over a file, which need not exist yet.</summary>
    public JsonCalibrationStore(string path) => _file = new JsonFile<Entry>(path);

    /// <inheritdoc/>
    public async ValueTask<EmbeddingCalibration?> ReadAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        var entries = await _file.ReadAsync(cancellationToken);
        return entries.LastOrDefault(entry => entry.Key == key)?.Calibration is { } calibration && IsUsable(calibration) ? calibration : null;
    }

    /// <inheritdoc/>
    public ValueTask SaveAsync(string key, EmbeddingCalibration calibration, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(calibration);
        return _file.UpdateAsync(entries =>
        {
            entries.RemoveAll(entry => entry.Key == key);
            entries.Add(new Entry(key, calibration));
            entries.RemoveRange(0, Math.Max(0, entries.Count - MaxKeys));
        }, cancellationToken);
    }

    /// <summary>Valid JSON can still lack values or name a winner that was not measured.</summary>
    private static bool IsUsable(EmbeddingCalibration calibration) =>
        calibration is { Devices: not null, Failures: not null, Rounds: >= 0 } &&
        calibration.Devices.All(device => device is { DeviceId.Length: > 0, Texts: > 0, Tokens: >= 0 } && device.Duration > TimeSpan.Zero) &&
        calibration.Failures.All(failure => failure is { DeviceId.Length: > 0 }) &&
        (calibration.Fastest is null || calibration.Devices.Any(device => device.DeviceId == calibration.Fastest));

    private sealed record Entry(string Key, EmbeddingCalibration? Calibration);
}

/// <summary>A list in a JSON file, replaced in one step: a crash leaves the old or the new content.</summary>
internal sealed class JsonFile<T>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _path;

    public JsonFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    public async ValueTask<IReadOnlyList<T>> ReadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await LoadAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask UpdateAsync(Action<List<T>> update, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var items = await LoadAsync(cancellationToken);
            update(items);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temporary = _path + ".tmp";
            await File.WriteAllBytesAsync(temporary, JsonSerializer.SerializeToUtf8Bytes(items, Json), cancellationToken);
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<List<T>> LoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var items = JsonSerializer.Deserialize<List<T?>>(await File.ReadAllBytesAsync(_path, cancellationToken), Json);
            return [.. (items ?? []).OfType<T>()];
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return [];
        }
    }
}
