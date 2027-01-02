// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.InteropServices;

namespace ContextIndex.Engine.Hardware;

/// <summary>
/// The graphics adapters <c>MTLCopyAllDevices()</c> of the Metal framework finds: that they are listed here is itself the proof that Metal can
/// use them. No <c>llama.cpp</c> and no ONNX Runtime library is loaded, only the Metal framework and the Objective-C runtime the operating
/// system already has. Metal exists only on macOS, so this reads nothing on another one.
/// </summary>
/// <remarks>
/// Apple's own chips have one GPU that shares the memory of the computer (<see cref="GpuKind.Integrated"/>); an older Intel Mac can have a
/// discrete one of its own. The architecture of the process, not the device, says which: the same one <c>LlamaCppGpus</c> uses for the
/// native backend.
/// </remarks>
internal static class MetalAdapters
{
    private const string Framework = "/System/Library/Frameworks/Metal.framework/Metal";
    private const string ObjectiveC = "/usr/lib/libobjc.A.dylib";

    /// <summary>The adapters with their ids; empty on a system that is not macOS, or without a usable Metal device.</summary>
    public static IReadOnlyList<DetectedGpu> List() => OperatingSystem.IsMacOS() ? GpuIdentity.WithIds(Read()) : [];

    private static List<DetectedGpu> Read()
    {
        var gpus = new List<DetectedGpu>();
        try
        {
            var devices = MTLCopyAllDevices();
            if (devices == IntPtr.Zero)
            {
                return gpus;
            }
            try
            {
                var count = (long)SendUIntPtr(devices, Selector("count"));
                var integrated = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
                for (var index = 0; index < count; index++)
                {
                    var device = SendIntPtrWithIndex(devices, Selector("objectAtIndex:"), (UIntPtr)index);
                    if (device != IntPtr.Zero && Describe(device, integrated) is { } gpu)
                    {
                        gpus.Add(new DetectedGpu(gpu, index));
                    }
                }
            }
            finally
            {
                Release(devices);
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            // No Metal framework, or one too old for these selectors.
        }
        return gpus;
    }

    private static GpuAdapter? Describe(IntPtr device, bool integrated)
    {
        var namePointer = SendIntPtr(device, Selector("name"));
        var utf8 = namePointer == IntPtr.Zero ? IntPtr.Zero : SendIntPtr(namePointer, Selector("UTF8String"));
        var name = utf8 == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(utf8);
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }
        var memory = (long)SendULong(device, Selector("recommendedMaxWorkingSetSize"));
        return new GpuAdapter("", name)
        {
            Kind = integrated ? GpuKind.Integrated : GpuKind.Discrete,
            MemoryBytes = integrated ? 0 : memory,
            SharedMemoryBytes = integrated ? memory : 0,
        };
    }

    private static IntPtr Selector(string name) => sel_registerName(name);

    private static void Release(IntPtr instance) => SendVoid(instance, Selector("release"));

    [DllImport(Framework)]
    private static extern IntPtr MTLCopyAllDevices();

    [DllImport(ObjectiveC)]
    private static extern IntPtr sel_registerName(string name);

    [DllImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendIntPtr(IntPtr receiver, IntPtr selector);

    [DllImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendIntPtrWithIndex(IntPtr receiver, IntPtr selector, UIntPtr index);

    [DllImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static extern UIntPtr SendUIntPtr(IntPtr receiver, IntPtr selector);

    [DllImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static extern ulong SendULong(IntPtr receiver, IntPtr selector);

    [DllImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(IntPtr receiver, IntPtr selector);
}
