<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Sample: facts

What documents *state*, stored beside their passages: recipes use ingredients, suppliers sell them. No model, no download, no network.

**What it shows:** an `IFactExtractor` of about 50 lines ([KitchenFacts.cs](KitchenFacts.cs)) that the index run calls for every file that changed,
`FindFactsAsync` (who uses saffron, and in which line), a link for a name that means something else (`SetFactLinksAsync`), and `WalkFactsAsync`
from a supplier over its goods to the recipes in another collection. The kinds (`recipe`, `uses`, `sells` ...) and the keys belong to the
sample; the engine only stores and compares them.

**Run:**

```
dotnet run --project samples/Facts
```

**Expect:**

```
recipes: 3 documents indexed, 3 sets of facts, 0 unchanged.
suppliers: 2 documents indexed, 2 sets of facts, 0 unchanged.
Saffron is used by recipe/paella (paella.md:6)
Linked: 1 use of curcuma means turmeric.
Without the Spice Market there is no Carrot curry, no Lentil soup, no Paella.
recipes: 0 documents indexed, 0 sets of facts, 3 unchanged.
suppliers: 0 documents indexed, 0 sets of facts, 2 unchanged.
```

Change the `Version` of the extractor when the same text gives other facts: the next run reads the files again, writes only the facts and keeps
passages and vectors. More in [PACKAGES.md](../../docs/PACKAGES.md#facts). Code: [FactsSample.cs](FactsSample.cs).
