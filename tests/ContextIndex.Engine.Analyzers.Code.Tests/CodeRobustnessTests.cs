// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Analyzers.Code.Tests;

/// <summary>
/// Files that are no code, for every language of the package. The grammars of TreeSitter are native code in the process of the host: a crash
/// there ends the test process, so that the whole run fails.
/// </summary>
[Collection(nameof(Robustness))]
public sealed class CodeRobustnessTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(120);

    /// <summary>Pieces that open, close and nest what the hand-written scanners of the grammars keep state for.</summary>
    private static readonly string[] Pieces =
    [
        "(", ")", "[", "]", "{", "}", "<", ">", "\"", "'", "`", "\\", "\n", "\r", "\t", " ", "    ", ";", ":", ",", ".", "=", "#", "$", "@", "!", "?", "%", "&", "|", "~", "^",
        "/*", "*/", "//", "/", "<!--", "-->", "\"\"\"", "'''", "${", "#{", "$\"{", "f'{", "f\"\"\"{", "r#\"", "\"#", "r###\"", "R\"x(", ")x\"", "R\"(", "<<EOF", "<<~'A'", "<<-\"B\"", "\nEOF\n", "\nA\n",
        "<<<EOT\n", "<<<'N'\n", "\nEOT;\n", "\nN;\n", "%w(", "%q{", "%Q[", "%(", "%i<", "?>", "<?php", "__END__\n", "=begin\n", "\n=end\n", "=>", "->", "::", "..", "...", "&&", "||", "??", "?.",
        "if ", "else ", "end\n", "do ", "def ", "class A", "function f", "fn f", "func f", "struct S", "enum E", "namespace N", "module M", "impl ", "trait T", "interface I", "type T",
        "#if A\n", "#else\n", "#endif\n", "#define X ", "\\\n", "template<", "operator", "async ", "await ", "yield ", "return ", "import ", "export ", "from ", "let ", "var ", "const ", "=/", "/g", "0x", "1e", "1_", "\0", "\u0001", "\uFEFF", "\u2028", "\u00A0",
        "\uD83D\uDE00", "\uD800", "\uDC00", "ä", "ع", "́", "a", "Z", "_", "0",
    ];

    public static TheoryData<string> Kinds => [.. CodeAnalyzers.Default.SelectMany(analyzer => analyzer.Formats).Select(format => format.Kind)];

    private static async Task<AnalyzedDocument> ReadAsync(string kind, SourceContent source, CancellationToken cancellationToken)
    {
        var analyzer = CodeAnalyzers.Default.Single(a => a.Formats.Any(format => format.Kind == kind));
        await using var content = source;
        return await analyzer.AnalyzeAsync(kind, content, cancellationToken);
    }

    private static bool IsRefusal(Exception exception) =>
        exception is SourceReadException refusal && refusal.EngineMessage.Code is EngineMessageCodes.DocumentTooComplex or EngineMessageCodes.DocumentTimeout;

    private static string Valid(string kind) => kind switch
    {
        "json" => "{\"name\":\"a\",\"b\":{\"c\":[1,2,\"\\u0041\"]}}",
        "msbuild" or "maven" => "<project><groupId>a</groupId><artifactId>b</artifactId><build name=\"x\"><a/></build></project>",
        "solution" => "Project(\"{A}\") = \"N\", \"p\", \"{B}\"\nEndProject\nGlobal\n\tGlobalSection(S) = preSolution\n\tEndGlobalSection\nEndGlobal\n",
        "toml" or "ini" => "[a]\nb = \"c\"\n[[d]]\n",
        "sql" => "CREATE OR REPLACE FUNCTION a.b() AS $$ SELECT 'x' $$;\nCREATE INDEX i ON \"t\" (c);\n",
        "mermaid" => "---\ntitle: T\n---\nflowchart TD\nsubgraph a [B]\nx-->y\nend\n",
        "python" => "@d\nclass A:\n    def f(self, x=f'{1}'):\n        '''doc'''\n        return x\n",
        "ruby" => "module M\n  class A\n    def f(x)\n      y = <<~EOF\n        #{x}\n      EOF\n    end\n  end\nend\n",
        "php" => "<?php\nnamespace N;\nclass A { function f($x) { return <<<EOT\n$x\nEOT;\n } }\n",
        "cpp" => "namespace n { template<class T> class A { void f(int x) { auto s = R\"x(a)x\"; } }; }\n",
        "rust" => "mod m { impl<T> A for B<T> { fn f(x: &'a str) { let s = r#\"a\"#; } } }\n",
        _ => "package p;\nclass A { int f(String x) { return 1; } }\nfunction g(a) { return `x${a}`; }\n",
    };

    [Theory]
    [MemberData(nameof(Kinds))]
    public Task Damaged_files_are_read_or_refused_with_a_code(string kind) => HostileInput.ReadAllAsync(
        $"code {kind}, damaged", HostileInput.Damaged(Encoding.UTF8.GetBytes(Valid(kind)), HostileInput.Rounds(200)),
        (bytes, token) => ReadAsync(kind, SourceContent.FromStream(new MemoryStream(bytes)), token), IsRefusal, Limit);

    /// <summary>As text, so that characters arrive that no decoder would give: NUL and halves of surrogate pairs.</summary>
    [Theory]
    [MemberData(nameof(Kinds))]
    public Task Pieces_of_code_in_any_order_are_read_or_refused_with_a_code(string kind) => HostileInput.ReadAllAsync(
        $"code {kind}, random pieces",
        Enumerable.Range(0, HostileInput.Rounds(60)).Select(seed => ($"seed {seed}", BitConverter.GetBytes(seed))),
        (bytes, token) =>
        {
            var seed = BitConverter.ToInt32(bytes);
            var start = kind == "php" && seed % 2 == 0 ? "<?php " : "";
            return ReadAsync(kind, SourceContent.FromText(start + HostileInput.Soup(Pieces, seed % 10 == 0 ? 50_000 : 3_000, seed)), token);
        },
        IsRefusal, Limit);

    /// <summary>Names and states longer than the buffers of the native scanners.</summary>
    [Theory]
    [InlineData("ruby", "heredocs")]
    [InlineData("ruby", "a heredoc with a long name")]
    [InlineData("php", "a heredoc with a long name")]
    [InlineData("cpp", "a raw string with a long delimiter")]
    [InlineData("rust", "a raw string with many signs")]
    [InlineData("python", "deep indentation")]
    [InlineData("python", "strings inside each other")]
    [InlineData("javascript", "templates inside each other")]
    public async Task Long_names_do_not_overflow_the_scanners(string kind, string shape)
    {
        foreach (var length in (int[])[200, 254, 255, 256, 257, 1000, 1023, 1024, 1025, 5000, 65_535, 65_536, 70_000])
        {
            var name = new string('A', length);
            var text = (kind, shape) switch
            {
                ("ruby", "heredocs") => "x = [" + string.Concat(Enumerable.Range(0, Math.Min(length, 5000)).Select(i => $"<<~E{i}, ")) + "]\na\nE0\n",
                ("ruby", _) => $"x = <<~{name}\na #{{<<~{name}B}}\n{name}B\n{name}\n",
                ("php", _) => $"<?php $x = <<<{name}\na {{$b}}\n{name};\n",
                ("cpp", _) => $"auto x = R\"{name}(a){name}\";\n",
                ("rust", _) => $"let x = r{new string('#', length)}\"a\"{new string('#', length)};\n",
                ("python", "deep indentation") => string.Concat(Enumerable.Range(0, Math.Min(length, 1500)).Select(i => new string(' ', i) + "if x:\n")),
                ("python", _) => "x = " + HostileInput.Repeat("f'{", length * 3),
                _ => "x = " + HostileInput.Repeat("`${", length * 3),
            };
            var result = await HostileInput.MeasureAsync(
                $"code {kind}, {shape} ({length})", token => ReadAsync(kind, SourceContent.FromText(text), token), Limit);
            Assert.True(result.Failure is null || IsRefusal(result.Failure), result.Failure?.ToString());
        }
    }

    /// <summary>A file of the largest size in one line.</summary>
    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task One_line_as_long_as_the_largest_file_is_read(string kind)
    {
        foreach (var piece in (string[])["a", " ", "\"", "a,", "\\", "0", "\uFFFD"])
        {
            var text = HostileInput.Repeat(piece, 2 * 1024 * 1024 / Encoding.UTF8.GetByteCount(piece));
            var result = await HostileInput.MeasureAsync(
                $"code {kind}, one line of 2 MB of '{piece}'", token => ReadAsync(kind, SourceContent.FromText(text), token), Limit);
            Assert.True(result.Failure is null || IsRefusal(result.Failure), result.Failure?.ToString());
            Assert.InRange(result.PeakGrowthBytes, long.MinValue, 1500L << 20);
            Assert.InRange(result.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(60));
        }
    }

    /// <summary>The time limit of a run only works when the analyzer notices it, also inside the native parser.</summary>
    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task A_running_read_notices_its_cancellation(string kind)
    {
        var text = HostileInput.Soup([.. Pieces.Where(piece => piece is not ("\0" or "\uD800" or "\uDC00")), Valid(kind)], 2_000_000, 3);
        var result = await HostileInput.MeasureAsync($"code {kind}, cancelled after 50 ms", async token =>
        {
            using var soon = CancellationTokenSource.CreateLinkedTokenSource(token);
            soon.CancelAfter(50);
            try
            {
                await ReadAsync(kind, SourceContent.FromText(text), soon.Token);
            }
            catch (Exception exception) when (IsRefusal(exception) || (exception is OperationCanceledException && !token.IsCancellationRequested))
            {
            }
        }, Limit);
        Assert.Null(result.Failure);
        Assert.InRange(result.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }
}
