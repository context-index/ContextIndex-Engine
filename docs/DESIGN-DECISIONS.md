<!-- Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public. -->
# Design decisions after revision 4

The design document of the engine is kept outside this repository. This file records decisions made after its revision 4, until the next
revision includes them.

## 2026-12-19: sync pipeline and facade

| # | Design section | Decision |
|---|---|---|
| 1 | 3.1 | The facade keeps its shape: `EngineBuilder.OpenAsync` instead of `Build`, because opening a store is asynchronous, and methods directly on `IndexEngine` (`SetCollection`, `SyncAsync`, `SearchAsync`) instead of `engine.Collections`, `engine.Indexing` and `engine.Search`. |
| 2 | 3.2 | `IOrderedSourceConnector` is dropped. Every scan is ordered by key, and resuming depends only on that order. |
| 3 | 3.2, 3.8 | The store remembers the sources of a collection. The next run removes the documents of a source that is no longer listed. A run over a part of the sources sets `IndexRunOptions.KeepUnlistedSources`. |
| 4 | 3.7 | Leaving out generated files is a setting, `ScanPolicy.SkipGeneratedFiles`: on by default, off in `ScanPolicy.Documents`. It does not apply to a host's own connector, which chooses its documents itself. |
| 5 | 3.8 | When one source fails, the other sources are still processed and the run ends `Failed`. A failure of the store ends the run at once. |
