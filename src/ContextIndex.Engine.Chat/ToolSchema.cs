// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;

namespace ContextIndex.Engine.Chat;

/// <summary>Checks tool arguments against the part of JSON schema that <see cref="ChatToolDefinition.ParametersSchema"/> lists.</summary>
internal sealed class ToolSchema
{
    // One name twice would let the host approve one value while the tool reads the other.
    private static readonly JsonDocumentOptions Strict = new() { MaxDepth = 32, AllowDuplicateProperties = false };

    private static readonly string[] Types = ["object", "array", "string", "number", "integer", "boolean", "null"];

    private readonly JsonElement _root;

    private ToolSchema(JsonElement root) => _root = root;

    public static ToolSchema Parse(string schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        if (!TryParse(schema, out var root))
        {
            throw new ArgumentException("The schema is not valid JSON.", nameof(schema));
        }
        if (Problem(root) is { } problem)
        {
            throw new ArgumentException(problem, nameof(schema));
        }
        return root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "object"
            ? new ToolSchema(root)
            : throw new ArgumentException("The schema must have the type object.", nameof(schema));
    }

    /// <summary>Parses arguments and checks them; false: they must not be used.</summary>
    public bool TryRead(string arguments, out JsonElement value)
    {
        try
        {
            return TryParse(string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments, out value) && Matches(_root, value);
        }
        catch (InvalidOperationException)
        {
            // A string with half a surrogate pair is valid JSON but no text.
            value = default;
            return false;
        }
    }

    private static bool TryParse(string json, out JsonElement value)
    {
        value = default;
        try
        {
            using var document = JsonDocument.Parse(json, Strict);
            value = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Why the schema cannot be checked, or null.</summary>
    private static string? Problem(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return "A schema must be a JSON object.";
        }
        foreach (var keyword in schema.EnumerateObject())
        {
            var value = keyword.Value;
            var valid = true;
            switch (keyword.Name)
            {
                case "$schema" or "title" or "description" or "default" or "examples":
                    break;
                case "type":
                    valid = value.ValueKind == JsonValueKind.Array
                        ? value.GetArrayLength() > 0 && value.EnumerateArray().All(IsType)
                        : IsType(value);
                    break;
                case "properties":
                    valid = value.ValueKind == JsonValueKind.Object;
                    if (valid && value.EnumerateObject().Select(property => Problem(property.Value)).FirstOrDefault(p => p is not null) is { } inner)
                    {
                        return inner;
                    }
                    break;
                case "items":
                    if (Problem(value) is { } item)
                    {
                        return item;
                    }
                    break;
                case "required":
                    valid = value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(name => name.ValueKind == JsonValueKind.String);
                    break;
                case "additionalProperties":
                    valid = value.ValueKind is JsonValueKind.True or JsonValueKind.False;
                    break;
                case "enum":
                    valid = value.ValueKind == JsonValueKind.Array;
                    break;
                case "const":
                    break;
                case "minimum" or "maximum":
                    valid = value.ValueKind == JsonValueKind.Number;
                    break;
                case "minLength" or "maxLength" or "minItems" or "maxItems":
                    valid = value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) && count >= 0;
                    break;
                default:
                    return $"The schema keyword '{keyword.Name}' is not supported.";
            }
            if (!valid)
            {
                return $"The schema keyword '{keyword.Name}' has an invalid value.";
            }
        }
        return null;
    }

    private static bool IsType(JsonElement value) => value.ValueKind == JsonValueKind.String && Types.Contains(value.GetString());

    private static bool Matches(JsonElement schema, JsonElement value)
    {
        foreach (var keyword in schema.EnumerateObject())
        {
            var expected = keyword.Value;
            var matches = (keyword.Name, value.ValueKind) switch
            {
                ("type", _) => expected.ValueKind == JsonValueKind.Array
                    ? expected.EnumerateArray().Any(type => HasType(type.GetString()!, value))
                    : HasType(expected.GetString()!, value),
                ("enum", _) => expected.EnumerateArray().Any(allowed => JsonElement.DeepEquals(allowed, value)),
                ("const", _) => JsonElement.DeepEquals(expected, value),
                ("required", JsonValueKind.Object) => expected.EnumerateArray().All(name => value.TryGetProperty(name.GetString()!, out _)),
                ("properties", JsonValueKind.Object) => expected.EnumerateObject().All(property =>
                    !value.TryGetProperty(property.Name, out var member) || Matches(property.Value, member)),
                ("additionalProperties", JsonValueKind.Object) => expected.ValueKind == JsonValueKind.True || value.EnumerateObject().All(member =>
                    schema.TryGetProperty("properties", out var known) && known.TryGetProperty(member.Name, out _)),
                ("items", JsonValueKind.Array) => value.EnumerateArray().All(item => Matches(expected, item)),
                ("minItems", JsonValueKind.Array) => value.GetArrayLength() >= expected.GetInt32(),
                ("maxItems", JsonValueKind.Array) => value.GetArrayLength() <= expected.GetInt32(),
                // JSON schema counts characters, not UTF-16 code units.
                ("minLength", JsonValueKind.String) => value.GetString()!.EnumerateRunes().Count() >= expected.GetInt32(),
                ("maxLength", JsonValueKind.String) => value.GetString()!.EnumerateRunes().Count() <= expected.GetInt32(),
                ("minimum", JsonValueKind.Number) => value.GetDouble() >= expected.GetDouble(),
                ("maximum", JsonValueKind.Number) => value.GetDouble() <= expected.GetDouble(),
                _ => true,
            };
            if (!matches)
            {
                return false;
            }
        }
        return true;
    }

    private static bool HasType(string type, JsonElement value) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "number" => value.ValueKind == JsonValueKind.Number,
        "integer" => value.ValueKind == JsonValueKind.Number && (value.TryGetInt64(out _) || double.IsInteger(value.GetDouble())),
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        _ => value.ValueKind == JsonValueKind.Null,
    };
}
