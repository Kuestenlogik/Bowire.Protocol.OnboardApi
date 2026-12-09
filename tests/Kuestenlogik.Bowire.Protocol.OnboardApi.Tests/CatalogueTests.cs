// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using Kuestenlogik.Bowire.Protocol.OnboardApi.Configuration;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Tests;

/// <summary>The runtime's generated public types become interfaces, messages and forms.</summary>
public sealed class CatalogueTests
{
    internal static IReadOnlyList<OnboardApiInterface> FakeCatalogue()
        => OnboardApiCatalogue.Read(OnboardApiRuntimeLoader.TryLoad(RuntimeLoaderTests.FakeFolder, out _)!.Assembly);

    private static OnboardApiConnection Connection(params OnboardApiEndpointConfig[] endpoints)
        => new("lab", 7, AllowSend: true, TrustedNetwork: false, endpoints);

    [Fact]
    public void Read_FindsBothInterfacesAndTheirMessagesWithDirections()
    {
        var catalogue = FakeCatalogue();

        Assert.Equal(["FakeCamera", "FakeMount", "FakeStick"], catalogue.Select(i => i.Name).Order(StringComparer.Ordinal));
        var stick = catalogue.Single(i => i.Name == "FakeStick");
        Assert.Equal(OnboardApiDirection.ToClient, stick.Messages.Single(m => m.Name == "ReportAxis").Direction);
        Assert.Equal(OnboardApiDirection.ToService, stick.Messages.Single(m => m.Name == "CmdCalibrate").Direction);
        var camera = catalogue.Single(i => i.Name == "FakeCamera");
        Assert.Equal(OnboardApiDirection.ToService, camera.Messages.Single(m => m.Name == "ConfigZoomLevel").Direction);
        Assert.Equal(OnboardApiDirection.ToClient, camera.Messages.Single(m => m.Name == "ReportZoomLevel").Direction);
    }

    [Fact]
    public void ToServices_StickAsService_OffersReportAxisAsUnaryAndCmdCalibrateAsStream()
    {
        var service = Assert.Single(OnboardApiCatalogue.ToServices(FakeCatalogue(),
            Connection(new OnboardApiEndpointConfig("FakeStick", "Bowire", OnboardApiRole.Service))));

        Assert.Equal("FakeStick", service.Name);
        Assert.Equal("Unary", service.Methods.Single(m => m.Name == "ReportAxis").MethodType);
        var calibrate = service.Methods.Single(m => m.Name == "CmdCalibrate");
        Assert.Equal("ServerStreaming", calibrate.MethodType);
        Assert.True(calibrate.ServerStreaming);
        Assert.Empty(calibrate.InputType.Fields);
    }

    [Fact]
    public void ToServices_CameraAsClient_OffersConfigZoomLevelAsUnaryAndReportZoomLevelAsStream()
    {
        var service = Assert.Single(OnboardApiCatalogue.ToServices(FakeCatalogue(),
            Connection(new OnboardApiEndpointConfig("FakeCamera", "Bowire", OnboardApiRole.Client))));

        Assert.Equal("Unary", service.Methods.Single(m => m.Name == "ConfigZoomLevel").MethodType);
        Assert.Equal("ServerStreaming", service.Methods.Single(m => m.Name == "ReportZoomLevel").MethodType);
    }

    [Fact]
    public void ToServices_OneInterfaceInBothRoles_NamesTheServiceSide()
    {
        var services = OnboardApiCatalogue.ToServices(FakeCatalogue(), Connection(
            new OnboardApiEndpointConfig("FakeStick", "Bowire", OnboardApiRole.Client),
            new OnboardApiEndpointConfig("FakeStick", "Bowire", OnboardApiRole.Service)));

        Assert.Equal(["FakeStick", "FakeStick (service)"], services.Select(s => s.Name));
    }

    [Fact]
    public void ToServices_AnInterfaceTheRuntimeDoesNotHave_IsLeftOut()
    {
        Assert.Empty(OnboardApiCatalogue.ToServices(FakeCatalogue(),
            Connection(new OnboardApiEndpointConfig("Nope", "Bowire", OnboardApiRole.Client))));
    }

    [Fact]
    public void ReportAxis_FormHasKeyAxisIndexAndValue()
    {
        var service = Assert.Single(OnboardApiCatalogue.ToServices(FakeCatalogue(),
            Connection(new OnboardApiEndpointConfig("FakeStick", "Bowire", OnboardApiRole.Service))));

        var axis = Assert.Single(service.Methods.Single(m => m.Name == "ReportAxis").InputType.Fields);
        Assert.Equal("Axis", axis.Name);
        Assert.Equal("message", axis.Type);
        Assert.Equal(
            [("KeyAxisIndex", "int32"), ("Value", "double")],
            axis.MessageType!.Fields.Select(f => (f.Name, f.Type)));
    }

    [Fact]
    public void Read_TouchesOnlyPublicMembers()
    {
        var stick = FakeCatalogue().Single(i => i.Name == "FakeStick");

        Assert.DoesNotContain(stick.Messages, m => m.Name is "CmdHidden" or "ReportHidden");
    }

    // R3: the plugin reads the runtime's public API only — no non-public
    // members, no method bodies (the runtime's EULA forbids analysing it).
    [Fact]
    public void Sources_NeverAskForNonPublicMembersOrMethodBodies()
    {
        var src = Path.Combine(RepoRoot(), "src");
        var offenders = Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => File.ReadAllText(f) is var text
                && (text.Contains("BindingFlags.NonPublic", StringComparison.Ordinal)
                    || text.Contains("GetMethodBody", StringComparison.Ordinal)
                    || text.Contains("GetManifestResource", StringComparison.Ordinal)))
            .ToList();

        Assert.Empty(offenders);
    }

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Bowire.Protocol.OnboardApi.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    // The documented MultiMount extends KinematicChain; its gimbal messages
    // are inherited and must be listed, a public Dispose must not.
    [Fact]
    public void Read_AnExtendedInterface_ListsInheritedMessagesAndNoDispose()
    {
        var mount = FakeCatalogue().Single(i => i.Name == "FakeMount");

        Assert.Equal(
            ["CmdPark", "NotifyAxisRotations", "ReportAxisRotations", "ReportMountStatus"],
            mount.Messages.Select(m => m.Name).Order(StringComparer.Ordinal));
        var notify = mount.Messages.Single(m => m.Name == "NotifyAxisRotations");
        Assert.Equal(OnboardApiDirection.ToService, notify.Direction);
        Assert.NotNull(notify.Send);
        Assert.NotNull(notify.Callback);
    }

    // A list class of the runtime is a repeated field of its element type,
    // never a message with Count and Capacity.
    [Fact]
    public void ToServices_TheRuntimesListTypes_AreRepeatedFields()
    {
        var connection = new OnboardApiConnection("lab", 1, true, false, [new OnboardApiEndpointConfig("FakeMount", "m", OnboardApiRole.Client)]);
        var notify = OnboardApiCatalogue.ToServices(FakeCatalogue(), connection).Single().Methods.Single(m => m.Name == "NotifyAxisRotations");

        var rotations = notify.InputType.Fields.Single(f => f.Name == "AxisRotations");
        Assert.True(rotations.IsRepeated);
        Assert.Equal("message", rotations.Type);
        Assert.Equal(["AxisId", "Angle"], rotations.MessageType!.Fields.Select(f => f.Name));
        var angle = rotations.MessageType.Fields.Single(f => f.Name == "Angle");
        Assert.True(angle.IsRepeated);
        Assert.Equal("double", angle.Type);
    }
}
