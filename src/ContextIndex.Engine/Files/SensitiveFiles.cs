// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Files;

/// <summary>
/// Files that typically hold secrets and are never listed or read, whatever the <see cref="ScanPolicy"/> says: environment files (their
/// templates are allowed), private keys and key stores, credential files of package managers and tools, and configuration files named like
/// secrets.
/// </summary>
internal static class SensitiveFiles
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".env", ".pem", ".key", ".p12", ".pfx", ".jks", ".keystore", ".truststore", ".ppk", ".gpg", ".pgp", ".asc", ".kdbx",
        ".tfvars", ".tfstate", ".secret", ".secrets", ".cer", ".der", ".p8", ".ovpn",
    };

    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "id_rsa", "id_dsa", "id_ecdsa", "id_ed25519", "id_rsa.pub", "id_dsa.pub", "id_ecdsa.pub", "id_ed25519.pub",
        ".npmrc", ".yarnrc.yml", ".pypirc", ".netrc", "_netrc", ".pgpass", ".git-credentials", ".htpasswd", ".dockercfg",
        "credentials", "credentials.json", "credentials.yml", "credentials.yaml", "client_secret.json", "service-account.json",
        "serviceaccount.json", "kubeconfig", "terraform.tfstate.backup", "secring.gpg", "local.settings.json",
        "nuget.config", ".yarnrc", "pip.conf", "pip.ini", "credentials.toml", "settings-security.xml",
    };

    private static readonly HashSet<string> Folders = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ssh", ".gnupg", ".aws", ".azure", ".kube", ".m2",
        // Its configuration can hold access tokens. Here also for links that lead to it under another name.
        ".git",
    };

    private static readonly HashSet<string> ConfigurationExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".json", ".jsonc", ".yml", ".yaml", ".toml", ".ini", ".cfg", ".conf", ".properties", ".xml", ".txt", ".env",
    };

    /// <summary>True when the file must never be indexed. Accepts '/' and '\' as separators.</summary>
    public static bool IsSensitive(string path)
    {
        var segments = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return false;
        }
        if (segments.AsSpan(0, segments.Length - 1).ContainsAny(Folders))
        {
            return true;
        }
        var name = segments[^1];
        if (IsTemplate(name))
        {
            return false;
        }
        if (Names.Contains(name)
            || name.Equals(".env", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        var dot = name.LastIndexOf('.');
        if (dot < 0)
        {
            return false;
        }
        return Extensions.Contains(name[dot..])
            || (dot > 0 && name.AsSpan(0, dot).Contains("secret", StringComparison.OrdinalIgnoreCase)
                && ConfigurationExtensions.Contains(name[dot..]));
    }

    /// <summary>True when the folder itself is one that holds secrets.</summary>
    public static bool IsSensitiveFolder(string path) => IsSensitive(path + "/file");

    private static bool ContainsAny(this Span<string> segments, HashSet<string> names)
    {
        foreach (var segment in segments)
        {
            if (names.Contains(segment))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary><c>.env.example</c>, <c>config.secrets.example.json</c>: templates hold no secrets.</summary>
    private static bool IsTemplate(string name) =>
        name.Equals(".env.dist", StringComparison.OrdinalIgnoreCase)
        || name.Equals(".env.defaults", StringComparison.OrdinalIgnoreCase)
        || HasPart(name, ".example")
        || HasPart(name, ".sample")
        || HasPart(name, ".template");

    private static bool HasPart(string name, string part) =>
        name.EndsWith(part, StringComparison.OrdinalIgnoreCase) || name.Contains(part + ".", StringComparison.OrdinalIgnoreCase);
}
