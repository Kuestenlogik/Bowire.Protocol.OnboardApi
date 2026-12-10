// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System;

namespace onboardapidotnet
{
    public class M_FakeCamera_ZoomLevelType
    {
        public int Level { get; set; }
    }


    /// <summary>A C++-style enum that does not start at zero.</summary>
    public enum M_FakeCamera_ModeType
    {
        Day = 1,
        Night = 2,
    }

    /// <summary>What a camera service receives.</summary>
    public abstract class M_FakeCamera_IService
    {
        public virtual void ConfigZoomLevel(M_FakeCamera_ZoomLevelType Level) { }
        public virtual void CmdSetMode(M_FakeCamera_ModeType Mode, string Label) { }
    }

    /// <summary>What a camera client receives.</summary>
    public abstract class M_FakeCamera_IClient
    {
        public virtual void ReportZoomLevel(M_FakeCamera_ZoomLevelType Level, bool IsRemoved) { }
    }

    public sealed class M_FakeCamera_ServiceSender
    {
        private readonly int _domain; private readonly string _name;
        internal M_FakeCamera_ServiceSender(int domain, string name) { _domain = domain; _name = name; }

        public void ReportZoomLevel(M_FakeCamera_ZoomLevelType Level, bool IsRemoved)
            => FakeBus.Deliver(_domain, "FakeCamera", _name, toServices: false, c => ((M_FakeCamera_IClient)c).ReportZoomLevel(Level, IsRemoved));
    }

    public sealed class M_FakeCamera_ClientSender
    {
        private readonly int _domain; private readonly string _name;
        internal M_FakeCamera_ClientSender(int domain, string name) { _domain = domain; _name = name; }

        public void ConfigZoomLevel(M_FakeCamera_ZoomLevelType Level)
            => FakeBus.Deliver(_domain, "FakeCamera", _name, toServices: true, c => ((M_FakeCamera_IService)c).ConfigZoomLevel(Level));

        /// <summary>Like a wrapper around std::string, a null label is refused.</summary>
        public void CmdSetMode(M_FakeCamera_ModeType Mode, string Label)
        {
            if (Label is null) throw new ArgumentNullException(nameof(Label), "null string");
            FakeBus.Deliver(_domain, "FakeCamera", _name, toServices: true, c => ((M_FakeCamera_IService)c).CmdSetMode(Mode, Label));
        }
    }

    public sealed class M_FakeCamera_Service : IDisposable
    {
        private readonly IDisposable _membership;
        private readonly M_FakeCamera_ServiceSender _sender;
        private M_FakeCamera_Service(int domainId, string name, M_FakeCamera_IService callbacks)
        {
            FakeRuntimeState.OnCreate(name);
            _membership = FakeBus.Join(domainId, "FakeCamera", name, isService: true, callbacks);
            _sender = new M_FakeCamera_ServiceSender(domainId, name);
        }

        public static M_FakeCamera_Service create(int domainId, string name, M_FakeCamera_IService callbacks)
            => new M_FakeCamera_Service(domainId, name, callbacks);

        public M_FakeCamera_ServiceSender send() => _sender;

        public void Dispose() => _membership.Dispose();
    }

    public sealed class M_FakeCamera_Client : IDisposable
    {
        private readonly IDisposable _membership;
        private readonly M_FakeCamera_ClientSender _sender;
        private M_FakeCamera_Client(int domainId, string name, M_FakeCamera_IClient callbacks)
        {
            FakeRuntimeState.OnCreate(name);
            _membership = FakeBus.Join(domainId, "FakeCamera", name, isService: false, callbacks);
            _sender = new M_FakeCamera_ClientSender(domainId, name);
        }

        public static M_FakeCamera_Client create(int domainId, string name, M_FakeCamera_IClient callbacks)
            => new M_FakeCamera_Client(domainId, name, callbacks);

        public M_FakeCamera_ClientSender send() => _sender;

        public void Dispose() => _membership.Dispose();
    }
}
