// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// What an application gets from the public tokenizer loader. The ids themselves: <see cref="ReferenceVectorTests"/> and
/// <see cref="ReferenceTokenTests"/>.
/// </summary>
public sealed class EmbeddingTokenizerTests : IDisposable
{
    private static readonly string[] Texts = ["", "red green", "Straße Ωμέγα 订单 😀", "<s> [CLS] </s>", "\uD800", "a\0b", new string('x', 2_000)];

    private readonly string _folder = Directory.CreateTempSubdirectory("ci-engine-tokenizer-").FullName;

    public static TheoryData<string> Kinds => [.. ReferenceVectorTests.AllKinds, .. ReferenceTokenTests.AllKinds];

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static string Reference(string kind) => Path.Combine(AppContext.BaseDirectory, "ReferenceData", $"tokenizer-{kind}.json");

    private static void AssertInvalid(string path)
    {
        var exception = Assert.Throws<EmbeddingException>(() => EmbeddingTokenizer.Load(path));
        Assert.Equal(EngineMessageCodes.EmbeddingModelInvalid, exception.ErrorCode);
        Assert.Equal("tokenizer", exception.EngineMessage.Args["Reason"]);
        Assert.NotNull(exception.InnerException);
    }

    [Fact]
    public void A_missing_file_has_a_code()
    {
        AssertInvalid(Path.Combine(_folder, "tokenizer.json"));
        AssertInvalid(Path.Combine(_folder, "missing", "tokenizer.json"));
        AssertInvalid(_folder);
    }

    [Theory]
    [InlineData("")]
    [InlineData("no json")]
    [InlineData("[]")]
    [InlineData("""{ "model": 1 }""")]
    [InlineData("""{ "model": { "type": "WordLevel" } }""")]
    [InlineData("""{ "model": { "type": "WordPiece" } }""")]
    [InlineData("""{ "model": { "type": "BPE", "vocab": { "a": "b" } } }""")]
    [InlineData("""{ "model": { "type": "Unigram", "vocab": [] } }""")]
    [InlineData("""{ "model": { "type": "Unigram", "vocab": [ [] ] } }""")]
    public void A_damaged_or_unsupported_file_has_a_code(string json)
    {
        var path = Path.Combine(_folder, "tokenizer.json");
        File.WriteAllText(path, json);
        AssertInvalid(path);
    }

    /// <summary>Damage that is noticed only while encoding ends in the errors the interface names, never in another one.</summary>
    [Theory]
    [MemberData(nameof(Kinds))]
    public Task A_damaged_file_is_refused_or_encodes_with_the_named_errors(string kind)
    {
        var path = Path.Combine(_folder, "tokenizer.json");
        return HostileInput.ReadAllAsync(
            $"tokenizer {kind}", HostileInput.Damaged(File.ReadAllBytes(Reference(kind)), HostileInput.Rounds(100)),
            async (bytes, token) =>
            {
                await File.WriteAllBytesAsync(path, bytes, token);
                var tokenizer = EmbeddingTokenizer.Load(path);
                foreach (var text in Texts)
                {
                    try
                    {
                        tokenizer.Encode(text, 64);
                    }
                    catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
                    {
                        // The text cannot be encoded with this file.
                    }
                }
            },
            exception => exception is EmbeddingException, TimeSpan.FromSeconds(120));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Wrong_arguments_are_refused(string kind)
    {
        var tokenizer = EmbeddingTokenizer.Load(Reference(kind));
        Assert.Throws<ArgumentNullException>(() => tokenizer.Encode(null!, 64));
        Assert.Throws<ArgumentOutOfRangeException>(() => tokenizer.Encode("red", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => tokenizer.Encode("red", -1));
        Assert.Throws<ArgumentNullException>(() => EmbeddingTokenizer.Load(null!));
        Assert.Throws<ArgumentException>(() => EmbeddingTokenizer.Load(" "));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void One_tokenizer_serves_several_threads(string kind)
    {
        var tokenizer = EmbeddingTokenizer.Load(Reference(kind));
        string[] texts = ["the red house", "Straße Ωμέγα", "订单 😀", "one two three four five six seven eight nine ten"];
        var expected = texts.Select(text => tokenizer.Encode(text, 64)).ToArray();
        Parallel.For(0, 400, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = TestContext.Current.CancellationToken }, i =>
            Assert.Equal(expected[i % texts.Length], tokenizer.Encode(texts[i % texts.Length], 64)));
    }

    /// <summary>The file is closed after loading, so that an application can replace or delete it.</summary>
    [Fact]
    public void The_file_is_not_held()
    {
        var path = Path.Combine(_folder, "tokenizer.json");
        File.Copy(Reference("wordpiece"), path);
        var tokenizer = EmbeddingTokenizer.Load(path);
        File.Delete(path);
        Assert.NotEmpty(tokenizer.Encode("red", 64));
    }

    [Fact]
    public void The_supported_types_are_fixed()
    {
        Assert.Equal(["BPE", "Unigram", "WordPiece"], EmbeddingTokenizer.SupportedModelTypes.Order(StringComparer.Ordinal));
        // The set belongs to the whole process: no application can change it for another part.
        Assert.True(EmbeddingTokenizer.SupportedModelTypes is not ICollection<string> { IsReadOnly: false });
    }
}
