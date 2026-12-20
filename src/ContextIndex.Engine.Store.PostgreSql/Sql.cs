// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;

namespace ContextIndex.Engine.Store.PostgreSql;

/// <summary>Names, parameters and text of the SQL of this package.</summary>
internal static partial class Sql
{
    /// <summary>The escape character of <see cref="Encode"/> (U+001A SUBSTITUTE).</summary>
    private const char Escape = '\u001A';

    /// <summary>
    /// The schema name, quoted. Only names that PostgreSQL itself would not quote are allowed; the system's own schemas are not.
    /// </summary>
    public static string QuoteSchema(string schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var match = SchemaName().Match(schema);
        if (!match.Success || match.Value.StartsWith("pg_", StringComparison.Ordinal) || match.Value == "information_schema")
        {
            throw new ArgumentException(
                "A schema name has 1 to 63 lower-case ASCII letters, digits and underscores, starts with a letter or an underscore and is " +
                "not one of PostgreSQL's own.",
                nameof(schema));
        }
        return "\"" + match.Value + "\"";
    }

    /// <summary>Quotes an identifier that the server named.</summary>
    public static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>The key of an advisory lock. Advisory locks belong to one database and are shared with other applications in it.</summary>
    public static long LockKey(params ReadOnlySpan<string> parts)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[sizeof(int)];
        foreach (var part in parts)
        {
            var bytes = Encoding.UTF8.GetBytes(part);
            BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
            hash.AppendData(length);
            hash.AppendData(bytes);
        }
        return BinaryPrimitives.ReadInt64LittleEndian(hash.GetHashAndReset());
    }

    /// <summary>The hash of a document key; the unique index holds it, because an index row is too small for the longest keys.</summary>
    public static byte[] KeyHash(string key) => SHA256.HashData(Encoding.UTF8.GetBytes(key));

    /// <summary>
    /// PostgreSQL's text has no U+0000: it is stored as U+001A 0, and U+001A itself as U+001A 1. Unpaired surrogates have no UTF-8 form
    /// and become U+FFFD, as in the SQLite store.
    /// </summary>
    public static string Encode(string text)
    {
        if (text.AsSpan().IndexOfAny('\0', Escape) < 0 && !HasUnpairedSurrogate(text))
        {
            return text;
        }
        var result = new StringBuilder(text.Length + 8);
        foreach (var rune in text.EnumerateRunes())
        {
            _ = rune.Value switch
            {
                '\0' => result.Append(Escape).Append('0'),
                Escape => result.Append(Escape).Append('1'),
                _ => result.Append(rune.ToString()),
            };
        }
        return result.ToString();
    }

    /// <summary>Reverses <see cref="Encode"/>.</summary>
    public static string Decode(string text)
    {
        if (!text.Contains(Escape, StringComparison.Ordinal))
        {
            return text;
        }
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == Escape && i + 1 < text.Length)
            {
                result.Append(text[++i] == '0' ? '\0' : Escape);
            }
            else
            {
                result.Append(text[i]);
            }
        }
        return result.ToString();
    }

    /// <summary>Adds the values as <c>$1</c>, <c>$2</c>, … . A <see cref="DbType"/> stands for a null of that type.</summary>
    public static NpgsqlParameterCollection Add(this NpgsqlParameterCollection parameters, params ReadOnlySpan<object> values)
    {
        foreach (var value in values)
        {
            parameters.Add(value switch
            {
                string text => new NpgsqlParameter<string> { TypedValue = text, NpgsqlDbType = NpgsqlDbType.Text },
                DbType type => new NpgsqlParameter { Value = DBNull.Value, DbType = type },
                _ => new NpgsqlParameter { Value = value },
            });
        }
        return parameters;
    }

    /// <summary>A nullable free text as a parameter value.</summary>
    public static object Text(string? value) => value is null ? DbType.String : Encode(value);

    /// <summary>A command with positional parameters on a connection.</summary>
    public static NpgsqlCommand Command(this NpgsqlConnection connection, string sql, params ReadOnlySpan<object> values)
    {
        var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(values);
        return command;
    }

    public static async Task<int> ExecuteAsync(
        this NpgsqlConnection connection, string sql, object[] values, CancellationToken cancellationToken)
    {
        await using var command = connection.Command(sql, values);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>The first value of the first row; default when there is no row or the value is null.</summary>
    public static async Task<T?> ScalarAsync<T>(
        this NpgsqlConnection connection, string sql, object[] values, CancellationToken cancellationToken)
    {
        await using var command = connection.Command(sql, values);
        return await command.ExecuteScalarAsync(cancellationToken) is T value ? value : default;
    }

    /// <summary>A free text column, or null.</summary>
    public static string? GetText(this NpgsqlDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : Decode(reader.GetString(column));

    private static bool HasUnpairedSurrogate(string text)
    {
        for (var i = text.AsSpan().IndexOfAnyInRange('\uD800', '\uDFFF'); i >= 0 && i < text.Length; i++)
        {
            if (char.IsSurrogate(text[i]) && (i + 1 == text.Length || !char.IsSurrogatePair(text[i], text[++i])))
            {
                return true;
            }
        }
        return false;
    }

    // \z, not $: $ would allow a line feed at the end.
    [GeneratedRegex(@"\A[a-z_][a-z0-9_]{0,62}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SchemaName();
}
