// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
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
                await using (await LlamaCppChatModel.OpenAsync(new LlamaCppModelOptions(args[0]) { GpuLayers = parts[0] == "open" ? 0 : 1 }))
                {
                }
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
using var process = Process.GetCurrentProcess();
foreach (ProcessModule library in process.Modules)
{
    var name = library.ModuleName;
    if (name.Contains("ggml", StringComparison.OrdinalIgnoreCase) || name is "llama.dll" or "libllama.so")
    {
        Console.WriteLine(library.FileName);
    }
}
