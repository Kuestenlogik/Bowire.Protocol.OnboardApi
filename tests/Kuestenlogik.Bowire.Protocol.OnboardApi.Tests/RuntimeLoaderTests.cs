// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.IO.Compression;
using System.Runtime.Loader;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Tests;

/// <summary>
/// The user's runtime is loaded from the package they downloaded or its
/// extracted folder, in a load context of its own.
/// </summary>
public sealed class RuntimeLoaderTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("onboardapi-loader-").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    internal static string FakeFolder => Path.Combine(AppContext.BaseDirectory, "fake-runtime");

    [Fact]
    public void TryLoad_TheFakeFolder_LoadsTheAssembly()
    {
        var runtime = OnboardApiRuntimeLoader.TryLoad(FakeFolder, out var problem, _temp);

        Assert.Null(problem);
        Assert.NotNull(runtime);
        Assert.Equal("onboardapidotnet", runtime.Assembly.GetName().Name);
        Assert.NotSame(AssemblyLoadContext.Default, AssemblyLoadContext.GetLoadContext(runtime.Assembly));
    }

    [Fact]
    public void TryLoad_AZipNupkgOfTheFake_ExtractsAndLoads()
    {
        var nupkg = Path.Combine(_temp, "onboardapidotnet.9.10.0.nupkg");
        ZipFile.CreateFromDirectory(FakeFolder, nupkg);

        // The loaded assembly stays locked for the life of the process, so the
        // extraction goes where the test run's output lies, not into _temp.
        var extractRoot = Path.Combine(AppContext.BaseDirectory, "loader-extract", Guid.NewGuid().ToString("N"));
        var runtime = OnboardApiRuntimeLoader.TryLoad(nupkg, out var problem, extractRoot);

        Assert.Null(problem);
        Assert.Equal("onboardapidotnet", runtime!.Assembly.GetName().Name);
        Assert.True(File.Exists(Path.Combine(runtime.Folder, "lib", "netstandard2.1", "onboardapidotnet.dll")));
    }

    [Fact]
    public void TryLoad_AFolderWithoutTheLib_ExplainsWhatIsMissing()
    {
        var runtime = OnboardApiRuntimeLoader.TryLoad(_temp, out var problem, _temp);

        Assert.Null(runtime);
        Assert.Contains("lib/netstandard2.1/onboardapidotnet.dll", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void TryLoad_APathThatDoesNotExist_SaysSo()
    {
        var missing = Path.Combine(_temp, "nowhere");

        Assert.Null(OnboardApiRuntimeLoader.TryLoad(missing, out var problem, _temp));
        Assert.Contains(missing, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void TryLoad_NativesOnlyForAnotherPlatform_NamesThisPlatform()
    {
        var folder = Path.Combine(_temp, "other-rid");
        CopyDirectory(FakeFolder, folder);
        Directory.CreateDirectory(Path.Combine(folder, "runtimes", "android-arm64", "native"));

        Assert.Null(OnboardApiRuntimeLoader.TryLoad(folder, out var problem, _temp));
        Assert.Contains(OnboardApiRuntimeLoader.PlatformRid, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void TryLoad_TwiceTheSamePath_LoadsOnce()
    {
        var first = OnboardApiRuntimeLoader.TryLoad(FakeFolder, out _, _temp);
        var second = OnboardApiRuntimeLoader.TryLoad(FakeFolder, out _, _temp);

        Assert.Same(first, second);
    }

    private static void CopyDirectory(string from, string to)
    {
        foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(dir.Replace(from, to, StringComparison.Ordinal));
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, file.Replace(from, to, StringComparison.Ordinal));
    }
    /// <summary>#10: unversioned and versioned shared objects are found, the shortest version first.</summary>
    [Theory]
    [InlineData("ddsc", "libddsc.so")]
    [InlineData("ddsc", "libddsc.so.0")]
    [InlineData("libddsc.so", "libddsc.so.0")]
    [InlineData("ddsc", "ddsc.dll")]
    [InlineData("onboardapi_native", "onboardapi_native.so")]
    public void NativeFile_FindsTheLibraryUnderItsPlatformsName(string requested, string present)
    {
        File.WriteAllText(Path.Combine(_temp, present), "");

        Assert.Equal(Path.Combine(_temp, present), OnboardApiRuntimeLoader.NativeFile(_temp, requested));
    }

    [Fact]
    public void NativeFile_SeveralVersions_TakesTheShortest()
    {
        foreach (var name in new[] { "libddsc.so.0.11.0", "libddsc.so.0" })
            File.WriteAllText(Path.Combine(_temp, name), "");

        Assert.Equal(Path.Combine(_temp, "libddsc.so.0"), OnboardApiRuntimeLoader.NativeFile(_temp, "ddsc"));
    }

    [Fact]
    public void NativeFile_NothingThere_IsNull()
    {
        Assert.Null(OnboardApiRuntimeLoader.NativeFile(_temp, "ddsc"));
        Assert.Null(OnboardApiRuntimeLoader.NativeFile(Path.Combine(_temp, "missing"), "ddsc"));
    }

    /// <summary>#10: a package that cannot be extracted leaves no <c>.partial-*</c> folder behind.</summary>
    [Fact]
    public void TryLoad_APackageThatIsNoZip_LeavesNoPartialFolder()
    {
        var nupkg = Path.Combine(_temp, "broken.nupkg");
        File.WriteAllText(nupkg, "not a zip");
        var extractRoot = Path.Combine(_temp, "extract");
        Directory.CreateDirectory(extractRoot);

        Assert.ThrowsAny<InvalidDataException>(() => OnboardApiRuntimeLoader.TryLoad(nupkg, out _, extractRoot));

        Assert.Empty(Directory.EnumerateFileSystemEntries(extractRoot));
    }
}
