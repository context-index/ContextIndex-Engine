// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Models;

// <install|stall|hold> <models folder> <source folder> <manifest file>; says on its output how far it is, and ends when its input ends.
var model = ModelManifest.Parse(File.ReadAllBytes(args[3]));
var installer = await ModelInstaller.OpenAsync(new ModelInstallerOptions
{
    ModelsFolder = args[1], Catalog = new ModelCatalog([model]), FreeSpaceReserveBytes = 0, Application = "Other",
});
switch (args[0])
{
    case "install":
        Console.WriteLine("ready");
        await Console.In.ReadLineAsync();
        Console.WriteLine((await installer.InstallFromDirectoryAsync(args[2], model)).AlreadyInstalled ? "found" : "installed");
        break;
    case "stall":
        await installer.InstallFromDirectoryAsync(args[2], model, new StopAtHalf());
        break;
    case "hold":
        using (await installer.OpenModelAsync(model.Id) ?? throw new InvalidOperationException("The model is not installed."))
        {
            Console.WriteLine("ready");
            await Console.In.ReadLineAsync();
        }
        break;
}

internal sealed class StopAtHalf : IProgress<ModelInstallProgress>
{
    public void Report(ModelInstallProgress value)
    {
        if (value.Step == ModelInstallStep.Transferring && value.DoneBytes > value.TotalBytes / 2)
        {
            Console.WriteLine("ready");
            Thread.Sleep(Timeout.Infinite);
        }
    }
}
