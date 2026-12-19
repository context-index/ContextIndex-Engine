// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Analyzers.Code.Tests;

/// <summary>The structure each analyzer finds.</summary>
public sealed class AnalyzerTests
{
    internal static async Task<AnalyzedDocument> AnalyzeAsync(
        string kind, string text, CodeAnalyzerOptions? options = null, CancellationToken? cancellationToken = null)
    {
        var analyzer = CodeAnalyzers.Create(options).Single(a => a.Formats.Any(format => format.Kind == kind));
        await using var content = SourceContent.FromStream(new MemoryStream(Encoding.UTF8.GetBytes(text)));
        return await analyzer.AnalyzeAsync(kind, content, cancellationToken ?? TestContext.Current.CancellationToken);
    }

    /// <summary>The title, and the headings as "line:level:title".</summary>
    private static async Task StructureAsync(string kind, string text, string? title, params string[] headings)
    {
        text = text.ReplaceLineEndings("\n");
        var document = await AnalyzeAsync(kind, text);
        Assert.Equal(text, document.Text);
        Assert.True(document.HasSourceLines);
        Assert.Equal(headings, document.Headings.Select(heading => $"{heading.Line}:{heading.Level}:{heading.Title}"));
        Assert.Equal(title, document.Title);
        // The same file with the line ends of Windows has the same structure.
        var windows = await AnalyzeAsync(kind, text.Replace("\n", "\r\n", StringComparison.Ordinal));
        Assert.Equal(document.Headings, windows.Headings);
        Assert.Equal(text, windows.Text);
    }

    [Fact]
    public Task CSharp_namespaces_types_and_members_start_with_their_comments() => StructureAsync(
        "csharp", """
        using System;

        namespace Shop.Orders;

        /// <summary>An order.</summary>
        [Serializable]
        public sealed class Order<T> : IOrder
        {
            private int _a, _b;

            // Creates one.
            public Order(int id, string name) { }

            /// <summary>Adds.</summary>
            public Task<int> AddAsync<U>(U item, CancellationToken ct = default)
            {
                int Local() => 1;
                return Local();
            }
            void IOrder.Close() { }
            public int Count { get; set; }
            public int this[int i] => i;
            public static Order<T> operator +(Order<T> a, int b) => a;
            public static implicit operator int(Order<T> a) => 1;
            public enum State { Open, Closed }
        }

        public record struct Point(int X, int Y);
        public delegate void Changed(object sender);
        """,
        "Order",
        "3:1:namespace Shop.Orders", "5:2:class Order<T>", "9:3:_a, _b", "11:3:Order(int, string)", "14:3:AddAsync<U>(U, CancellationToken)",
        "20:3:IOrder.Close()", "21:3:Count", "22:3:this[int]", "23:3:operator +(Order<T>, int)", "24:3:implicit operator int(Order<T>)",
        "25:3:enum State", "28:2:record struct Point", "29:2:delegate Changed(object)");

    [Fact]
    public async Task CSharp_with_errors_or_as_a_script_is_read_as_far_as_possible()
    {
        await StructureAsync("csharp", "class A\n{\n    void M( {\n    }\n    void N() { }\n}\nclass", "A", "1:1:class A", "3:2:M()", "5:2:N()");
        await StructureAsync("csharp-script", "#r \"x\"\nvar a = 1;\nint F(int b) => b;\n", null, "2:1:a", "3:1:F(int)");
        await StructureAsync("csharp", "", null);
    }

    [Fact]
    public Task Sql_objects_of_several_dialects() => StructureAsync(
        "sql", """
        -- The orders.
        CREATE TABLE [dbo].[Order Items] (Id int, Note nvarchar(10) DEFAULT 'CREATE TABLE no');
        GO
        /* CREATE TABLE no /* nested */ CREATE TABLE no */
        CREATE OR ALTER PROCEDURE dbo.AddOrder @id int AS
        BEGIN
            CREATE TABLE #t (Id int);
        END
        GO
        create unique index if not exists ix_a on "public"."orders" (id);
        CREATE OR REPLACE FUNCTION total(a int) RETURNS int AS $body$
        CREATE TABLE no (id int);
        $body$ LANGUAGE sql;
        CREATE TABLE IF NOT EXISTS `shop`.`customers` (id int);
        ALTER TABLE customers ADD name text;
        SELECT 1; INSERT INTO t VALUES ('it''s');
        CREATE VIEW v AS SELECT 1;
        """,
        "dbo.Order Items",
        "1:1:table dbo.Order Items", "4:1:procedure dbo.AddOrder", "10:1:index ix_a on public.orders", "11:1:function total",
        "14:1:table shop.customers", "15:1:alter table customers", "17:1:view v");

    [Fact]
    public Task Dart_types_and_members() => StructureAsync(
        "dart", """
        import 'dart:io';

        /// A point.
        @immutable
        class Point<T> extends Shape with A {
          final int x = f({1: '}'});
          static const Point zero = Point(0);

          // Creates one.
          Point(this.x, {required int y}) : super(x) {
            print('${y.map((e) => "{$e}").join('}')}');
          }
          Point.origin() : this(0);
          factory Point.of(int a) => Point(a);

          @override
          int get area => x * x;
          Future<List<int>> load<U>(U a) async {
            void local() {}
          }
          @override
          bool operator ==(Object other) => true;
        }
        enum Color { red, green; int get v => 1; }
        mixin Walks on Animal { void walk() {} }
        extension Text on String { int twice() => 2; }
        typedef Compare = int Function(int a);
        void main() { /* } */ }
        """,
        "Point",
        "3:1:class Point", "6:2:x", "7:2:zero", "9:2:Point(this.x, {required int y})", "13:2:Point.origin()", "14:2:Point.of(int a)",
        "16:2:area", "18:2:load(U a)", "21:2:operator ==(Object other)", "24:1:enum Color", "25:1:mixin Walks", "26:1:extension Text",
        "27:1:typedef Compare", "28:1:main()");

    [Fact]
    public async Task Mermaid_diagrams()
    {
        await StructureAsync(
            "mermaid", "---\ntitle: \"Order flow\"\n---\n%% note\ngraph TD\n  A-->B\n  subgraph one [The first]\n    subgraph two\n    end\n  end\n  subgraph three\n  end\n",
            "Order flow", "5:1:flowchart: Order flow", "7:2:subgraph The first", "8:3:subgraph two", "11:2:subgraph three");
        await StructureAsync(
            "mermaid", "%%{init: {\n}}%%\nclassDiagram\n  class Order {\n    +int id\n  }\n  Order --> Item\n  namespace Shop {\n    class Item {\n    }\n  }\n",
            null, "3:1:classDiagram", "4:2:class Order", "8:2:namespace Shop", "9:3:class Item");
        await StructureAsync("mermaid", "gantt\n  title Plan\n  section Build\n  a: 1d\n  section Test\n", "Plan", "1:1:gantt", "3:2:Build", "5:2:Test");
        await StructureAsync("mermaid", "pie showData title Pets\n \"Dogs\" : 3\n", "Pets", "1:1:pie: Pets");
        await StructureAsync("mermaid", "", null);
    }

    [Fact]
    public async Task Project_files()
    {
        await StructureAsync(
            "msbuild", """
            <Project Sdk="Microsoft.NET.Sdk">
              <!-- note -->
              <PropertyGroup>
                <AssemblyName>Shop.Api</AssemblyName>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Dapper" />
              </ItemGroup>
              <Target Name="Copy" AfterTargets="Build"><Exec Command="x" /></Target>
              <Import Project="a.props" />
            </Project>
            """,
            "Shop.Api", "3:1:PropertyGroup AssemblyName", "6:1:ItemGroup PackageReference", "9:1:Target Copy", "10:1:Import a.props");
        await StructureAsync(
            "maven", """
            <?xml version="1.0"?>
            <project xmlns="http://maven.apache.org/POM/4.0.0">
              <parent><groupId>p</groupId><artifactId>parent</artifactId></parent>
              <groupId>org.shop</groupId>
              <artifactId>api</artifactId>
              <dependencies>
                <dependency><groupId>junit</groupId><artifactId>junit</artifactId></dependency>
              </dependencies>
            </project>
            """,
            "org.shop:api", "3:1:parent", "4:1:groupId", "5:1:artifactId", "6:1:dependencies");
        await StructureAsync(
            "solution", "\nMicrosoft Visual Studio Solution File\nProject(\"{F}\") = \"Api\", \"src\\Api.csproj\", \"{1}\"\nEndProject\nGlobal\n\tGlobalSection(SolutionProperties) = preSolution\n\tEndGlobalSection\nEndGlobal\n",
            null, "3:1:Project Api", "5:1:Global", "6:2:SolutionProperties");
        await StructureAsync("solution", "<Solution>\n  <Folder Name=\"/src/\">\n    <Project Path=\"a.csproj\" />\n  </Folder>\n</Solution>", null, "2:1:Folder /src/");
        await StructureAsync("msbuild", "<Project>\n  <ItemGroup>\n    <A />\n  </ItemGroup>\n<<<<<<< HEAD\n", null, "2:1:ItemGroup A");
    }

    [Fact]
    public async Task Manifests_in_json_toml_ini_and_go()
    {
        await StructureAsync(
            "json", """
            {
              // comments are allowed
              "name": "shop",
              "scripts": {
                "build": "tsc",
                "nested": { "a": 1 }
              },
              "files": ["a", { "b": [1] }],
            }
            """,
            "shop", "3:1:name", "4:1:scripts", "6:2:nested", "8:1:files");
        await StructureAsync("json", "{\"a\":1}\n{\"b\":2}\n", null, "1:1:a");
        await StructureAsync("json", "[1, {\"a\": {}}]", null);
        await StructureAsync(
            "toml", "# The package.\n[package]\nname = \"shop\"\ntext = \"\"\"\n[no]\n\"\"\"\nlist = [\n  [1, 2],\n  [3],\n]\n\n[dependencies.serde] # x\nversion = \"1\"\n[[bin]]\n",
            "shop", "1:1:package", "12:2:dependencies.serde", "14:1:bin");
        await StructureAsync("ini", "a=1\n[core]\nb=2\n; note\n[remote \"origin\"]\n", null, "2:1:core", "4:1:remote \"origin\"");
        await StructureAsync("gomod", "module example.com/shop\n\ngo 1.24\n\nrequire (\n\ta v1\n)\n", "example.com/shop", "1:1:module example.com/shop", "5:1:require");
    }

    [Fact]
    public async Task TypeScript_and_JavaScript()
    {
        await StructureAsync(
            "typescript", """
            import a from 'a';
            /** A shop. */
            @Injectable()
            export class Shop<T> extends Base {
              private items: T[] = [];
              constructor(private readonly http: Http) { super(); }
              // Loads.
              async load(id: number): Promise<T> { function local() {} return x; }
            }
            export interface Order { id: number; total(a: number): number }
            export type Id = string;
            export enum Color { Red }
            namespace Tools { export function help(): void {} }
            export const add = (a: number, b: number) => a + b;
            const limit = 5;
            """,
            "Shop",
            "2:1:class Shop", "5:2:items", "6:2:constructor(private readonly http: Http)", "7:2:load(id: number)", "10:1:interface Order",
            "11:1:type Id", "12:1:enum Color", "13:1:namespace Tools", "14:1:add(a: number, b: number)");
        // JSX needs the second grammar.
        await StructureAsync("typescript", "export function App(p: Props) {\n  return <b>{p.a}</b>;\n}\n", null, "1:1:App(p: Props)");
        await StructureAsync("javascript", "class A {\n  run() {}\n}\nfunction* gen(a) {}\nconst f = function (x) {};\n", "A", "1:1:class A", "2:2:run()", "4:1:gen(a)", "5:1:f(x)");
    }

    [Fact]
    public async Task Python_Java_and_Go()
    {
        await StructureAsync(
            "python", "# A shop.\n@dataclass\nclass Shop(Base):\n    \"\"\"Doc.\"\"\"\n    @property\n    def total(self) -> int:\n        def local(): pass\n        return 1\n\nif True:\n    def main(a, *b): pass\n",
            "Shop", "1:1:class Shop", "5:2:total(self)", "11:1:main(a, *b)");
        await StructureAsync(
            "java", "package org.shop;\n\n/** An order. */\n@Entity\npublic class Order<T> {\n    Order(int id) {}\n    @Override\n    public <U> int add(U a) { return 1; }\n    enum State { OPEN; int v() { return 1; } }\n}\nrecord Point(int x) {}\n",
            "Order", "1:1:package org.shop", "3:2:class Order", "6:3:Order(int id)", "7:3:add(U a)", "9:3:enum State", "11:2:record Point(int x)");
        await StructureAsync(
            "go", "package shop\n\n// Order is one.\ntype Order[T any] struct{ ID int }\n\nfunc (o *Order[T]) Add(x int) error { return nil }\nfunc New() *Order { return nil }\ntype (\n\tA int\n\tB int\n)\n",
            "Order", "1:1:package shop", "3:2:type Order", "6:2:Order.Add(x int)", "7:2:New()", "8:2:type A", "10:2:type B");
    }

    [Fact]
    public async Task Rust_Php_and_Ruby()
    {
        await StructureAsync(
            "rust", "/// A shop.\n#[derive(Debug)]\npub struct Shop { id: u32 }\nimpl Display for Shop {\n    fn fmt(&self, f: &mut F) -> R { ok() }\n}\nmod tools {\n    pub trait Run { fn run(&self); }\n}\nmacro_rules! m { () => {} }\n",
            "Shop", "1:1:struct Shop", "4:1:impl Display for Shop", "5:2:fmt(&self, f: &mut F)", "7:1:mod tools", "8:2:trait Run", "10:1:macro m");
        await StructureAsync(
            "php", "<?php\nnamespace App\\Shop;\n\n/** An order. */\nfinal class Order {\n    public function add(int $a): int { return 1; }\n}\nfunction help() {}\n",
            "Order", "2:1:namespace App\\Shop", "4:2:class Order", "6:3:add(int $a)", "8:2:help()");
        await StructureAsync(
            "ruby", "module Shop\n  # An order.\n  class Order < Base\n    def add(a, b = 1)\n    end\n    def self.all; end\n  end\nend\n",
            "Order", "1:1:module Shop", "2:2:class Order", "4:3:add(a, b = 1)", "6:3:self.all");
    }

    [Fact]
    public async Task C_and_Cpp()
    {
        await StructureAsync(
            "c", "#include <a.h>\n#ifdef X\n/* Adds. */\nint *add(int a, char *b);\n#endif\nstruct point { int x; };\nstruct point origin;\nstatic void\nrun(void)\n{\n    int x;\n}\n",
            "point", "3:1:add(int a, char *b)", "6:1:struct point", "8:1:run(void)");
        // A header with C++ in it needs the second grammar.
        const string Cpp = "namespace shop {\ntemplate <typename T>\nclass Order : public Base {\npublic:\n    explicit Order(int id);\n    int total() const { return 1; }\n};\n}\nint shop::Order::add(int a) { return a; }\nenum class Color { Red };\n";
        string[] headings = ["1:1:namespace shop", "2:2:class Order", "5:3:Order(int id)", "6:3:total()", "9:1:shop::Order::add(int a)", "10:1:enum Color"];
        await StructureAsync("cpp", Cpp, "Order", headings);
        await StructureAsync("c", Cpp, "Order", headings);
    }

    [Fact]
    public async Task Titles_and_levels_are_limited()
    {
        var nested = string.Concat(Enumerable.Range(0, 20).Select(i => $"class C{i} {{\n")) + new string('}', 20);
        Assert.Equal(Enumerable.Range(1, 8), (await AnalyzeAsync("csharp", nested)).Headings.Select(heading => heading.Level));
        var parameters = string.Join(", ", Enumerable.Range(0, 500).Select(i => $"a{i}: number"));
        Assert.Equal(300, Assert.Single((await AnalyzeAsync("typescript", $"function f({parameters}) {{}}")).Headings).Title.Length);
        // Only the outermost declaration of a line has a heading.
        Assert.Equal("class A", Assert.Single((await AnalyzeAsync("javascript", "class A { run() {} } class B {}")).Headings).Title);
    }
}
