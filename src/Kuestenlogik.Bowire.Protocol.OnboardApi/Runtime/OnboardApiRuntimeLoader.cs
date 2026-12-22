// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;

/// <summary>The user's onboardapi runtime, loaded.</summary>
/// <param name="Assembly">The runtime's <c>onboardapidotnet</c> assembly.</param>
/// <param name="Folder">The package folder it was loaded from.</param>
internal sealed record OnboardApiRuntime(Assembly Assembly, string Folder)
{
    /// <summary>The assembly's version, as the runtime states it.</summary>
    public string Version => Assembly.GetName().Version?.ToString() ?? "unknown";
}

/// <summary>
/// Loads the user's <c>onboardapidotnet</c> package — the <c>.nupkg</c> they
/// downloaded or its extracted folder — into a load context of its own:
/// <c>lib/netstandard2.1/onboardapidotnet.dll</c>, with its native libraries
/// from <c>runtimes/{rid}/native</c>. Each path is loaded once.
/// </summary>
internal static class OnboardApiRuntimeLoader
{
    private const string LibPath = "lib/netstandard2.1/onboardapidotnet.dll";
    private static readonly ConcurrentDictionary<string, Lazy<OnboardApiRuntime>> s_loaded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The platform the natives are picked for, e.g. <c>win-x64</c>.</summary>
    public static string PlatformRid { get; } =
        (OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsAndroid() ? "android" : "other")
        + "-" + RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            Architecture.Arm => "arm",
            var other => other.ToString(),
        };

    /// <summary>
    /// The runtime at <paramref name="path"/>, or <c>null</c> with
    /// <paramref name="problem"/> naming what is missing.
    /// </summary>
    /// <param name="path">A <c>.nupkg</c> or an extracted package folder.</param>
    /// <param name="problem">What keeps the runtime from loading.</param>
    /// <param name="extractRoot">Where a package is extracted; default <c>%LOCALAPPDATA%/Bowire/onboardapi</c>.</param>
    public static OnboardApiRuntime? TryLoad(string path, out string? problem, string? extractRoot = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        problem = null;
        string folder;
        if (File.Exists(path))
        {
            folder = Extract(path, extractRoot ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bowire", "onboardapi"));
        }
        else if (Directory.Exists(path))
        {
            folder = Path.GetFullPath(path);
        }
        else
        {
            problem = $"The onboardapi runtime path '{path}' does not exist.";
            return null;
        }

        var lib = Path.Combine(folder, LibPath);
        if (!File.Exists(lib))
        {
            problem = $"'{path}' is not an onboardapidotnet package: {LibPath} is missing.";
            return null;
        }

        var runtimes = Path.Combine(folder, "runtimes");
        var natives = Path.Combine(runtimes, PlatformRid, "native");
        if (Directory.Exists(runtimes) && !Directory.Exists(natives))
        {
            problem = $"The onboardapi runtime at '{path}' has no native libraries for {PlatformRid} (runtimes/{PlatformRid}/native).";
            return null;
        }

        return s_loaded.GetOrAdd(lib, _ => new Lazy<OnboardApiRuntime>(() =>
        {
            // Before any native of the runtime loads: CycloneDDS reads its configuration once.
            CycloneDdsLog.RouteToStandardError();
            var context = new OnboardApiLoadContext(natives);
            return new OnboardApiRuntime(context.LoadFromAssemblyPath(lib), folder);
        })).Value;
    }

    /// <summary>The package extracted once per content hash under <paramref name="root"/>.</summary>
    private static string Extract(string nupkg, string root)
    {
        string hash;
        using (var stream = File.OpenRead(nupkg))
            hash = Convert.ToHexStringLower(SHA256.HashData(stream));
        var folder = Path.Combine(root, hash);
        if (!Directory.Exists(folder))
        {
            var staging = folder + ".partial-" + Guid.NewGuid().ToString("N");
            try
            {
                ZipFile.ExtractToDirectory(nupkg, staging);
                try { Directory.Move(staging, folder); }
                catch (IOException) when (Directory.Exists(folder)) { /* another load won; ours is removed below */ }
            }
            finally
            {
                // #10: a failed or lost extraction leaves no .partial-* folder behind.
                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            }
        }
        return folder;
    }

    /// <summary>The runtime's own context: managed dependencies from the host, natives from the package.</summary>
    private sealed class OnboardApiLoadContext(string nativeFolder) : AssemblyLoadContext("onboardapi")
    {
        protected override Assembly? Load(AssemblyName assemblyName) => null;

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
            => NativeFile(nativeFolder, unmanagedDllName) is { } file ? LoadUnmanagedDllFromPath(file) : IntPtr.Zero;
    }

    /// <summary>
    /// The native library <paramref name="name"/> names in <paramref name="folder"/>: the name as
    /// given, a <c>.dll</c>, or a shared object with or without <c>lib</c> and with or without a
    /// version (<c>libddsc.so</c>, <c>libddsc.so.0</c>, <c>libddsc.so.0.11.0</c>), the shortest
    /// version first (#10).
    /// </summary>
    internal static string? NativeFile(string folder, string name)
    {
        if (!Directory.Exists(folder)) return null;
        var bare = name.EndsWith(".so", StringComparison.Ordinal) ? name[..^3] : name;
        var stem = bare.StartsWith("lib", StringComparison.Ordinal) ? bare[3..] : bare;
        foreach (var candidate in new[] { name, name + ".dll", stem + ".dll", "lib" + stem + ".so", stem + ".so" })
        {
            var file = Path.Combine(folder, candidate);
            if (File.Exists(file)) return file;
        }
        return Directory.EnumerateFiles(folder, "lib" + stem + ".so.*")
            .Concat(Directory.EnumerateFiles(folder, stem + ".so.*"))
            .OrderBy(f => f.Length).ThenBy(f => f, StringComparer.Ordinal)
            .FirstOrDefault();
    }
}
