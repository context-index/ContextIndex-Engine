// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

// Usage: doc-coverage [--list] [--markdown] [--root <repository>] [package names or folder names...]
var arguments = args.ToList();
var list = arguments.Remove("--list");
var markdown = arguments.Remove("--markdown");
var rootIndex = arguments.IndexOf("--root");
var root = Directory.GetCurrentDirectory();
if (rootIndex >= 0)
{
    root = arguments[rootIndex + 1];
    arguments.RemoveRange(rootIndex, 2);
}

var packages = Directory.GetDirectories(Path.Combine(root, "src"))
    .Where(folder => Directory.GetFiles(folder, "*.csproj").Length > 0)
    .Select(folder => Path.GetFileName(folder)!)
    .Where(name => arguments.Count == 0 || arguments.Any(a => name.EndsWith(a, StringComparison.OrdinalIgnoreCase)))
    .Order(StringComparer.Ordinal)
    .ToList();

var runtimeFolder = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
var references = Directory.GetFiles(runtimeFolder, "System*.dll").Concat(Directory.GetFiles(runtimeFolder, "Microsoft*.dll"))
    .Append(typeof(object).Assembly.Location)
    .Select(path => MetadataReference.CreateFromFile(path)).ToList();
var parseOptions = new CSharpParseOptions(LanguageVersion.Preview, DocumentationMode.Diagnose);

var rows = new List<Row>();
foreach (var package in packages)
{
    var folder = Path.Combine(root, "src", package);
    var trees = Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories)
        .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
        .Select(file => CSharpSyntaxTree.ParseText(File.ReadAllText(file), parseOptions, file))
        .ToList();
    var compilation = CSharpCompilation.Create(package, trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    var row = new Row(package);
    Visit(compilation.Assembly.GlobalNamespace, row, root);
    rows.Add(row);
}

if (list)
{
    foreach (var row in rows)
    {
        foreach (var missing in row.Missing)
        {
            Console.WriteLine($"{row.Package}: {missing}");
        }
    }
}

var table = new StringBuilder();
table.AppendLine("| Package | Public types | without summary | Public members | without summary | Summary coverage |");
table.AppendLine("|---|---|---|---|---|---|");
foreach (var row in rows)
{
    var total = row.Types + row.Members;
    var missing = row.TypesMissing + row.MembersMissing;
    var percent = total == 0 ? 100.0 : 100.0 * (total - missing) / total;
    table.AppendLine($"| `{row.Package}` | {row.Types} | {row.TypesMissing} | {row.Members} | {row.MembersMissing} | {percent:0.0} % |");
}
var allTotal = rows.Sum(r => r.Types + r.Members);
var allMissing = rows.Sum(r => r.TypesMissing + r.MembersMissing);
table.AppendLine($"| **all** | {rows.Sum(r => r.Types)} | {rows.Sum(r => r.TypesMissing)} | {rows.Sum(r => r.Members)} | {rows.Sum(r => r.MembersMissing)} | {(allTotal == 0 ? 100.0 : 100.0 * (allTotal - allMissing) / allTotal):0.0} % |");
Console.Write(table.ToString());
if (markdown)
{
    Console.WriteLine();
    Console.WriteLine("Members without parameter or return documentation (second measure, not required by the compiler):");
    foreach (var row in rows)
    {
        Console.WriteLine($"{row.Package}: {row.ParamGaps} method(s) with undocumented parameters, {row.ReturnGaps} with undocumented return value");
    }
}
return 0;

static bool IsVisible(ISymbol symbol)
{
    for (var current = symbol; current is not null and not INamespaceSymbol; current = current.ContainingSymbol)
    {
        if (current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal))
        {
            return false;
        }
    }
    return true;
}

static bool HasSummary(ISymbol symbol)
{
    var xml = symbol.GetDocumentationCommentXml(expandIncludes: false);
    if (string.IsNullOrWhiteSpace(xml))
    {
        return false;
    }
    try
    {
        var document = XDocument.Parse("<root>" + xml + "</root>");
        if (document.Descendants("inheritdoc").Any() || document.Descendants("include").Any())
        {
            return true;
        }
        return document.Descendants("summary").Any(summary => !string.IsNullOrWhiteSpace(summary.Value));
    }
    catch (System.Xml.XmlException)
    {
        return false;
    }
}

static bool PrimaryParameterDocumented(IPropertySymbol property)
{
    foreach (var reference in property.DeclaringSyntaxReferences)
    {
        if (reference.GetSyntax() is ParameterSyntax parameter)
        {
            var xml = property.ContainingType.GetDocumentationCommentXml(expandIncludes: false) ?? "";
            return xml.Contains($"<param name=\"{parameter.Identifier.Text}\"", StringComparison.Ordinal);
        }
    }
    return false;
}

static string Where(ISymbol symbol, string root)
{
    var location = symbol.Locations.FirstOrDefault(l => l.IsInSource);
    if (location is null)
    {
        return symbol.ToDisplayString();
    }
    var line = location.GetLineSpan();
    return $"{Path.GetRelativePath(root, line.Path).Replace('\\', '/')}:{line.StartLinePosition.Line + 1} {symbol.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)}";
}

static void Visit(INamespaceOrTypeSymbol container, Row row, string root)
{
    foreach (var member in container.GetMembers())
    {
        switch (member)
        {
            case INamespaceSymbol ns:
                Visit(ns, row, root);
                break;
            case INamedTypeSymbol type when !type.IsImplicitlyDeclared && IsVisible(type):
                row.Types++;
                if (!HasSummary(type))
                {
                    row.TypesMissing++;
                    row.Missing.Add("type " + Where(type, root));
                }
                foreach (var inner in type.GetMembers())
                {
                    if (inner is INamedTypeSymbol)
                    {
                        Visit(type, row, root);
                        break;
                    }
                }
                foreach (var inner in type.GetMembers())
                {
                    if (inner is INamedTypeSymbol || inner.IsImplicitlyDeclared || !IsVisible(inner))
                    {
                        continue;
                    }
                    if (inner is IMethodSymbol { MethodKind: MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove or MethodKind.StaticConstructor or MethodKind.Destructor })
                    {
                        continue;
                    }
                    if (inner is IMethodSymbol { Name: "Deconstruct" or "<Clone>$" or "PrintMembers" or "EqualityContract" } && inner.IsImplicitlyDeclared)
                    {
                        continue;
                    }
                    row.Members++;
                    var documented = HasSummary(inner) || (inner is IPropertySymbol property && PrimaryParameterDocumented(property));
                    if (!documented)
                    {
                        row.MembersMissing++;
                        row.Missing.Add("member " + Where(inner, root));
                    }
                    if (inner is IMethodSymbol method && method.Parameters.Length > 0)
                    {
                        var xml = method.GetDocumentationCommentXml(expandIncludes: false) ?? "";
                        if (!xml.Contains("<inheritdoc") && method.Parameters.Any(p => !xml.Contains($"<param name=\"{p.Name}\"", StringComparison.Ordinal)))
                        {
                            row.ParamGaps++;
                        }
                    }
                    if (inner is IMethodSymbol { ReturnsVoid: false, MethodKind: MethodKind.Ordinary } returning)
                    {
                        var xml = returning.GetDocumentationCommentXml(expandIncludes: false) ?? "";
                        if (!xml.Contains("<inheritdoc") && !xml.Contains("<returns>"))
                        {
                            row.ReturnGaps++;
                        }
                    }
                }
                break;
        }
    }
}

internal sealed class Row(string package)
{
    public string Package { get; } = package;
    public int Types { get; set; }
    public int TypesMissing { get; set; }
    public int Members { get; set; }
    public int MembersMissing { get; set; }
    public int ParamGaps { get; set; }
    public int ReturnGaps { get; set; }
    public List<string> Missing { get; } = [];
}
