// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>The facade over SQLite files.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteIndexEngineTests : IndexEngineTests<SqliteStoreFactory>;
