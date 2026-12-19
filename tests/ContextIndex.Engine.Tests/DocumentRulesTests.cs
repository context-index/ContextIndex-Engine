// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

public sealed class DocumentRulesTests
{
    [Theory]
    [MemberData(nameof(KeyVectors.ValidNames), MemberType = typeof(KeyVectors))]
    public void Valid_key_vectors_pass_validation(string name) => Assert.Null(DocumentKey.Validate(KeyVectors.Valid[name]));

    [Theory]
    [MemberData(nameof(KeyVectors.InvalidNames), MemberType = typeof(KeyVectors))]
    public void Invalid_key_vectors_fail_with_their_code(string name)
    {
        var (key, code) = KeyVectors.Invalid[name];
        Assert.Equal(code, DocumentKey.Validate(key)?.Code);
        Assert.Equal(code, Assert.Throws<EngineValidationException>(() => DocumentKey.ThrowIfInvalid(key)).EngineMessage.Code);
    }

    [Fact]
    public void Null_key_is_invalid() => Assert.Equal(EngineMessageCodes.KeyInvalid, DocumentKey.Validate(null)?.Code);

    [Fact]
    public void Key_length_counts_utf16_code_units()
    {
        Assert.Equal(1024, DocumentKey.MaxLength);
        Assert.Null(DocumentKey.Validate(string.Concat(Enumerable.Repeat("😀", 512))));
        var tooLong = DocumentKey.Validate(string.Concat(Enumerable.Repeat("😀", 512)) + "x");
        Assert.Equal(EngineMessageCodes.KeyTooLong, tooLong?.Code);
        Assert.Equal("1025", tooLong!.Args["Length"]);
        Assert.Equal("1024", tooLong.Args["MaxLength"]);
        Assert.Contains("1025", tooLong.EnglishText, StringComparison.Ordinal);
    }

    [Fact]
    public void Key_messages_never_contain_the_key()
    {
        const string secretKey = "dbo.SecretPayrollTable\0";
        var message = DocumentKey.Validate(secretKey)!;
        Assert.DoesNotContain("Payroll", message.EnglishText, StringComparison.Ordinal);
        Assert.DoesNotContain(message.Args.Values, value => value.Contains("Payroll", StringComparison.Ordinal));
    }

    [Fact]
    public void Key_comparer_is_ordinal_and_case_sensitive()
    {
        Assert.False(DocumentKey.Comparer.Equals("Doc", "doc"));
        Assert.False(DocumentKey.Comparer.Equals("caf\u00E9", "cafe\u0301"));
        Assert.True(DocumentKey.Comparer.Equals("same", "same"));
    }

    [Theory]
    [InlineData("text", null)]
    [InlineData("row-sample", null)]
    [InlineData("جدول", null)]
    [InlineData("", EngineMessageCodes.KindInvalid)]
    [InlineData("a\0", EngineMessageCodes.KindInvalid)]
    public void Kinds_are_open_strings(string kind, string? code) => Assert.Equal(code, DocumentKind.Validate(kind)?.Code);

    [Fact]
    public void Kind_length_limit_is_64()
    {
        Assert.Null(DocumentKind.Validate(new string('k', 64)));
        Assert.Equal(EngineMessageCodes.KindTooLong, DocumentKind.Validate(new string('k', 65))?.Code);
    }

    [Fact]
    public void Change_tokens_may_be_null_and_are_limited_to_256()
    {
        Assert.Null(ChangeToken.Validate(null));
        Assert.Null(ChangeToken.Validate(new string('t', 256)));
        Assert.Equal(EngineMessageCodes.ChangeTokenTooLong, ChangeToken.Validate(new string('t', 257))?.Code);
        Assert.Equal(EngineMessageCodes.ChangeTokenInvalid, ChangeToken.Validate("a\uD800")?.Code);
    }

    [Fact]
    public void Collection_ids_are_validated()
    {
        Assert.Null(CollectionId.Validate("shelf-1"));
        Assert.NotNull(CollectionId.Validate(""));
        Assert.NotNull(CollectionId.Validate(new string('c', 257)));
        Assert.NotNull(CollectionId.Validate("a\0"));
    }

    [Fact]
    public void Content_hash_is_lowercase_hex_sha256_of_utf8()
    {
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", ContentHash.Compute("abc"));
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", ContentHash.Compute(string.Empty));
        Assert.Equal(64, ContentHash.Compute(new string('ب', 10_000)).Length);
        Assert.NotEqual(ContentHash.Compute("caf\u00E9"), ContentHash.Compute("cafe\u0301"));
    }

    [Fact]
    public void Chunks_hash_their_text_unless_given()
    {
        Assert.Equal(ContentHash.Compute("x"), new DocumentChunk(0, "x").TextHash);
        Assert.Equal("given", new DocumentChunk(0, "x", textHash: "given").TextHash);
    }

    [Fact]
    public void Every_engine_code_has_an_english_text()
    {
        foreach (var field in typeof(EngineMessageCodes).GetFields())
        {
            var code = (string)field.GetValue(null)!;
            var text = new EngineMessage(code).EnglishText;
            Assert.NotEqual(code, text);
        }
        Assert.Equal("HostCode", new EngineMessage("HostCode").EnglishText);
    }

    [Fact]
    public void Feature_exception_is_a_NotSupportedException_with_a_message()
    {
        var error = new StoreFeatureNotSupportedException(StoreFeature.Graph);
        Assert.IsAssignableFrom<NotSupportedException>(error);
        Assert.Equal(EngineMessageCodes.StoreFeatureNotSupported, error.EngineMessage.Code);
        Assert.Equal("Graph", error.EngineMessage.Args["Feature"]);
    }
}
