// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;

namespace ContextIndex.Engine.Files;

/// <summary>
/// Matches patterns in the syntax of <c>.gitignore</c> (negation, folder-only patterns, anchoring, <c>*</c>, <c>?</c>, <c>**</c>, character
/// classes) against '/'-separated relative paths. Later patterns win. Invalid patterns are skipped and reported, they never fail a scan.
/// The patterns are matched without regular expressions: a strange folder can bring thousands of them, and each one costs at most the
/// length of the pattern times the length of the path. Not safe for use from several threads.
/// </summary>
internal sealed class IgnoreMatcher(bool ignoreCase)
{
    private const int MaxPatternLength = 1000;

    private readonly List<Rule> _rules = [];
    private readonly Dictionary<string, bool> _folders = new(StringComparer.Ordinal);

    /// <summary>How many patterns there are.</summary>
    public int Count => _rules.Count;

    /// <summary>Adds patterns and returns the 1-based numbers of the invalid ones.</summary>
    /// <param name="patterns">The lines of an ignore file.</param>
    /// <param name="baseFolder">The folder the patterns apply to ("" for the root).</param>
    public IReadOnlyList<int> Add(IEnumerable<string> patterns, string baseFolder = "")
    {
        var invalid = new List<int>();
        var line = 0;
        foreach (var pattern in patterns)
        {
            line++;
            try
            {
                if (Parse(pattern, baseFolder) is { } rule)
                {
                    _rules.Add(rule);
                }
            }
            catch (ArgumentException)
            {
                invalid.Add(line);
            }
        }
        _folders.Clear();
        return invalid;
    }

    /// <summary>Adds folders that are ignored at any depth, by their exact name (no wildcards).</summary>
    public void AddFolderNames(IEnumerable<string> names) =>
        Add(names.Select(name => string.Concat(name.Select(c => char.IsLetterOrDigit(c) || char.IsSurrogate(c) ? c.ToString() : "\\" + c)) + "/"));

    /// <summary>True when the file or folder, or a folder above it, is ignored.</summary>
    public bool IsIgnored(string path, bool isFolder = false)
    {
        if (_rules.Count == 0)
        {
            return false;
        }
        for (var slash = path.IndexOf('/'); slash > 0; slash = path.IndexOf('/', slash + 1))
        {
            if (IsFolderIgnored(path[..slash]))
            {
                return true;
            }
        }
        return isFolder ? IsFolderIgnored(path) : Evaluate(path, isFolder: false);
    }

    private bool IsFolderIgnored(string folder)
    {
        if (!_folders.TryGetValue(folder, out var ignored))
        {
            ignored = Evaluate(folder, isFolder: true);
            _folders[folder] = ignored;
        }
        return ignored;
    }

    private bool Evaluate(string path, bool isFolder)
    {
        for (var i = _rules.Count - 1; i >= 0; i--)
        {
            var rule = _rules[i];
            if (rule.FolderOnly && !isFolder)
            {
                continue;
            }
            var local = path;
            if (rule.BaseFolder.Length > 0)
            {
                if (path.Length <= rule.BaseFolder.Length || path[rule.BaseFolder.Length] != '/'
                    || !path.StartsWith(rule.BaseFolder, StringComparison.Ordinal))
                {
                    continue;
                }
                local = path[(rule.BaseFolder.Length + 1)..];
            }
            if (rule.Glob.IsMatch(local))
            {
                return !rule.Negated;
            }
        }
        return false;
    }

    private Rule? Parse(string pattern, string baseFolder)
    {
        var line = pattern.TrimEnd('\r', '\n');
        while (line.EndsWith(' ') && !line.EndsWith("\\ ", StringComparison.Ordinal))
        {
            line = line[..^1];
        }
        if (line.Length == 0 || line[0] == '#')
        {
            return null;
        }
        var negated = line[0] == '!';
        if (negated)
        {
            line = line[1..];
        }
        var folderOnly = line.EndsWith('/');
        line = line.TrimEnd('/');
        var anchored = line.Contains('/');
        line = line.TrimStart('/');
        if (line.Length == 0)
        {
            return null;
        }
        if (line.Length > MaxPatternLength)
        {
            throw new ArgumentException("The pattern is too long.", nameof(pattern));
        }
        return new Rule(new Glob(line, anchored, ignoreCase), negated, folderOnly, baseFolder);
    }

    private sealed record Rule(Glob Glob, bool Negated, bool FolderOnly, string BaseFolder);

    private enum Part
    {
        /// <summary>One character of the pattern itself.</summary>
        Character,

        /// <summary><c>?</c>: any character but '/'.</summary>
        One,

        /// <summary><c>[...]</c>: one character of a set, never '/'.</summary>
        Set,

        /// <summary><c>*</c>: any characters but '/'.</summary>
        Many,

        /// <summary><c>**</c> at the end: any characters.</summary>
        Everything,

        /// <summary><c>**/</c>: any folders, also none.</summary>
        Folders,
    }

    /// <summary>One pattern. A pattern without '/' is compared with the last name of a path: folders above it are asked separately.</summary>
    private sealed class Glob
    {
        private readonly List<(Part Part, char Value, CharacterSet? Set)> _parts = [];
        private readonly string? _literal;
        private readonly bool _anchored;
        private readonly bool _ignoreCase;

        public Glob(string pattern, bool anchored, bool ignoreCase)
        {
            _anchored = anchored;
            _ignoreCase = ignoreCase;
            var literal = new StringBuilder();
            for (var i = 0; i < pattern.Length; i++)
            {
                var c = pattern[i];
                switch (c)
                {
                    case '*' when i + 1 < pattern.Length && pattern[i + 1] == '*':
                        var atStart = i == 0 || pattern[i - 1] == '/';
                        if (atStart && i + 2 < pattern.Length && pattern[i + 2] == '/')
                        {
                            AddRepeated(Part.Folders);
                            i += 2;
                        }
                        else
                        {
                            AddRepeated(i + 2 >= pattern.Length ? Part.Everything : Part.Many);
                            i++;
                        }
                        break;
                    case '*':
                        AddRepeated(Part.Many);
                        break;
                    case '?':
                        _parts.Add((Part.One, c, null));
                        break;
                    case '[' when pattern.IndexOf(']', i + 1) is >= 0 and var end:
                        _parts.Add((Part.Set, c, new CharacterSet(pattern[(i + 1)..end], ignoreCase)));
                        i = end;
                        break;
                    case '\\' when i + 1 >= pattern.Length:
                        break;
                    default:
                        c = c == '\\' ? pattern[++i] : c;
                        literal.Append(c);
                        _parts.Add((Part.Character, Fold(c), null));
                        break;
                }
            }
            _literal = literal.Length == _parts.Count ? literal.ToString() : null;
        }

        public bool IsMatch(string path)
        {
            var text = _anchored ? path : path.AsSpan(path.LastIndexOf('/') + 1);
            if (_literal is not null)
            {
                return text.Equals(_literal, _ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            }
            // All places in the pattern that the text read so far can lead to, at the same time: no way is tried twice.
            Span<bool> now = stackalloc bool[MaxPatternLength + 1];
            Span<bool> next = stackalloc bool[MaxPatternLength + 1];
            now = now[..(_parts.Count + 1)];
            next = next[..(_parts.Count + 1)];
            now.Clear();
            Enter(now, 0);
            foreach (var c in text)
            {
                next.Clear();
                var isAlive = false;
                var folded = Fold(c);
                for (var i = now.IndexOf(true); i >= 0 && i < _parts.Count; i++)
                {
                    if (!now[i])
                    {
                        continue;
                    }
                    var (part, value, set) = _parts[i];
                    switch (part)
                    {
                        case Part.Character when folded == value:
                        case Part.One when c != '/':
                        case Part.Set when c != '/' && set!.Contains(c):
                            Enter(next, i + 1);
                            isAlive = true;
                            break;
                        case Part.Many when c != '/':
                        case Part.Everything:
                            Enter(next, i);
                            isAlive = true;
                            break;
                        case Part.Folders:
                            // Inside a folder name; what follows the folders starts behind a '/'.
                            next[i] = true;
                            isAlive = true;
                            if (c == '/')
                            {
                                Enter(next, i + 1);
                            }
                            break;
                    }
                }
                if (!isAlive)
                {
                    return false;
                }
                var read = now;
                now = next;
                next = read;
            }
            return now[_parts.Count];
        }

        /// <summary>Marks a place and the places behind parts that may be empty.</summary>
        private void Enter(Span<bool> places, int place)
        {
            places[place] = true;
            while (place < _parts.Count && _parts[place].Part is Part.Many or Part.Everything or Part.Folders)
            {
                places[++place] = true;
            }
        }

        /// <summary>Two of them in a row mean the same as one.</summary>
        private void AddRepeated(Part part)
        {
            if (_parts.Count == 0 || _parts[^1].Part != part)
            {
                _parts.Add((part, default, null));
            }
        }

        private char Fold(char c) => _ignoreCase ? char.ToUpperInvariant(c) : c;
    }

    /// <summary>The characters between <c>[</c> and <c>]</c>: single ones, ranges, and <c>!</c> or <c>^</c> in front for all others.</summary>
    private sealed class CharacterSet
    {
        private readonly List<(char First, char Last)> _ranges = [];
        private readonly bool _negated;
        private readonly bool _ignoreCase;

        public CharacterSet(string content, bool ignoreCase)
        {
            _ignoreCase = ignoreCase;
            _negated = content is ['!' or '^', ..];
            var start = _negated ? 1 : 0;
            if (start == content.Length)
            {
                throw new ArgumentException("The set is empty.", nameof(content));
            }
            for (var i = start; i < content.Length; i++)
            {
                var first = content[i];
                var last = first;
                if (i + 2 < content.Length && content[i + 1] == '-')
                {
                    last = content[i + 2];
                    i += 2;
                }
                if (last < first)
                {
                    throw new ArgumentException("The range is in the wrong order.", nameof(content));
                }
                _ranges.Add((first, last));
            }
        }

        public bool Contains(char c) =>
            _negated != (IsInRange(c) || (_ignoreCase && (IsInRange(char.ToUpperInvariant(c)) || IsInRange(char.ToLowerInvariant(c)))));

        private bool IsInRange(char c)
        {
            foreach (var (first, last) in _ranges)
            {
                if (c >= first && c <= last)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
