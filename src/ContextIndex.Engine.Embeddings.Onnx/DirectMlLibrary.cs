// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>Whether a <c>DirectML.dll</c> can be used. Later versions can add states.</summary>
public enum DirectMlLibraryState
{
    /// <summary>Not Windows: there is no DirectML.</summary>
    NotSupported,

    /// <summary>None was found.</summary>
    Missing,

    /// <summary>
    /// It is older than the lowest version that works, or it does not say a version of the redistributable library (1.x or 2.x): none at all, or
    /// another number, for example that of Windows.
    /// </summary>
    TooOld,

    /// <summary>It is new enough.</summary>
    Usable,
}

/// <summary>The <c>DirectML.dll</c> of this process.</summary>
/// <param name="State">Whether it can be used.</param>
/// <param name="Path">The full path; null without a library. It can contain the name of the user, so it belongs in no report.</param>
/// <param name="Version">Its version; null without a library, or when it does not say one.</param>
/// <param name="IsLoaded">It is in the memory of the process: another one works only after a restart.</param>
public sealed record DirectMlLibraryInfo(DirectMlLibraryState State, string? Path, Version? Version, bool IsLoaded);

/// <summary>
/// The library behind <see cref="ExecutionProviders.DirectMl"/>. ONNX Runtime takes the <c>DirectML.dll</c> beside its own library; without one,
/// a <c>DirectML.dll</c> that is loaded already, and then the one of Windows. Windows 10 and early versions of Windows 11 have one that is too
/// old. The package downloads nothing: the application brings a newer one and loads it here, before the first session on a DirectML device.
/// </summary>
public static class DirectMlLibrary
{
    internal const string FileName = "DirectML.dll";

    /// <summary>The lowest version that works with ONNX Runtime 1.24.4 (docs/PACKAGES.md, "The DirectML library").</summary>
    internal static readonly Version Lowest = new(1, 14, 0);

    private const string RuntimeFileName = "onnxruntime.dll";
    private static readonly Lock Gate = new();

    /// <summary>Says which library a DirectML device uses, or would use when it is opened now. It loads nothing.</summary>
    /// <param name="preferredPath">
    /// The full path of a library the application would pass to <see cref="Load"/>. When the file exists and could still be loaded, the answer is
    /// about it. Null: none.
    /// </param>
    /// <exception cref="ArgumentException">On Windows: the path is not a full path to a file with the name <c>DirectML.dll</c>.</exception>
    public static DirectMlLibraryInfo Current(string? preferredPath = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new DirectMlLibraryInfo(DirectMlLibraryState.NotSupported, null, null, false);
        }
        var preferred = preferredPath is null ? null : FullPath(preferredPath, nameof(preferredPath));
        return Choose(BesideRuntime(), LoadedPath(FileName), preferred, SystemPlaces(), File.Exists, VersionOf, path => LoadedPath(path) is not null);
    }

    /// <summary>
    /// Loads a library for all DirectML devices of the process. Call it before the first session on one. The same library again does nothing;
    /// it stays loaded until the process ends. The code runs with all rights of the process: load only a file that nobody else can change.
    /// </summary>
    /// <param name="path">The full path of a file with the name <c>DirectML.dll</c>, for example from <see cref="ExtractAsync"/>.</param>
    /// <exception cref="EmbeddingException">
    /// <see cref="EngineMessageCodes.EmbeddingDirectMlInUse"/>: another one is loaded already, so the application has to restart first.
    /// <see cref="EngineMessageCodes.EmbeddingDirectMlTooOld"/>: the file is too old and was not loaded.
    /// <see cref="EngineMessageCodes.EmbeddingRuntimeMissing"/>: there is no such file, or it is not for this processor.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Another <c>DirectML.dll</c> lies beside the <c>onnxruntime.dll</c> of the application. ONNX Runtime always takes that one: replace the file.
    /// </exception>
    /// <exception cref="ArgumentException">The path is not a full path to a file with the name <c>DirectML.dll</c>.</exception>
    /// <exception cref="PlatformNotSupportedException">This is not Windows.</exception>
    public static void Load(string path)
    {
        RequireWindows();
        var full = FullPath(path, nameof(path));
        lock (Gate)
        {
            if (BesideRuntime() is { } beside && File.Exists(beside))
            {
                if (!SamePath(beside, full))
                {
                    throw new InvalidOperationException($"ONNX Runtime uses the {FileName} in its own folder; replace that file to use another one.");
                }
            }
            else if (LoadedPath(FileName) is { } loaded)
            {
                if (!SamePath(loaded, full))
                {
                    throw InUse();
                }
                return;
            }
            if (!File.Exists(full))
            {
                throw new EmbeddingException(new EngineMessage(EngineMessageCodes.EmbeddingRuntimeMissing));
            }
            var version = VersionOf(full);
            if (StateOf(version) == DirectMlLibraryState.TooOld)
            {
                throw TooOld(version);
            }
            try
            {
                // Never freed: ONNX Runtime looks for a loaded library of this name.
                _ = NativeLibrary.Load(full);
            }
            catch (Exception exception) when (exception is DllNotFoundException or BadImageFormatException)
            {
                throw new EmbeddingException(new EngineMessage(EngineMessageCodes.EmbeddingRuntimeMissing), exception);
            }
        }
    }

    /// <summary>
    /// Takes the library for this processor and the licence out of the NuGet package <c>Microsoft.AI.DirectML</c>, which the application has
    /// fetched. The checksum is compared before anything of the package is read. Whether the user accepts the licence of Microsoft is asked by the
    /// application, before it calls this.
    /// </summary>
    /// <param name="package">The package (<c>.nupkg</c>), read once from its current position to its end.</param>
    /// <param name="sha512">
    /// The SHA-512 of the package, which the application knows beforehand: 128 hexadecimal digits, or Base64 as NuGet states it.
    /// </param>
    /// <param name="targetFolder">
    /// The full path of a folder that only the application can write to, best one per version. It is created when it is missing. During the call
    /// it needs room for the whole package, about 200 MB.
    /// </param>
    /// <param name="cancellationToken">Cancels the work; nothing incomplete is left.</param>
    /// <returns>The full path of the <c>DirectML.dll</c>, for <see cref="Load"/>. The licence is beside it as <c>DirectML-LICENSE.txt</c>.</returns>
    /// <exception cref="InvalidDataException">The checksum differs, or the package is damaged, too large or without the library.</exception>
    /// <exception cref="EmbeddingException">
    /// <see cref="EngineMessageCodes.EmbeddingDirectMlInUse"/>: the process uses another library in this folder, so it cannot be replaced.
    /// </exception>
    /// <exception cref="ArgumentException">The checksum is not a SHA-512, or the folder is not a full path.</exception>
    /// <exception cref="PlatformNotSupportedException">This is not Windows, or there is no DirectML for the processor.</exception>
    public static async Task<string> ExtractAsync(
        Stream package, string sha512, string targetFolder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        RequireWindows();
        try
        {
            return await DirectMlPackage.ExtractAsync(
                package, sha512, targetFolder, RuntimeInformation.ProcessArchitecture, DirectMlPackage.Limits.Default, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            && LoadedPath(Path.Combine(Path.GetFullPath(targetFolder), FileName)) is not null)
        {
            throw InUse(exception);
        }
    }

    /// <summary>
    /// Refuses a library that is too old, for a device that is about to use it. It does nothing with a build of ONNX Runtime without DirectML,
    /// which has an error of its own, or when no library was found: ONNX Runtime also looks in places that are not known here.
    /// </summary>
    internal static void RefuseTooOld()
    {
        if (OnnxTelemetry.DisableEvents().GetAvailableProviders().Contains("DmlExecutionProvider", StringComparer.Ordinal)
            && Current() is { State: DirectMlLibraryState.TooOld } found)
        {
            throw TooOld(found.Version);
        }
    }

    /// <summary>The library ONNX Runtime takes.</summary>
    /// <param name="besideRuntime">The place beside the library of ONNX Runtime, which it tries first; null when that is not known.</param>
    /// <param name="loaded">The library of this name in the process.</param>
    /// <param name="preferred">The library the application could load.</param>
    /// <param name="system">Where Windows then looks.</param>
    /// <param name="exists">Whether there is a file.</param>
    /// <param name="versionOf">The version of a file.</param>
    /// <param name="isLoaded">Whether the process has loaded the file with this path.</param>
    internal static DirectMlLibraryInfo Choose(
        string? besideRuntime, string? loaded, string? preferred, IEnumerable<string> system, Func<string, bool> exists,
        Func<string, Version?> versionOf, Func<string, bool> isLoaded)
    {
        string?[] places = [besideRuntime, loaded, preferred, .. system];
        if (places.FirstOrDefault(place => place is not null && (place == loaded || exists(place))) is not { } path)
        {
            return new DirectMlLibraryInfo(DirectMlLibraryState.Missing, null, null, false);
        }
        var version = versionOf(path);
        return new DirectMlLibraryInfo(StateOf(version), path, version, path == loaded || isLoaded(path));
    }

    internal static EmbeddingException TooOld(Version? version) => new(EngineMessage.Create(
        EngineMessageCodes.EmbeddingDirectMlTooOld, ("Version", version?.ToString() ?? "?"), ("Lowest", Lowest)));

    /// <summary>The path of a library in the process, by its name or its full path; null when it is not loaded.</summary>
    internal static string? LoadedPath(string nameOrPath)
    {
        var module = GetModuleHandle(nameOrPath);
        if (module == IntPtr.Zero)
        {
            return null;
        }
        // The longest path Windows has.
        var path = new char[32_768];
        var length = GetModuleFileName(module, path, path.Length);
        return length == 0 ? null : new string(path, 0, length);
    }

    private static EmbeddingException InUse(Exception? inner = null) =>
        new(new EngineMessage(EngineMessageCodes.EmbeddingDirectMlInUse), inner);

    /// <remarks>
    /// Only 1.x and 2.x are versions of the redistributable library, so only they can be compared with <see cref="Lowest"/>. A file with another
    /// major number, for example a Windows number such as 10.0.19041, is not a redistributable one, although that number compares as higher.
    /// </remarks>
    private static DirectMlLibraryState StateOf(Version? version) =>
        version is { Major: 1 or 2 } && version >= Lowest ? DirectMlLibraryState.Usable : DirectMlLibraryState.TooOld;

    /// <summary>The place beside the library of ONNX Runtime that is loaded, or that will be (<see cref="OnnxNativeLibrary"/>).</summary>
    private static string? BesideRuntime()
    {
        if (LoadedPath(RuntimeFileName) is { } loaded)
        {
            return Path.Combine(Path.GetDirectoryName(loaded)!, FileName);
        }
        var native = Path.Combine("runtimes", "win-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(), "native");
        string[] folders =
        [
            .. (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string)?.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries) ?? [],
            AppContext.BaseDirectory,
            Path.Combine(AppContext.BaseDirectory, native),
        ];
        return folders.FirstOrDefault(folder => File.Exists(Path.Combine(folder, RuntimeFileName))) is { } found ? Path.Combine(found, FileName) : null;
    }

    /// <summary>Where Windows looks for a library that is named without a folder: beside the program and in its system folder.</summary>
    private static IEnumerable<string> SystemPlaces()
    {
        if (Path.GetDirectoryName(Environment.ProcessPath) is { Length: > 0 } program)
        {
            yield return Path.Combine(program, FileName);
        }
        yield return Path.Combine(Environment.SystemDirectory, FileName);
    }

    private static Version? VersionOf(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return info.FileVersion is null ? null : new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
        }
        catch (IOException)
        {
            // Removed a moment ago.
            return null;
        }
    }

    private static string FullPath(string path, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path, parameter);
        return Path.IsPathFullyQualified(path) && string.Equals(Path.GetFileName(path), FileName, StringComparison.OrdinalIgnoreCase)
            ? Path.GetFullPath(path)
            : throw new ArgumentException($"A full path to a {FileName} is needed.", parameter);
    }

    private static bool SamePath(string first, string second) =>
        string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);

    private static void RequireWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DirectML is a part of Windows.");
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetModuleHandle(string name);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleFileNameW", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetModuleFileName(IntPtr module, [Out] char[] path, int size);
}
