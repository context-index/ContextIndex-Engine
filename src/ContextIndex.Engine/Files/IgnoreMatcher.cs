// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace ContextIndex.Engine.Files;

/// <summary>
/// Matches patterns in the syntax of <c>.gitignore</c> (negation, folder-only patterns, anchoring, <c>*</c>, <c>?</c>, <c>**</c>, character
/// classes) against '/'-separated relative paths. Later patterns win. Invalid patterns are skipped and reported, they never fail a scan.
/// Not safe for use from several threads.
/// </summary>
internal sealed class IgnoreMatcher(bool ignoreCase)
{
    private const int MaxPatternLength = 1000;
    private const int MaxCompiledPatterns = 4096;
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    /// <summary>Compiled patterns, shared: every scan of every source uses mostly the same ones.</summary>
    private static readonly ConcurrentDictionary<(string Pattern, RegexOptions Options), Regex> Compiled = new();

    private readonly List<Rule> _rules = [];
    private readonly Dictionary<string, bool> _folders = new(StringComparer.Ordinal);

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
            if (Matches(rule.Regex, local))
            {
                return !rule.Negated;
            }
        }
        return false;
    }

    private static bool Matches(Regex regex, string path)
    {
        try
        {
            return regex.IsMatch(path);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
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
        var options = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
        return new Rule(Compile(ToRegex(line, anchored), options), negated, folderOnly, baseFolder);
    }

    private static string ToRegex(string line, bool anchored)
    {
        var regex = new StringBuilder(anchored ? "^" : "^(?:.*/)?");
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            switch (c)
            {
                case '*' when i + 1 < line.Length && line[i + 1] == '*':
                    var atStart = i == 0 || line[i - 1] == '/';
                    if (atStart && i + 2 < line.Length && line[i + 2] == '/')
                    {
                        regex.Append("(?:.*/)?");
                        i += 2;
                    }
                    else
                    {
                        regex.Append(i + 2 >= line.Length ? ".*" : "[^/]*");
                        i++;
                    }
                    break;
                case '*':
                    regex.Append("[^/]*");
                    break;
                case '?':
                    regex.Append("[^/]");
                    break;
                case '[' when line.IndexOf(']', i + 1) is >= 0 and var end:
                    var set = line[(i + 1)..end];
                    if (set.StartsWith('!'))
                    {
                        set = "^" + set[1..];
                    }
                    regex.Append('[').Append(set.Replace("\\", "\\\\", StringComparison.Ordinal)).Append(']');
                    i = end;
                    break;
                case '\\':
                    if (i + 1 < line.Length)
                    {
                        i++;
                        regex.Append(Regex.Escape(line[i].ToString()));
                    }
                    break;
                default:
                    regex.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }
        // "$" would also match before a final line break, which a file name may contain on Linux.
        return regex.Append("\\z").ToString();
    }

    private static Regex Compile(string pattern, RegexOptions options)
    {
        if (Compiled.Count >= MaxCompiledPatterns)
        {
            Compiled.Clear();
        }
        return Compiled.GetOrAdd((pattern, options), static key => new Regex(key.Pattern, key.Options, MatchTimeout));
    }

    private sealed record Rule(Regex Regex, bool Negated, bool FolderOnly, string BaseFolder);
}
