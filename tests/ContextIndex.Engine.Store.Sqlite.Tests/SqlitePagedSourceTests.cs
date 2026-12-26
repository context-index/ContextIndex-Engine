// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>Paged sources over the SQLite store: native sweep.</summary>
[RequiresNative("SQLite")]
public sealed class SqlitePagedSourceTests : PagedSourceTests<SqliteStoreFactory>;

/// <summary>The same with every value protected, also the document keys: the parts that cannot be read are matched against the keys in clear.</summary>
[RequiresNative("SQLite")]
public sealed class FullyProtectedSqlitePagedSourceTests : PagedSourceTests<FullyProtectedStoreFactory<SqliteStoreFactory>>;
