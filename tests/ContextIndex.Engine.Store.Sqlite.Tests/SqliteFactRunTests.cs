// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>Facts in the index run over the SQLite store.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteFactRunTests : FactRunTests<SqliteStoreFactory>;

/// <summary>The same with encrypted values.</summary>
[RequiresNative("SQLite")]
public sealed class ProtectedSqliteFactRunTests : FactRunTests<ProtectedStoreFactory<SqliteStoreFactory>>;
