// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>The pipeline over the SQLite store: native sweep and native streamed write.</summary>
public sealed class SqliteIndexPipelineTests : IndexPipelineTests<SqliteStoreFactory>;
