// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;

namespace ContextIndex.Engine.Tests.Files;

/// <summary>
/// Links for the tests of folders. What a Windows account may do with links differs, and the two answers are independent of each other: it may
/// create junctions but no symbolic links, and a program that runs with the redirection guard of Windows (such as everything started through
/// its SSH server) may create links to folders and files but not follow them. Both are asked once, and only these two answers of Windows skip
/// a test.
/// </summary>
internal static class TestLinks
{
    /// <summary>ERROR_PRIVILEGE_NOT_HELD.</summary>
    private const int PrivilegeNotHeld = unchecked((int)0x80070522);

    /// <summary>ERROR_UNTRUSTED_MOUNT_POINT.</summary>
    private const int UntrustedMountPoint = unchecked((int)0x800701C0);

    private const string NotFollowed = "Windows does not let this process follow links (redirection guard, error 448).";

    private static readonly Lazy<bool> CanLinkFiles = new(() => Probe(PrivilegeNotHeld, folder =>
        File.CreateSymbolicLink(Path.Combine(folder, "link.txt"), Path.Combine(folder, "target", "a.txt"))));

    private static readonly Lazy<bool> CanFollowFolders = new(() => Probe(UntrustedMountPoint, folder =>
    {
        LinkFolder(Path.Combine(folder, "link"), Path.Combine(folder, "target"));
        Assert.Equal("text", File.ReadAllText(Path.Combine(folder, "link", "a.txt")));
    }));

    private static readonly Lazy<bool> CanFollowFiles = new(() => Probe(UntrustedMountPoint, folder =>
    {
        var link = Path.Combine(folder, "link.txt");
        File.CreateSymbolicLink(link, Path.Combine(folder, "target", "a.txt"));
        Assert.Equal("text", File.ReadAllText(link));
    }));

    /// <summary>For tests that reach files through <see cref="LinkFolder"/>. A test that only expects a link to be refused does not need it.</summary>
    public static void RequireFollowedFolders() =>
        Assert.SkipUnless(CanFollowFolders.Value, NotFollowed);

    /// <summary>For tests that read files through <see cref="LinkFile"/>. A test that only expects a link to be refused does not need it.</summary>
    public static void RequireFollowedFiles()
    {
        RequireLinkedFiles();
        Assert.SkipUnless(CanFollowFiles.Value, NotFollowed);
    }

    /// <summary>A link to a folder: a junction on Windows (needs no privilege), a symbolic link elsewhere.</summary>
    public static void LinkFolder(string link, string target) => LinkFolders([(link, target)]);

    /// <summary>Links to folders, all at once: on Windows every call starts a process.</summary>
    public static void LinkFolders(IReadOnlyList<(string Link, string Target)> links)
    {
        foreach (var (link, target) in links)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateSymbolicLink(link, target);
            }
        }
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        var script = Path.Combine(Path.GetTempPath(), "engine-links-" + Guid.NewGuid().ToString("N") + ".cmd");
        try
        {
            // The command processor reads the file in the code page of the system, and a user name in the path may need another one.
            File.WriteAllLines(script, ["@chcp 65001 >nul", .. links.Select(l => $"@mklink /J \"{l.Link}\" \"{l.Target}\" >nul || exit /b 1")]);
            using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c \"{script}\"") { UseShellExecute = false, CreateNoWindow = true })!;
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
        }
        finally
        {
            File.Delete(script);
        }
    }

    /// <summary>A symbolic link to a file. Skips the test where the account may not create one.</summary>
    public static void LinkFile(string link, string target)
    {
        RequireLinkedFiles();
        File.CreateSymbolicLink(link, target);
    }

    private static void RequireLinkedFiles() =>
        Assert.SkipUnless(CanLinkFiles.Value, "Creating a symbolic link needs a privilege on this machine.");

    /// <summary>False only when Windows refuses with this error. Every other failure is one of the test.</summary>
    private static bool Probe(int refusal, Action<string> attempt)
    {
        var folder = Path.Combine(Path.GetTempPath(), "engine-link-probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(folder, "target"));
        try
        {
            File.WriteAllText(Path.Combine(folder, "target", "a.txt"), "text");
            attempt(folder);
            return true;
        }
        catch (IOException ex) when (OperatingSystem.IsWindows() && ex.HResult == refusal)
        {
            return false;
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
