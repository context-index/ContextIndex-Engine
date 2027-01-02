// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>What <see cref="EmbeddingErrorSanitizer.Sanitize"/> removes from the message of a device failure before it is persisted.</summary>
public sealed class EmbeddingErrorSanitizerTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Nothing_is_kept_of_an_empty_message(string? message) => Assert.Null(EmbeddingErrorSanitizer.Sanitize(message));

    [Fact]
    public void A_message_without_anything_to_remove_is_kept_as_it_is() =>
        Assert.Equal("CUDA failure 2: out of memory", EmbeddingErrorSanitizer.Sanitize("CUDA failure 2: out of memory"));

    [Fact]
    public void A_Windows_path_is_removed()
    {
        var sanitized = EmbeddingErrorSanitizer.Sanitize(
            "LoadLibrary failed with error 126 when trying to load \"C:\\Users\\husam\\AppData\\Local\\onnxruntime_providers_cuda.dll\"");
        Assert.DoesNotContain(@"C:\Users", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("husam", sanitized, StringComparison.Ordinal);
        Assert.Contains("LoadLibrary failed with error 126", sanitized, StringComparison.Ordinal);
        Assert.Contains("<path>", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public void A_UNC_share_is_removed()
    {
        var sanitized = EmbeddingErrorSanitizer.Sanitize(@"Model file \\build-server\models\gte\model.onnx could not be opened");
        Assert.DoesNotContain("build-server", sanitized, StringComparison.Ordinal);
        Assert.Contains("Model file", sanitized, StringComparison.Ordinal);
        Assert.Contains("could not be opened", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public void A_POSIX_path_is_removed()
    {
        var sanitized = EmbeddingErrorSanitizer.Sanitize("/home/husam/.cache/onnxruntime/model.onnx: No such file or directory");
        Assert.DoesNotContain("husam", sanitized, StringComparison.Ordinal);
        Assert.Contains("No such file or directory", sanitized, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("GPU/CPU fallback failed")]
    [InlineData("and/or the driver")]
    public void A_slash_that_is_not_a_path_is_kept(string message) => Assert.Equal(message, EmbeddingErrorSanitizer.Sanitize(message));

    [Fact]
    public void A_reported_host_name_is_removed()
    {
        var sanitized = EmbeddingErrorSanitizer.Sanitize(
            @"CUDA failure 2: out of memory ; GPU=0 ; hostname=MYPC-DESKTOP ; file=D:\a\_work\1\s\onnxruntime\core\providers\cuda\cuda_call.cc ; line=116");
        Assert.DoesNotContain("MYPC-DESKTOP", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain(@"D:\a", sanitized, StringComparison.Ordinal);
        Assert.Contains("CUDA failure 2: out of memory", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public void A_guid_is_removed()
    {
        var sanitized = EmbeddingErrorSanitizer.Sanitize("Device {3fa85f64-5717-4562-b3fc-2c963f66afa6} not found");
        Assert.DoesNotContain("3fa85f64-5717-4562-b3fc-2c963f66afa6", sanitized, StringComparison.Ordinal);
        Assert.Contains("Device", sanitized, StringComparison.Ordinal);
        Assert.Contains("not found", sanitized, StringComparison.Ordinal);
    }
}
