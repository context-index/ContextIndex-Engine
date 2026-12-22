// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.InteropServices;
using LLama.Native;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>Where this process finds the native files of llama.cpp when they are not next to the application.</summary>
public static class LlamaCppNativeLibrary
{
    private static string[] _folders = [];

    /// <summary>The chosen folders. Read and written under <see cref="LlamaNative.Setup"/>.</summary>
    internal static IReadOnlyList<string> Folders => _folders;

    /// <summary>The name LLamaSharp gives the folder of this platform.</summary>
    internal static string Runtime
    {
        get
        {
            var system = OperatingSystem.IsWindows() ? "win"
                : OperatingSystem.IsMacOS() ? "osx"
                : RuntimeInformation.RuntimeIdentifier.Contains("musl", StringComparison.OrdinalIgnoreCase)
                    && RuntimeInformation.ProcessArchitecture != Architecture.Arm64 ? "linux-musl" : "linux";
            return system + (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "-arm64" : "-x64");
        }
    }

    /// <summary>
    /// Names folders with native files of llama.cpp, for example a Vulkan build in the data folder of the application. Each is laid out as a
    /// LLamaSharp backend package puts its files into the output folder: <c>runtimes/win-x64/native/vulkan/llama.dll</c>, with
    /// <c>ggml-base.dll</c> and the other libraries beside it. They are searched in this order and before the folder of the application,
    /// which still supplies the builds they do not have.
    /// <para>
    /// The native library is loaded once per process, so call this before the first model is opened. The last call counts; without folders it
    /// takes back an earlier one. After loading only the same folders are accepted. The folders have no effect when
    /// <see cref="LlamaCppModelOptions.ConfigureNativeLibrary"/> is <c>false</c>.
    /// </para>
    /// <para>The files run as code in this process and are not checked: name only folders whose content the application has verified.</para>
    /// </summary>
    /// <param name="folders">Full paths.</param>
    /// <exception cref="ArgumentException">A path is empty or not a full path.</exception>
    /// <exception cref="ChatFailureException">
    /// <see cref="EngineMessageCodes.ChatNativeFolderInvalid"/>: a folder does not exist or has no complete build for this platform; the
    /// folders of the last call stay. <see cref="EngineMessageCodes.ChatNativeFolderTooLate"/>: the process has loaded the library already,
    /// or has tried to.
    /// </exception>
    public static void UseFolders(params IReadOnlyList<string> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        string[] chosen = [.. folders];
        if (!chosen.All(Path.IsPathFullyQualified))
        {
            throw new ArgumentException("A folder of native libraries needs a full path.", nameof(folders));
        }
        lock (LlamaNative.Setup)
        {
            if (NativeLibraryConfig.LLama.LibraryHasLoaded)
            {
                if (!chosen.SequenceEqual(_folders, StringComparer.Ordinal))
                {
                    throw TooLate();
                }
                return;
            }
            if (chosen.Select(Problem).FirstOrDefault(problem => problem is not null) is { } reason)
            {
                throw new ChatFailureException(EngineMessage.Create(EngineMessageCodes.ChatNativeFolderInvalid, ("Reason", reason)));
            }
            _folders = chosen;
        }
    }

    internal static ChatFailureException TooLate() => new(new EngineMessage(EngineMessageCodes.ChatNativeFolderTooLate));

    internal static string FileName(string library) =>
        OperatingSystem.IsWindows() ? library + ".dll" : "lib" + library + (OperatingSystem.IsMacOS() ? ".dylib" : ".so");

    /// <summary>
    /// Why the folder cannot be used, or null. LLamaSharp itself only takes another build, or none, when a file is missing. The text does not
    /// name the folder: it can contain the name of a user.
    /// </summary>
    internal static string? Problem(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return "it does not exist";
        }
        try
        {
            var native = Path.Combine(folder, "runtimes", Runtime, "native");
            string[] builds = Directory.Exists(native)
                ? [.. Directory.GetDirectories(native).Prepend(native).Where(build => Has(build, "llama"))]
                : [];
            return builds.Length == 0 ? "it has no build of llama.cpp for this platform"
                : builds.All(IsComplete) ? null : "a build of llama.cpp in it is not complete";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "it cannot be read";
        }
    }

    private static bool IsComplete(string build)
    {
        var name = Path.GetFileName(build);
        return Has(build, "ggml") && Has(build, "ggml-base")
            && (name != "vulkan" || Has(build, "ggml-vulkan"))
            && (!name.StartsWith("cuda", StringComparison.Ordinal) || Has(build, "ggml-cuda"));
    }

    private static bool Has(string build, string library) => File.Exists(Path.Combine(build, FileName(library)));
}
