// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace ContextIndex.Engine;

/// <summary>
/// A version as Semantic Versioning 2.0.0 defines it: <c>MAJOR.MINOR.PATCH</c>, optionally <c>-pre.release</c> and <c>+build.metadata</c>.
/// <para>
/// Order (precedence, section 11 of the specification): major, minor and patch compare as numbers; a version with a pre-release is lower than
/// the same version without one; pre-release identifiers compare one by one, numeric ones as numbers and below alphanumeric ones, which compare
/// ordinal in ASCII; a shorter list is lower when all its identifiers equal the start of the longer one. So
/// <c>1.0.0-alpha &lt; 1.0.0-alpha.1 &lt; 1.0.0-alpha.beta &lt; 1.0.0-beta &lt; 1.0.0-beta.2 &lt; 1.0.0-beta.11 &lt; 1.0.0-rc.1 &lt; 1.0.0</c>.
/// </para>
/// <para>
/// Build metadata takes no part in the order and, so that equality agrees with the order, none in <see cref="Equals(SemanticVersion)"/> either:
/// <c>1.0.0+a</c> equals <c>1.0.0+b</c>. <see cref="ToString"/> keeps it.
/// </para>
/// Parsing is strict: no leading <c>v</c>, no white space, no leading zeros in numbers, no empty identifiers, only <c>[0-9A-Za-z-]</c> in
/// identifiers. Major, minor and patch must fit into <see cref="int"/>; numeric pre-release identifiers may have any length.
/// </summary>
public sealed class SemanticVersion : IComparable<SemanticVersion>, IEquatable<SemanticVersion>
{
    private readonly string[] _preRelease;
    private readonly string[] _build;

    /// <summary>Creates a version from its parts.</summary>
    /// <param name="major">The major version, not negative.</param>
    /// <param name="minor">The minor version, not negative.</param>
    /// <param name="patch">The patch version, not negative.</param>
    /// <param name="preRelease">The pre-release identifiers separated by dots, without the leading <c>-</c>; null or empty: none.</param>
    /// <param name="buildMetadata">The build metadata separated by dots, without the leading <c>+</c>; null or empty: none.</param>
    /// <exception cref="ArgumentOutOfRangeException">A number is negative.</exception>
    /// <exception cref="ArgumentException">An identifier is empty, has another character than <c>[0-9A-Za-z-]</c>, or is a number with a leading zero.</exception>
    public SemanticVersion(int major, int minor, int patch, string? preRelease = null, string? buildMetadata = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(major);
        ArgumentOutOfRangeException.ThrowIfNegative(minor);
        ArgumentOutOfRangeException.ThrowIfNegative(patch);
        _preRelease = string.IsNullOrEmpty(preRelease) ? [] : Identifiers(preRelease, isPreRelease: true)
            ?? throw new ArgumentException("The pre-release is not valid.", nameof(preRelease));
        _build = string.IsNullOrEmpty(buildMetadata) ? [] : Identifiers(buildMetadata, isPreRelease: false)
            ?? throw new ArgumentException("The build metadata is not valid.", nameof(buildMetadata));
        Major = major;
        Minor = minor;
        Patch = patch;
    }

    private SemanticVersion(int major, int minor, int patch, string[] preRelease, string[] build)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        _preRelease = preRelease;
        _build = build;
    }

    /// <summary>The major version.</summary>
    public int Major { get; }

    /// <summary>The minor version.</summary>
    public int Minor { get; }

    /// <summary>The patch version.</summary>
    public int Patch { get; }

    /// <summary>The pre-release identifiers in their order; empty for a release.</summary>
    public IReadOnlyList<string> PreReleaseIdentifiers => _preRelease;

    /// <summary>The pre-release without the leading <c>-</c>, for example <c>preview.1</c>; empty for a release.</summary>
    public string PreRelease => string.Join('.', _preRelease);

    /// <summary>The build metadata without the leading <c>+</c>; empty when there is none.</summary>
    public string BuildMetadata => string.Join('.', _build);

    /// <summary>True when the version has a pre-release.</summary>
    public bool IsPreRelease => _preRelease.Length > 0;

    /// <summary>Reads a version.</summary>
    /// <param name="text">For example <c>1.2.3</c>, <c>0.1.0-preview.1</c> or <c>2.0.0-rc.1+build.5</c>.</param>
    /// <exception cref="ArgumentException">The text is not a semantic version (wrong use, as for every engine API; use <see cref="TryParse"/> for text from outside).</exception>
    public static SemanticVersion Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return TryParse(text, out var version) ? version : throw new ArgumentException("The text is not a semantic version.", nameof(text));
    }

    /// <summary>Reads a version; false when the text is null or not a semantic version.</summary>
    /// <param name="text">The text to read.</param>
    /// <param name="version">The version, or null.</param>
    public static bool TryParse([NotNullWhen(true)] string? text, [NotNullWhen(true)] out SemanticVersion? version)
    {
        version = null;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }
        var plus = text.IndexOf('+');
        var core = plus < 0 ? text : text[..plus];
        string[] build = [];
        if (plus >= 0)
        {
            if (Identifiers(text[(plus + 1)..], isPreRelease: false) is not { } parsedBuild)
            {
                return false;
            }
            build = parsedBuild;
        }
        var dash = core.IndexOf('-');
        var numbers = dash < 0 ? core : core[..dash];
        string[] preRelease = [];
        if (dash >= 0)
        {
            if (Identifiers(core[(dash + 1)..], isPreRelease: true) is not { } parsedPreRelease)
            {
                return false;
            }
            preRelease = parsedPreRelease;
        }
        var parts = numbers.Split('.');
        if (parts.Length != 3 || !TryNumber(parts[0], out var major) || !TryNumber(parts[1], out var minor) || !TryNumber(parts[2], out var patch))
        {
            return false;
        }
        version = new SemanticVersion(major, minor, patch, preRelease, build);
        return true;
    }

    /// <summary>Compares the precedence of two versions; build metadata takes no part. Null is lower than every version.</summary>
    /// <param name="other">The version to compare with.</param>
    /// <returns>-1, 0 or 1.</returns>
    public int CompareTo(SemanticVersion? other)
    {
        if (other is null)
        {
            return 1;
        }
        var result = Math.Sign(Major.CompareTo(other.Major));
        if (result == 0)
        {
            result = Math.Sign(Minor.CompareTo(other.Minor));
        }
        if (result == 0)
        {
            result = Math.Sign(Patch.CompareTo(other.Patch));
        }
        if (result != 0)
        {
            return result;
        }
        if (_preRelease.Length == 0 || other._preRelease.Length == 0)
        {
            // A release is higher than its pre-releases.
            return (_preRelease.Length == 0 ? 1 : 0) - (other._preRelease.Length == 0 ? 1 : 0);
        }
        for (var i = 0; i < Math.Min(_preRelease.Length, other._preRelease.Length); i++)
        {
            result = CompareIdentifiers(_preRelease[i], other._preRelease[i]);
            if (result != 0)
            {
                return result;
            }
        }
        return Math.Sign(_preRelease.Length.CompareTo(other._preRelease.Length));
    }

    /// <summary>True when both have the same precedence: equal numbers and pre-release, whatever their build metadata.</summary>
    /// <param name="other">The version to compare with.</param>
    public bool Equals(SemanticVersion? other) => other is not null && CompareTo(other) == 0;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as SemanticVersion);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Major);
        hash.Add(Minor);
        hash.Add(Patch);
        foreach (var identifier in _preRelease)
        {
            hash.Add(identifier, StringComparer.Ordinal);
        }
        return hash.ToHashCode();
    }

    /// <summary>The version in its normal form, with pre-release and build metadata.</summary>
    public override string ToString()
    {
        var text = string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");
        if (_preRelease.Length > 0)
        {
            text += "-" + PreRelease;
        }
        if (_build.Length > 0)
        {
            text += "+" + BuildMetadata;
        }
        return text;
    }

    /// <summary>Equal precedence (<see cref="Equals(SemanticVersion)"/>).</summary>
    public static bool operator ==(SemanticVersion? left, SemanticVersion? right) => left is null ? right is null : left.Equals(right);

    /// <summary>Different precedence.</summary>
    public static bool operator !=(SemanticVersion? left, SemanticVersion? right) => !(left == right);

    /// <summary>Lower precedence; null is lower than every version.</summary>
    public static bool operator <(SemanticVersion? left, SemanticVersion? right) => Compare(left, right) < 0;

    /// <summary>Lower or equal precedence.</summary>
    public static bool operator <=(SemanticVersion? left, SemanticVersion? right) => Compare(left, right) <= 0;

    /// <summary>Higher precedence.</summary>
    public static bool operator >(SemanticVersion? left, SemanticVersion? right) => Compare(left, right) > 0;

    /// <summary>Higher or equal precedence.</summary>
    public static bool operator >=(SemanticVersion? left, SemanticVersion? right) => Compare(left, right) >= 0;

    private static int Compare(SemanticVersion? left, SemanticVersion? right) =>
        left is null ? (right is null ? 0 : -1) : left.CompareTo(right);

    /// <summary>Numeric identifiers are lower than alphanumeric ones and compare as numbers of any length.</summary>
    private static int CompareIdentifiers(string left, string right)
    {
        var leftIsNumber = IsDigits(left);
        var rightIsNumber = IsDigits(right);
        if (leftIsNumber && rightIsNumber)
        {
            // Without leading zeros the longer number is the larger one.
            return Math.Sign(left.Length != right.Length ? left.Length.CompareTo(right.Length) : string.CompareOrdinal(left, right));
        }
        if (leftIsNumber != rightIsNumber)
        {
            return leftIsNumber ? -1 : 1;
        }
        return Math.Sign(string.CompareOrdinal(left, right));
    }

    /// <summary>The dot-separated identifiers, or null when one is empty or has another character; numeric pre-release identifiers have no leading zero.</summary>
    private static string[]? Identifiers(string text, bool isPreRelease)
    {
        var identifiers = text.Split('.');
        foreach (var identifier in identifiers)
        {
            if (identifier.Length == 0 || !identifier.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            {
                return null;
            }
            if (isPreRelease && identifier.Length > 1 && identifier[0] == '0' && IsDigits(identifier))
            {
                return null;
            }
        }
        return identifiers;
    }

    private static bool TryNumber(string text, out int value)
    {
        value = 0;
        return text.Length > 0 && IsDigits(text) && (text.Length == 1 || text[0] != '0')
            && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool IsDigits(string text) => text.All(char.IsAsciiDigit);
}
