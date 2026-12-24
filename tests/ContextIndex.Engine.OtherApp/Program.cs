// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Runtime.CompilerServices;
using ContextIndex.Engine.Runs;

// Says on its output how far it is, and goes on when it gets a line.
var lease = new FileWriteLease(args[1]);
switch (args[0])
{
    // hold <lease folder> <store id> <collection id>: takes the lease, frees it, and goes on running.
    case "hold":
        var result = await lease.TryAcquireAsync(args[2], args[3]);
        Console.WriteLine(result.Lease is null ? "busy" : "ready");
        await Console.In.ReadLineAsync();
        if (result.Lease is not null)
        {
            await result.Lease.DisposeAsync();
        }
        Console.WriteLine("released");
        await Console.In.ReadLineAsync();
        break;

    // forget <lease folder> <store id> <collection id>: takes the lease, keeps no reference to it, and ends without freeing it.
    case "forget":
        Forget(lease, args[2], args[3]);
        for (var i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Console.WriteLine("ready");
        await Console.In.ReadLineAsync();
        break;

    // count <lease folder> <file> <times>: adds one to the number in the file, each time under the lease.
    case "count":
        Console.WriteLine("ready");
        await Console.In.ReadLineAsync();
        for (var i = 0; i < int.Parse(args[3], CultureInfo.InvariantCulture); i++)
        {
            var turn = await lease.AcquireAsync("store", "count", TimeSpan.FromSeconds(60));
            await using (turn.Lease ?? throw new TimeoutException())
            {
                var number = int.Parse(await File.ReadAllTextAsync(args[2]), CultureInfo.InvariantCulture);
                await Task.Yield();
                await File.WriteAllTextAsync(args[2], (number + 1).ToString(CultureInfo.InvariantCulture));
            }
        }
        Console.WriteLine("done");
        break;
}

[MethodImpl(MethodImplOptions.NoInlining)]
static void Forget(FileWriteLease lease, string store, string collection)
{
    if (lease.TryAcquireAsync(store, collection).AsTask().GetAwaiter().GetResult().Lease is null)
    {
        throw new InvalidOperationException("The lease is not free.");
    }
}
