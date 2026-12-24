// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Frozen;
using System.Reflection;
using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.Testing;

/// <summary>What a text property of an engine event holds (<see cref="EngineEventContract.TextProperties"/>).</summary>
public enum EventTextKind
{
    /// <summary>A stable code of the engine: one of <see cref="EngineMessageCodes"/>, an exception type name, a port name or a format.</summary>
    EngineCode,

    /// <summary>An id the engine or the store made (<see cref="Storage.StoreInfo.InstanceId"/>).</summary>
    EngineId,

    /// <summary>An id the host chose and gave to the engine, returned as given.</summary>
    HostId,
}

/// <summary>
/// The shape every <see cref="EngineEvent"/> keeps, so that no event can carry content (<see cref="IEngineEventSink"/>): its public
/// properties are numbers, flags, enum values, <see cref="Guid"/>s, durations, times, records of such values and lists of them. Text is
/// allowed only in the properties of <see cref="TextProperties"/>. A new text property is a decision, not an accident: it fails
/// <see cref="FindViolations"/> until it is listed here.
/// </summary>
public static class EngineEventContract
{
    private const int MaxDepth = 6;

    /// <summary>The text properties of the engine's events, as <c>TypeName.PropertyName</c>, and what each of them holds.</summary>
    public static IReadOnlyDictionary<string, EventTextKind> TextProperties { get; } = new Dictionary<string, EventTextKind>(StringComparer.Ordinal)
    {
        ["RebuildRequired.EngineFormat"] = EventTextKind.EngineCode,
        ["IndexRunFinished.ReasonCode"] = EventTextKind.EngineCode,
        ["ModelLoadMeasured.ErrorCode"] = EventTextKind.EngineCode,
        ["ModelInstallFinished.ErrorCode"] = EventTextKind.EngineCode,
        ["WebOperationMeasured.ErrorCode"] = EventTextKind.EngineCode,
        ["RunEnded.ReasonCode"] = EventTextKind.EngineCode,
        ["SchedulerPortFailed.Port"] = EventTextKind.EngineCode,
        ["SchedulerPortFailed.ErrorCode"] = EventTextKind.EngineCode,
        ["EmbeddingSchedulerIssue.ErrorCode"] = EventTextKind.EngineCode,
        ["RebuildRequired.InstanceId"] = EventTextKind.EngineId,
        ["StoreUpgraded.InstanceId"] = EventTextKind.EngineId,
        ["IndexReset.InstanceId"] = EventTextKind.EngineId,
        ["IndexReset.PreviousInstanceId"] = EventTextKind.EngineId,
        ["IndexingElsewhere.InstanceId"] = EventTextKind.EngineId,
        ["RebuildProgress.InstanceId"] = EventTextKind.EngineId,
        ["IndexSwapped.InstanceId"] = EventTextKind.EngineId,
        ["CollectionRef.StoreId"] = EventTextKind.EngineId,
        ["IndexingElsewhere.CollectionId"] = EventTextKind.HostId,
        ["IndexingElsewhere.Holder"] = EventTextKind.HostId,
        ["RebuildProgress.CollectionId"] = EventTextKind.HostId,
        ["IndexSwapped.CollectionId"] = EventTextKind.HostId,
        ["CollectionRef.CollectionId"] = EventTextKind.HostId,
        ["ModelInstallFinished.ModelId"] = EventTextKind.HostId,
        ["EmbeddingDeviceMeasured.DeviceId"] = EventTextKind.HostId,
        ["RunConditionsChanged.Blocking"] = EventTextKind.HostId,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenSet<Type> Values = new[]
    {
        typeof(bool), typeof(byte), typeof(sbyte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong),
        typeof(float), typeof(double), typeof(decimal), typeof(Guid), typeof(TimeSpan), typeof(DateTimeOffset), typeof(DateTime),
    }.ToFrozenSet();

    /// <summary>
    /// The public event types of <paramref name="assemblies"/> and the properties that break the shape, as
    /// <c>TypeName.PropertyName: reason</c>; empty when every event keeps it.
    /// </summary>
    public static IReadOnlyList<string> FindViolations(params IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        var violations = new List<string>();
        foreach (var type in EventTypes(assemblies))
        {
            Check(type, violations, depth: 0);
        }
        return violations;
    }

    /// <summary>The public, non-abstract types of <paramref name="assemblies"/> that derive from <see cref="EngineEvent"/>.</summary>
    public static IReadOnlyList<Type> EventTypes(params IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        return [.. assemblies.Distinct().SelectMany(assembly => assembly.GetExportedTypes())
            .Where(type => !type.IsAbstract && typeof(EngineEvent).IsAssignableFrom(type))
            .OrderBy(type => type.FullName, StringComparer.Ordinal)];
    }

    private static void Check(Type type, List<string> violations, int depth)
    {
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || property.GetMethod is not { IsPublic: true })
            {
                continue;
            }
            var name = $"{type.Name}.{property.Name}";
            if (Reason(property.PropertyType, name, depth) is { } reason)
            {
                violations.Add($"{name}: {reason}");
            }
            else if (Underlying(property.PropertyType) is var inner && IsRecordOfValues(inner) && depth < MaxDepth)
            {
                Check(inner, violations, depth + 1);
            }
        }
    }

    /// <summary>Why the type may not appear in an event, or null when it may.</summary>
    private static string? Reason(Type type, string name, int depth)
    {
        type = Underlying(type);
        if (type == typeof(string))
        {
            return TextProperties.ContainsKey(name) ? null : "text that is not listed in EngineEventContract.TextProperties";
        }
        if (Values.Contains(type) || type.IsEnum)
        {
            return null;
        }
        if (ElementOf(type) is { } element)
        {
            return Reason(element, name, depth);
        }
        if (IsRecordOfValues(type))
        {
            return depth < MaxDepth ? null : "nested too deeply";
        }
        return $"the type {type.Name} can carry content";
    }

    private static Type Underlying(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return ElementOf(type) is { } element ? Underlying(element) : type;
    }

    private static Type? ElementOf(Type type) =>
        type.IsArray ? type.GetElementType()
        : type.IsGenericType && type.GetGenericTypeDefinition() is var definition
            && (definition == typeof(IReadOnlyList<>) || definition == typeof(IReadOnlyCollection<>)) ? type.GetGenericArguments()[0]
        : null;

    /// <summary>A record or struct of this engine, whose own properties are checked in turn.</summary>
    private static bool IsRecordOfValues(Type type)
    {
        if (type.Namespace?.StartsWith("ContextIndex.Engine", StringComparison.Ordinal) != true || type.IsEnum || type.IsInterface
            || typeof(Delegate).IsAssignableFrom(type) || typeof(Exception).IsAssignableFrom(type))
        {
            return false;
        }
        // A record class has the compiler's clone method; a struct holds its values itself.
        return type.IsValueType || type.GetMethod("<Clone>$") is not null;
    }
}
