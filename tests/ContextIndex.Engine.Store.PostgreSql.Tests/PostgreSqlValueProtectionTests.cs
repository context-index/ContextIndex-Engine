// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Store.PostgreSql.Tests;

/// <summary>REQUIRED contract tests through the value protection decorator over PostgreSQL (keyword tokens in its full-text index).</summary>
public sealed class ProtectedPostgreSqlStoreRequiredContractTests : RequiredStoreContractTests<ProtectedStoreFactory<PostgreSqlStoreFactory>>;

/// <summary>OPTIONAL contract tests through the value protection decorator over PostgreSQL.</summary>
[Collection(nameof(MemoryMeasurement))]
public sealed class ProtectedPostgreSqlStoreOptionalContractTests : OptionalStoreContractTests<ProtectedStoreFactory<PostgreSqlStoreFactory>>;

/// <summary>Hybrid search with PostgreSQL's full-text and vector search over protected values.</summary>
public sealed class ProtectedPostgreSqlHybridSearchTests : HybridSearchTests<ProtectedStoreFactory<PostgreSqlStoreFactory>>;

/// <summary>REQUIRED contract tests with vectors, meta values and document keys protected too.</summary>
public sealed class FullyProtectedPostgreSqlRequiredContractTests : RequiredStoreContractTests<FullyProtectedStoreFactory<PostgreSqlStoreFactory>>;

/// <summary>OPTIONAL contract tests with vectors, meta values and document keys protected too.</summary>
[Collection(nameof(MemoryMeasurement))]
public sealed class FullyProtectedPostgreSqlOptionalContractTests : OptionalStoreContractTests<FullyProtectedStoreFactory<PostgreSqlStoreFactory>>;

/// <summary>Hybrid search over PostgreSQL that keeps opaque vectors: the engine ranks them in memory.</summary>
public sealed class FullyProtectedPostgreSqlHybridSearchTests : HybridSearchTests<FullyProtectedStoreFactory<PostgreSqlStoreFactory>>;
