// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ContextIndex.Engine.Analyzers.Code.TreeSitter;

/// <summary>A grammar of the native TreeSitter libraries, loaded once per process and never unloaded. Many threads may use it.</summary>
internal sealed unsafe class Grammar
{
    private static readonly ConcurrentDictionary<string, Grammar?> Loaded = new(StringComparer.Ordinal);

    private readonly nint _language;
    private readonly nint _serialize;
    private readonly string[] _types;

    private Grammar(nint language, nint serialize)
    {
        _language = language;
        _serialize = serialize;
        _types = new string[NativeMethods.SymbolCount(language)];
        for (var i = 0; i < _types.Length; i++)
        {
            _types[i] = Marshal.PtrToStringUTF8(NativeMethods.SymbolName(language, (ushort)i)) ?? "";
        }
    }

    /// <summary>The grammar, or null when its native library is missing or does not fit on this machine.</summary>
    public static Grammar? Find(string name) => Loaded.GetOrAdd(name, Load);

    public string TypeOf(NativeMethods.Node node)
    {
        // An error node has the highest number, which is no index.
        var symbol = NativeMethods.NodeSymbol(node);
        return symbol < _types.Length ? _types[symbol] : "ERROR";
    }

    /// <summary>Parses a text and reads its tree.</summary>
    /// <param name="kind">The document kind, for a refusal.</param>
    /// <param name="text">The text.</param>
    /// <param name="options">The parse ends when the memory of the process has grown by more than its limit, or the time is over.</param>
    /// <param name="read">Gets the root of the tree, which is valid only during the call.</param>
    /// <param name="cancellationToken">Also ends a running parse.</param>
    public T Parse<T>(string kind, string text, CodeAnalyzerOptions options, Func<NativeMethods.Node, T> read, CancellationToken cancellationToken)
    {
        var parser = NativeMethods.ParserNew();
        nint tree = 0;
        try
        {
            NativeMethods.ParserSetLanguage(parser, _language);
            fixed (char* characters = text)
            {
                var run = new Run(
                    (nint)characters, (uint)text.Length * sizeof(char), Environment.WorkingSet + options.MaxParserMemoryBytes,
                    Stopwatch.GetTimestamp() + (long)(options.MaxParserTime.TotalSeconds * Stopwatch.Frequency), cancellationToken);
                var handle = GCHandle.Alloc(run);
                bool isStateTooLarge;
                try
                {
                    var payload = GCHandle.ToIntPtr(handle);
                    ScannerStates.Begin(_serialize);
                    tree = NativeMethods.ParserParse(
                        parser, 0, new NativeMethods.Input { Payload = payload, Read = &ReadText, Encoding = NativeMethods.Utf16 },
                        new NativeMethods.ParseOptions { Payload = payload, Progress = &OnProgress });
                }
                finally
                {
                    isStateTooLarge = ScannerStates.End();
                    handle.Free();
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (isStateTooLarge)
                {
                    throw Refusals.TooComplex(kind, ScannerStates.LimitName, ScannerStates.BufferSize);
                }
                if (tree == 0)
                {
                    throw run.IsLate
                        ? Refusals.TooSlow(kind, options.MaxParserTime)
                        : Refusals.TooComplex(kind, nameof(CodeAnalyzerOptions.MaxParserMemoryBytes), options.MaxParserMemoryBytes);
                }
            }
            return read(NativeMethods.TreeRoot(tree));
        }
        finally
        {
            if (tree != 0)
            {
                NativeMethods.TreeDelete(tree);
            }
            NativeMethods.ParserDelete(parser);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte* ReadText(nint payload, uint position, NativeMethods.Point point, uint* length)
    {
        var run = (Run)GCHandle.FromIntPtr(payload).Target!;
        *length = position < run.Length ? run.Length - position : 0;
        return (byte*)run.Text + Math.Min(position, run.Length);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte OnProgress(NativeMethods.ParseState* state) =>
        ScannerStates.IsTooLarge || ((Run)GCHandle.FromIntPtr(state->Payload).Target!).MustStop() ? (byte)1 : (byte)0;

    private static Grammar? Load(string name)
    {
        try
        {
            if (!NativeLibrary.TryLoad("tree-sitter-" + name, typeof(Grammar).Assembly, null, out var library)
                || !NativeLibrary.TryGetExport(library, "tree_sitter_" + name, out var export))
            {
                return null;
            }
            var language = ((delegate* unmanaged[Cdecl]<nint>)export)();
            var parser = NativeMethods.ParserNew();
            try
            {
                if (NativeMethods.ParserSetLanguage(parser, language) == 0)
                {
                    return null;
                }
                // A scanner whose saved state might not fit ends the process: without the guard the grammar is not used.
                var guarded = ScannerStates.Guard(language, library, name, out var serialize);
                return guarded != 0 && NativeMethods.ParserSetLanguage(parser, guarded) != 0 ? new Grammar(guarded, serialize) : null;
            }
            finally
            {
                NativeMethods.ParserDelete(parser);
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>The state of one parse, for the callbacks. They run in native code and therefore must not throw.</summary>
    private sealed class Run(nint text, uint length, long maxWorkingSet, long end, CancellationToken cancellationToken)
    {
        private long _nextCheck = Stopwatch.GetTimestamp();

        public nint Text => text;

        public uint Length => length;

        /// <summary>The parse was ended because its time was over.</summary>
        public bool IsLate { get; private set; }

        public bool MustStop()
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return true;
            }
            var now = Stopwatch.GetTimestamp();
            if (now < _nextCheck)
            {
                return false;
            }
            _nextCheck = now + (Stopwatch.Frequency / 50);
            IsLate = now > end;
            return IsLate || Environment.WorkingSet > maxWorkingSet;
        }
    }
}
