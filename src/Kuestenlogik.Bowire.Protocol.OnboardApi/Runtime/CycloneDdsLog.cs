// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;

/// <summary>
/// Keeps CycloneDDS, which the onboardapi runtime is built on, off standard output (#25).
/// Without a <c>CYCLONEDDS_URI</c> CycloneDDS writes a warning about it to standard output,
/// and on <c>bowire mcp serve</c> over stdio that line is no protocol message. Before the
/// runtime's natives load, a missing <c>CYCLONEDDS_URI</c> is set to a configuration that
/// only moves CycloneDDS's log to standard error; every other setting keeps its default.
/// A <c>CYCLONEDDS_URI</c> the user set is left as it is.
/// </summary>
internal static class CycloneDdsLog
{
    /// <summary>The variable CycloneDDS reads its configuration from.</summary>
    public const string Variable = "CYCLONEDDS_URI";

    /// <summary>The configuration set when the user set none: the log on standard error.</summary>
    public const string StandardErrorOnly = "<Tracing><OutputFile>stderr</OutputFile></Tracing>";

    /// <summary>
    /// Sets <see cref="Variable"/> to <see cref="StandardErrorOnly"/> unless it is set.
    /// True when this call set it.
    /// </summary>
    public static bool RouteToStandardError() => NativeEnvironment.SetIfUnset(Variable, StandardErrorOnly);
}

/// <summary>
/// The process environment as native code reads it. .NET's
/// <see cref="Environment.SetEnvironmentVariable(string, string)"/> does not reach the C
/// runtime's copy on Linux, and on Windows not the copy the C runtime took at start-up,
/// so a native library calling <c>getenv</c> would not see it.
/// </summary>
internal static partial class NativeEnvironment
{
    /// <summary>The variable as native code sees it, or <c>null</c>.</summary>
    public static string? Get(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (OperatingSystem.IsWindows())
        {
            var wide = WindowsGet(name);
            return wide == IntPtr.Zero ? null : Marshal.PtrToStringUni(wide);
        }
        var pointer = UnixGet(name);
        return pointer == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(pointer);
    }

    /// <summary>Sets the variable for managed and native code unless it is set. True when set here.</summary>
    public static bool SetIfUnset(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentException.ThrowIfNullOrEmpty(value);
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)) || !string.IsNullOrEmpty(Get(name)))
            return false;
        var failed = OperatingSystem.IsWindows() ? WindowsPut(name, value) : UnixSet(name, value, overwrite: 0);
        if (failed != 0) return false;
        Environment.SetEnvironmentVariable(name, value);
        return true;
    }

    /// <summary>Removes the variable for managed and native code (tests).</summary>
    internal static void Remove(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (OperatingSystem.IsWindows()) WindowsPut(name, string.Empty);
        else UnixUnset(name);
        Environment.SetEnvironmentVariable(name, null);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("libc", EntryPoint = "getenv", StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr UnixGet(string name);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("libc", EntryPoint = "setenv", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int UnixSet(string name, string value, int overwrite);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("libc", EntryPoint = "unsetenv", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int UnixUnset(string name);

    // The universal C runtime the natives link against: _wputenv_s changes its copy and the
    // process's; _wgetenv reads its copy (the pointer stays owned by the C runtime).
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ucrtbase.dll", EntryPoint = "_wputenv_s", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int WindowsPut(string name, string value);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ucrtbase.dll", EntryPoint = "_wgetenv", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr WindowsGet(string name);
}
