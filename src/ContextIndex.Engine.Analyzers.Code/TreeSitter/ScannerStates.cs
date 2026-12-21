// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ContextIndex.Engine.Analyzers.Code.TreeSitter;

/// <summary>
/// Keeps the saved state of an external scanner inside the buffer that TreeSitter gives it. TreeSitter saves the state of the scanner after
/// every token the scanner finds, into a buffer of <see cref="BufferSize"/> bytes. Two scanners of TreeSitter.DotNet 1.3.0 can write one byte
/// more:
/// <list type="bullet">
/// <item>Python writes two bytes per level of indentation while the bytes written are fewer than 1,024. When a string is open and the
/// number of open strings is odd, it ends at 1,025: for example, a string inside 511 levels of indentation.</item>
/// <item>Ruby checks the room for 2 bytes before it writes the 4 bytes that begin an open heredoc. It ends at 1,025 when the open strings
/// and heredocs fill the buffer up to 1,021 bytes: for example, five heredocs opened on one line with names of 200, 200, 200, 200 and 203
/// characters.</item>
/// </list>
/// The runtime of Linux and macOS keeps its C assertions and ends the process when the length is greater than the buffer (SIGABRT); that
/// cannot be caught. The Windows builds have no assertions: there the extra byte overwrites the first byte of the field after the buffer,
/// which is a pointer of the parser.
/// </summary>
/// <remarks>
/// So every grammar with an external scanner is used through a copy of its language. In the copy the scanner saves its state into a larger
/// buffer on the stack first. A state that fits is copied to the buffer of TreeSitter. A state that does not fit is dropped, the parse stops
/// and the file is refused with <see cref="Refusals.TooComplex"/> (limit <see cref="LimitName"/>). Only the parse that has this problem is
/// refused, so no file is refused that TreeSitter would read safely. The copy needs the layout of the language, which TreeSitter versions
/// with its ABI; a grammar of an ABI that is not known here is not used.
/// </remarks>
internal static unsafe class ScannerStates
{
    /// <summary>The buffer of TreeSitter for the state of a scanner (<c>TREE_SITTER_SERIALIZATION_BUFFER_SIZE</c>).</summary>
    public const int BufferSize = 1024;

    /// <summary>The name of the limit in a refusal.</summary>
    public const string LimitName = "ScannerState";

    /// <summary>
    /// The larger buffer. The scanners of TreeSitter.DotNet 1.3.0 write at most 1,025 bytes: each one stops when it has written about
    /// <see cref="BufferSize"/> bytes.
    /// </summary>
    private const int ScratchSize = 4 * BufferSize;

    /// <summary>The serialize function of the scanner whose grammar parses on this thread now, or zero.</summary>
    [ThreadStatic]
    private static nint _serialize;

    /// <summary>A state of the running parse on this thread did not fit.</summary>
    [ThreadStatic]
    private static bool _isTooLarge;

    /// <summary>The language that TreeSitter uses, from <c>tree_sitter/parser.h</c> of ABI 15. ABI 13 ends before <see cref="PrimaryStateIds"/>, ABI 14 before <see cref="Name"/>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Language
    {
        public uint AbiVersion;
        public uint SymbolCount;
        public uint AliasCount;
        public uint TokenCount;
        public uint ExternalTokenCount;
        public uint StateCount;
        public uint LargeStateCount;
        public uint ProductionIdCount;
        public uint FieldCount;
        public ushort MaxAliasSequenceLength;
        public nint ParseTable;
        public nint SmallParseTable;
        public nint SmallParseTableMap;
        public nint ParseActions;
        public nint SymbolNames;
        public nint FieldNames;
        public nint FieldMapSlices;
        public nint FieldMapEntries;
        public nint SymbolMetadata;
        public nint PublicSymbolMap;
        public nint AliasMap;
        public nint AliasSequences;
        public nint LexModes;
        public nint LexFunction;
        public nint KeywordLexFunction;
        public ushort KeywordCaptureToken;
        public nint ExternalStates;
        public nint ExternalSymbolMap;
        public nint Create;
        public nint Destroy;
        public nint Scan;
        public nint Serialize;
        public nint Deserialize;
        public nint PrimaryStateIds;
        public nint Name;
        public nint ReservedWords;
        public ushort MaxReservedWordSetSize;
        public uint SupertypeCount;
        public nint SupertypeSymbols;
        public nint SupertypeMapSlices;
        public nint SupertypeMapEntries;
        public byte MajorVersion;
        public byte MinorVersion;
        public byte PatchVersion;
    }

    /// <summary>
    /// The language to use for a grammar: the language itself when it has no external scanner, otherwise a copy whose scanner saves its state
    /// through <see cref="Serialize"/>. The copy is never freed, like the grammar. Zero when the layout of the language is not known here.
    /// </summary>
    /// <param name="language">The language from the native library of the grammar.</param>
    /// <param name="library">The native library, for a check of the layout.</param>
    /// <param name="name">The name of the grammar, as in <c>tree_sitter_python</c>.</param>
    /// <param name="serialize">The serialize function of the scanner, or zero.</param>
    public static nint Guard(nint language, nint library, string name, out nint serialize)
    {
        serialize = 0;
        var head = (Language*)language;
        var size = head->AbiVersion switch
        {
            13 => (int)Marshal.OffsetOf<Language>(nameof(Language.PrimaryStateIds)),
            14 => (int)Marshal.OffsetOf<Language>(nameof(Language.Name)),
            15 => sizeof(Language),
            _ => 0,
        };
        // The counts are read through the runtime too, so a wrong layout shows here.
        if (size == 0 || head->StateCount != NativeMethods.LanguageStateCount(language) || head->FieldCount != NativeMethods.LanguageFieldCount(language)
            || (head->AbiVersion == 15 && head->Name != NativeMethods.LanguageName(language)))
        {
            return 0;
        }
        if (head->ExternalTokenCount == 0 && head->Serialize == 0)
        {
            return language;
        }
        // On Linux and macOS the scanner functions of the grammars are exported: they must be where the layout says.
        if (head->Serialize == 0 || head->Deserialize == 0 || head->Create == 0 || head->Scan == 0
            || (NativeLibrary.TryGetExport(library, "tree_sitter_" + name + "_external_scanner_serialize", out var export) && export != head->Serialize))
        {
            return 0;
        }
        var copy = (Language*)NativeMemory.AllocZeroed((nuint)sizeof(Language));
        Buffer.MemoryCopy(head, copy, sizeof(Language), size);
        serialize = head->Serialize;
        copy->Serialize = (nint)(delegate* unmanaged[Cdecl]<nint, byte*, uint>)&Serialize;
        return (nint)copy;
    }

    /// <summary>Begins a parse on this thread with the scanner of a grammar.</summary>
    /// <param name="serialize">From <see cref="Guard"/>.</param>
    public static void Begin(nint serialize)
    {
        _serialize = serialize;
        _isTooLarge = false;
    }

    /// <summary>Ends the parse on this thread.</summary>
    /// <returns>A state of the parse did not fit into the buffer of TreeSitter.</returns>
    public static bool End()
    {
        var isTooLarge = _isTooLarge;
        _serialize = 0;
        _isTooLarge = false;
        return isTooLarge;
    }

    /// <summary>A state of the running parse on this thread did not fit: the parse should stop.</summary>
    public static bool IsTooLarge => _isTooLarge;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static uint Serialize(nint payload, byte* buffer)
    {
        var serialize = (delegate* unmanaged[Cdecl]<nint, byte*, uint>)_serialize;
        if (serialize == null)
        {
            // Not during a parse of Grammar: there is no state to keep.
            _isTooLarge = true;
            return 0;
        }
        var scratch = stackalloc byte[ScratchSize];
        var length = serialize(payload, scratch);
        if (length > BufferSize)
        {
            _isTooLarge = true;
            return 0;
        }
        Buffer.MemoryCopy(scratch, buffer, BufferSize, length);
        return length;
    }
}
