// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using AngleSharp.Html.Parser.Tokens;

namespace ContextIndex.Engine.WebSearch;

/// <summary>The blocks of text of a page and where they stand. Elements are closed by simplified rules of HTML.</summary>
internal sealed class PageOutline
{
    /// <summary>Elements below this level are not tracked; their text belongs to the last tracked one.</summary>
    private const int MaxDepth = 512;

    /// <summary>The least text in code units an element must have to count as the content because of its name alone.</summary>
    private const int EnoughText = 200;

    /// <summary>The least characters outside links a block needs to count as a paragraph of text.</summary>
    private const int ProseCharacters = 80;

    private static readonly HashSet<string> Void =
        ["area", "base", "basefont", "bgsound", "br", "col", "embed", "frame", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr"];

    private static readonly HashSet<string> Invisible =
    [
        "script", "style", "noscript", "iframe", "noframes", "noembed", "template", "svg", "canvas", "object", "select", "button", "textarea",
        "datalist", "dialog", "audio", "video", "map", "progress", "meter",
    ];

    private static readonly HashSet<string> Containers =
        ["div", "section", "article", "main", "form", "center", "header", "footer", "nav", "aside"];

    private static readonly HashSet<string> TableParts = ["table", "thead", "tbody", "tfoot", "tr", "td", "th", "caption"];

    /// <summary>Elements that begin and end a block of text.</summary>
    private static readonly HashSet<string> Blocks =
    [
        .. Containers, "p", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "menu", "dl", "li", "dt", "dd", "pre", "xmp", "blockquote", "figure",
        "figcaption", "fieldset", "legend", "address", "details", "summary", "table", "tr", "caption",
    ];

    /// <summary>Elements an inline element cannot close.</summary>
    private static readonly HashSet<string> Barriers = [.. Blocks, .. TableParts, .. Invisible, "title"];

    private readonly List<Element> _open = [];

    /// <summary>How many elements of a name are open, so that most searches in <see cref="_open"/> are not needed.</summary>
    private readonly Dictionary<string, int> _openNames = new(StringComparer.Ordinal);

    private readonly List<Block> _blocks = [];
    private readonly List<int> _containerParents = [0];
    private readonly StringBuilder _current = new();
    private readonly StringBuilder _title = new();
    private int _untracked;
    private int _linkCharacters;
    private int _heading;
    private bool _hasTitle;
    private bool _isItem;
    private bool _isListItem;

    [Flags]
    private enum Place
    {
        None = 0,
        Hidden = 1,
        Link = 2,
        Preformatted = 4,
        Title = 8,
        Boilerplate = 16,
        Main = 32,
        Article = 64,
        Content = Main | Article,
        Region = Boilerplate | Main | Article,
    }

    /// <summary>The first title of the page, else its first heading.</summary>
    public string Title => _title.Length > 0 ? _title.ToString() : _blocks.Find(block => block.IsHeading)?.Text.TrimStart('#') ?? "";

    private Place Here => _open.Count == 0 ? Place.None : _open[^1].Place;

    private int Container => _open.Count == 0 ? 0 : _open[^1].Container;

    public void Start(HtmlTagToken tag)
    {
        var name = tag.Name;
        if (name is "html" or "body" or "head")
        {
            Flush();
            return;
        }
        CloseImplied(name);
        if (Blocks.Contains(name) || name == "hr")
        {
            Flush();
        }
        if (name == "br")
        {
            Append("\n");
        }
        else if (name is "td" or "th" && _current.Length > 0)
        {
            Append(" | ");
        }
        if (Void.Contains(name) || (tag.IsSelfClosing && (name == "svg" || IsOpen("svg"))))
        {
            return;
        }
        if (_open.Count >= MaxDepth)
        {
            _untracked++;
            return;
        }

        var around = Here;
        var place = around | PlaceOf(name, tag, around);
        if ((place & Place.Region) != (around & Place.Region))
        {
            Flush();
        }
        var container = Container;
        if (Containers.Contains(name))
        {
            _containerParents.Add(container);
            container = _containerParents.Count - 1;
        }
        _open.Add(new Element(name, place, container));
        _openNames[name] = _openNames.GetValueOrDefault(name) + 1;
        if (place.HasFlag(Place.Hidden))
        {
            return;
        }
        if (name is ['h', >= '1' and <= '6'])
        {
            _heading = name[1] - '0';
        }
        else if (name is "li" or "dt" or "dd" or "tr")
        {
            _isItem = true;
            _isListItem = name == "li";
        }
    }

    public void End(string name)
    {
        if (name is "html" or "body" or "head" || Void.Contains(name))
        {
            return;
        }
        if (_untracked > 0)
        {
            _untracked--;
            return;
        }
        if (!IsOpen(name))
        {
            return;
        }
        // An inline element does not close the block around it, and only a part of a table closes the cell around it.
        var barriers = name == "table" ? [] : TableParts.Contains(name) ? ["table"] : Barriers.Contains(name) ? TableParts : Barriers;
        for (var i = _open.Count - 1; i >= 0; i--)
        {
            if (_open[i].Name == name)
            {
                CloseFrom(i);
                return;
            }
            if (barriers.Contains(_open[i].Name))
            {
                return;
            }
        }
    }

    public void Text(string data)
    {
        if (!Here.HasFlag(Place.Title))
        {
            Append(data);
        }
        else if (!_hasTitle && !Here.HasFlag(Place.Hidden))
        {
            // Pictures inside the page have titles too; the first one is the page's.
            _title.Append(data);
        }
    }

    /// <summary>The text of the blocks that are most likely the content, at most <paramref name="maxCharacters"/> code units.</summary>
    public (string Text, bool IsComplete) MainText(int maxCharacters)
    {
        Flush();
        var result = new StringBuilder();
        var previousIsItem = false;
        foreach (var block in Content())
        {
            if (result.Length > 0)
            {
                result.Append(previousIsItem && block.IsItem ? "\n" : "\n\n");
            }
            previousIsItem = block.IsItem;
            result.Append(block.Text);
            if (result.Length > maxCharacters)
            {
                return (WebText.Cut(result.ToString(), maxCharacters), false);
            }
        }
        return (result.ToString(), true);
    }

    private static Place PlaceOf(string name, HtmlTagToken tag, Place around)
    {
        var place = name switch
        {
            "a" => Place.Link,
            "pre" or "xmp" => Place.Preformatted,
            "title" => Place.Title,
            "main" => Place.Main,
            "article" => Place.Article,
            // The header of a page is not content, the one of an article is.
            "header" when (around & Place.Content) != 0 => Place.None,
            "nav" or "footer" or "aside" or "header" => Place.Boilerplate,
            _ when Invisible.Contains(name) => Place.Hidden,
            _ => Place.None,
        };
        foreach (var attribute in tag.Attributes)
        {
            place |= attribute.Name switch
            {
                "hidden" => Place.Hidden,
                "aria-hidden" when attribute.Value == "true" => Place.Hidden,
                "style" when Hides(attribute.Value) => Place.Hidden,
                "role" => attribute.Value switch
                {
                    "main" => Place.Main,
                    "article" => Place.Article,
                    "navigation" or "banner" or "contentinfo" or "complementary" or "search" => Place.Boilerplate,
                    _ => Place.None,
                },
                _ => Place.None,
            };
        }
        return place;
    }

    private static bool Hides(string style)
    {
        var compact = string.Concat(style.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return compact.Contains("display:none", StringComparison.OrdinalIgnoreCase)
            || compact.Contains("visibility:hidden", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The start of some elements ends an open one.</summary>
    private void CloseImplied(string name)
    {
        switch (name)
        {
            case "li":
                CloseNearest("li", until => until is "ul" or "ol" or "menu" or "table");
                break;
            case "dt" or "dd":
                CloseNearest("dt", until => until is "dd" or "dl" or "table");
                CloseNearest("dd", until => until is "dl" or "table");
                break;
            case "td" or "th":
                CloseNearest("td", until => until is "th" or "tr" or "table");
                CloseNearest("th", until => until is "tr" or "table");
                break;
            case "tr":
                CloseNearest("tr", until => until is "table");
                break;
            case "a":
                CloseNearest("a", TableParts.Contains);
                break;
        }
        if (Blocks.Contains(name))
        {
            CloseNearest("p", TableParts.Contains);
        }
    }

    private void CloseNearest(string name, Predicate<string> until)
    {
        if (!IsOpen(name))
        {
            return;
        }
        for (var i = _open.Count - 1; i >= 0; i--)
        {
            if (_open[i].Name == name)
            {
                CloseFrom(i);
                return;
            }
            if (until(_open[i].Name))
            {
                return;
            }
        }
    }

    private bool IsOpen(string name) => _openNames.GetValueOrDefault(name) > 0;

    private void CloseFrom(int index)
    {
        var (name, inside) = (_open[index].Name, Here);
        var outside = index == 0 ? Place.None : _open[index - 1].Place;
        if (Blocks.Contains(name) || (outside & Place.Region) != (inside & Place.Region))
        {
            Flush();
        }
        _hasTitle |= name == "title" && _title.Length > 0;
        // An empty item or heading does not mark the text after it.
        if (name is "li" or "dt" or "dd" or "tr")
        {
            _isItem = false;
            _isListItem = false;
        }
        else if (name is ['h', >= '1' and <= '6'])
        {
            _heading = 0;
        }
        for (var i = index; i < _open.Count; i++)
        {
            _openNames[_open[i].Name]--;
        }
        _open.RemoveRange(index, _open.Count - index);
    }

    private void Append(string data)
    {
        if (Here.HasFlag(Place.Hidden))
        {
            return;
        }
        var before = _current.Length;
        if (Here.HasFlag(Place.Preformatted))
        {
            _current.Append(data);
        }
        else
        {
            var isAfterSpace = _current.Length == 0 || char.IsWhiteSpace(_current[^1]);
            foreach (var c in data)
            {
                var isSpace = char.IsWhiteSpace(c);
                if (!isSpace || !isAfterSpace)
                {
                    _current.Append(isSpace ? ' ' : c);
                }
                isAfterSpace = isSpace;
            }
        }
        if (Here.HasFlag(Place.Link))
        {
            _linkCharacters += _current.Length - before;
        }
    }

    private void Flush()
    {
        // Nothing to write: an item or a heading keeps waiting for its text.
        if (_current.Length == 0)
        {
            return;
        }
        var raw = _current.ToString();
        var (heading, linkCharacters) = (_heading, _linkCharacters);
        _current.Clear();
        _heading = 0;
        _linkCharacters = 0;
        // A row of empty cells has only separators.
        if (raw.AsSpan().Trim(" |\r\n\t").IsEmpty)
        {
            return;
        }
        var text = WebText.RemoveHidden(Here.HasFlag(Place.Preformatted) ? raw.Trim('\r', '\n').TrimEnd() : raw.Trim());
        if (text.Length == 0)
        {
            return;
        }
        var prefix = heading > 0 ? new string('#', heading) + " " : _isItem && _isListItem ? "- " : "";
        _blocks.Add(new Block(prefix + text, Math.Max(0, text.Length - linkCharacters), Container, Here, _isItem, heading > 0));
        _isItem = false;
        _isListItem = false;
    }

    private List<Block> Content()
    {
        var candidates = _blocks.FindAll(block => !block.Place.HasFlag(Place.Boilerplate));
        if (candidates.Count == 0)
        {
            return _blocks;
        }
        foreach (var named in new[] { Place.Main, Place.Article })
        {
            var content = candidates.FindAll(block => block.Place.HasFlag(named));
            var length = content.Sum(block => (long)block.Text.Length);
            if (length >= EnoughText || (length > 0 && length * 2 >= candidates.Sum(block => (long)block.Text.Length)))
            {
                return WithoutLeadingLinks(content);
            }
        }

        // Without a name the content is the smallest container with two thirds of the text outside links.
        var own = new long[_containerParents.Count];
        foreach (var block in candidates)
        {
            own[block.Container] += block.OwnCharacters;
        }
        // A container has a higher number than the one around it. Containers with two thirds each lie inside each other.
        for (var i = own.Length - 1; i > 0; i--)
        {
            own[_containerParents[i]] += own[i];
        }
        var best = own[0] == 0 ? 0 : Array.FindLastIndex(own, length => length * 3 >= own[0] * 2);
        return WithoutLeadingLinks(candidates.FindAll(block => IsInside(block.Container, best)));
    }

    /// <summary>
    /// Menus of links (the languages of an encyclopedia article, the tabs above it) stand between the title and the text of a page.
    /// The blocks that are mostly links and come before the first paragraph of real text are left out; headings stay. A page without
    /// any paragraph of text, such as an index of links, is kept as it is.
    /// </summary>
    private static List<Block> WithoutLeadingLinks(List<Block> content)
    {
        var first = content.FindIndex(block => block.OwnCharacters >= ProseCharacters && block.OwnCharacters * 2 >= block.Text.Length);
        return first <= 0
            ? content
            : [.. content.Where((block, index) => index >= first || block.IsHeading || block.OwnCharacters * 2 >= block.Text.Length)];
    }

    private bool IsInside(int container, int outer)
    {
        while (container > outer)
        {
            container = _containerParents[container];
        }
        return container == outer;
    }

    private readonly record struct Element(string Name, Place Place, int Container);

    /// <summary>A block of text; the own characters are those outside links.</summary>
    private sealed record Block(string Text, int OwnCharacters, int Container, Place Place, bool IsItem, bool IsHeading);
}
