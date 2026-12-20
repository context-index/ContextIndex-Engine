// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Xml;

namespace ContextIndex.Engine.Analyzers.Code;

/// <summary>
/// Project files of MSBuild, solutions and <c>pom.xml</c>: the children of the root element. The streaming reader of .NET needs no stack
/// for the nesting. DTDs are ignored and nothing is loaded; what stands behind an error has no headings.
/// </summary>
internal sealed class XmlManifestAnalyzer(CodeAnalyzerOptions options) : CodeAnalyzer("project", "1", options, "msbuild", "solution", "maven")
{
    private static readonly string[] NameAttributes = ["Name", "Label", "Project", "Path", "Include"];

    protected override void Read(string kind, string text, Outline outline, CancellationToken cancellationToken)
    {
        if (kind == "solution" && !text.AsSpan().TrimStart("\uFEFF \t\n").StartsWith("<"))
        {
            ReadSolution(outline, cancellationToken);
            return;
        }
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, IgnoreComments = true, IgnoreWhitespace = true };
        using var reader = XmlReader.Create(new StringReader(text.TrimStart('\uFEFF')), settings);
        var position = (IXmlLineInfo)reader;
        var section = "";
        var sectionLine = 0;
        var element = "";
        string? group = null, artifact = null, title = null;
        var count = 0;
        try
        {
            while (reader.Read())
            {
                if ((++count & 1023) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
                if (reader.NodeType == XmlNodeType.Element && reader.Depth == 1)
                {
                    AddSection("");
                    section = element = reader.LocalName;
                    sectionLine = position.LineNumber;
                    if (NameAttributes.Select(reader.GetAttribute).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) is { } name)
                    {
                        AddSection(name);
                    }
                }
                else if (reader.NodeType == XmlNodeType.Element && reader.Depth == 2)
                {
                    element = reader.LocalName;
                    // Says what a group contains: ItemGroup PackageReference.
                    AddSection(section.EndsWith("Group", StringComparison.Ordinal) ? element : "");
                }
                else if (reader.NodeType == XmlNodeType.Text && reader.Depth is 2 or 3)
                {
                    switch (element)
                    {
                        case "groupId" when kind == "maven" && reader.Depth == 2:
                            group ??= Outline.Clean(reader.Value);
                            break;
                        case "artifactId" when kind == "maven" && reader.Depth == 2:
                            artifact ??= Outline.Clean(reader.Value);
                            break;
                        case "PackageId" or "AssemblyName" when kind == "msbuild" && reader.Depth == 3 && !reader.Value.Contains('$'):
                            title ??= Outline.Clean(reader.Value);
                            break;
                    }
                }
            }
        }
        catch (XmlException)
        {
            // Not well-formed from here on: the rest stays without headings.
        }
        AddSection("");
        title ??= group is null || artifact is null ? artifact : $"{group}:{artifact}";
        outline.Title = string.IsNullOrEmpty(title) ? null : title;

        void AddSection(string name)
        {
            if (section.Length > 0)
            {
                outline.Add(sectionLine, 1, name.Length > 0 ? $"{section} {name}" : section);
                section = "";
            }
        }
    }

    /// <summary>The older text format: <c>Project("{type}") = "Name", "path", "{id}"</c>.</summary>
    private static void ReadSolution(Outline outline, CancellationToken cancellationToken)
    {
        for (var line = 1; line <= outline.LineCount; line++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = outline.Line(line);
            if (text.StartsWith("Project("))
            {
                var parts = text.ToString().Split('"', 7);
                outline.Add(line, 1, parts.Length > 3 ? "Project " + parts[3] : "Project");
            }
            else if (text.TrimEnd() is "Global")
            {
                outline.Add(line, 1, "Global");
            }
            else if (text.TrimStart().StartsWith("GlobalSection("))
            {
                var name = text.TrimStart()["GlobalSection(".Length..];
                var end = name.IndexOf(')');
                outline.Add(line, 2, end > 0 ? name[..end].ToString() : "GlobalSection");
            }
        }
    }
}
