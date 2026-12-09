// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System;

namespace onboardapidotnet
{
    // An interface that extends another, as the documented MultiMount extends
    // KinematicChain: the chain's messages are inherited, the chain itself has
    // no service or client of its own. The callback classes also carry a
    // public virtual Dispose, which is not a message.

    public abstract class M_FakeChain_IService
    {
        public virtual void NotifyAxisRotations(double[] Angles) { }
    }

    public abstract class M_FakeChain_IClient : IDisposable
    {
        public virtual void ReportAxisRotations(double[] Angles) { }
        public virtual void Dispose() { }
    }

    public abstract class M_FakeMount_IService : M_FakeChain_IService
    {
        public virtual void CmdPark(bool Park) { }
    }

    public abstract class M_FakeMount_IClient : M_FakeChain_IClient
    {
        public virtual void ReportMountStatus(int Status, bool IsRemoved) { }
    }

    public class M_FakeChain_ServiceSender
    {
        protected readonly int _domain; protected readonly string _name;
        internal M_FakeChain_ServiceSender(int domain, string name) { _domain = domain; _name = name; }

        public void ReportAxisRotations(double[] Angles)
            => FakeBus.Deliver(_domain, "FakeMount", _name, toServices: false, c => ((M_FakeChain_IClient)c).ReportAxisRotations(Angles));
    }

    public sealed class M_FakeMount_ServiceSender : M_FakeChain_ServiceSender
    {
        internal M_FakeMount_ServiceSender(int domain, string name) : base(domain, name) { }

        public void ReportMountStatus(int Status, bool IsRemoved)
            => FakeBus.Deliver(_domain, "FakeMount", _name, toServices: false, c => ((M_FakeMount_IClient)c).ReportMountStatus(Status, IsRemoved));
    }

    public class M_FakeChain_ClientSender
    {
        protected readonly int _domain; protected readonly string _name;
        internal M_FakeChain_ClientSender(int domain, string name) { _domain = domain; _name = name; }

        public void NotifyAxisRotations(double[] Angles)
            => FakeBus.Deliver(_domain, "FakeMount", _name, toServices: true, c => ((M_FakeChain_IService)c).NotifyAxisRotations(Angles));
    }

    public sealed class M_FakeMount_ClientSender : M_FakeChain_ClientSender
    {
        internal M_FakeMount_ClientSender(int domain, string name) : base(domain, name) { }

        public void CmdPark(bool Park)
            => FakeBus.Deliver(_domain, "FakeMount", _name, toServices: true, c => ((M_FakeMount_IService)c).CmdPark(Park));
    }

    public sealed class M_FakeMount_Service : IDisposable
    {
        private readonly IDisposable _membership;
        private readonly M_FakeMount_ServiceSender _sender;
        private M_FakeMount_Service(int domainId, string name, M_FakeMount_IService callbacks)
        {
            _membership = FakeBus.Join(domainId, "FakeMount", name, isService: true, callbacks);
            _sender = new M_FakeMount_ServiceSender(domainId, name);
        }

        public static M_FakeMount_Service create(int domainId, string name, M_FakeMount_IService callbacks)
            => new M_FakeMount_Service(domainId, name, callbacks);

        public M_FakeMount_ServiceSender send() => _sender;

        public void Dispose() => _membership.Dispose();
    }

    public sealed class M_FakeMount_Client : IDisposable
    {
        private readonly IDisposable _membership;
        private readonly M_FakeMount_ClientSender _sender;
        private M_FakeMount_Client(int domainId, string name, M_FakeMount_IClient callbacks)
        {
            _membership = FakeBus.Join(domainId, "FakeMount", name, isService: false, callbacks);
            _sender = new M_FakeMount_ClientSender(domainId, name);
        }

        public static M_FakeMount_Client create(int domainId, string name, M_FakeMount_IClient callbacks)
            => new M_FakeMount_Client(domainId, name, callbacks);

        public M_FakeMount_ClientSender send() => _sender;

        public void Dispose() => _membership.Dispose();
    }
}
