// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// The helper process of <see cref="OnnxModelPreparation"/>: it compiles a model for a device and tries it out, and ends. The compiler of a
/// vendor can end its process and needs much memory, so it does not run in the application.
/// </summary>
public static class OnnxHelper
{
    /// <summary>The only argument of a helper process; the rest comes through its standard input.</summary>
    internal const string Argument = "--contextindex-onnx-helper";

    /// <summary>What the helper writes before it takes its work: another program would not.</summary>
    internal static ReadOnlySpan<byte> Ready => "contextindex-onnx-1\n"u8;

    /// <summary>
    /// Prepares a model when the engine started this process for it. An app that uses <see cref="OnnxHelperCommand.ThisApplication"/> calls it
    /// first in <c>Main</c> and returns when the result is true.
    /// </summary>
    /// <param name="args">The arguments of <c>Main</c>.</param>
    /// <returns>True when this process was a helper and is done.</returns>
    public static bool RunIfRequested(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args is not [Argument])
        {
            return false;
        }
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        output.Write(Ready);
        output.Flush();
        // One line. The input stays open: its end says that the application is done with the helper, or gone.
        using var reader = new StreamReader(input, Encoding.UTF8);
        if (reader.ReadLine() is not { } line || JsonSerializer.Deserialize<PreparationRequest>(line) is not { } request)
        {
            return true;
        }
        new Thread(() => EndWithInput(reader)) { IsBackground = true }.Start();
        var answer = PreparationWork.Run(request, place => Report(output, request.Marker, place));
        // Renamed when it is complete: a file with this name is a whole answer.
        var temporary = request.AnswerFile + ".tmp";
        File.WriteAllBytes(temporary, PreparationAnswer.Write(answer));
        File.Move(temporary, request.AnswerFile, overwrite: true);
        return true;
    }

    /// <summary>A line of its own, also when a library has just written half a line.</summary>
    private static void Report(Stream output, string marker, int place)
    {
        output.Write(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"\n{marker} {place}\n")));
        output.Flush();
    }

    private static void EndWithInput(StreamReader input)
    {
        try
        {
            while (input.Read() >= 0)
            {
            }
        }
        catch (IOException)
        {
        }
        // Not Environment.Exit: it waits for libraries that may be compiling for minutes.
        using var process = Process.GetCurrentProcess();
        process.Kill();
    }
}
