// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.InteropServices;

namespace ContextIndex.Engine.Analyzers.Code.TreeSitter;

/// <summary>
/// The functions of the native library <c>tree-sitter</c> (0.25) that are used here. The .NET classes of the package cannot stop a parse;
/// the native function can.
/// </summary>
internal static unsafe partial class NativeMethods
{
    public const string Library = "tree-sitter";

    /// <summary>UTF-16 in little-endian order, the strings of .NET on every supported platform.</summary>
    public const int Utf16 = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct Node
    {
        public uint Context0;
        public uint Context1;
        public uint Context2;
        public uint Context3;
        public nint Id;
        public nint Tree;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Cursor
    {
        public nint Tree;
        public nint Id;
        public uint Context0;
        public uint Context1;
        public uint Context2;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Point
    {
        public uint Row;
        public uint Column;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Input
    {
        public nint Payload;
        public delegate* unmanaged[Cdecl]<nint, uint, Point, uint*, byte*> Read;
        public int Encoding;
        public nint Decode;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ParseState
    {
        public nint Payload;
        public uint CurrentByteOffset;
        public byte HasError;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ParseOptions
    {
        public nint Payload;

        /// <summary>Called again and again; anything but zero stops the parse.</summary>
        public delegate* unmanaged[Cdecl]<ParseState*, byte> Progress;
    }

    [LibraryImport(Library, EntryPoint = "ts_parser_new")]
    public static partial nint ParserNew();

    [LibraryImport(Library, EntryPoint = "ts_parser_delete")]
    public static partial void ParserDelete(nint parser);

    /// <summary>Zero when the grammar has another binary version than the library.</summary>
    [LibraryImport(Library, EntryPoint = "ts_parser_set_language")]
    public static partial byte ParserSetLanguage(nint parser, nint language);

    [LibraryImport(Library, EntryPoint = "ts_parser_parse_with_options")]
    public static partial nint ParserParse(nint parser, nint oldTree, Input input, ParseOptions options);

    [LibraryImport(Library, EntryPoint = "ts_tree_delete")]
    public static partial void TreeDelete(nint tree);

    [LibraryImport(Library, EntryPoint = "ts_tree_root_node")]
    public static partial Node TreeRoot(nint tree);

    [LibraryImport(Library, EntryPoint = "ts_tree_cursor_new")]
    public static partial Cursor CursorNew(Node node);

    [LibraryImport(Library, EntryPoint = "ts_tree_cursor_delete")]
    public static partial void CursorDelete(Cursor* cursor);

    [LibraryImport(Library, EntryPoint = "ts_tree_cursor_goto_first_child")]
    public static partial byte CursorFirstChild(Cursor* cursor);

    [LibraryImport(Library, EntryPoint = "ts_tree_cursor_goto_next_sibling")]
    public static partial byte CursorNextSibling(Cursor* cursor);

    [LibraryImport(Library, EntryPoint = "ts_tree_cursor_goto_parent")]
    public static partial byte CursorParent(Cursor* cursor);

    [LibraryImport(Library, EntryPoint = "ts_tree_cursor_current_node")]
    public static partial Node CursorNode(Cursor* cursor);

    [LibraryImport(Library, EntryPoint = "ts_node_symbol")]
    public static partial ushort NodeSymbol(Node node);

    [LibraryImport(Library, EntryPoint = "ts_node_start_byte")]
    public static partial uint NodeStart(Node node);

    [LibraryImport(Library, EntryPoint = "ts_node_end_byte")]
    public static partial uint NodeEnd(Node node);

    [LibraryImport(Library, EntryPoint = "ts_node_has_error")]
    public static partial byte NodeHasError(Node node);

    [LibraryImport(Library, EntryPoint = "ts_node_named_child")]
    public static partial Node NodeNamedChild(Node node, uint index);

    [LibraryImport(Library, EntryPoint = "ts_node_child_by_field_name", StringMarshalling = StringMarshalling.Utf8)]
    public static partial Node NodeField(Node node, string name, uint length);

    [LibraryImport(Library, EntryPoint = "ts_language_symbol_count")]
    public static partial uint SymbolCount(nint language);

    [LibraryImport(Library, EntryPoint = "ts_language_symbol_name")]
    public static partial nint SymbolName(nint language, ushort symbol);

    [LibraryImport(Library, EntryPoint = "ts_language_state_count")]
    public static partial uint LanguageStateCount(nint language);

    [LibraryImport(Library, EntryPoint = "ts_language_field_count")]
    public static partial uint LanguageFieldCount(nint language);

    /// <summary>The name of a language of ABI 15, otherwise zero.</summary>
    [LibraryImport(Library, EntryPoint = "ts_language_name")]
    public static partial nint LanguageName(nint language);
}
