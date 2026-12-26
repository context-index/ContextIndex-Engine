// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Globalization;
using ContextIndex.Engine.Benchmarks;

// See benchmarks/README.md.
switch (args)
{
    case ["all", .. var options]:
        return await Runner.RunAllAsync(options);
    case ["summary", .. var folder]:
        Runner.Summarize(folder.Length > 0 ? folder[0] : Path.Combine("benchmarks", "results"));
        return 0;
    case ["case", var name, var work, .. var arguments]:
        await Cases.RunAsync(name, work, arguments);
        return 0;
    case ["search-quality", var models]:
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        await SearchQuality.RunAsync(models);
        return 0;
    case ["facts", .. var size]:
        await FactStorage.RunAsync(
            size.Length > 0 ? int.Parse(size[0], CultureInfo.InvariantCulture) : 1_000_000,
            size.Length > 1 ? int.Parse(size[1], CultureInfo.InvariantCulture) : 1);
        return 0;
    case ["facts-runs", .. var number]:
        await FactStorage.RunsAsync(number.Length > 0 ? int.Parse(number[0], CultureInfo.InvariantCulture) : 10_000);
        return 0;
    case ["value-protection", .. var scale]:
        await ValueProtection.RunAsync(
            scale.Length > 0 ? int.Parse(scale[0], CultureInfo.InvariantCulture) : 10_000,
            scale.Length > 1 ? int.Parse(scale[1], CultureInfo.InvariantCulture) : 3);
        return 0;
    case ["memory-keywords", .. var size]:
        await ValueProtection.RunMemoryKeywordsAsync(
            size.Length > 0 ? int.Parse(size[0], CultureInfo.InvariantCulture) : 10_000,
            size.Length > 1 ? int.Parse(size[1], CultureInfo.InvariantCulture) : 3);
        return 0;
    case ["postgres-collections", .. var amount]:
        await PostgreSqlCollections.RunAsync(
            amount.Length > 0 ? int.Parse(amount[0], CultureInfo.InvariantCulture) : 24,
            amount.Length > 1 ? int.Parse(amount[1], CultureInfo.InvariantCulture) : 100,
            amount.Length > 2 ? int.Parse(amount[2], CultureInfo.InvariantCulture) : 3);
        return 0;
    case ["upgrade-prepare-sqlite", var fixture, var file, var size]:
        await UpgradeCost.PrepareSqliteAsync(fixture, file, int.Parse(size, CultureInfo.InvariantCulture));
        return 0;
    case ["upgrade-sqlite", var file, .. var cancel]:
        await UpgradeCost.UpgradeSqliteAsync(
            file, cancel.Length > 0 ? TimeSpan.FromSeconds(double.Parse(cancel[0], CultureInfo.InvariantCulture)) : null);
        return 0;
    case ["upgrade-prepare-postgres", var fixture, var size]:
        await UpgradeCost.PreparePostgreSqlAsync(fixture, int.Parse(size, CultureInfo.InvariantCulture));
        return 0;
    case ["upgrade-postgres", .. var cancel]:
        await UpgradeCost.UpgradePostgreSqlAsync(
            cancel.Length > 0 ? TimeSpan.FromSeconds(double.Parse(cancel[0], CultureInfo.InvariantCulture)) : null);
        return 0;
    case ["write-hostile", var folder, var variant]:
        HostileFiles.Write(folder, variant);
        return 0;
    case [] or ["--large"]:
        await VectorTable.RunAsync(large: args.Length > 0);
        return 0;
    default:
        Console.Error.WriteLine(
            "Usage: all [--only <areas>] [--work <folder>] [--results <folder>] [--repetitions <n>] [--max-count <n>] "
            + "[--max-memory-load <percent>] | summary [<folder>] | search-quality <models folder> | value-protection [<passages> [<repetitions>]] | "
            + "memory-keywords [<passages> [<repetitions>]] | facts [<facts> [<collections>]] | facts-runs [<documents>] | postgres-collections [<collections> [<documents> [<repetitions>]]] | [--large] | upgrade-prepare-sqlite <fixture> <file> <MB> | upgrade-sqlite <file> [<cancel after s>] | "
            + "upgrade-prepare-postgres <fixture> <MB> | upgrade-postgres [<cancel after s>]");
        return 2;
}
