// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Tests;

/// <summary>
/// CycloneDDS never writes to standard output, where <c>bowire mcp serve</c> over stdio
/// carries only protocol messages (#25): the runtime loads with a <c>CYCLONEDDS_URI</c>
/// that native code reads, and one the user set stays theirs.
/// </summary>
public sealed class CycloneDdsLogTests
{
    private static string UniqueName() => "BOWIRE_ONBOARDAPI_TEST_" + Guid.NewGuid().ToString("N");

    [Fact]
    public void SetIfUnset_AnUnsetVariable_IsSeenByNativeAndManagedCode()
    {
        var name = UniqueName();
        try
        {
            Assert.True(NativeEnvironment.SetIfUnset(name, "<Tracing/>"));

            Assert.Equal("<Tracing/>", NativeEnvironment.Get(name));
            Assert.Equal("<Tracing/>", Environment.GetEnvironmentVariable(name));
        }
        finally
        {
            NativeEnvironment.Remove(name);
        }
    }

    [Fact]
    public void SetIfUnset_AVariableTheUserSet_IsLeftAsItIs()
    {
        var name = UniqueName();
        try
        {
            Assert.True(NativeEnvironment.SetIfUnset(name, "file:///etc/cyclonedds.xml"));

            Assert.False(NativeEnvironment.SetIfUnset(name, CycloneDdsLog.StandardErrorOnly));
            Assert.Equal("file:///etc/cyclonedds.xml", NativeEnvironment.Get(name));
        }
        finally
        {
            NativeEnvironment.Remove(name);
        }
    }

    [Fact]
    public void Remove_TakesTheVariableAwayForNativeAndManagedCode()
    {
        var name = UniqueName();
        NativeEnvironment.SetIfUnset(name, "x");

        NativeEnvironment.Remove(name);

        Assert.True(string.IsNullOrEmpty(NativeEnvironment.Get(name)));
        Assert.Null(Environment.GetEnvironmentVariable(name));
    }

    [Fact]
    public void StandardErrorOnly_MovesTheLogAndNothingElse()
        => Assert.Equal("<Tracing><OutputFile>stderr</OutputFile></Tracing>", CycloneDdsLog.StandardErrorOnly);

    [Fact]
    public void TryLoad_LeavesCycloneDdsAConfigurationNativeCodeReads()
    {
        var temp = Directory.CreateTempSubdirectory("onboardapi-cyclone-").FullName;
        try
        {
            Assert.NotNull(OnboardApiRuntimeLoader.TryLoad(RuntimeLoaderTests.FakeFolder, out _, temp));

            Assert.False(string.IsNullOrEmpty(NativeEnvironment.Get(CycloneDdsLog.Variable)));
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }
}
