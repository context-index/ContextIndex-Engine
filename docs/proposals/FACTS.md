<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Facts of a document

Status: open questions decided on 2026-12-23. All slices of the [order of implementation](#order-of-implementation) are implemented: the types,
the store members, both stores, the index run, the queries and walks of `IndexEngine`, links, the copy of the application's facts in a rebuild and
`SectionFactExtractor`. The code was read at commit `1444f58` (0.1.0-preview.3). What the implementation decided beyond
this page is in [Decided while implementing](#decided-while-implementing).

The engine stores passages and finds them by words and by meaning. Many applications also need what a document *states*: it declares a thing
with a name, it refers to another thing, it has a section 4.2. Today such an application keeps tables of its own beside the index, and has to
keep them in step with it: replaced when a document changes, deleted when it goes, rebuilt when the index is rebuilt. This page proposes to store
these facts in the index, with the document they come from.

## Goals

1. A generic fact: a kind, a key, optionally a target, attributes, a certainty and the place in the source. The application defines the kinds.
2. Facts live and die with their document, in the same transaction as its passages.
3. Three ways to produce them: an analyzer, an extractor in the index run, or the application itself at a later time.
4. Queries by key, name, kind, target and document, and a bounded walk along relations, also between collections.
5. An index without facts stays what it is, byte for byte. Turning facts on, or a new version of an extractor, keeps passages and vectors.

## Non-goals

- Entity types. No class, table, person or endpoint is known to the engine, and it ships no list of kinds or relations.
- Rules that decide which thing a name means. The engine matches keys exactly; a fuzzy match is a decision the application records (section 5).
- A query language, inference, or a general graph database.
- Using facts in the ranking of a search. A fact names its passage and a passage its facts, so an application can combine them.
- Facts from the engine's own code analyzers (question 6).

## Hard constraints

| | Constraint | How the design keeps it | Test |
|---|---|---|---|
| C1 | The index format and stored vectors do not change. An existing index is neither reset nor read again when the package is updated | `SchemaVersion` stays (SQLite 2, PostgreSQL 1) and so does `EngineFormat.Current`. The fact tables are additional and created by the first write of facts | `An_index_without_facts_has_the_schema_of_preview_3` |
| C2 | Facts never cost vectors | facts have versions of their own, outside `AnalyzerFingerprint` (section 3) | `A_new_extractor_version_keeps_passages_and_vectors` |
| C3 | Nobody sees new text with old facts, or facts of a deleted document | one transaction; and a check for writers that do not know facts (section 4) | `Facts_and_passages_change_together`, `An_older_engine_cannot_leave_stale_facts` |
| C4 | No type of an application in the engine | kinds, keys and attributes are strings; the prefix `engine.` is reserved for the engine | `Kinds_with_the_engine_prefix_are_refused` |
| C5 | An encrypted index does not gain a plain-text copy of its content | `ValueProtectingIndexStore` covers facts in the slice that adds them (section 7) | `No_fact_value_is_readable_in_the_file` |

## What exists today

| Type | What it does | Why it is not enough |
|---|---|---|
| `IndexDocument.Attributes` | free strings per document | no place in the text, several values per name are impossible, no query |
| `AnalyzedDocument.Headings`, `Pages` | the structure an analyzer finds | used to cut passages, then gone |
| `IndexStoreBase.GetSectionsAsync` | the sections of one document from the heading paths of its passages | no numbers, no lookup over a collection; two sections with the same path are one; lines are those of whole passages |
| `GraphData`, `GraphNode`, `GraphEdge`, `ReplaceGraphAsync`, `GetGraphAsync` | one graph per collection, written and read as a whole | see below |

The graph of `StoreFeature.Graph` looks close, but:

- it is replaced as a whole, so one changed document means writing all nodes and edges again;
- it is not connected to the lifecycle: deleting a document leaves its nodes, and only `DeleteCollectionAsync` removes them;
- an edge has no document, line, certainty or attributes, and a node belongs to at most one document, although a thing can be declared in several;
- it is only read completely: no query by key or name;
- a rebuild does not carry it over, and an export does not contain it. Nothing in the engine itself writes or reads it.

So facts are a new feature beside it (question 3), not an extension of it.

## 1. What a fact is

```csharp
namespace ContextIndex.Engine.Facts;                                     // package Abstractions

public sealed record DocumentFact(string Kind, string Key)
{
    public string? Target { get; init; }                                // null: the document declares Key. Set: Key relates to Target
    public string? Name { get; init; }                                  // shown and searched, for example the short name
    public string? Parent { get; init; }                                // key of the thing that contains it
    public int Certainty { get; init; } = MaxCertainty;                 // 0 to 100
    public LineRange? Lines { get; init; }
    public int? Page { get; init; }
    public int? PassageOrdinal { get; init; }                           // DocumentChunk.Ordinal
    public IReadOnlyDictionary<string, string>? Attributes { get; init; }
    public FactLink? Link { get; init; }                                // section 5
    public const int MaxCertainty = 100;
}
```

A fact says: *this document states, at this place, that `Key` exists* (a declaration) or *that `Key` has a relation of the kind `Kind` to `Target`*.
One type for both, because they share everything but one field, and because a reader mostly wants both for a key.

- **Kind and key are opaque.** They are compared ordinal and never normalised, like document keys. An application that wants `Orders` and `orders` to
  be one thing gives both the same key and keeps the spelling in `Name`.
- **A key is not unique.** Two documents may declare the same key, and one may do so twice. Every fact has exactly one document: its evidence.
  An application that wants one node per key groups by key.
- **A target need not exist.** It may be declared in a document that is indexed later, in another collection, or nowhere.
- **Certainty** is a number with one rule: higher is more certain, 100 is the default. The meaning of the steps belongs to the producer
  (question 2). The engine only filters by it and takes the smallest value along a path.
- **The place.** A producer in the index run gives lines of the text it was given. The run then sets `PassageOrdinal`, and `Page` when the document has
  pages, and removes `Lines` when they are not lines of the source (`AnalyzedDocument.HasSourceLines`), as it does for passages. So every
  fact with a place leads to a passage and thus to a citation, also in a PDF or Word file.

Example, an application for cooking recipes: `("ingredient", "ingredient:saffron") { Name = "Saffron" }` and
`("replaces", "ingredient:turmeric") { Target = "ingredient:saffron", Certainty = 60 }`.

## 2. Who produces facts

Facts are written in **sets**: all facts of one producer for one document. A producer replaces its own set and never touches another one's.

```csharp
public sealed record FactSet(string Producer, string Version, IReadOnlyList<DocumentFact> Facts)
{
    public EngineMessage? Problem { get; init; }                        // why there are none, although the producer was asked
}
```

An empty set is stored too. It says "read, found nothing", so nobody asks again.

| Producer | For | How |
|---|---|---|
| analyzer | facts its parser sees anyway; the file is parsed once | `AnalyzedDocument.Facts`; the producer is the id of the analyzer |
| extractor | facts from the text of any kind: references, defined terms, ids by a pattern | `IFactExtractor`, called in the index run after the analyzer |
| application | facts that need more than one document, a model or much time | `ReplaceFactSetsAsync` at any time after the run, with `GetPendingFactsPageAsync` as its work list |

```csharp
public interface IFactExtractor
{
    string Id { get; }                                                  // the producer: 1 to 64 of a-z 0-9 . _ -
    string Version { get; }                                             // changes when the facts of the same text can change
    bool Reads(string kind);                                            // DocumentKind
    ValueTask<IReadOnlyList<DocumentFact>> ExtractAsync(FactDocument document, CancellationToken cancellationToken = default);
}

public sealed record FactDocument(string CollectionId, Guid SourceId, string Key, string Kind, string Text)
{
    public string? Title { get; init; }
    public IReadOnlyList<TextHeading> Headings { get; init; } = [];
    public IReadOnlyList<TextPage> Pages { get; init; } = [];
}

public interface IDocumentAnalyzer                                      // existing; new member with a default body
{
    string? FactsVersion => null;                                       // null: it gives no facts
}

public sealed record AnalyzedDocument                                   // existing
{
    public IReadOnlyList<DocumentFact> Facts { get; init; } = [];
}

public sealed record IndexPipelineOptions                               // existing; in Engine
{
    public IReadOnlyList<IFactExtractor> FactExtractors { get; init; } = [];
    public int MaxFactsPerDocument { get; init; } = 50_000;             // for each producer
}

public sealed class EngineBuilder                                       // existing; in Engine
{
    public EngineBuilder AddFactExtractors(IEnumerable<IFactExtractor> extractors);    // the same on IndexBuilder
}
```

- `FactDocument.CollectionId` is the id the application knows, also during a rebuild, when the collection is stored under another one.
- An analyzer whose `FactsVersion` is null gives no facts, whatever `AnalyzedDocument.Facts` holds. With a version, its id follows the rule for producers.
- Two producers with the same id are an `ArgumentException` when the pipeline is created.
- Extractors work in the process of the host, like analyzers, with the same duty to keep limits. They share `MaxAnalysisTime`.
- A document that is streamed (without an analyzer, above `MaxBufferedBytes`) is never complete in memory. Extractors are not called for it; the set
  is stored with the problem `FactsTextTooLarge`.

## 3. When facts are renewed

The version of the facts is **not** part of `IndexDocument.AnalyzerFingerprint`. A store that sees another fingerprint replaces the passages and
drops their vectors, so a corrected extractor would cost a new embedding of the whole index. The run compares the versions of the sets instead:

| Document | Sets of the configured producers | The run |
|---|---|---|
| change token and fingerprint as stored | all present in the current version | skips it without reading, as today |
| the same | one is missing or has another version | reads it. With the same content hash it writes only the facts (and the token, if that changed) |
| content or fingerprint changed | any | writes the document and the new sets in one transaction. **All** older sets of the document go, those of the application too |
| refused, or its analyzer failed | any | keeps the older version with its facts, as decision 11 says for the text |
| removed, or removed because it is encrypted now | any | facts go with the document |

- Turning facts on for an existing index therefore reads every document of the kinds in question once and keeps passages and vectors.
- The sets of a producer that is no longer configured stay until their document changes. `DeleteFactSetsAsync` removes them at once.
- The checkpoint of an interrupted run includes ids and versions of the producers, so it does not count for a run with other ones.
- An extractor that fails does not refuse the document: its text is indexed, and the set is missing. The next run reads the document again.
  A set that is refused for a limit is stored with its problem and not tried again until the document or the version changes.

**Facts of the application.** It computes them from one version of a document, and that version may be replaced meanwhile. So a write names the content
hash it was made from, and the store refuses it with `FactsOutdated` when the document has another one:

```csharp
public sealed record FactSetWrite(Guid SourceId, string Key, string ContentHash, FactSet Set);
public sealed record FactWriteResult(int Written, IReadOnlyList<DocumentRejection> Rejected);
public sealed record PendingFactDocument(long DocumentId, Guid SourceId, string Key, string Kind, string ContentHash);
public sealed record PendingFactPage(IReadOnlyList<PendingFactDocument> Items, long? NextCursor);
```

## 4. Storage

```csharp
public abstract class IndexStoreBase                                    // existing; each with a …CoreAsync member that throws by default
{
    public ValueTask<FactWriteResult> ReplaceFactSetsAsync(string collectionId, IReadOnlyList<FactSetWrite> writes, CancellationToken ct = default);
    public ValueTask<int> DeleteFactSetsAsync(string collectionId, string producer, CancellationToken ct = default);
    public ValueTask<IReadOnlyList<FactSetState>> GetFactSetStatesAsync(string collectionId, Guid sourceId, CancellationToken ct = default);
    public ValueTask<PendingFactPage> GetPendingFactsPageAsync(
        string collectionId, string producer, string version, long? afterDocumentId, int limit, CancellationToken ct = default);
    public ValueTask<FactPage> FindFactsAsync(FactQuery query, CancellationToken ct = default);
    public ValueTask<int> SetFactLinksAsync(string collectionId, IReadOnlyList<FactLinkUpdate> updates, CancellationToken ct = default);
}

public sealed record FactSetState(string Key, string Producer, string Version, string? ProblemCode);

public sealed record IndexDocument { public IReadOnlyList<FactSet>? FactSets { get; init; } }         // existing; null: write none
public enum StoreFeature { /* … */ Facts }                                                            // new, at the end
public sealed record StoreCapabilities { public CapabilityLevel Facts { get; init; } }                // default NotSupported
public sealed record StoreStatistics { public long? Facts { get; init; } }                            // null: not known
```

`IndexDocument.FactSets` follows section 3: when content hash and fingerprint are those of the stored document, the given sets replace those of the
same producers and the others stay; otherwise only the given sets remain.

There is no emulation: facts without an index of their keys would be a scan of all documents. A store without the feature works as today. An
index run with extractors then reports `StoreFeatureUnavailable` once and does not call them. Writing an `IndexDocument` with `FactSets` directly
to such a store throws `StoreFeatureNotSupportedException` instead of losing them.

**Tables of the SQLite store** (PostgreSQL: the same columns, names with the suffix `_1`):

| Table | Columns | Indexes |
|---|---|---|
| `fact_sets` | id, document_id, producer, version, problem, fact_count | unique (document_id, producer) |
| `facts` | id (never reused), set_id, document_id, kind, fact_key, target, name, name_folded, parent, certainty, ordinal, line_start, line_end, page, attributes, link_collection, link_key, link_state | set_id; fact_key; and, only for rows that have a value: target, name_folded, parent, link_key |
| `fact_state` | collection_id, generation | primary key |

- **A long key in PostgreSQL.** A B-tree entry has at most about 2,700 bytes, and a key can be longer. Keys, targets and links get hash indexes there, as
  `text_hash` has today, and names a B-tree over their first 200 characters.
- **Why no new schema version.** Another `SchemaVersion` resets every index when it is opened: all passages and vectors gone, for a feature most
  applications do not use. The tables are created inside the transaction of the first write of facts. Until then the file is the one of
  preview.3, and a store opened for reading that has no tables answers with no facts.
- **Without the right to create tables.** A store opened with `StoreUpgradePolicy.NoUpgrades` never changes its schema. When the tables are missing
  there, writing facts throws `StoreUnavailableException` with `StoreSchemaMissing`, and a run goes on without its extractors and reports
  `StoreFeatureUnavailable`. An administrator who gives the program no such right in PostgreSQL opens the index once with the right and writes facts.
- **Their own version.** `store_props` gets `facts_version` (1) with the tables. A later layout drops and creates only the fact tables; the sets are
  then pending, and documents and vectors stay. Facts of a newer engine make the fact members throw `StoreSchemaNewer`; everything else works.
- **An older engine on the same index** opens it, because the version is the same, and changes documents without touching their facts. SQLite can
  even give the id of a deleted document to a new one. So `fact_state` records the generation of the collection at the end of every write by an
  engine that knows facts. When it differs from `generations`, somebody else has written: the facts of this collection are not returned, and
  the next write discards them (`FactSetsDiscarded` event), so they are pending. It costs one comparison per query and needs no trigger, which
  the check of an edition would refuse.
- **Every write of facts raises the generation**, because a snapshot must notice it. The in-memory vector index then refreshes at the next search:
  cheap when all passages have vectors, a full load when some are pending. The run writes facts together with the documents, and an application
  should write in batches of documents, not one by one.
- **Editions.** An edition without facts keeps its hash and its manifest. With facts, the tables are part of the content hash like the others, and
  opening checks their definitions as strictly as the rest. An older engine opens such an edition and ignores the facts, but its `EditionVerifier`
  refuses it, because it finds tables it does not know. That is right: it cannot vouch for them.

## 5. Links between collections

The target of a relation is often something in another collection. Two mechanisms, and only the second is stored:

1. **The same key.** A query over several collections compares targets with keys in all of them. No work after an index run, never out of date.
2. **A link.** Where the text names something else than its key (a short name, an alias, a thing of another project), the application decides what is
   meant and records it on the fact:

```csharp
public sealed record FactLink(string State)                              // application-defined: "exact", "by-name", "ambiguous", "external" …
{
    public string? CollectionId { get; init; }                          // null: the collection of the fact
    public string? Key { get; init; }                                   // null: decided, but there is no target
}

public sealed record FactLinkUpdate(long FactId, FactLink? Link);        // null: undecided again
```

- `FactQuery.Unlinked` lists the relations without a link: the work list of the application's linker. A changed document has new facts and thus
  new, undecided relations; the linker does only these.
- A link names the collection by the id the application uses, so it survives a rebuild of the target.
- The engine does not follow up: when the target is deleted, the link stays and leads to nothing. A query for the target shows that. The application
  resets such links (`FactQuery.LinkedCollectionIds`) when it removes a collection.
- An id in `SetFactLinksAsync` that no longer exists is left out; the result counts what was written.
- **A query never shows more than it was allowed to.** The host passes the collections a user may read, as for a search. A fact whose link leads to a
  collection outside this list is returned without the link and with `IsLinkHidden`, and such a link never matches `Targets`, because the key
  alone can tell something. A store cannot compare its stored ids with the ids in links after a rebuild, so `IndexEngine` hands it the
  list in `FactQuery.LinkScope`. Who queries a store directly has to do the same.

## 6. Reading facts

```csharp
public sealed record FactQuery(SearchFilter Filter)                      // collections, sources, kinds and languages of the documents
{
    public IReadOnlyList<string>? Kinds { get; init; }                  // kinds of the facts
    public IReadOnlyList<string>? Producers { get; init; }
    public FactShape Shape { get; init; }                               // All, Declarations, Relations
    public IReadOnlyList<string>? Keys { get; init; }
    public IReadOnlyList<string>? Targets { get; init; }                // the target or the key of the link
    public string? Parent { get; init; }
    public string? Name { get; init; }                                  // upper and lower case are the same
    public FactNameMatch NameMatch { get; init; }                       // Exact, Prefix, Contains
    public FactDocumentRef? Document { get; init; }                     // (CollectionId, SourceId, Key)
    public int MinCertainty { get; init; }
    public bool Unlinked { get; init; }
    public IReadOnlyList<string>? LinkedCollectionIds { get; init; }
    public IReadOnlyList<string>? LinkScope { get; init; }              // where links may lead; null: the collections of the filter
    public long? AfterId { get; init; }
    public int Limit { get; init; } = 100;                              // at most IndexStoreBase.MaxListLimit
}

public sealed record StoredFact(long Id, string CollectionId, Guid SourceId, string DocumentKey, string Producer, DocumentFact Fact)
{
    public bool IsLinkHidden { get; init; }
}

public sealed record FactPage(IReadOnlyList<StoredFact> Items, long? NextCursor);

public sealed class IndexEngine                                          // existing
{
    public ValueTask<FactPage> FindFactsAsync(FactQuery query, string? storeId = null, CancellationToken cancellationToken = default);
    public ValueTask<FactGraph> WalkFactsAsync(FactWalk walk, string? storeId = null, CancellationToken cancellationToken = default);
}
```

- All conditions must hold; the values inside a list are alternatives. `Keys` and `Targets` have at most 1,000 values.
- The order is the id, as for `ListDocumentsAsync`, so pages have no gaps or duplicates while nothing is written. There is no ranking.
- `Exact` and `Prefix` use an index. `Contains` reads the names of the chosen collections; it is meant for a search box, not for a loop.
  "The same case" is the invariant lower case of .NET, computed by the engine, so that both stores agree.
- The members of `IndexEngine` take and return the application's collection ids and repeat a read when a rebuild was swapped in meanwhile, as a search
  does. The members of a store use stored ids, like `ListDocumentsAsync`.

**Walking along relations**

```csharp
public sealed record FactWalk(SearchFilter Filter, IReadOnlyList<FactNode> Start)
{
    public FactDirection Direction { get; init; }                       // Both, Outgoing, Incoming
    public IReadOnlyList<string>? Kinds { get; init; }                  // relations to follow
    public int MinCertainty { get; init; }
    public int MaxDepth { get; init; } = 1;                             // at most 8
    public int MaxRelations { get; init; } = 1_000;                     // at most 10,000
}

public sealed record FactNode(string CollectionId, string Key);
public sealed record FactGraphNode(FactNode Node, int Depth, int Certainty);   // the most certain path among the shortest ones
public sealed record FactGraph(IReadOnlyList<FactGraphNode> Nodes, IReadOnlyList<StoredFact> Relations, bool IsTruncated);
```

- The engine walks breadth first with one `FindFactsAsync` per level and direction, inside one read snapshot. It works on every store with the feature
  and needs no recursive SQL.
- A relation leads to its link; without one, to the declarations of its target key in its own collection, else in the other collections of the
  filter. When nothing declares the key, the node is reported in the collection of the relation and not followed further.
- A relation with a hidden link is reported with `IsLinkHidden` and not followed, not even to a declaration of its target key.
- A key that everything refers to can have a million relations. At `MaxRelations` the walk ends with `IsTruncated`; levels before it are complete.
- `Nodes` has only keys. Names and attributes of the declarations come from one `FindFactsAsync` with these keys.
- Several stores: an application with a `StoreSet` names the store. A walk over stores is not part of this proposal (question 5).

## 7. Encrypted values

`ValueProtectingIndexStore` treats a fact like the other values:

| Value | In the store | Consequence |
|---|---|---|
| key, target, parent, key of a link, name and folded name | encrypted deterministically | exact lookups use the index; equal values can be recognised as equal |
| values of attributes | encrypted, a new nonce per write | nothing in the store reads them |
| kind, producer, version, problem, certainty, lines, page, ordinal, names of attributes, state and collection of a link | plain | the store filters by them |

`Prefix` and `Contains` cannot be answered by the store then. The decorator reads the facts that match the other conditions page by page and
compares the decrypted names: correct, but slow without a kind or a source in the query. A decorator of an application that changes values must
override the new members too; `DelegatingIndexStore` passes facts on unchanged. The changelog says so.

## 8. Numbered sections

"Section 4.2" is how people refer to a part of a contract, a standard or a manual. The headings are known to the engine, so it ships one extractor, off by
default:

```csharp
public sealed class SectionFactExtractor : IFactExtractor                // in Engine
{
    public const string SectionKind = "engine.section";
    public SectionFactExtractor(SectionFactOptions? options = null);
}

public sealed record SectionFactOptions
{
    public bool IncludeUnnumbered { get; init; }                        // key "line:<n>"
}
```

- One fact per heading that begins with a number: `Key` is the number as written, without a final dot (`4.2`, `A.1`, `§ 12`), `Name` the title
  without it, `Parent` the number of the section around it, `Lines` from the heading to the line before the next heading of the same or a higher
  level, and the attribute `level`.
- It reads `Headings`. A document without an analyzer has none, so plain text gives no sections; Markdown needs `Analyzers.Documents`.
- The number has to be part of the text of the heading. Numbers that Word computes from a list style are not read by the Word analyzer today, so
  such headings count as unnumbered. That is a gap of the analyzer, to be closed there.
- "Section 4.2 in all contracts" is `FindFactsAsync` with the kind `engine.section` and the key `4.2`; the text follows from `PassageOrdinal` or, for
  documents with source lines, `ReadLinesAsync`.
- `GetSectionsAsync` stays as it is: it needs no extractor and serves a table of contents.

## 9. Rebuild, export, import

- **Rebuild.** The new version is built by the same run, so facts of analyzers and extractors are there before the swap. Sets of the application are not:
  before the swap, they are copied for every document whose content hash is unchanged, with their links. Their `PassageOrdinal` is computed
  again from the lines, and is null without lines, because passages may have moved. `RebuildResult.PendingFactSets` counts what could not be copied;
  it does not stop the swap (question 4). Reverting a rebuild brings back the old version with its facts.
- **Export and import** carry the sets in `IndexDocument.FactSets`, with their links. A writer of an application that does not know the property loses
  only the facts. A store without the feature imports the documents and reports `StoreFeatureUnavailable`.
- `DeleteCollectionAsync`, `DeleteSourceAsync`, `DeleteDocumentsAsync` and the sweep delete the facts of what they delete.
- `RenewInstanceIdAsync` and `PruneEmbeddingsAsync` do not touch facts.

## 10. Limits, errors, events

| Limit | Value | Above it |
|---|---|---|
| `FactRules.MaxKindLength` | 64, as for the kind of a document | `FactInvalid` |
| `FactRules.MaxKeyLength` (key, target, parent, name, key of a link) | 1,024 UTF-16 code units | `FactInvalid` |
| `FactRules.MaxAttributes`, `MaxAttributeCharacters` | 32; 16,384 in all names and values of a fact | `FactInvalid` |
| `IndexPipelineOptions.MaxFactsPerDocument` | 50,000 for each producer | `FactsTooMany` |
| `FactRules.MaxFactsPerSet`, checked by the store | 1,000,000 | `FactsTooMany` |

A set above a limit, or with one invalid fact, is refused **as a whole** and reported. Half a set looks like a complete answer (decision 8). Nothing is
cut. U+0000 and unpaired surrogates are invalid in keys and kinds, as in document keys.

| Code (new) | When | Kept as the problem of the set |
|---|---|---|
| `FactInvalid` (`Producer`, `Reason`) | a rule above is broken, or a kind of a foreign producer begins with `engine.` | yes |
| `FactsTooMany` (`Producer`, `Limit`) | more facts than allowed | yes |
| `FactsTextTooLarge` (`Producer`, `LimitBytes`) | the document is streamed | yes |
| `FactsFailed` (`Producer`) | the extractor threw; the exception is not in the message | no: tried again |
| `FactsTimeout` (`Producer`, `LimitSeconds`) | over `MaxAnalysisTime` | no: tried again |
| `FactsOutdated` | the document changed since the application read it, or is gone | not stored |

- The reserved prefix is checked in the run and in `ReplaceFactSetsAsync`, not in an import, which may bring facts of the engine's own extractor.
- Wrong arguments (an empty list of collections, a limit out of range) are the usual .NET exceptions. `Reason` names the rule, never a value.
- `SyncResult.FactSets` counts the written sets and `SyncResult.FactProblems` lists them with document and code. Problems with facts do not make a run
  fail. `EngineStage.Facts` measures the extractors.
- Events carry no content: `FactSetsDiscarded(FactDiscardReason Reason)` has a reason only (`WrittenByOtherEngine`, `LayoutOutdated`).
- **Facts are not trusted text.** Names and attributes come from documents. An application that puts them into a prompt, a query or a page treats them like
  the text of a passage. The stores pass every value as a parameter.

## What does not change

These tests exist and stay green **unchanged** in every slice, with one exception named below.

| Behaviour | Tests |
|---|---|
| all rules of a store without facts | `RequiredStoreContractTests`, `OptionalStoreContractTests`, for all stores and decorators |
| skip rules, resume, removal | `IndexPipelineTests` for all stores |
| rebuild, revert, reuse of vectors | `RebuildTests` for all stores |
| editions and their hashes | `SqliteEditionTests`, `SignedEditionTests`, `EditionTamperTests` |
| snapshots, protected values | `SqliteReadSnapshotTests`, `PostgreSqlReadSnapshotTests`, `ValueProtectingIndexStoreTests` |

The exception is one line: `NotSupported_members_throw_only_the_feature_exception_…` in `OptionalStoreContractTests` has a call for every feature
and gets one for `Facts`. Tests that compare a store with a complete list (`StoreCapabilities.AllNative`, `StoreCapabilityChecks.MissingOverrides`)
stay unchanged, but include the new feature by themselves. So both stores have to implement it in the change that adds the members; see the
order below.

What an existing application can notice without using facts:

- `ToString()` and the equality of the extended records include the new members.
- A store of its own that returns `StoreCapabilities.AllNative` claims facts it does not have. `StoreCapabilityChecks` reports it; its documentation
  will say to name features one by one. With no extractor configured, nothing calls them.

## Tests and fixtures

- **`FactStoreContractTests<TFactory>`** in `ContextIndex.Engine.Testing`, abstract like the others, so that every store is checked by the same rules: written
  and read back unchanged (Arabic, combining marks, a key of 1,024 characters, all attributes); replace per producer; the lifecycle table of
  section 3; every condition of `FactQuery` alone and in pairs, compared with a filter in memory over random facts; pages under a steady writer; a
  snapshot that keeps its facts; hidden links; invalid sets leave the old one; cancelling in the middle leaves nothing.
- **Fixture**: a small invented world (recipes, ingredients, suppliers in two collections) as Markdown files with an extractor of about 50 lines. It proves
  that kinds come from the application, and becomes the sample `samples/Facts`.
- **Files of preview.3**: one SQLite file and one signed edition, written by the released package and stored in the test project. Opened by the new version:
  the same schema text, ids and vectors; the edition verifies.
- **An older engine in between**: the tests replay the writes of preview.3 with its SQL on a file with facts (change, delete, a new document that gets
  the old id) and expect no stale fact. For PostgreSQL in a rolling update the same, with two stores at once.
- **Pipeline**: a new version of an extractor with a counting embedding provider (no passage is embedded again); an extractor that throws, hangs,
  returns too much or invalid facts; two producers for one document; resume after an interruption.
- **Walk**: a cycle, a self relation, a key with 100,000 relations, two collections with the same key, a target outside the filter.
- **Damaged files**: a fact row with a wrong type or broken attributes gives `StoreDamaged` for facts, as `SqliteRobustnessTests` expects for the rest.
- **Measured before the tables are final** (slice 2, `docs/MEASUREMENTS.md`): one million facts in one collection and in a hundred; time of a run with and
  without facts, size of the file, a query by key, `Contains`, a walk of depth 3. No number is promised here, because none was measured.

Everything runs without a GPU and a network. The PostgreSQL tests need a server, as today.

## Packages and documentation

| Package | Gets |
|---|---|
| `ContextIndex.Engine.Abstractions` (net10.0 and net11.0) | the types of sections 1 to 6, the store members, codes, events, the protected values |
| `ContextIndex.Engine` | the run, `IndexEngine.FindFactsAsync` and `WalkFactsAsync`, `SectionFactExtractor`, the rebuild |
| `ContextIndex.Engine.Store.Sqlite`, `ContextIndex.Engine.Store.PostgreSql` | the tables |
| `ContextIndex.Engine.Testing` | `FactStoreContractTests`. `InMemoryIndexStore` stays on the engine defaults, so it has no facts |

No new package and no new dependency. `docs/PACKAGES.md` gets a chapter "Facts", rows in the tables of the stores and of protected values; `docs/LIMITS.md` the
limits; `docs/DESIGN-DECISIONS.md` the answers to the questions below; `CHANGELOG.md` "No index rebuild is required". The new codes get English default
texts; applications translate by code.

## Order of implementation

| Slice | Content | Needs | Risk |
|---|---|---|---|
| 1 | types, rules, store members, capability, codes, `DelegatingIndexStore`, `ValueProtectingIndexStore`, contract tests | | low: additions; the names are the decision |
| 2 | SQLite: tables on demand, `fact_state`, editions, snapshots, export and import, the files of preview.3, measurements | 1 | **high**: a mistake here touches existing indexes and signed editions |
| 3 | PostgreSQL: the same, hash indexes, two engine versions at once | 1 | medium: locks when tables are created while others read |
| 4 | the run: extractors, facts of analyzers, renewal without new passages, problems, stage, event | 2 | **high**: changes the skip rules every run depends on |
| 5 | `FindFactsAsync` and `WalkFactsAsync` of the engine, the sample | 2, 4 | medium: cost of large nodes |
| 6 | links | 2, 3, 5 | low |
| 7 | rebuild: copying the sets of the application | 4, 6 | medium |
| 8 | `SectionFactExtractor` | 4 | low: a wrong number pattern affects only this extractor |

Slices 1 to 3 reach the main branch together, because the checks for complete stores fail with less. 2 and 3 can be written in parallel, and
so can 6 and 8. An application can replace its own tables after slice 6; if it writes facts itself, after 7.

## Decided while implementing

Slices 4 to 6:

- **Who is asked.** An extractor works only after the run knows that its set is needed: for a document read only for its hash, none does. Of an
  unchanged document, only the producers whose set is missing are asked.
- **A kind that only the text tells** (a file without a known extension): every extractor gets a set for it, an empty one when it does not read the
  kind. Without it every run would read the file again.
- **A fact with a page and no lines** gets the first passage of that page.
- **An analyzer that did not read a document** because it is above its own limit (`AnalyzerFormat.ReadLargerAsText`) has the problem
  `FactsTextTooLarge` too; extractors read the text.
- **The right to create tables** is tried before the first document is read, so no extractor works in vain. The attempt writes nothing.
- **The time limit** counts for each extractor, not for all of them together.
- **A walk also ends when it has read too much**: ten times `MaxRelations`, at least 10,000. A key that is common in one collection could otherwise make a
  walk in another one read everything.
- **The pages of a walk grow**, because a store may find all matches again for each page. With pages of one size, a small walk from a key with 10,000
  relations in other collections needed about 100 queries.
- **A start of a walk** is followed even when nothing declares it: the caller has named it.
- **A store without native read snapshots** is walked without one.

Slice 7:

- **The old version is read as an export reads it.** A query leaves out links to collections it does not name, and the state of a set has only the
  code of its problem. A store with facts but without `StoreFeature.Transfer` therefore copies nothing, and all its sets are pending.
- **The copy is the last step before the swap.** What the application writes to the old version after it is pending in the new one. A rebuild that goes
  on after an interruption copies again, so nothing older than the version in use remains.
- **Links the application set on relations of an extractor or analyzer** are kept too, when the text and the version of the producer are the same: then the
  same relation (kind, key, target, in this order) is there again. With another version they are open, as after a normal run.
- **What is not counted as pending:** facts of a document that is gone, and links, which `FactQuery.Unlinked` lists.
- **An extractor that is no longer configured** cannot be told from the application, so its sets are copied. Those of `SectionFactExtractor` are not: the
  engine knows it and makes them again when it is added.
- **Facts this engine cannot read** (of a newer engine) do not stop a rebuild. They are not copied, and `StoreFeatureUnavailable` says so.

Slice 8:

- **What a number is.** Digits of any script with dots between them, with `§` or a capital letter and a dot before them, and one small letter after
  them. A final dot, parenthesis or colon does not belong to it, nor does a dash before the title. `A. Scope`, `IV. Results` and `Section 4.2`
  are unnumbered: a letter or a word alone is too often not a number. So are `3D printing`, `50% more` and `2024-05-01`.
- **`§ 12` has one ordinary space** in the key, whatever white space the document has, because a query is typed with that one.
- **`Parent` is the key of the nearest section around it that has a fact**, so with `IncludeUnnumbered` it can be `line:<n>`.
- **A title that breaks a rule of facts** (longer than 1,024 characters) is left out, and the section stays. Otherwise one bad heading would cost all sections.
- **The kind `engine.section`** is allowed for this extractor only. Its producer id is `engine.sections`, and the options are a part of its version.

## Entries for `PublicAPI.Unshipped.txt`

All entries are additions; no line is removed or changed. The list has the declared members; for records the code fix adds the generated ones.
`Facts` stands for `ContextIndex.Engine.Facts`, and parameters named `…` are those shown above.

| Package | Member | Slice |
|---|---|---|
| Abstractions | `Facts.DocumentFact`, `.DocumentFact(string! Kind, string! Key)`, `.Target.get -> string?`, `.Name.get -> string?`, `.Parent.get -> string?`, `.Certainty.get -> int`, `.Lines.get -> LineRange?`, `.Page.get -> int?`, `.PassageOrdinal.get -> int?`, `.Attributes.get -> IReadOnlyDictionary<string!, string!>?`, `.Link.get -> FactLink?`, `const .MaxCertainty = 100 -> int` | 1 |
| Abstractions | `Facts.FactLink`, `.State.get -> string!`, `.CollectionId.get -> string?`, `.Key.get -> string?`; `Facts.FactLinkUpdate`, `.FactId.get -> long`, `.Link.get -> FactLink?` | 1 |
| Abstractions | `Facts.FactSet`, `.Producer.get`, `.Version.get`, each `-> string!`, `.Facts.get -> IReadOnlyList<DocumentFact!>!`, `.Problem.get -> EngineMessage?`; `Facts.FactSetWrite`, `Facts.FactWriteResult`, `Facts.FactSetState`, `Facts.PendingFactDocument`, `Facts.PendingFactPage` | 1 |
| Abstractions | `Facts.FactQuery`, `Facts.StoredFact`, `Facts.FactPage`, `Facts.FactDocumentRef`, `Facts.FactShape` (`All = 0`, `Declarations = 1`, `Relations = 2`), `Facts.FactNameMatch` (`Exact = 0`, `Prefix = 1`, `Contains = 2`) | 1 |
| Abstractions | `static Facts.FactRules`, `const .MaxKindLength = 64`, `.MaxKeyLength = 1024`, `.MaxAttributes = 32`, `.MaxAttributeCharacters = 16384`, `.MaxFactsPerSet = 1000000`, `.ReservedKindPrefix = "engine."`, `static .Validate(FactSet? set) -> EngineMessage?` | 1 |
| Abstractions | `IndexStoreBase.ReplaceFactSetsAsync(…) -> ValueTask<FactWriteResult!>`, `.DeleteFactSetsAsync(…) -> ValueTask<int>`, `.GetFactSetStatesAsync(…) -> ValueTask<IReadOnlyList<FactSetState!>!>`, `.GetPendingFactsPageAsync(…) -> ValueTask<PendingFactPage!>`, `.FindFactsAsync(…) -> ValueTask<FactPage!>`, `.SetFactLinksAsync(…) -> ValueTask<int>`; for each a `virtual …CoreAsync`, and its `override` in `DelegatingIndexStore` and `ValueProtectingIndexStore` | 1 |
| Abstractions | `StoreFeature.Facts = 14`, `StoreCapabilities.Facts.get -> CapabilityLevel`, `StoreStatistics.Facts.get -> long?`, `IndexDocument.FactSets.get -> IReadOnlyList<FactSet!>?` | 1 |
| Abstractions | `const EngineMessageCodes.FactInvalid`, `.FactsTooMany`, `.FactsTextTooLarge`, `.FactsFailed`, `.FactsTimeout`, `.FactsOutdated`, each `-> string!` | 1 |
| Abstractions | `Events.FactSetsDiscarded`, `Events.FactDiscardReason` (`WrittenByOtherEngine = 0`, `LayoutOutdated = 1`) | 2 |
| Testing | `FactStoreContractTests<TFactory>` | 1 |
| Abstractions | `Facts.IFactExtractor`, `.Id.get`, `.Version.get`, each `-> string!`, `.Reads(string! kind) -> bool`, `.ExtractAsync(…) -> ValueTask<IReadOnlyList<DocumentFact!>!>`; `Facts.FactDocument` | 4 |
| Abstractions | `IDocumentAnalyzer.FactsVersion.get -> string?`, `AnalyzedDocument.Facts.get -> IReadOnlyList<DocumentFact!>!`, `Events.EngineStage.Facts = 5` | 4 |
| Engine | `IndexPipelineOptions.FactExtractors.get -> IReadOnlyList<IFactExtractor!>!`, `.MaxFactsPerDocument.get -> int`, `EngineBuilder.AddFactExtractors(…) -> EngineBuilder!`, `IndexBuilder.AddFactExtractors(…) -> IndexBuilder!`, `SyncResult.FactSets.get -> int`, `.FactProblems.get -> IReadOnlyList<DocumentRejection!>!` | 4 |
| Abstractions | `Facts.FactWalk`, `Facts.FactNode`, `Facts.FactGraphNode`, `Facts.FactGraph`, `Facts.FactDirection` (`Both = 0`, `Outgoing = 1`, `Incoming = 2`) | 5 |
| Engine | `IndexEngine.FindFactsAsync(…) -> ValueTask<FactPage!>`, `.WalkFactsAsync(…) -> ValueTask<FactGraph!>` | 5 |
| Engine | `RebuildResult.PendingFactSets.get -> long` | 7 |
| Engine | `Facts.SectionFactExtractor`, `const .SectionKind = "engine.section" -> string!`, `Facts.SectionFactOptions`, `.IncludeUnnumbered.get -> bool` | 8 |

## Options that were considered

| | Shape | Why not |
|---|---|---|
| B | extend `GraphData` by documents, lines and queries | every member would change its meaning; a node with one document cannot hold two declarations |
| C | two types, entity and relation, with a table each | double the members and queries; the difference is one field. The indexes on filled rows only give the same lookups |
| D | facts as JSON in `IndexDocument.Attributes` | no lookup without reading all documents; replaced by the connector |
| E | a new `SchemaVersion` | resets every index and loses its vectors, for a feature that is optional |
| F | the version of an extractor in `AnalyzerFingerprint` | every correction drops the vectors of all documents |
| G | a package and a file of its own for facts | two files cannot change in one transaction; this is the situation applications have today |
| H | foreign keys or triggers that delete facts with a document | an edition with a trigger is refused, and foreign keys depend on a setting of each connection |
| I | one stored graph of merged nodes | which declarations are the same thing is a decision of the application |

## Open questions

1. **Tables on demand, or a new schema version?** (a) additional tables with a version of their own, created by the first facts; (b) a new
   `SchemaVersion`, simpler code, every index is built again. Recommendation: (a). It costs the check for older engines, but no user loses vectors.
2. **How is certainty expressed?** (a) a number from 0 to 100, its steps defined by the producer; (b) four fixed steps (verified, stated, inferred,
   unknown). Recommendation: (a). An application with fixed steps maps them to four numbers; the other direction loses information.
3. **What happens to `GraphData` and `StoreFeature.Graph`?** (a) both stay; (b) `[Obsolete]` with the first preview that has facts, removed before 0.1.0;
   (c) removed at once. Recommendation: (b). Nothing in the engine uses it, and two graphs in one API confuse; after 0.1.0 it would have to stay.
   The tables stay empty in the schema, so no index is reset.
4. **May a rebuild swap when facts of the application could not be copied?** (a) yes, counted in the result and pending afterwards; (b) no, unless
   `AllowMissingContent` is set. Recommendation: (a). Unlike passages they can be computed again at any time, and (b) could block a rebuild
   whenever a format change alters content hashes.
5. **Queries and walks over several stores of a `StoreSet`?** (a) later, when an application needs it: until then it asks each store and follows links itself;
   (b) in this proposal. Recommendation: (a). Paging and snapshots over several stores need a design of their own.
6. **Should the code analyzers of the engine produce facts (declarations, calls)?** (a) not now: only the extension points; (b) declarations as a further
   slice, with kinds under `engine.`; (c) with relations. Recommendation: (a), and (b) after one application has used the API. Kinds the engine
   ships are a promise that is hard to change.
7. **Filtering facts by attributes of their document** (for example a branch or a release state)? (a) not in this proposal; the application filters what it
   gets; (b) a general attribute filter in `SearchFilter`, for searches and facts alike, as its own proposal. Recommendation: (b), because a
   filter after paging is wrong for large results, and searches need the same.
8. **All slices in one preview?** (a) all eight; (b) slices 1 to 6 first, 7 and 8 in the next. Recommendation: (b). An application then tries the store and
   the queries before the rest is fixed. Until slice 7 a rebuild leaves the facts of the application pending, which the changelog has to say.
