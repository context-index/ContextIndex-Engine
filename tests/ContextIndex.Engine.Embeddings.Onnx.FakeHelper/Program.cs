// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Text;
using System.Text.Json;

// The arguments: what to do, a file for notes, and the argument of the engine.
var (mode, notes) = (args[0], args[1]);
using var output = Console.OpenStandardOutput();
if (mode == "other-program")
{
    output.Write("Welcome to another program.\n"u8);
    return 0;
}
output.Write("contextindex-onnx-1\n"u8);
output.Flush();
using var request = JsonDocument.Parse(Console.In.ReadLine()!);
var folder = request.RootElement.GetProperty("OutputFolder").GetString()!;
var marker = request.RootElement.GetProperty("Marker").GetString()!;
var shapes = request.RootElement.GetProperty("Shapes").GetArrayLength();
var work = Directory.CreateDirectory(Path.Combine(folder, "work")).FullName;
File.WriteAllLines(notes,
[
    Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), string.Join(' ', args[2..]),
    Environment.GetEnvironmentVariable("ORT_DISABLE_TELEMETRY") ?? "", Environment.GetEnvironmentVariable("ORT_RUNNING_UNIT_TESTS") ?? "",
]);
var problem = "null";
var share = "0.9";
switch (mode)
{
    case "crash":
        using (var process = Process.GetCurrentProcess())
        {
            process.Kill();
        }
        break;
    case "hang":
        Thread.Sleep(Timeout.Infinite);
        break;
    case "no-answer":
        return 0;
    case "damaged":
        File.WriteAllText(Path.Combine(work, "answer.json"), """{"Shapes":[""");
        return 0;
    case "noise":
        // A line without an end longer than any limit, marks that are wrong, then the right ones.
        output.Write(Encoding.ASCII.GetBytes(new string('x', 100_000) + $"{marker} 0\n{marker} 99\n{marker} -1\n{marker}\n"));
        for (var place = 0; place < shapes; place++)
        {
            output.Write(Encoding.ASCII.GetBytes($"half a line\n{marker} {place}\n"));
        }
        break;
    case "impossible":
        share = "7";
        break;
    case "unknown-error":
        problem = """{"Code":"Hello","Values":{}}""";
        break;
    case "strange-value":
        problem = """{"Code":"EmbeddingDeviceUnavailable","Values":{"Error":"C:\\Users\\somebody <b>"}}""";
        break;
    case "device-error":
        problem = """{"Code":"EmbeddingDeviceUnavailable","Values":{"Error":"missing"}}""";
        break;
    case "low-share":
        share = "0.2";
        break;
}
for (var place = 0; place < shapes && mode != "no-files"; place++)
{
    File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(folder, $"s{place}", "deep")).FullName, "cache.bin"), mode);
}
var shape = $$"""{"Compiled":true,"CompileSeconds":1.5,"RunSeconds":0.25,"MinCosine":0.999,"ProviderShare":{{share}}}""";
File.WriteAllText(
    Path.Combine(work, "answer.json"),
    $$"""{"Shapes":[{{string.Join(',', Enumerable.Repeat(shape, shapes))}}],"ShapeCosine":1,"Problem":{{problem}}}""");
// As a library that crashes when it is unloaded.
return mode == "noise" ? 3 : 0;
