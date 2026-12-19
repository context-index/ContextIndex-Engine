// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Reflection;
using System.Text.RegularExpressions;

namespace ContextIndex.Engine.Testing;

/// <summary>Every exception type of the engine carries a stable error code (design 3.11, N6).</summary>
public abstract partial class EngineExceptionTests
{
    /// <summary>The exceptions wrong use of the API throws; they have no code.</summary>
    private static readonly string[] PlainExceptions =
        ["ArgumentException", "ArgumentNullException", "ArgumentOutOfRangeException", "InvalidOperationException"];

    /// <summary>The engine assemblies of this test project.</summary>
    protected abstract Assembly[] Assemblies { get; }

    private static string[] Codes { get; } =
    [
        .. typeof(EngineMessageCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral).Select(field => (string)field.GetRawConstantValue()!),
    ];

    private Type[] ExceptionTypes() =>
        [.. Assemblies.SelectMany(assembly => assembly.GetTypes()).Where(type => type.IsAssignableTo(typeof(Exception)) && !type.IsAbstract)];

    [Fact]
    public void Every_exception_type_of_the_engine_has_an_error_code()
    {
        var types = ExceptionTypes();
        Assert.NotEmpty(types);
        foreach (var type in types)
        {
            Assert.True(type.IsAssignableTo(typeof(IEngineMessageException)), $"{type.Name} has no error code.");
            var constructor = Assert.Single(type.GetConstructors());
            object?[] arguments =
            [
                .. constructor.GetParameters().Select(parameter =>
                    parameter.ParameterType == typeof(EngineMessage) ? new EngineMessage(EngineMessageCodes.StoreFailed)
                    : parameter.ParameterType.IsValueType ? Activator.CreateInstance(parameter.ParameterType)
                    : null),
            ];
            var exception = (IEngineMessageException)constructor.Invoke(arguments);
            Assert.Contains(exception.ErrorCode, Codes);
            Assert.Equal(exception.EngineMessage.Code, exception.ErrorCode);
        }
    }

    [Fact]
    public void Codes_are_their_own_names_and_every_code_has_an_english_text()
    {
        foreach (var field in typeof(EngineMessageCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            Assert.Equal(field.Name, field.GetRawConstantValue());
            Assert.NotEqual(field.Name, new EngineMessage(field.Name).EnglishText);
        }
    }

    [Fact]
    public void The_packages_throw_only_engine_exceptions_and_those_for_wrong_use()
    {
        var allowed = ExceptionTypes().Select(type => type.Name).Concat(PlainExceptions).ToHashSet(StringComparer.Ordinal);
        foreach (var assembly in Assemblies)
        {
            var folder = Path.Combine(PackageClosure.RepositoryRoot(), "src", assembly.GetName().Name!);
            foreach (var file in Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories)
                .Where(file => !file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
            {
                foreach (Match match in Thrown().Matches(File.ReadAllText(file)))
                {
                    Assert.True(allowed.Contains(match.Groups[1].Value), $"{Path.GetFileName(file)} throws {match.Groups[1].Value} without a code.");
                }
            }
        }
    }

    [GeneratedRegex(@"\bthrow new (\w+)")]
    private static partial Regex Thrown();
}
