// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using ContextIndex.Engine.Chat;
using ContextIndex.Engine.Chat.LlamaCpp;
using LLama.Native;

// Runs the steps of the command line one after the other and prints a line for each: "ok" or the error code. Then it prints the native
// libraries of llama.cpp that are in the process. The first argument is the model.
Console.OutputEncoding = System.Text.Encoding.UTF8;
foreach (var step in args.Skip(1))
{
    var parts = step.Split('=', 2);
    try
    {
        switch (parts[0])
        {
            case "folder":
                LlamaCppNativeLibrary.UseFolders(parts[1]);
                break;
            case "no-folder":
                LlamaCppNativeLibrary.UseFolders();
                break;
            case "library":
                LlamaCppNativeLibrary.UseLibrary(parts[1]);
                break;
            case "no-library":
                LlamaCppNativeLibrary.UseLibrary(null);
                break;
            case "choose":
                LlamaCppNativeLibrary.ChooseGpuBuild(builds =>
                {
                    Console.WriteLine("asked with " + builds.Count);
                    return parts[1].Length == 0 ? [] : [new LlamaCppBuild(LlamaCppBuildKind.Vulkan, parts[1])];
                });
                break;
            case "build":
                Console.WriteLine(LlamaCppNativeLibrary.LoadedGpuBuild?.ToString() ?? "no build");
                break;
            case "open":
            case "open-gpu":
            case "open-gpu-no-vk16":
                await using (await LlamaCppChatModel.OpenAsync(new LlamaCppModelOptions(args[0])
                {
                    GpuLayers = parts[0] == "open" ? 0 : 1,
                    DisableVulkanF16 = parts[0] == "open-gpu-no-vk16",
                }))
                {
                }
                break;
            case "vk16-env":
                Console.WriteLine("vk16-env " + (Environment.GetEnvironmentVariable("GGML_VK_DISABLE_F16") ?? "unset"));
                break;
            case "disable-vk16":
                LlamaCppNativeLibrary.DisableVulkanF16();
                break;
            case "processor-build":
                Console.WriteLine("processor " + LlamaCppNativeLibrary.StartProcessorBuild());
                break;
            case "started":
                Console.WriteLine("started " + LlamaCppNativeLibrary.IsStarted);
                break;
            case "gpu-build":
                Console.WriteLine("card " + LlamaCppNativeLibrary.StartGpuBuild());
                break;
            case "installed":
                PrintGpus(LlamaCppGpus.ListInstalled());
                break;
            case "gpus":
                PrintGpus(LlamaCppGpus.List());
                break;
            case "ask":
            case "ask-gpu":
                await AskAsync(parts[0] == "ask" ? 0 : LlamaCppModelOptions.AllGpuLayers, parts.Length > 1 ? parts[1] : null);
                break;
            case "llamasharp":
                // The application uses LLamaSharp itself, before the package does.
                NativeApi.llama_max_devices();
                break;
            default:
                throw new ArgumentException(step);
        }
        Console.WriteLine("ok");
    }
    catch (ChatFailureException exception)
    {
        Console.WriteLine(exception.ErrorCode);
    }
    catch (TypeInitializationException)
    {
        Console.WriteLine("LLamaSharp found no library");
    }
}
PrintLibraries();

// For a check by hand with a real model: where it runs, and that it answers.
async Task AskAsync(int gpuLayers, string? gpu)
{
    var options = new LlamaCppModelOptions(args[0]) { GpuLayers = gpuLayers, GpuId = gpu, GpuFallback = LlamaCppGpuFallback.NextGpu };
    await using var model = await LlamaCppChatModel.OpenAsync(options);
    var watch = Stopwatch.StartNew();
    await foreach (var update in model.GenerateAsync(new([new ChatMessage(ChatRole.User, "What is the capital of France?")]) { Temperature = 0 }))
    {
        Console.WriteLine($"{watch.ElapsedMilliseconds} ms: {update}");
    }
    Console.WriteLine(model.Status);
}

static void PrintGpus(IEnumerable<ContextIndex.Engine.GpuAdapter> gpus)
{
    foreach (var gpu in gpus)
    {
        Console.WriteLine("gpu " + gpu);
    }
}

static void PrintLibraries()
{
    using var process = Process.GetCurrentProcess();
    foreach (ProcessModule library in process.Modules)
    {
        var name = library.ModuleName;
        if (name.Contains("ggml", StringComparison.OrdinalIgnoreCase) || name is "llama.dll" or "libllama.so")
        {
            Console.WriteLine(library.FileName);
        }
    }
}
