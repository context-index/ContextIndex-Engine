<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Sample: signed edition

A publisher makes an index of two short texts, signs it as one file, and a reader checks who published it. No model, no download, no network.

**What it shows:** `IndexBuilder`, `SqliteIndexStore.SealSignedAsync` with an `EcdsaEditionSigner`, `EditionVerifier.VerifyAsync` with a trust list, and
what the verifier says about a copy in which somebody changed one word.

**Run:**

```
dotnet run --project samples/SignedEdition
```

**Expect:**

```
The edition: Valid, published by Example University Press
Found in: danube.md
The changed copy: ContentChanged
```

The private key is made in memory and is gone when the sample ends. A real publisher keeps one key for years, in a vault or on a smart card, and
implements `IEditionSigner` for it. The reader must get the public key on another way than with the edition: anybody can sign a file
with a key of their own.

What a signature proves and what it does not: [Signed editions](../../docs/PACKAGES.md#signed-editions). Code:
[SignedEditionSample.cs](SignedEditionSample.cs).
