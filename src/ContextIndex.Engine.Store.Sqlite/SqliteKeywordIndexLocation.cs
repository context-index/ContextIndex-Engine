// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>Where a <see cref="SqliteIndexStore"/> keeps its keyword index.</summary>
public enum SqliteKeywordIndexLocation
{
    /// <summary>In the index file.</summary>
    File = 0,

    /// <summary>
    /// In the memory of the process. It is built from the passages when the store opens, and the index file has no keyword index at all.
    /// </summary>
    Memory = 1,
}
