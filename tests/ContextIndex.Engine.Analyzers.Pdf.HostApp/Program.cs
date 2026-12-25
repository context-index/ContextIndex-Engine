// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Analyzers.Pdf;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Sources;
using Velopack;
#if VELOPACK
using Velopack.Locators;
#endif

// The order the documentation asks for: the helper before everything else, also before Velopack, whose startup code can apply a downloaded
// update and restart the app. The tests of the wrong order ask for Velopack first, in the app or only in its helper processes.
if (Environment.GetEnvironmentVariable("CONTEXTINDEX_HOSTAPP_VELOPACK_FIRST") is { Length: > 0 } first
    && first == (args is ["--contextindex-pdf-helper", ..] ? "helper" : "app"))
{
    VelopackApp.Build().Run();
}
if (PdfHelper.RunIfRequested(args))
{
    return 0;
}

// From here on this is the application. A helper that got here would add a second line.
if (Environment.GetEnvironmentVariable("CONTEXTINDEX_HOSTAPP_STARTS") is { Length: > 0 } starts)
{
    File.AppendAllText(starts, "started\n");
}
#if VELOPACK
VelopackApp.Build().Run();
Console.WriteLine($"velopack: {VelopackLocator.Current.CurrentlyInstalledVersion}");
#endif
Console.WriteLine($"process: {Environment.ProcessPath}");
try
{
    PdfAnalyzers.Create();
    Console.WriteLine("dotnet host: available");
}
catch (InvalidOperationException)
{
    Console.WriteLine("dotnet host: unavailable");
}

var events = new HelperCounter();
var analyzer = PdfAnalyzers.Create(new PdfAnalyzerOptions
{
    Helper = PdfHelperCommand.ThisApplication, MaxHelpers = 1, MaxDocumentsPerHelper = 2, Events = events,
})[0];
foreach (var file in args)
{
    await using var content = SourceContent.FromStream(File.OpenRead(file));
    try
    {
        var document = await analyzer.AnalyzeAsync(DocumentKind.Pdf, content);
        Console.WriteLine($"read: {document.Text.ReplaceLineEndings(" ")}");
    }
    catch (SourceReadException exception)
    {
        Console.WriteLine($"refused: {exception.EngineMessage.Code}");
        if (exception.InnerException is { } cause)
        {
            Console.WriteLine($"cause: {cause.Message}");
        }
    }
}
Console.WriteLine($"helpers started: {events.Started}");
return 0;

/// <summary>Counts the helper processes.</summary>
internal sealed class HelperCounter : IEngineEventSink
{
    private int _started;

    public int Started => _started;

    public void Publish(EngineEvent engineEvent)
    {
        if (engineEvent is PdfHelperStarted)
        {
            Interlocked.Increment(ref _started);
        }
    }
}
