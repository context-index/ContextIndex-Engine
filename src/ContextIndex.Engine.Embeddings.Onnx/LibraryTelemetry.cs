// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// Looks for telemetry in the file of a provider library. Such a library has a copy of the telemetry code of ONNX Runtime, or code of its own,
/// and <see cref="Microsoft.ML.OnnxRuntime.OrtEnv.DisableTelemetryEvents"/> does not reach it. What is known (docs/PACKAGES.md, "Provider libraries"):
/// <list type="bullet">
/// <item>WebGPU 0.6.0: uploads over HTTPS on every platform unless <c>ORT_DISABLE_TELEMETRY</c> is set, and on Windows events of the event tracing
/// unless <c>ORT_RUNNING_UNIT_TESTS</c> is set.</item>
/// <item>QNN (source of ONNX Runtime 1.32) on Windows: registers an event provider of its own and reads neither variable.</item>
/// </list>
/// </summary>
internal static class LibraryTelemetry
{
    private const string UploadAddress = "events.data.microsoft.com";
    private const string WindowsEventProvider = "Microsoft.ML.ONNXRuntime";
    private const int ChunkSize = 1 << 20;

    /// <summary>Reads the file from its start to its end.</summary>
    /// <param name="library">The file.</param>
    /// <param name="windows">Whether it is for Windows: only there the event tracing exists and <see cref="OnnxTelemetry.WindowsVariable"/> is set.</param>
    public static EmbeddingLibraryTelemetry Check(Stream library, bool windows)
    {
        Mark upload = new(UploadAddress), events = new(WindowsEventProvider), word = new("elemetry", "ELEMETRY");
        Mark variable = new(OnnxTelemetry.Variable), windowsVariable = new(OnnxTelemetry.WindowsVariable);
        Mark[] marks = [upload, events, word, variable, windowsVariable];
        var overlap = marks.Max(mark => mark.Longest) - 1;
        var buffer = new byte[overlap + ChunkSize];
        var kept = 0;
        int read;
        while ((read = library.ReadAtLeast(buffer.AsSpan(kept), ChunkSize, throwOnEndOfStream: false)) > 0)
        {
            var filled = buffer.AsSpan(0, kept + read);
            foreach (var mark in marks)
            {
                mark.LookIn(filled);
            }
            // A text can begin in this part and end in the next one.
            kept = Math.Min(overlap, filled.Length);
            filled[^kept..].CopyTo(buffer);
        }

        var hasEvents = windows && events.Found;
        if (!upload.Found && !hasEvents && !word.Found)
        {
            return EmbeddingLibraryTelemetry.NotFound;
        }
        var readsWindowsVariable = windows && windowsVariable.Found;
        return (!upload.Found || variable.Found) && (!hasEvents || readsWindowsVariable) && (variable.Found || readsWindowsVariable)
            ? EmbeddingLibraryTelemetry.SwitchedOff
            : EmbeddingLibraryTelemetry.NotSwitchedOff;
    }

    /// <summary>Texts with one meaning, as a library can hold them: one or two bytes per character.</summary>
    private sealed class Mark(params string[] texts)
    {
        private readonly byte[][] _forms = [.. texts.SelectMany(text => new[] { Encoding.ASCII.GetBytes(text), Encoding.Unicode.GetBytes(text) })];

        public bool Found { get; private set; }

        public int Longest => _forms.Max(form => form.Length);

        public void LookIn(ReadOnlySpan<byte> bytes)
        {
            foreach (var form in _forms)
            {
                Found = Found || bytes.IndexOf(form) >= 0;
            }
        }
    }
}
