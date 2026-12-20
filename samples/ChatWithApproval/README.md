<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Sample: chat with tool approval

One chat turn that runs offline, because the model is a script (`MadeUpModel`). The host decides about every tool call and records it.

**What it shows:** `ChatOrchestrator` with `EngineChatRetriever` (passages get the ids `P1`, `P2`), a `ChatToolRegistry` with two tools, `IToolApproval`
(here a rule: tools that read are approved, tools that write are refused) and `IToolAudit` (a record for every call, also a refused one,
with a digest of the result, not the result). Nothing runs without approval; a refused call gives the model a short note instead.
To use a real model, implement `IChatModel` (context size, token count, streamed generation).

**Run:**

```
dotnet run --project samples/ChatWithApproval
```

**Expect:**

```
Sources: P1 budget-notes.md, P2 release-plan.txt
Approval: read_note (ReadIndex) {"name":"budget-notes.md"} -> approved
Audit: read_note Completed, approved True
Approval: delete_note (Write) {"name":"budget-notes.md"} -> refused
Audit: delete_note Refused, approved False
Tool read_note: Completed
Tool delete_note: Refused
Answer: Let me read the note.

The approved travel budget is 12,000 euros [P1] [D1].
Cited: P1; unknown citations: 0
```

Code: [ChatWithApprovalSample.cs](ChatWithApprovalSample.cs).
