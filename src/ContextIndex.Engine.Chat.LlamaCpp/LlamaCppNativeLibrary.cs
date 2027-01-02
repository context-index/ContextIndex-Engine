// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.InteropServices;
using LLama.Native;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>What a build of llama.cpp computes on besides the processor.</summary>
public enum LlamaCppBuildKind
{
    /// <summary>Graphics processors of every vendor, through Vulkan.</summary>
    Vulkan,

    /// <summary>NVIDIA graphics processors, through CUDA.</summary>
    Cuda,
}

/// <summary>A build of llama.cpp for graphics processors.</summary>
/// <param name="Kind">What it computes on.</param>
/// <param name="Folder">The full path of the folder that has <c>llama</c>, <c>ggml</c>, <c>ggml-base</c> and <c>ggml-vulkan</c> or
/// <c>ggml-cuda</c>. It can contain the name of a user.</param>
public sealed record LlamaCppBuild(LlamaCppBuildKind Kind, string Folder);

/// <summary>How serious a line of the log of llama.cpp is.</summary>
public enum LlamaCppLogLevel
{
    /// <summary>llama.cpp states no level.</summary>
    None,

    /// <summary>Details.</summary>
    Debug,

    /// <summary>Information.</summary>
    Info,

    /// <summary>Something is not as expected.</summary>
    Warning,

    /// <summary>Something failed.</summary>
    Error,

    /// <summary>Goes on with the line before and has its level.</summary>
    Continuation,
}

/// <summary>A piece of the log of llama.cpp.</summary>
/// <param name="Level">How serious it is.</param>
/// <param name="Text">The text as llama.cpp writes it, often with its line end. It can contain paths, for example the path of the model.</param>
public sealed record LlamaCppLogMessage(LlamaCppLogLevel Level, string Text);

/// <summary>Where this process finds the native files of llama.cpp when they are not next to the application, and its log.</summary>
public static class LlamaCppNativeLibrary
{
    private static string[] _folders = [];
    private static string? _library;
    private static Func<IReadOnlyList<LlamaCppBuild>, IReadOnlyList<LlamaCppBuild>>? _choose;
    private static volatile Action<LlamaCppLogMessage>? _log;

    /// <summary>The receiver of <see cref="ReceiveLog"/>.</summary>
    internal static Action<LlamaCppLogMessage>? Log => _log;

    /// <summary>The chosen folders. Read and written under <see cref="LlamaNative.Setup"/>.</summary>
    internal static IReadOnlyList<string> Folders => _folders;

    /// <summary>The library of <see cref="UseLibrary"/>. Read and written under <see cref="LlamaNative.Setup"/>.</summary>
    internal static string? Library => _library;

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

    /// <summary>
    /// Names the one build of llama.cpp this process uses, for example a build of the application's own, for the processor or for graphics
    /// processors. Its folder needs no special layout. Nothing is searched then: <see cref="UseFolders"/>, <see cref="ChooseGpuBuild"/> and the files
    /// of the application have no effect, and when the library cannot be loaded, the load fails with
    /// <see cref="EngineMessageCodes.ChatRuntimeMissing"/> instead of taking another build.
    /// <para>
    /// The native library is loaded once per process, so call this before the first model is opened. The last call counts; null takes back an
    /// earlier one. After loading only the same library is accepted. It has no effect when
    /// <see cref="LlamaCppModelOptions.ConfigureNativeLibrary"/> is <c>false</c>.
    /// </para>
    /// <para>
    /// The files run as code in this process. Neither their content nor their version is checked: the build must fit LLamaSharp 0.30.0, and the
    /// application must have verified the folder.
    /// </para>
    /// </summary>
    /// <param name="path">The full path of <c>llama.dll</c>, <c>libllama.so</c> or <c>libllama.dylib</c>. The other libraries of the build lie beside
    /// it: <c>ggml</c>, <c>ggml-base</c>, those it computes with (such as <c>ggml-cpu</c> and <c>ggml-vulkan</c>), and <c>mtmd</c> for models that
    /// read images. Null: search, as without a call.</param>
    /// <exception cref="ArgumentException">The path is empty or not a full path.</exception>
    /// <exception cref="ChatFailureException">
    /// <see cref="EngineMessageCodes.ChatNativeFolderInvalid"/>: the file does not exist or has another name, or <c>ggml</c> or <c>ggml-base</c> is
    /// not beside it; the library of the last call stays. <see cref="EngineMessageCodes.ChatNativeFolderTooLate"/>: the process has loaded a library
    /// already, or has tried to.
    /// </exception>
    public static void UseLibrary(string? path)
    {
        if (path is not null && !Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("A native library needs a full path.", nameof(path));
        }
        var library = path is null ? null : Path.GetFullPath(path);
        lock (LlamaNative.Setup)
        {
            if (NativeLibraryConfig.LLama.LibraryHasLoaded)
            {
                if (!string.Equals(library, _library, StringComparison.Ordinal))
                {
                    throw TooLate();
                }
                return;
            }
            if (library is not null && LibraryProblem(library) is { } reason)
            {
                throw new ChatFailureException(EngineMessage.Create(EngineMessageCodes.ChatNativeFolderInvalid, ("Reason", reason)));
            }
            _library = library;
        }
    }

    /// <summary>
    /// Passes the log of llama.cpp and of LLamaSharp's loading of it on to the application, for diagnostics. It counts for the whole process;
    /// the last call counts, and it can be changed at any time. Call it before the first model is opened to also get the lines of loading the
    /// library. It has no effect when <see cref="LlamaCppModelOptions.ConfigureNativeLibrary"/> is <c>false</c>: the application then configures
    /// the log itself.
    /// <para>
    /// It is called on the thread that llama.cpp logs on, which waits for it: return at once and call nothing of this package. What it throws
    /// is ignored.
    /// </para>
    /// </summary>
    /// <param name="receiver">The receiver, or null: none.</param>
    public static void ReceiveLog(Action<LlamaCppLogMessage>? receiver) => _log = receiver;

    /// <summary>
    /// The complete builds for graphics processors in the folders of <see cref="UseFolders"/> and of the application, in the order they are
    /// searched; within a folder CUDA first, as LLamaSharp takes them. Only looks at the names of files: nothing is loaded.
    /// </summary>
    public static IReadOnlyList<LlamaCppBuild> GpuBuilds()
    {
        lock (LlamaNative.Setup)
        {
            return GpuBuilds([.. _folders, AppContext.BaseDirectory]);
        }
    }

    internal static IReadOnlyList<LlamaCppBuild> GpuBuilds(IReadOnlyList<string> folders)
    {
        var builds = new List<LlamaCppBuild>();
        foreach (var folder in folders)
        {
            try
            {
                var native = Path.Combine(folder, "runtimes", Runtime, "native");
                if (Directory.Exists(native))
                {
                    builds.AddRange(Directory.GetDirectories(native).Select(KindOf).OfType<LlamaCppBuild>().Where(IsComplete)
                        .OrderByDescending(build => build.Kind).ThenByDescending(build => build.Folder, StringComparer.Ordinal));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // It has no build that could be loaded.
            }
        }
        return builds;

        static LlamaCppBuild? KindOf(string build) =>
            Has(build, "ggml-cuda") ? new LlamaCppBuild(LlamaCppBuildKind.Cuda, build)
            : Has(build, "ggml-vulkan") ? new LlamaCppBuild(LlamaCppBuildKind.Vulkan, build) : null;
    }

    /// <summary>
    /// Lets the application choose the build for graphics processors, for example Vulkan although a CUDA build is there too, or a build in a
    /// folder with a layout of its own. The function gets <see cref="GpuBuilds()"/> and returns the builds to try, best first; it may return
    /// others. When none of them can be loaded, or it returns none, the build for the processor is used. Null: LLamaSharp chooses, CUDA before
    /// Vulkan.
    /// <para>
    /// It is asked once, when the native library is loaded for a model with <see cref="LlamaCppModelOptions.GpuLayers"/> or by
    /// <see cref="LlamaCppGpus.List(bool)"/>, on the thread of that call and while other loads wait: it must return soon and open no model.
    /// It has no effect when <see cref="LlamaCppModelOptions.ConfigureNativeLibrary"/> is <c>false</c>.
    /// </para>
    /// <para>The files run as code in this process and are not checked: name only folders whose content the application has verified.</para>
    /// </summary>
    /// <param name="choose">The function, or null. The last call before the first load counts.</param>
    /// <exception cref="ChatFailureException">
    /// <see cref="EngineMessageCodes.ChatNativeFolderTooLate"/>: the process has loaded the library already, or has tried to. The load itself fails
    /// with <see cref="EngineMessageCodes.ChatNativeFolderInvalid"/> when a returned build is not complete, and with
    /// <see cref="EngineMessageCodes.ChatRuntimeMissing"/> when the function throws; the next load asks again.
    /// </exception>
    public static void ChooseGpuBuild(Func<IReadOnlyList<LlamaCppBuild>, IReadOnlyList<LlamaCppBuild>>? choose)
    {
        lock (LlamaNative.Setup)
        {
            if (NativeLibraryConfig.LLama.LibraryHasLoaded && choose != _choose)
            {
                throw TooLate();
            }
            _choose = choose;
        }
    }

    /// <summary>
    /// Starts llama.cpp with its build for the processor, for an application that must not touch a graphics processor, for example because the
    /// person turned that off. The native library is loaded once per process and its build never changes afterwards, so call it before anything
    /// else of this package computes. It takes the folders of <see cref="UseFolders"/> into account. A library of <see cref="UseLibrary"/> is
    /// loaded as it is, whatever it computes on; on macOS the only build has Metal.
    /// </summary>
    /// <returns>
    /// Whether the library of this process has no graphics processors. False: it was loaded with them before, or it is one of those above; models
    /// with <see cref="LlamaCppModelOptions.GpuLayers"/> 0 still run on the processor. True on macOS when this call (or an earlier one) is what
    /// decided the build, even though the only build there has Metal compiled in too.
    /// </returns>
    /// <exception cref="ChatFailureException"><see cref="EngineMessageCodes.ChatRuntimeMissing"/>.</exception>
    public static bool StartProcessorBuild()
    {
        LlamaNative.EnsureLoaded(gpu: false, configure: true);
        return !NativeApi.llama_supports_gpu_offload() || (OperatingSystem.IsMacOS() && LlamaNative.LoadedProcessorOnly());
    }

    /// <summary>
    /// Starts llama.cpp with a build for graphics processors and says whether it has a card to use. As <see cref="StartProcessorBuild"/> it has an
    /// effect only before anything else loaded the library. When <paramref name="guard"/> remembers every installed card as failed, the build for
    /// the processor is started instead, so that the driver that failed is not loaded at all.
    /// </summary>
    /// <param name="guard">Cards it remembers as failed are not usable; null: none.</param>
    /// <returns>
    /// Whether llama.cpp of this process has a card it can use. False: the machine has none, the application ships no backend for it, the guard
    /// remembers all of them, or the build for the processor was loaded before.
    /// </returns>
    /// <exception cref="ChatFailureException"><see cref="EngineMessageCodes.ChatRuntimeMissing"/>.</exception>
    public static bool StartGpuBuild(LlamaCppGpuGuard? guard = null)
    {
        if (guard is not null && LlamaCppGpus.ListInstalled() is { Count: > 0 } installed && installed.All(gpu => guard.IsAborted(gpu.Id)))
        {
            StartProcessorBuild();
            return false;
        }
        return LlamaCppGpus.List().Any(gpu => guard?.IsAborted(gpu.Id) != true);
    }

    /// <summary>
    /// The build for graphics processors this process has loaded; null: none was loaded yet, or the one for the processor. Always null on macOS,
    /// where the only build has Metal. Tell the two apart with <see cref="IsStarted"/>.
    /// </summary>
    public static LlamaCppBuild? LoadedGpuBuild => LlamaNative.LoadedGpuBuild();

    /// <summary>Whether llama.cpp has loaded a build in this process, the processor's or one for graphics processors.</summary>
    public static bool IsStarted => LlamaNative.HasLoaded();

    /// <summary>
    /// Sets the native library's own variable for <see cref="LlamaCppModelOptions.DisableVulkanF16"/>, for an application that starts llama.cpp
    /// itself instead of through this package (for example with <see cref="LlamaCppModelOptions.ConfigureNativeLibrary"/> false, or a native
    /// library this package never loads): call it before that, so the variable is set before llama.cpp reads it once for the process. Does
    /// nothing when the variable is already set, by this or by the application. As <see cref="StartProcessorBuild"/> it has an effect only once,
    /// before anything of this process loaded the library with graphics processors.
    /// </summary>
    public static void DisableVulkanF16()
    {
        if (Environment.GetEnvironmentVariable(LlamaNative.VulkanDisableF16) is null)
        {
            Environment.SetEnvironmentVariable(LlamaNative.VulkanDisableF16, "1");
        }
    }

    /// <summary>What the application chose, or null when it did not ask to choose. Called under <see cref="LlamaNative.Setup"/>.</summary>
    internal static IReadOnlyList<LlamaCppBuild>? ChosenGpuBuilds() => _choose is { } choose ? Checked(choose(GpuBuilds())) : null;

    internal static IReadOnlyList<LlamaCppBuild> Checked(IReadOnlyList<LlamaCppBuild> builds) =>
        builds.All(build => Path.IsPathFullyQualified(build.Folder) && IsComplete(build))
            ? builds
            : throw new ChatFailureException(EngineMessage.Create(
                EngineMessageCodes.ChatNativeFolderInvalid, ("Reason", "a chosen build of llama.cpp is not complete")));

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

    /// <summary>
    /// Why the library cannot be used, or null. Other libraries of llama.cpp ask for <c>llama</c> by its name, so it cannot have another one. The text
    /// does not name the file: its path can contain the name of a user.
    /// </summary>
    internal static string? LibraryProblem(string library)
    {
        var folder = Path.GetDirectoryName(library);
        return !string.Equals(
                Path.GetFileName(library), FileName("llama"), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                ? "the library in it must be named " + FileName("llama")
            : folder is null || !File.Exists(library) ? "the library in it does not exist"
            : Has(folder, "ggml") && Has(folder, "ggml-base") ? null : "the build of llama.cpp in it is not complete";
    }

    private static bool IsComplete(string build)
    {
        var name = Path.GetFileName(build);
        return Has(build, "ggml") && Has(build, "ggml-base")
            && (name != "vulkan" || Has(build, "ggml-vulkan"))
            && (!name.StartsWith("cuda", StringComparison.Ordinal) || Has(build, "ggml-cuda"));
    }

    private static bool IsComplete(LlamaCppBuild build) =>
        Has(build.Folder, "llama") && Has(build.Folder, "ggml") && Has(build.Folder, "ggml-base")
        && Has(build.Folder, build.Kind == LlamaCppBuildKind.Cuda ? "ggml-cuda" : "ggml-vulkan");

    private static bool Has(string build, string library) => File.Exists(Path.Combine(build, FileName(library)));
}
