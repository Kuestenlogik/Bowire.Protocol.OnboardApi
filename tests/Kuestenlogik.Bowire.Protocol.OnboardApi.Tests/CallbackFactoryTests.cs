// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using Kuestenlogik.Bowire.Protocol.OnboardApi.Runtime;

namespace Kuestenlogik.Bowire.Protocol.OnboardApi.Tests;

/// <summary>
/// The factory emits one callback type per callback class into one shared
/// module; the runtime can be loaded more than once (a host with two runtime
/// paths, a test next to the plugin), and endpoints are created concurrently.
/// </summary>
public sealed class CallbackFactoryTests
{
    // Two callback classes of the same name from two loaded copies of a runtime.
    [Fact]
    public void Create_TwoCallbackClassesOfTheSameName_BothGetTheirType()
    {
        var name = "M_Twin" + Guid.NewGuid().ToString("N") + "_IClient";
        var first = CallbackClass(name);
        var second = CallbackClass(name);

        var a = OnboardApiCallbackFactory.Create(first, (_, _) => { });
        var b = OnboardApiCallbackFactory.Create(second, (_, _) => { });

        Assert.IsAssignableFrom(first, a);
        Assert.IsAssignableFrom(second, b);
    }

    [Fact]
    public async Task Create_ManyCallersForOneNewClassAtOnce_AllGetOneType()
    {
        var callbackClass = CallbackClass("M_Race" + Guid.NewGuid().ToString("N") + "_IService");
        using var start = new Barrier(8);

        var created = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            start.SignalAndWait(TestContext.Current.CancellationToken);
            return OnboardApiCallbackFactory.Create(callbackClass, (_, _) => { });
        })));

        Assert.Single(created.Select(c => c.GetType()).Distinct());
    }

    private static Type CallbackClass(string name)
    {
        var module = AssemblyBuilder
            .DefineDynamicAssembly(new AssemblyName("FakeRuntimeCopy" + Guid.NewGuid().ToString("N")), AssemblyBuilderAccess.Run)
            .DefineDynamicModule("Copy");
        var type = module.DefineType(name, TypeAttributes.Public | TypeAttributes.Class);
        type.DefineDefaultConstructor(MethodAttributes.Public);
        return type.CreateType();
    }
    /// <summary>#10: what the factory cannot subclass faithfully is refused, naming the class and member.</summary>
    [Theory]
    [InlineData(typeof(ByReference), "ReportAxis", "'value' by reference")]
    [InlineData(typeof(Overloaded), "ReportAxis", "2 overloads")]
    [InlineData(typeof(AbstractHelper), "Helper", "abstract but no message")]
    public void Create_ACallbackClassItCannotSubclass_IsRefusedByName(Type callbackClass, string member, string why)
    {
        var refused = Assert.Throws<NotSupportedException>(() => OnboardApiCallbackFactory.Create(callbackClass, (_, _) => { }));

        Assert.Contains(callbackClass.Name, refused.Message, StringComparison.Ordinal);
        Assert.Contains(member, refused.Message, StringComparison.Ordinal);
        Assert.Contains(why, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EnsureSupported_AnOrdinaryCallbackClass_Passes()
        => OnboardApiCallbackFactory.EnsureSupported(typeof(Ordinary));

    internal abstract class ByReference
    {
        public virtual void ReportAxis(ref int value) { }
    }

    internal abstract class Overloaded
    {
        public virtual void ReportAxis(int value) { }

        public virtual void ReportAxis(int value, double extra) { }
    }

    internal abstract class AbstractHelper
    {
        public virtual void ReportAxis(int value) { }

        public abstract void Helper();
    }

    internal abstract class Ordinary
    {
        public virtual void ReportAxis(int value) { }

        public virtual void Dispose() { }
    }
}
