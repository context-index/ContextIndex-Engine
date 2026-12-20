// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace ContextIndex.Engine.Benchmarks;

/// <summary>
/// Made-up words of one language. How often a word is used follows Zipf's law, as in real text: a few words are in almost every passage, most
/// are rare. The same seed always gives the same text.
/// </summary>
internal sealed class Vocabulary
{
    private const int Size = 20_000;

    private readonly string[] _words;
    private readonly double[] _cumulative;

    private Vocabulary(int seed, string[] syllables)
    {
        var random = new Random(seed);
        var words = new HashSet<string>(StringComparer.Ordinal);
        while (words.Count < Size)
        {
            // Frequent words are short.
            var length = words.Count < 100 ? random.Next(1, 3) : random.Next(2, 5);
            words.Add(string.Concat(Enumerable.Range(0, length).Select(_ => syllables[random.Next(syllables.Length)])));
        }
        _words = [.. words];
        _cumulative = new double[Size];
        var sum = 0.0;
        for (var rank = 0; rank < Size; rank++)
        {
            _cumulative[rank] = sum += 1.0 / (rank + 1);
        }
    }

    public static Vocabulary English { get; } = new(1,
        "the and er ing tion re con ver ment al ter est in pro for com per ate ough sh ch st an on it is ly ness able un dis sub form port serv count".Split(' '));

    public static Vocabulary German { get; } = new(2,
        "der die und ein ver be ge er heit keit ung lich isch über für schön größ auf aus ab zu mit nach vor stell halt trag schrift zeit wert punkt straß".Split(' '));

    public static Vocabulary Arabic { get; } = new(3,
        "ال و في من كت اب مد رس عل م ية ون ات ين مع حم سا ري قو ل نا فه ر طا ئ شر ح بي ان ها تا ست خد جد".Split(' '));

    public static Vocabulary[] All { get; } = [English, Arabic, German];

    public string Word(Random random)
    {
        var index = Array.BinarySearch(_cumulative, random.NextDouble() * _cumulative[^1]);
        return _words[Math.Min(index < 0 ? ~index : index, Size - 1)];
    }

    /// <summary>A word that is neither one of the 100 most frequent nor one of the rarest, as people type into a search field.</summary>
    public string ContentWord(Random random) => _words[random.Next(100, 5_000)];

    public string Sentence(Random random)
    {
        var words = Enumerable.Range(0, random.Next(8, 19)).Select(_ => Word(random)).ToArray();
        words[0] = char.ToUpperInvariant(words[0][0]) + words[0][1..];
        return string.Join(' ', words) + ".";
    }

    /// <summary>Sentences up to about <paramref name="characters"/> characters, in lines of at most about 100 characters.</summary>
    public string Paragraph(Random random, int characters)
    {
        var text = new StringBuilder();
        var line = 0;
        while (text.Length < characters)
        {
            foreach (var word in Sentence(random).Split(' '))
            {
                if (line > 0)
                {
                    var wraps = line + word.Length > 100;
                    text.Append(wraps ? '\n' : ' ');
                    line = wraps ? 0 : line + 1;
                }
                text.Append(word);
                line += word.Length;
            }
        }
        return text.ToString();
    }
}

/// <summary>Writes the files the index runs read.</summary>
internal static class Corpus
{
    /// <summary>Creates the folder with <paramref name="count"/> files of a kind, or uses it when it is complete already.</summary>
    public static string Ensure(string work, string kind, int count)
    {
        var folder = Path.Combine(work, "corpus-" + kind + "-" + count.ToString(CultureInfo.InvariantCulture));
        var marker = folder + ".complete";
        if (File.Exists(marker))
        {
            return folder;
        }
        Parallel.For(0, count, number =>
        {
            var directory = Path.Combine(folder, (number / 1_000).ToString("D4", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(directory);
            var name = number.ToString("D6", CultureInfo.InvariantCulture);
            var random = new Random(number);
            switch (kind)
            {
                case "text":
                    File.WriteAllText(Path.Combine(directory, name + ".txt"), Text(random, Vocabulary.All[number % 3]));
                    break;
                case "csharp":
                    File.WriteAllText(Path.Combine(directory, "Type" + name + ".cs"), CSharp(random, "Type" + name));
                    break;
                case "pdf":
                    File.WriteAllBytes(Path.Combine(directory, name + ".pdf"), Pdf(random, pages: 4));
                    break;
                default:
                    throw new ArgumentException("Unknown kind of file: " + kind, nameof(kind));
            }
        });
        File.WriteAllText(marker, "");
        return folder;
    }

    /// <summary>1,000 to 8,000 characters in paragraphs.</summary>
    public static string Text(Random random, Vocabulary vocabulary)
    {
        var length = random.Next(1_000, 8_000);
        var text = new StringBuilder();
        while (text.Length < length)
        {
            text.Append(vocabulary.Paragraph(random, random.Next(200, 900))).Append("\n\n");
        }
        return text.ToString();
    }

    private static string CSharp(Random random, string type)
    {
        var words = Vocabulary.English;
        string Name() => string.Concat(Enumerable.Range(0, 2).Select(_ => words.ContentWord(random)).Select(word => char.ToUpperInvariant(word[0]) + word[1..]));
        var code = new StringBuilder("using System;\nusing System.Collections.Generic;\n\nnamespace Generated.")
            .Append(Name()).Append(";\n\n/// <summary>").Append(words.Sentence(random)).Append("</summary>\npublic sealed class ").Append(type).Append("\n{\n");
        for (int i = 0, members = random.Next(4, 14); i < members; i++)
        {
            code.Append("    /// <summary>").Append(words.Sentence(random)).Append("</summary>\n    public int ").Append(Name()).Append(i)
                .Append("(IReadOnlyList<int> values, string name)\n    {\n        var total = name.Length;\n");
            for (int j = 0, statements = random.Next(2, 9); j < statements; j++)
            {
                code.Append("        foreach (var ").Append("item").Append(j).Append(" in values)\n        {\n            // ")
                    .Append(words.Sentence(random)).Append("\n            total += item").Append(j).Append(" * ").Append(random.Next(1_000)).Append(";\n        }\n");
            }
            code.Append("        return total;\n    }\n\n");
        }
        return code.Append("}\n").ToString();
    }

    /// <summary>English text in a standard font, 45 lines on a page, compressed as usual.</summary>
    private static byte[] Pdf(Random random, int pages) => PdfFile(
        Enumerable.Range(0, pages).Select(_ =>
        {
            var lines = Vocabulary.English.Paragraph(random, 4_000).Split('\n').Take(45);
            return Encoding.ASCII.GetBytes("BT /F1 10 Tf 50 760 Td 14 TL\n" + string.Concat(lines.Select(line => "(" + line + ") Tj T*\n")) + "ET");
        }),
        compress: true);

    public static byte[] PdfFile(IEnumerable<byte[]> pageContents, bool compress)
    {
        var contents = pageContents.ToArray();
        using var pdf = new MemoryStream();
        var offsets = new List<long>();
        void Write(string text) => pdf.Write(Encoding.ASCII.GetBytes(text));
        void Begin()
        {
            offsets.Add(pdf.Position);
            Write(string.Create(CultureInfo.InvariantCulture, $"{offsets.Count} 0 obj\n"));
        }

        Write("%PDF-1.4\n");
        Begin();
        Write("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Begin();
        Write(string.Create(CultureInfo.InvariantCulture,
            $"<< /Type /Pages /Kids [{string.Join(' ', contents.Select((_, i) => $"{4 + 2 * i} 0 R"))}] /Count {contents.Length} >>\nendobj\n"));
        Begin();
        Write("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        for (var i = 0; i < contents.Length; i++)
        {
            Begin();
            Write(string.Create(CultureInfo.InvariantCulture,
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents {5 + 2 * i} 0 R >>\nendobj\n"));
            var data = contents[i];
            if (compress)
            {
                using var packed = new MemoryStream();
                using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
                {
                    zlib.Write(data);
                }
                data = packed.ToArray();
            }
            Begin();
            Write(string.Create(CultureInfo.InvariantCulture, $"<< /Length {data.Length}{(compress ? " /Filter /FlateDecode" : "")} >>\nstream\n"));
            pdf.Write(data);
            Write("\nendstream\nendobj\n");
        }
        var table = pdf.Position;
        Write(string.Create(CultureInfo.InvariantCulture, $"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets)
        {
            Write(offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        }
        Write(string.Create(CultureInfo.InvariantCulture, $"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n"));
        return pdf.ToArray();
    }
}
