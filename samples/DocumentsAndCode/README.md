<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Sample: documents and code

One index over Markdown, HTML, a PDF file and source code (C# and Python), and the place of every hit: a page of the PDF file, a line range of
the code.

**What it shows:** `DocumentAnalyzers.Default` (Word, PowerPoint, Excel, HTML, Markdown), `PdfAnalyzers.Create()` and `CodeAnalyzers.Default` (C#, Python
and other languages, with their declarations as headings) added to the engine. A PDF file is read by a short-lived helper process, so a
damaged file cannot end your program. `ScanPolicy.Code` lists the source files; the sample adds `.html` and `.pdf`. The PDF file is written by the sample
at the start (`SamplePdf`), so the repository has no binary file.

**Run:**

```
dotnet run --project samples/DocumentsAndCode
dotnet run --project samples/DocumentsAndCode -- "<your folder>"
```

**Expect:**

```
Indexed 5 documents, 0 rejected.
Search "invoice backlog":
  report.pdf (pdf) [report.pdf#page=1]
  InvoiceReader.cs (csharp) [InvoiceReader.cs:1-8]
  invoices.py (python) [invoices.py:1-11]
Search "ReadInvoiceNumber":
  InvoiceReader.cs (csharp) [InvoiceReader.cs:1-8]
Search "maintenance windows":
  status.html (html) [status.html]
Search "release notes":
  handbook.md (markdown) [handbook.md:1-9]
```

A self-contained or single-file application calls `PdfHelper.RunIfRequested(args)` first in `Main` (see [PACKAGES.md](../../docs/PACKAGES.md#pdf)).
Code: [DocumentsAndCodeSample.cs](DocumentsAndCodeSample.cs).
