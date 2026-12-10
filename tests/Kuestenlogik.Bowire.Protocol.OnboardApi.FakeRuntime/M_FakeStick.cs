// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System;

namespace onboardapidotnet
{
    public class M_FakeStick_AxisType
    {
        public int KeyAxisIndex { get; set; }
        public double Value { get; set; }
    }

    public class M_FakeStick_CalibrationType
    {
        public string Mode { get; set; } = "";
    }

    /// <summary>What a stick service receives.</summary>
    public abstract class M_FakeStick_IService
    {
        public virtual void CmdCalibrate(M_FakeStick_CalibrationType C) { }
    }

    /// <summary>What a stick client receives.</summary>
    public abstract class M_FakeStick_IClient
    {
        public virtual void ReportAxis(M_FakeStick_AxisType Axis) { }

        // Not public: the plugin must never override or list it.
        protected virtual void ReportHidden(int Code) { }
    }

    public sealed class M_FakeStick_ServiceSender
    {
        private readonly int _domain; private readonly string _name;
        internal M_FakeStick_ServiceSender(int domain, string name) { _domain = domain; _name = name; }

        public void ReportAxis(M_FakeStick_AxisType Axis)
            => FakeBus.Deliver(_domain, "FakeStick", _name, toServices: false, c => ((M_FakeStick_IClient)c).ReportAxis(Axis));
    }

    public sealed class M_FakeStick_ClientSender
    {
        private readonly int _domain; private readonly string _name;
        internal M_FakeStick_ClientSender(int domain, string name) { _domain = domain; _name = name; }

        public void CmdCalibrate(M_FakeStick_CalibrationType C)
            => FakeBus.Deliver(_domain, "FakeStick", _name, toServices: true, c => ((M_FakeStick_IService)c).CmdCalibrate(C));

        // Not public: the plugin must never see it (it uses the public API only).
        private void CmdHidden(int Code) { _ = Code; }
    }

    public sealed class M_FakeStick_Service : IDisposable
    {
        private readonly IDisposable _membership;
        private readonly M_FakeStick_ServiceSender _sender;
        private M_FakeStick_Service(int domainId, string name, M_FakeStick_IService callbacks)
        {
            FakeRuntimeState.OnCreate(name);
            _membership = FakeBus.Join(domainId, "FakeStick", name, isService: true, callbacks);
            _sender = new M_FakeStick_ServiceSender(domainId, name);
        }

        public static M_FakeStick_Service create(int domainId, string name, M_FakeStick_IService callbacks)
            => new M_FakeStick_Service(domainId, name, callbacks);

        public M_FakeStick_ServiceSender send() => _sender;

        public void Dispose() => _membership.Dispose();
    }

    public sealed class M_FakeStick_Client : IDisposable
    {
        private readonly IDisposable _membership;
        private readonly M_FakeStick_ClientSender _sender;
        private M_FakeStick_Client(int domainId, string name, M_FakeStick_IClient callbacks)
        {
            FakeRuntimeState.OnCreate(name);
            _membership = FakeBus.Join(domainId, "FakeStick", name, isService: false, callbacks);
            _sender = new M_FakeStick_ClientSender(domainId, name);
        }

        public static M_FakeStick_Client create(int domainId, string name, M_FakeStick_IClient callbacks)
            => new M_FakeStick_Client(domainId, name, callbacks);

        public M_FakeStick_ClientSender send() => _sender;

        public void Dispose() => _membership.Dispose();
    }
}
