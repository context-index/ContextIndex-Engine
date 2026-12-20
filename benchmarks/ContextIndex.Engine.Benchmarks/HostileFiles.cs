// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.IO.Compression;
using System.Text;

namespace ContextIndex.Engine.Benchmarks;

/// <summary>Files of 200 MB that try to take an app down.</summary>
internal static class HostileFiles
{
    private const long Size = 200L * 1024 * 1024;

    public static string[] Variants { get; } = ["text-lines", "text-one-line", "text-zero-bytes", "csharp", "html", "docx", "pdf-garbage", "pdf-one-page"];

    public static void Write(string folder, string variant)
    {
        var line = Encoding.ASCII.GetBytes(Vocabulary.English.Sentence(new Random(7)) + "\n");
        switch (variant)
        {
            case "text-lines":
                Repeat(Path.Combine(folder, "hostile.txt"), [], line, []);
                break;
            case "text-one-line":
                Repeat(Path.Combine(folder, "hostile.txt"), [], "abcdefghij"u8.ToArray(), []);
                break;
            case "text-zero-bytes":
                Repeat(Path.Combine(folder, "hostile.txt"), [], new byte[1], []);
                break;
            case "csharp":
                Repeat(Path.Combine(folder, "Hostile.cs"), "class Hostile\n{\n"u8, "    int Value() { return 1; }\n"u8.ToArray(), "}\n"u8);
                break;
            case "html":
                // Never closed: a parser that builds the tree nests one element in the other.
                Repeat(Path.Combine(folder, "hostile.html"), "<html><body>"u8, "<div>text "u8.ToArray(), []);
                break;
            case "docx":
                using (var archive = ZipFile.Open(Path.Combine(folder, "hostile.docx"), ZipArchiveMode.Create))
                {
                    WriteEntry(archive, "[Content_Types].xml",
                        "<?xml version=\"1.0\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
                    WriteEntry(archive, "_rels/.rels",
                        "<?xml version=\"1.0\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"r1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
                    using var document = archive.CreateEntry("word/document.xml", CompressionLevel.NoCompression).Open();
                    Repeat(document, "<?xml version=\"1.0\"?><w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>"u8,
                        "<w:p><w:r><w:t>some text of a paragraph</w:t></w:r></w:p>"u8.ToArray(), "</w:body></w:document>"u8);
                }
                break;
            case "pdf-garbage":
                var noise = new byte[1024 * 1024];
                new Random(8).NextBytes(noise);
                Repeat(Path.Combine(folder, "hostile.pdf"), "%PDF-1.4\n"u8, noise, []);
                break;
            case "pdf-one-page":
                var operators = Encoding.ASCII.GetBytes("(some text on a page) Tj T*\n");
                using (var content = new MemoryStream())
                {
                    Repeat(content, "BT /F1 10 Tf 50 760 Td 14 TL\n"u8, operators, "ET"u8);
                    File.WriteAllBytes(Path.Combine(folder, "hostile.pdf"), Corpus.PdfFile([content.ToArray()], compress: false));
                }
                break;
            default:
                throw new ArgumentException("Unknown variant: " + variant, nameof(variant));
        }
    }

    private static void WriteEntry(ZipArchive archive, string name, string text)
    {
        using var entry = archive.CreateEntry(name).Open();
        entry.Write(Encoding.UTF8.GetBytes(text));
    }

    private static void Repeat(string path, ReadOnlySpan<byte> start, byte[] part, ReadOnlySpan<byte> end)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1);
        Repeat(file, start, part, end);
    }

    private static void Repeat(Stream target, ReadOnlySpan<byte> start, byte[] part, ReadOnlySpan<byte> end)
    {
        target.Write(start);
        var block = new byte[Math.Max(1, 1024 * 1024 / part.Length) * part.Length];
        for (var i = 0; i < block.Length; i += part.Length)
        {
            part.CopyTo(block, i);
        }
        for (var written = 0L; written < Size; written += block.Length)
        {
            target.Write(block);
        }
        target.Write(end);
    }
}
