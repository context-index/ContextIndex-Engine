// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Text;

namespace ContextIndex.Engine.WebSearch;

/// <summary>
/// Decodes a page as browsers do: byte order mark, then the header, then the page's own statement, then UTF-8 if the bytes are valid, else
/// Windows-1252. UTF-7 and UTF-32 are not used on the web and are treated as unknown.
/// </summary>
internal static partial class PageDecoder
{
    private const int DeclarationBytes = 4096;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string Decode(ReadOnlySpan<byte> bytes, string? headerCharset, bool isHtml)
    {
        switch (bytes)
        {
            case [0xEF, 0xBB, 0xBF, ..]:
                return Encoding.UTF8.GetString(bytes[3..]);
            case [0xFE, 0xFF, ..]:
                return Encoding.BigEndianUnicode.GetString(bytes[2..]);
            case [0xFF, 0xFE, ..]:
                return Encoding.Unicode.GetString(bytes[2..]);
        }
        if (Find(headerCharset) is { } announced)
        {
            return announced.GetString(bytes);
        }
        if (isHtml)
        {
            var start = Encoding.Latin1.GetString(bytes[..Math.Min(bytes.Length, DeclarationBytes)]);
            if (Declaration().Match(start) is { Success: true } match && Find(match.Groups[1].Value) is { } declared)
            {
                // The declaration was readable as ASCII, so the page cannot be UTF-16.
                return (declared.CodePage is 1200 or 1201 ? Encoding.UTF8 : declared).GetString(bytes);
            }
        }
        return DecodeUndeclared(bytes);
    }

    private static string DecodeUndeclared(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException exception) when (exception.Index >= bytes.Length - 3)
        {
            // Only the end is invalid: the page was cut inside a letter.
            return StrictUtf8.GetString(bytes[..exception.Index]);
        }
        catch (DecoderFallbackException)
        {
            return TextEncoding.Windows1252.GetString(bytes);
        }
    }

    private static Encoding? Find(string? name)
    {
        name = name?.Trim(' ', '"', '\'');
        return !string.IsNullOrEmpty(name) && TextEncoding.IsSupported(name) && TextEncoding.Resolve(name) is var encoding
            && encoding.CodePage is not (65000 or 12000 or 12001)
            ? encoding
            : null;
    }

    [GeneratedRegex("""<meta\s[^>]{0,500}?charset\s{0,9}=\s{0,9}["']?([A-Za-z0-9_:\-]{2,40})""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Declaration();
}
