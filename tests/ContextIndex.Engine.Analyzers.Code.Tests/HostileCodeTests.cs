// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Globalization;
using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Analyzers.Code.Tests;

/// <summary>
/// Files made to harm the process. Every one is read or refused, soon and without much memory. A stack overflow would end the test process,
/// so that the whole run fails.
/// </summary>
public sealed class HostileCodeTests
{
    private const int Deep = 100_000;

    /// <summary>Shapes of nesting: beginning, opening part, middle, closing part, end.</summary>
    private static readonly Dictionary<string, (string Start, string Open, string Middle, string Close, string End)> CSharp = new(StringComparer.Ordinal)
    {
        ["parentheses"] = ("class C{int x=", "(", "1", ")", ";}"),
        ["open parentheses"] = ("class C{int x=", "(", "", "", ""),
        ["attribute"] = ("[A(", "(", "1", ")", ")]class C{}"),
        ["types"] = ("class C{", "A<", "B", ">", " x;}"),
        ["types in lists"] = ("class C{", "A<B,", "B", ">", " x;}"),
        ["tuples"] = ("class C{", "(int,", "int", ")", " x;}"),
        ["arrays"] = ("class C{int", "[]", "", "", " x;}"),
        ["patterns"] = ("class C{bool x=a is ", "not ", "null", "", ";}"),
        ["property patterns"] = ("class C{bool x=a is ", "{A:", "null", "}", ";}"),
        ["strings"] = ("class C{string x=", "$\"{", "1", "}\"", ";}"),
        ["expressions in a string"] = ("class C{string x=$\"{", "(", "1", ")", "}\";}"),
        ["brackets in a raw string"] = ("class C{string x=$$\"\"\"{{", "(", "1", ")", "}}\"\"\";}"),
        ["raw strings"] = ("class C{string x=", "$\"\"\"{", "1", "}\"\"\"", ";}"),
        ["lists in verbatim strings"] = ("class C{string x=", "@$\"{new[]{", "1", "}}\"", ";}"),
        ["patterns in a string"] = ("class C{string x=$\"{a is ", "not ", "null", "", "}\";}"),
        ["behind text that is left out"] = ("#if A\n /* $@\" \"\"\"\n#endif\nclass C{string x=$\"{", "(", "1", ")", "}\";}"),
        ["behind marks and comments"] = ("class C{string x=$\"{'\"' + '\\'' /* \" */ + @\"\\\" + \"\\\"\" + ", "[", "1", "]", "}\";}"),
        ["directives"] = ("", "#if A\n", "", "#endif\n", ""),
        ["condition"] = ("#if ", "(", "A", ")", "\n#endif\n"),
        ["negated condition"] = ("#if ", "!", "A", "", "\n#endif\n"),
        ["reference in a comment"] = ("/// <see cref=\"", "A{", "B", "}", "\"/>\nclass C{}"),
        ["comment"] = ("/// ", "<a>", "", "", "\nclass C{}"),
        ["classes"] = ("", "class C{", "", "}", ""),
        ["namespaces"] = ("", "namespace N{", "", "}", ""),
        ["blocks"] = ("class C{void M()", "{", "", "}", "}"),
        ["conditions"] = ("class C{void M(){", "if(a)", ";", "", "}}"),
        ["else"] = ("class C{void M(){", "if(a);else ", ";", "", "}}"),
        ["functions"] = ("class C{object x=", "a=>", "1", "", ";}"),
        ["conditional"] = ("class C{int x=", "a?b:", "1", "", ";}"),
        ["casts"] = ("class C{int x=", "(int)", "1", "", ";}"),
        ["signs"] = ("class C{bool x=", "!", "true", "", ";}"),
        ["sum"] = ("class C{int x=1", "+1", "", "", ";}"),
        ["calls"] = ("class C{int x=a", ".b()", "", "", ";}"),
    };

    private static readonly Dictionary<string, (string Kind, string Start, string Open, string Middle, string Close, string End)> Others = new(StringComparer.Ordinal)
    {
        ["sql parentheses"] = ("sql", "SELECT ", "(", "1", ")", ""),
        ["sql comments"] = ("sql", "", "/*", "", "*/", ""),
        ["sql open comments"] = ("sql", "", "/*", "", "", ""),
        ["sql blocks"] = ("sql", "", "BEGIN ", "", "END ", ""),
        ["sql dollars"] = ("sql", "", "$a", "", "$ ", ""),
        ["dart parentheses"] = ("dart", "var x = ", "(", "1", ")", ";"),
        ["dart strings"] = ("dart", "var x = ", "'${", "1", "}'", ";"),
        ["dart classes"] = ("dart", "", "class C {", "", "}", ""),
        ["dart comments"] = ("dart", "", "/*", "", "*/", ""),
        ["dart types"] = ("dart", "", "A<", "B", ">", " f() {}"),
        ["mermaid subgraphs"] = ("mermaid", "graph TD\n", "subgraph a\n", "", "end\n", ""),
        ["json"] = ("json", "{\"a\":", "[", "", "]", "}"),
        ["open json"] = ("json", "", "{\"a\":", "", "", ""),
        ["xml"] = ("msbuild", "<Project>", "<a>", "", "</a>", "</Project>"),
        ["xml attributes"] = ("maven", "<project ", "a", "='' ", "", "/>"),
        ["xml entities"] = ("maven", "<!DOCTYPE p [", "<!ENTITY a \"b\">", "", "", "]><project/>"),
        ["toml"] = ("toml", "", "[", "a", "]", ""),
        ["javascript parentheses"] = ("javascript", "x=", "(", "1", ")", ""),
        ["javascript open lists"] = ("javascript", "x=", "[", "", "", ""),
        ["javascript classes"] = ("javascript", "", "class A { b = ", "1", "}", ""),
        ["javascript templates"] = ("javascript", "x=", "`${", "", "}`", ""),
        ["typescript types"] = ("typescript", "let x:", "A<", "B", ">", ""),
        ["typescript namespaces"] = ("typescript", "", "namespace a {", "", "}", ""),
        ["typescript elements"] = ("typescript", "x=", "<a>", "", "", ""),
        ["python parentheses"] = ("python", "x=", "(", "1", ")", ""),
        ["python strings"] = ("python", "x=", "f'{", "", "", ""),
        ["java classes"] = ("java", "", "class C{", "", "}", ""),
        ["go parentheses"] = ("go", "package a\nvar x=", "(", "1", ")", ""),
        ["rust modules"] = ("rust", "", "mod a{", "", "}", ""),
        ["php lists"] = ("php", "<?php $x=", "[", "", "]", ";"),
        ["ruby strings"] = ("ruby", "x=", "\"#{", "", "", ""),
        ["c pointers"] = ("c", "int ", "*", "x", "", ";"),
        ["c functions"] = ("c", "int ", "(", "f", ")", "(void);"),
        ["c directives"] = ("c", "", "#if A\n", "", "#endif\n", ""),
        ["cpp namespaces"] = ("cpp", "", "namespace a{", "", "}", ""),
    };

    public static TheoryData<string> CSharpShapes => [.. CSharp.Keys];

    public static TheoryData<string> OtherShapes => [.. Others.Keys];

    private static string Nest(string start, string open, string middle, string close, string end, int depth) =>
        start + string.Concat(Enumerable.Repeat(open, depth)) + middle + string.Concat(Enumerable.Repeat(close, depth)) + end;

    /// <summary>True when the file was read, false when it was refused as too complex.</summary>
    private static async Task<bool> ReadsAsync(string kind, string text, CodeAnalyzerOptions? options = null)
    {
        var time = Stopwatch.StartNew();
        try
        {
            await AnalyzerTests.AnalyzeAsync(kind, text, options);
            return true;
        }
        catch (SourceReadException exception)
        {
            Assert.Equal(EngineMessageCodes.DocumentTooComplex, ((IEngineMessageException)exception).ErrorCode);
            Assert.Equal(kind, exception.EngineMessage.Args["Format"]);
            Assert.DoesNotContain("{", exception.Message, StringComparison.Ordinal);
            return false;
        }
        finally
        {
            Assert.InRange(time.Elapsed.TotalSeconds, 0, 60);
        }
    }

    [Theory]
    [MemberData(nameof(CSharpShapes))]
    public async Task CSharp_of_any_depth_never_ends_the_process(string shape)
    {
        var (start, open, middle, close, end) = CSharp[shape];
        await ReadsAsync("csharp", Nest(start, open, middle, close, end, Deep));
        // Just below and above the limits, where the parser needs the most stack.
        foreach (var depth in (int[])[990, 1010, 3_300, 4_990, 9_900, 9_999, 10_010])
        {
            await ReadsAsync("csharp", Nest(start, open, middle, close, end, depth));
        }
        // Some shapes open three brackets or strings at a time.
        Assert.True(await ReadsAsync("csharp", Nest(start, open, middle, close, end, 50)));
    }

    [Theory]
    [MemberData(nameof(OtherShapes))]
    public async Task Other_files_of_any_depth_are_read(string shape)
    {
        var (kind, start, open, middle, close, end) = Others[shape];
        Assert.True(await ReadsAsync(kind, Nest(start, open, middle, close, end, Deep)));
    }

    [Fact]
    public async Task Brackets_that_do_not_fit_do_not_hide_the_nesting()
    {
        Assert.False(await ReadsAsync("csharp", "class C{int x=" + string.Concat(Enumerable.Repeat("(]", 5_000)) + ";}"));
        Assert.False(await ReadsAsync("csharp", "class C{int x=" + string.Concat(Enumerable.Repeat("[)", 5_000)) + ";}"));
        await ReadsAsync("csharp", "class C{int x=" + string.Concat(Enumerable.Repeat("({", 50_000)) + string.Concat(Enumerable.Repeat("}", 50_000)));
    }

    [Fact]
    public async Task Large_ordinary_code_is_not_refused()
    {
        var table = string.Join(",\n", Enumerable.Range(0, 40_000).Select(i => $"new Row({i}, \"a{i}\", a < b)"));
        Assert.True(await ReadsAsync("csharp", $"class Data {{ static Row[] Rows = {{ {table} }}; }}"));
        var members = string.Concat(Enumerable.Range(0, 15_000).Select(i => $"/// <summary>A.</summary>\npublic Dictionary<string, List<int>> M{i}(int a) {{ return $\"{{a}}\"; }}\n"));
        var document = await AnalyzerTests.AnalyzeAsync("csharp", $"class Data {{\n{members}}}");
        Assert.Equal(15_001, document.Headings.Count);
    }

    /// <summary>Shapes whose time could grow with the square of their length, close to the largest size that is read.</summary>
    private static string LongFile(string shape)
    {
        const int Size = 1_900_000;
        static string Fill(string start, string part, int size) => start + string.Concat(Enumerable.Repeat(part, (size - start.Length) / part.Length));
        return shape switch
        {
            "strings with an open line comment" => Fill("", "$\"{//", Size),
            "strings with an open comment" => Fill("", "$\"{/*", Size),
            "open verbatim strings in raw strings" =>
                string.Concat(Enumerable.Range(0, 1_300).Select(i => "$" + new string('"', 1_303 - i))) + new string(' ', Size - 849_550),
            "conditions on one line" => Fill("", "#elif ", Size),
            "closing braces behind open brackets" => Fill("class C{int x=}" + new string('(', 900), "}", Size),
            "declarations below a long comment" => Fill("", "//\n", Size / 2) + Fill("", "a;", Size / 2),
            "annotated members of a deep class" => Fill(string.Concat(Enumerable.Repeat("class C {\n", 12)), "@A x;\n", Size),
            "classes below a long comment" => Fill("", "//\n", Size / 4) + Fill("", "class A{}", Size / 4),
            // Every name is just short enough, and many begin inside others; the last one is too long, so the whole file is looked at.
            "heredoc names just below the limit" =>
                Fill("", "<<~'" + string.Concat(Enumerable.Repeat("<<a", 80)) + "'\n<<-\"" + new string('b', 250) + "\"\n", Size) + "<<" + new string('A', 256),
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };
    }

    [Theory]
    [InlineData("csharp", "strings with an open line comment")]
    [InlineData("csharp", "strings with an open comment")]
    [InlineData("csharp", "open verbatim strings in raw strings")]
    [InlineData("csharp", "conditions on one line")]
    [InlineData("csharp", "closing braces behind open brackets")]
    [InlineData("dart", "declarations below a long comment")]
    [InlineData("dart", "annotated members of a deep class")]
    [InlineData("javascript", "classes below a long comment")]
    [InlineData("ruby", "heredoc names just below the limit")]
    public async Task A_long_file_costs_no_quadratic_time(string kind, string shape)
    {
        var text = LongFile(shape);
        Assert.InRange(text.Length, 900_000, 2 * 1024 * 1024);
        var time = Stopwatch.StartNew();
        await ReadsAsync(kind, text);
        Assert.InRange(time.Elapsed.TotalSeconds, 0, 15);
    }

    /// <summary>
    /// The Ruby grammar keeps the length of a heredoc name in one byte. On Linux and macOS a name of 256 to about 1,029 characters ended the
    /// process. Such names are refused before the parser sees them, on every system alike.
    /// </summary>
    [Theory]
    [InlineData("x = <<{0}\na\n{0}\n")]
    [InlineData("x = <<-{0}\na\n  {0}\n")]
    [InlineData("x = <<~{0}\n  a\n  {0}\n")]
    [InlineData("x = <<'{0}'\na\n{0}\n")]
    [InlineData("x = <<~\"{0}\"\na #{{b}}\n{0}\n")]
    [InlineData("x = <<-`{0}`\nls\n{0}\n")]
    [InlineData("x = f(<<A, <<{0})\na\nA\nb\n{0}\n")]
    [InlineData("x = <<~A\n  #{{<<~{0}}}\n  b\n  {0}\n  A\n")]
    [InlineData("# a comment <<{0}\n")]
    [InlineData("x = \"<<-'{0}'\"\n")]
    public async Task Ruby_heredoc_names_longer_than_the_scanner_keeps_are_refused(string shape)
    {
        foreach (var (length, reads) in ((int, bool)[])[(1, true), (255, true), (256, false), (257, false), (1029, false), (1030, false), (5000, false)])
        {
            var text = string.Format(CultureInfo.InvariantCulture, shape, new string('A', length));
            Assert.True(reads == await ReadsAsync("ruby", text), $"{length}: {shape}");
        }
    }

    [Fact]
    public async Task Ruby_heredoc_names_are_counted_as_the_scanner_counts_them()
    {
        // A quoted name goes on across lines, and up to the end of the file without its closing quote.
        Assert.False(await ReadsAsync("ruby", "x = <<'" + new string('a', 200) + "\n" + new string('b', 60) + "'\nc\n"));
        Assert.False(await ReadsAsync("ruby", "x = <<\"" + new string('a', 256)));
        Assert.True(await ReadsAsync("ruby", "x = <<\"" + new string('a', 255)));
        // A pair of surrogates is one character, and every character outside ASCII may belong to a name.
        Assert.True(await ReadsAsync("ruby", "x = <<\"" + string.Concat(Enumerable.Repeat("\uD83D\uDE00", 255)) + "\"\n"));
        Assert.False(await ReadsAsync("ruby", "x = <<\"" + string.Concat(Enumerable.Repeat("\uD83D\uDE00", 256)) + "\"\n"));
        Assert.True(await ReadsAsync("ruby", "x = <<" + new string('\u00E4', 255) + "\n"));
        Assert.False(await ReadsAsync("ruby", "x = <<" + new string('\u00E4', 256) + "\n"));
        // Long words that are no heredoc names.
        Assert.True(await ReadsAsync("ruby", "class << self\n  def " + new string('a', 300) + "; end\nend\nx << " + new string('b', 300) + "\n"));
        Assert.True(await ReadsAsync("ruby", "x = <<" + new string('a', 200) + "." + new string('a', 200) + "\n"));
        Assert.True(await ReadsAsync("ruby", "x = <<'" + new string('a', 200) + "' + '" + new string('b', 200) + "'\n"));
        // Other languages are not concerned.
        Assert.True(await ReadsAsync("python", "x = 1 <<" + new string('a', 300) + "\n"));
    }

    [Fact]
    public async Task Ruby_with_heredocs_is_read()
    {
        var document = await AnalyzerTests.AnalyzeAsync(
            "ruby", "class A\n  X = <<~'" + new string('E', 255) + "'\n    text\n  " + new string('E', 255) + "\n  def f\n    <<-B\n    b\n    B\n  end\nend\n");
        Assert.Equal(["1:class A", "2:f"], document.Headings.Select(heading => $"{heading.Level}:{heading.Title}"));
    }

    /// <summary>
    /// TreeSitter keeps the state of a scanner in 1,024 bytes. The scanners of Python and Ruby can write 1,025. Then the runtime ended the
    /// process on Linux and macOS (SIGABRT), and on Windows the byte overwrote a pointer of the parser. Such a file is refused; one byte less
    /// is read.
    /// </summary>
    [Theory]
    [InlineData("python", "a string in 511 levels", "a string in 510 levels")]
    [InlineData("python", "255 open strings in 384 levels", "255 open strings in 383 levels")]
    [InlineData("ruby", "five heredocs of 1,025 bytes", "five heredocs of 1,024 bytes")]
    [InlineData("ruby", "a heredoc behind 203 open strings", "a shorter heredoc behind 203 open strings")]
    public async Task Scanner_states_that_do_not_fit_are_refused(string kind, string tooLarge, string fits)
    {
        Assert.Equal(ScannerStateLimit, await RefusedLimitAsync(kind, ScannerStateFile(tooLarge)));
        Assert.Null(await RefusedLimitAsync(kind, ScannerStateFile(fits)));
    }

    /// <summary>Without an open string the state of Python ends at 1,024 bytes. A nested string first opens one string, which is odd.</summary>
    [Theory]
    [InlineData("511 levels", null)]
    [InlineData("600 levels", null)]
    [InlineData("a nested string in 511 levels", ScannerStateLimit)]
    public async Task Python_scanner_states_without_an_open_string_fit(string shape, string? limit) =>
        Assert.Equal(limit, await RefusedLimitAsync("python", ScannerStateFile(shape)));

    /// <summary>
    /// The other scanners keep their state within the buffer: PHP checks the room for every heredoc label, Rust keeps the number of <c>#</c>
    /// of a raw string in one byte (it counts on from 0 after 255, so the string ends elsewhere, but nothing breaks), C++ allows 16 characters
    /// for the delimiter of a raw string. The scanners of TypeScript and JavaScript keep no state, and Go, Java and C have none.
    /// </summary>
    [Fact]
    public async Task Long_labels_and_delimiters_of_the_other_scanners_are_read()
    {
        foreach (var length in (int[])[254, 255, 256, 300, 1_000])
        {
            var label = new string('L', length);
            Assert.True(await ReadsAsync("php", $"<?php\n$x = <<<{label}\na\n{label};\n"), $"heredoc {length}");
            Assert.True(await ReadsAsync("php", $"<?php\n$x = <<<'{label}'\na\n{label};\n"), $"nowdoc {length}");
        }
        Assert.True(await ReadsAsync("php", "<?php\nf(" + string.Join(", ", Enumerable.Range(0, 300).Select(i => $"<<<H{i}")) + ");\n"));
        Assert.True(await ReadsAsync("php", "<?php\nf(" + string.Join(", ", Enumerable.Range(0, 5).Select(i => "<<<" + new string((char)('A' + i), 60))) + ");\n"));
        foreach (var count in (int[])[255, 256, 257, 1_000])
        {
            var hashes = new string('#', count);
            Assert.True(await ReadsAsync("rust", $"fn f() {{ let x = r{hashes}\"a\"{hashes}; }}\n"), $"raw string {count}");
        }
        foreach (var length in (int[])[16, 17, 300])
        {
            var delimiter = new string('d', length);
            Assert.True(await ReadsAsync("cpp", $"auto x = R\"{delimiter}(a){delimiter}\";\n"), $"raw string {length}");
        }
    }

    private const string ScannerStateLimit = "ScannerState";

    /// <summary>The limit of the refusal, or null when the file was read.</summary>
    private static async Task<string?> RefusedLimitAsync(string kind, string text)
    {
        try
        {
            await AnalyzerTests.AnalyzeAsync(kind, text);
            return null;
        }
        catch (SourceReadException exception)
        {
            Assert.Equal(EngineMessageCodes.DocumentTooComplex, ((IEngineMessageException)exception).ErrorCode);
            Assert.Equal(kind, exception.EngineMessage.Args["Format"]);
            return exception.EngineMessage.Args["Limit"];
        }
    }

    /// <summary>
    /// Files whose scanner state has a known size. Python: 1 byte, 1 for the number of open strings (at most 255 are kept), 1 per open string,
    /// 2 per level of indentation, while fewer than 1,024 bytes are written. Ruby: 1 byte, 5 per open string, 1, 4 and the name per open heredoc.
    /// </summary>
    private static string ScannerStateFile(string shape) => shape switch
    {
        "a string in 511 levels" => PythonLevels(511, "x = \"s\""),
        "a string in 510 levels" => PythonLevels(510, "x = \"s\""),
        "a nested string in 511 levels" => PythonLevels(511, "x = f\"{\"s\"}\""),
        "511 levels" => PythonLevels(511, "x = 1"),
        "600 levels" => PythonLevels(600, "x = 1"),
        "255 open strings in 384 levels" => PythonLevels(384, "x = " + string.Concat(Enumerable.Repeat("f\"{", 255))),
        "255 open strings in 383 levels" => PythonLevels(383, "x = " + string.Concat(Enumerable.Repeat("f\"{", 255))),
        "five heredocs of 1,025 bytes" => RubyHeredocsAtOnce(203),
        "five heredocs of 1,024 bytes" => RubyHeredocsAtOnce(202),
        "a heredoc behind 203 open strings" => "x = " + string.Concat(Enumerable.Repeat("\"#{", 203)) + "<<ABCD\n",
        "a shorter heredoc behind 203 open strings" => "x = " + string.Concat(Enumerable.Repeat("\"#{", 203)) + "<<ABC\n",
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    /// <summary>Blocks in blocks, one space deeper each, and a line in the deepest.</summary>
    private static string PythonLevels(int levels, string line) =>
        string.Concat(Enumerable.Range(0, levels).Select(level => new string(' ', level) + "if 1:\n")) + new string(' ', levels) + line + "\n";

    /// <summary>Five heredocs opened in one call: four names of 200 characters and one of <paramref name="last"/>.</summary>
    private static string RubyHeredocsAtOnce(int last)
    {
        string[] names = [.. Enumerable.Range(0, 4).Select(i => new string((char)('A' + i), 200)), new string('E', last)];
        return "f(" + string.Join(", ", names.Select(name => "<<" + name)) + ")\n" + string.Concat(names.Select(name => "x\n" + name + "\n"));
    }

    [Fact]
    public async Task The_native_parser_is_stopped_when_it_needs_too_much_memory()
    {
        // Every "<" may begin type arguments or compare, and the parser follows both readings.
        var text = "x=" + string.Concat(Enumerable.Repeat("a<b,", Deep));
        Assert.False(await ReadsAsync("typescript", text, new CodeAnalyzerOptions { MaxParserMemoryBytes = 128 * 1024 * 1024 }));
        Assert.True(await ReadsAsync("typescript", "const a = 1;"));
    }

    [Theory]
    [InlineData("csharp", "class C { }\n")]
    [InlineData("sql", "SELECT 1;\n")]
    [InlineData("dart", "int a = 1;\n")]
    [InlineData("json", "1\n")]
    [InlineData("msbuild", "<a/>\n")]
    [InlineData("toml", "a = 1\n")]
    [InlineData("mermaid", "graph TD\n")]
    [InlineData("python", "a = 1\n")]
    public async Task Every_analyzer_stops_when_it_is_told_to(string kind, string line) =>
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => AnalyzerTests.AnalyzeAsync(kind, line, cancellationToken: new CancellationToken(canceled: true)));

    [Fact]
    public async Task A_running_native_parse_stops_soon()
    {
        using var source = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var text = "x=" + string.Concat(Enumerable.Repeat("a<b,", Deep));
        var time = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => AnalyzerTests.AnalyzeAsync("typescript", text, new CodeAnalyzerOptions { MaxParserMemoryBytes = 1L << 40 }, source.Token));
        Assert.InRange(time.Elapsed.TotalSeconds, 0, 10);
    }

    [Fact]
    public async Task Random_damage_never_hangs_or_crashes()
    {
        (string Kind, string Text)[] files =
        [
            ("csharp", "namespace A { class B<T> { int M(int a) => $\"{a}\".Length; #if X\n #endif\n } }"),
            ("sql", "CREATE TABLE [a] (b int); -- c\nCREATE PROC d AS /* e */ SELECT 'f'\nGO"),
            ("dart", "class A { int f(a) => '${a}'; B.c() : d = {}; }"),
            ("mermaid", "---\ntitle: a\n---\nclassDiagram\nclass B {\n}\n"),
            ("json", "{\"a\":{\"b\":[1,\"\\u0041\"]}}"),
            ("maven", "<?xml version=\"1.0\"?><p><a>b</a><c d=\"e\"/></p>"),
            ("toml", "[a]\nb = \"\"\"c\"\"\"\n[[d]]"),
            .. new[] { "typescript", "python", "java", "go", "rust", "php", "ruby", "cpp" }.Select(kind => (kind, "class A { <b> def f(a): `${c}` } /* d */ <<E \"#{f}\" 'g'")),
        ];
        const string Damage = "{}()[]<>\"'`$#/*\\\n\0\uD800=;a";
        var random = new Random(7);
        foreach (var (kind, text) in files)
        {
            for (var round = 0; round < 200; round++)
            {
                var characters = text.ToCharArray();
                for (var change = 0; change <= round % 4; change++)
                {
                    characters[random.Next(characters.Length)] = Damage[random.Next(Damage.Length)];
                }
                Assert.True(await ReadsAsync(kind, new string(characters, 0, random.Next(characters.Length + 1))));
            }
        }
    }
}
