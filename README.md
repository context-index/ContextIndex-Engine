<!-- Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public. -->
# ContextIndex Engine

An in-process .NET library for indexing and searching documents: an opaque, connector-neutral document model, one wide index-store
contract (`IndexStoreBase`) with capability reporting, a complete SQLite reference store and in-memory vector ranking.

The engine runs inside the host application's process. It has no UI, no web server, no database server, no accounts and no licence
checks. Anything the engine must not decide alone goes to the host through a small port with a safe default.

Status: early development (phase 0). The public API is not stable yet and no packages are published.
