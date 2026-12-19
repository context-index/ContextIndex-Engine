// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Xml;

namespace ContextIndex.Engine.Analyzers.Documents.Office;

/// <summary>
/// Reads one XML part of an Office file forward only. Elements are matched by their local name, so the transitional and the strict form
/// of the format read the same. Depth, names and the length of a single text or tag are limited: the XML reader would otherwise keep
/// each of them in memory.
/// </summary>
internal sealed class PartReader : IDisposable
{
    private const int MaxDepth = 256;
    private const int MaxNames = 20_000;

    private readonly XmlReader _xml;
    private readonly string _kind;

    public PartReader(Stream part, string kind, long maxCharacters, Action<int> charge, CancellationToken cancellationToken)
    {
        _kind = kind;
        // Office parts are UTF-8, or UTF-16 with a byte order mark.
        _xml = XmlReader.Create(
            new GuardedReader(new StreamReader(part), kind, charge, cancellationToken),
            new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                MaxCharactersInDocument = maxCharacters,
                NameTable = new LimitedNameTable(kind),
                CloseInput = true,
            });
    }

    /// <summary>The local name of the current start or end element.</summary>
    public string Name => _xml.LocalName;

    public bool IsStart => _xml.NodeType == XmlNodeType.Element;

    /// <summary>An end element, or a start element without content (which has no end element of its own).</summary>
    public bool IsEnd => _xml.NodeType == XmlNodeType.EndElement || IsEmpty;

    public bool IsEmpty => _xml.NodeType == XmlNodeType.Element && _xml.IsEmptyElement;

    /// <summary>The text of the current node, or null when it is none.</summary>
    public string? Text =>
        _xml.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace ? _xml.Value : null;

    public bool Read()
    {
        if (!_xml.Read())
        {
            return false;
        }
        return _xml.Depth <= MaxDepth ? true : throw Refusals.TooComplex(_kind, "Depth", MaxDepth);
    }

    /// <summary>Moves from a start element to its end.</summary>
    public void Skip()
    {
        if (_xml.IsEmptyElement)
        {
            return;
        }
        var depth = _xml.Depth;
        while (Read() && _xml.Depth > depth)
        {
        }
    }

    /// <summary>An attribute of the current element by its local name.</summary>
    public string? Attribute(string localName, bool withPrefix = false)
    {
        string? value = null;
        while (value is null && _xml.MoveToNextAttribute())
        {
            if (_xml.LocalName == localName && (!withPrefix || _xml.Prefix.Length > 0))
            {
                value = _xml.Value;
            }
        }
        _xml.MoveToElement();
        return value;
    }

    public void Dispose() => _xml.Dispose();

    /// <summary>The XML reader keeps every different name until the end.</summary>
    private sealed class LimitedNameTable(string kind) : NameTable
    {
        private int _names;

        public override string Add(char[] key, int start, int len) => Get(key, start, len) ?? Counted(base.Add(key, start, len));

        public override string Add(string key) => Get(key) ?? Counted(base.Add(key));

        private string Counted(string name) => ++_names <= MaxNames ? name : throw Refusals.TooComplex(kind, "Names", MaxNames);
    }

    /// <summary>
    /// Counts what is unpacked, stops when the time is over, and refuses a tag, text or CDATA section longer than any program writes.
    /// </summary>
    private sealed class GuardedReader(StreamReader inner, string kind, Action<int> charge, CancellationToken cancellationToken) : TextReader
    {
        private const int MaxRun = 2_000_000;

        private State _state;
        private long _run;

        private enum State
        {
            Markup,
            AfterLess,
            AfterExclamation,
            CData,
            CDataBracket,
            CDataTwoBrackets,
        }

        public override int Read(char[] buffer, int index, int count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = inner.Read(buffer, index, count);
            charge(read);
            Scan(buffer.AsSpan(index, read));
            return read;
        }

        public override int Read()
        {
            var one = new char[1];
            return Read(one, 0, 1) == 0 ? -1 : one[0];
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }
            base.Dispose(disposing);
        }

        private void Scan(ReadOnlySpan<char> text)
        {
            while (text.Length > 0)
            {
                var taken = 1;
                switch (_state)
                {
                    case State.Markup:
                        var less = text.IndexOf('<');
                        taken = less < 0 ? text.Length : less + 1;
                        if (less >= 0)
                        {
                            ThrowIfTooLong(taken);
                            _run = -taken;
                            _state = State.AfterLess;
                        }
                        break;
                    case State.CData:
                        var bracket = text.IndexOf(']');
                        taken = bracket < 0 ? text.Length : bracket + 1;
                        _state = bracket < 0 ? State.CData : State.CDataBracket;
                        break;
                    case State.AfterLess:
                        _state = text[0] == '!' ? State.AfterExclamation : State.Markup;
                        break;
                    case State.AfterExclamation:
                        _state = text[0] == '[' ? State.CData : State.Markup;
                        break;
                    case State.CDataBracket:
                        _state = text[0] == ']' ? State.CDataTwoBrackets : State.CData;
                        break;
                    case State.CDataTwoBrackets:
                        _state = text[0] switch
                        {
                            '>' => State.Markup,
                            ']' => State.CDataTwoBrackets,
                            _ => State.CData,
                        };
                        break;
                }
                ThrowIfTooLong(taken);
                _run += taken;
                text = text[taken..];
            }
        }

        private void ThrowIfTooLong(int more)
        {
            if (_run + more > MaxRun)
            {
                throw Refusals.TooComplex(kind, "TextLength", MaxRun);
            }
        }
    }
}
