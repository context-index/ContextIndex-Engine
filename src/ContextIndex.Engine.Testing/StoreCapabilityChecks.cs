// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Reflection;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Testing;

/// <summary>Reflection checks: capability consistency and reference-store completeness.</summary>
public static class StoreCapabilityChecks
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>The optional (virtual, non-abstract) <c>…Core</c> members of <see cref="IndexStoreBase"/> with their feature.</summary>
    public static IReadOnlyList<(MethodInfo Method, StoreFeature Feature)> FeatureMembers() =>
    [
        .. typeof(IndexStoreBase).GetMethods(Instance)
            .Where(m => m.DeclaringType == typeof(IndexStoreBase) && m.IsVirtual && !m.IsAbstract)
            .Select(m => (Method: m, Attribute: m.GetCustomAttribute<StoreFeatureMemberAttribute>()))
            .Where(x => x.Attribute is not null)
            .Select(x => (x.Method, x.Attribute!.Feature)),
    ];

    /// <summary>Every virtual member (methods and property getters) declared by <see cref="IndexStoreBase"/>.</summary>
    public static IReadOnlyList<MethodInfo> VirtualMembers() =>
    [
        .. typeof(IndexStoreBase).GetMethods(Instance)
            .Where(m => m.DeclaringType == typeof(IndexStoreBase) && m.IsVirtual && !m.IsFinal),
    ];

    public static bool IsOverriddenBy(MethodInfo baseMethod, Type storeType)
    {
        var parameterTypes = baseMethod.GetParameters().Select(p => p.ParameterType).ToArray();
        var method = storeType.GetMethod(baseMethod.Name, Instance, binder: null, parameterTypes, modifiers: null);
        return method is not null && method.DeclaringType != typeof(IndexStoreBase)
            && method.GetBaseDefinition().DeclaringType == typeof(IndexStoreBase);
    }

    /// <summary>
    /// Inconsistencies between what a store overrides and what it declares: overriding a member of a feature declared NotSupported,
    /// or declaring a feature Native without overriding all its members.
    /// </summary>
    public static IReadOnlyList<string> FindInconsistencies(Type storeType, StoreCapabilities capabilities)
    {
        var problems = new List<string>();
        foreach (var group in FeatureMembers().GroupBy(x => x.Feature))
        {
            var level = capabilities.Get(group.Key);
            foreach (var (method, _) in group)
            {
                var overridden = IsOverriddenBy(method, storeType);
                if (overridden && level == CapabilityLevel.NotSupported)
                {
                    problems.Add($"{storeType.Name} overrides {method.Name} but declares {group.Key} NotSupported.");
                }
                if (!overridden && level == CapabilityLevel.Native)
                {
                    problems.Add($"{storeType.Name} declares {group.Key} Native but does not override {method.Name}.");
                }
            }
        }
        return problems;
    }

    /// <summary>
    /// The inconsistencies of a store instance. A decorator (<see cref="DelegatingIndexStore"/>) forwards every member, so the innermost store
    /// is checked with its own capabilities. The decorator may declare less than that store (for example no vector search over encrypted
    /// vectors), but not more.
    /// </summary>
    public static IReadOnlyList<string> FindInconsistencies(IndexStoreBase store)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (store is not DelegatingIndexStore delegating)
        {
            return FindInconsistencies(store.GetType(), store.Capabilities);
        }
        var innermost = delegating.Innermost;
        return
        [
            .. FindInconsistencies(innermost.GetType(), innermost.Capabilities),
            .. Enum.GetValues<StoreFeature>()
                .Where(feature => store.Capabilities.Get(feature) > innermost.Capabilities.Get(feature))
                .Select(feature => $"{store.GetType().Name} declares {feature} {store.Capabilities.Get(feature)}, more than the store it decorates."),
        ];
    }

    /// <summary>The virtual members of <see cref="IndexStoreBase"/> a store does not override (reference-store completeness).</summary>
    public static IReadOnlyList<string> MissingOverrides(Type storeType) =>
        [.. VirtualMembers().Where(m => !IsOverriddenBy(m, storeType)).Select(m => m.Name)];
}
