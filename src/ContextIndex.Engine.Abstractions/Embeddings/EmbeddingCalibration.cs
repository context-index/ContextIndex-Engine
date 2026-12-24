// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using ContextIndex.Engine.Embeddings.Onnx;

namespace ContextIndex.Engine.Embeddings;

/// <summary>
/// What a comparison of devices found (<c>EmbeddingCalibrator.CompareAsync</c>). It is a suggestion: the engine never changes a device because of it.
/// </summary>
/// <param name="Devices">
/// The devices that were measured in every round, in the order in which they were given, each with its median round. The numbers belong to the
/// texts of the comparison: do not compare them with those of other texts.
/// </param>
/// <param name="Fastest">
/// The device that is faster than each of the others by more than the noise of the measurement. Null: no clear winner, so keep the device in use.
/// </param>
public sealed record EmbeddingCalibration(IReadOnlyList<EmbeddingDeviceMeasurement> Devices, string? Fastest)
{
    /// <summary>
    /// The complete rounds behind the medians. With fewer than asked for, a time limit or a failure ended the comparison; with fewer than three there
    /// is no <see cref="Fastest"/>.
    /// </summary>
    public int Rounds { get; init; }

    /// <summary>The devices that could not be measured, <see cref="EmbeddingDeviceState.Failed"/> or <see cref="EmbeddingDeviceState.Lost"/>, with the error.</summary>
    public IReadOnlyList<EmbeddingDeviceStatus> Failures { get; init; } = [];

    /// <summary>
    /// The original exception of each device in <see cref="Failures"/>, by the id of the device: the one that the device threw first, or an
    /// <see cref="EmbeddingException"/> when it returned an error for a text.
    /// <para>
    /// Its message can contain paths and other private values, so decide what of it goes into a log or to a user. It is never written as JSON: a
    /// result that comes from an <see cref="IEmbeddingCalibrationStore"/> usually has none.
    /// </para>
    /// </summary>
    [JsonIgnore]
    public IReadOnlyDictionary<string, Exception> Exceptions { get; init; } = ReadOnlyDictionary<string, Exception>.Empty;

    /// <summary>When the comparison ended.</summary>
    public DateTimeOffset MeasuredAt { get; init; }
}

/// <summary>
/// Host port that keeps the results of comparisons, so that an application need not measure at every start. Only the application uses it:
/// nothing in the engine reads it to choose a device.
/// </summary>
public interface IEmbeddingCalibrationStore
{
    /// <summary>The stored result, or null when there is none.</summary>
    /// <param name="key">The conditions of the comparison (<see cref="EmbeddingCalibrationKey.For"/>).</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    ValueTask<EmbeddingCalibration?> ReadAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Stores a result and replaces the one with the same key. One without a winner can be worth keeping too: it saves the next comparison.</summary>
    ValueTask SaveAsync(string key, EmbeddingCalibration calibration, CancellationToken cancellationToken = default);
}

/// <summary>Makes the keys of an <see cref="IEmbeddingCalibrationStore"/>.</summary>
public static class EmbeddingCalibrationKey
{
    /// <summary>
    /// A key for one model, a set of devices and everything else that makes an old result invalid. It is a hash: it contains none of the values.
    /// </summary>
    /// <param name="space">The vector space of the model.</param>
    /// <param name="deviceIds">The ids of the compared devices, at least one. Their order does not matter.</param>
    /// <param name="conditions">
    /// What else the speed depends on, in an order that stays the same: for example the driver version, the version of ONNX Runtime, the tuning
    /// and the identity of the computer when several share the store. May be empty.
    /// </param>
    /// <returns>64 hexadecimal digits. The same values give the same key on every computer.</returns>
    /// <exception cref="ArgumentException">There is no device id, or an id or a condition is null, or an id is empty.</exception>
    public static string For(VectorSpace space, IReadOnlyList<string> deviceIds, IReadOnlyList<string> conditions)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(deviceIds);
        ArgumentNullException.ThrowIfNull(conditions);
        if (deviceIds.Count == 0 || deviceIds.Any(string.IsNullOrEmpty))
        {
            throw new ArgumentException("At least one device id is needed, and none may be empty.", nameof(deviceIds));
        }
        if (conditions.Contains(null!))
        {
            throw new ArgumentException("A condition is null.", nameof(conditions));
        }
        string[] devices = [.. deviceIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        // Each value with its length, so that no two lists give the same text.
        var text = new StringBuilder("calibration-1");
        foreach (var values in (IReadOnlyList<string>[])[[space.Id], devices, conditions])
        {
            text.Append(CultureInfo.InvariantCulture, $"|{values.Count}");
            foreach (var value in values)
            {
                text.Append(CultureInfo.InvariantCulture, $"|{value.Length}:").Append(value);
            }
        }
        return ContentHash.Compute(text.ToString());
    }
}
