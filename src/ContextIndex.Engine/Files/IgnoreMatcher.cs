// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;

namespace ContextIndex.Engine.Files;

/// <summary>
/// Matches patterns in the syntax of <c>.gitignore</c> against '/'-separated relative paths: the matcher the file connector uses for
/// <see cref="ScanPolicy.IgnoredFolderNames"/>, <see cref="ScanPolicy.IgnoreGlobs"/> and the <c>.gitignore</c> files of a folder.
/// <para>Semantics, kept stable:</para>
/// <list type="bullet">
/// <item>Empty lines and lines starting with <c>#</c> are skipped; trailing spaces are removed unless escaped with <c>\</c>.</item>
/// <item><c>!</c> in front negates a pattern; a pattern ending with <c>/</c> matches only folders.</item>
/// <item>A pattern with a <c>/</c> at its beginning or in its middle is anchored at its base folder; one without matches the last name of a
/// path at any depth.</item>
/// <item><c>*</c> is any characters but '/', <c>?</c> one character but '/', <c>[a-z]</c>, <c>[!a-z]</c> and <c>[^a-z]</c> a set of
/// characters, <c>**/</c> any folders (also none), <c>**</c> at the end everything below; <c>\</c> takes the meaning from the next character.</item>
/// <item>The last pattern that matches wins. A path is ignored when it or a folder above it is ignored; as in git, a negation cannot bring back
/// a path below an ignored folder.</item>
/// <item>Invalid patterns (a set in the wrong order or empty, longer than 1,000 characters) are skipped and their line numbers returned; they
/// never fail.</item>
/// </list>
/// The patterns are matched without regular expressions: a strange folder can bring thousands of them, and each one costs at most the
/// length of the pattern times the length of the path. Not safe for use from several threads at once: use one matcher per thread.
/// </summary>
/// <param name="ignoreCase">Compare without case, as the file system of Windows does.</param>
public sealed class IgnoreMatcher(bool ignoreCase)
{
    private const int MaxPatternLength = 1000;

    private readonly List<Rule> _rules = [];
    private readonly Dictionary<string, bool> _folders = new(StringComparer.Ordinal);

    /// <summary>How many patterns there are.</summary>
    public int Count => _rules.Count;

    /// <summary>Adds patterns and returns the 1-based numbers of the invalid ones.</summary>
    /// <param name="patterns">The lines of an ignore file.</param>
    /// <param name="baseFolder">The folder the patterns apply to, '/'-separated without a '/' at its ends ("" for the root).</param>
    /// <returns>The 1-based numbers of the invalid patterns; empty when all are valid.</returns>
    public IReadOnlyList<int> Add(IEnumerable<string> patterns, string baseFolder = "")
    {
        ArgumentNullException.ThrowIfNull(patterns);
        ArgumentNullException.ThrowIfNull(baseFolder);
        var invalid = new List<int>();
        var line = 0;
        foreach (var pattern in patterns)
        {
            line++;
            try
            {
                if (pattern is not null && Parse(pattern, baseFolder) is { } rule)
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
    /// <param name="names">Folder names, for example <c>node_modules</c>.</param>
    public void AddFolderNames(IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        Add(names.Select(name => string.Concat(name.Select(c => char.IsLetterOrDigit(c) || char.IsSurrogate(c) ? c.ToString() : "\\" + c)) + "/"));
    }

    /// <summary>True when the file or folder, or a folder above it, is ignored.</summary>
    /// <param name="path">The path relative to the root, '/'-separated, for example <c>docs/a.md</c>.</param>
    /// <param name="isFolder">The path names a folder: patterns that end with '/' apply to it.</param>
    public bool IsIgnored(string path, bool isFolder = false)
    {
        ArgumentNullException.ThrowIfNull(path);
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
