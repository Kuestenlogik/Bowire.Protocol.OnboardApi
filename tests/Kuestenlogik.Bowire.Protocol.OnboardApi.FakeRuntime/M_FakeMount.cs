// Copyright 2026 Küstenlogik
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections;
using System.Collections.Generic;

namespace onboardapidotnet
{
    // An interface that extends another, as the documented MultiMount extends
    // KinematicChain: the chain's messages are inherited, the chain itself has
    // no service or client of its own. The callback classes also carry a
    // public virtual Dispose, which is not a message.

    // Lists as the documented runtime has them: a class of its own that
    // implements IList<T>, with extra public members such as Capacity.
    public class M_FakeChain_DoubleVector : IList<double>
    {
        private readonly List<double> _items = new List<double>();
        public int Capacity { get => _items.Capacity; set => _items.Capacity = value; }
        public double this[int index] { get => _items[index]; set => _items[index] = value; }
        public int Count => _items.Count;
        public bool IsReadOnly => false;
        public void Add(double item) => _items.Add(item);
        public void Clear() => _items.Clear();
        public bool Contains(double item) => _items.Contains(item);
        public void CopyTo(double[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);
        public IEnumerator<double> GetEnumerator() => _items.GetEnumerator();
        public int IndexOf(double item) => _items.IndexOf(item);
        public void Insert(int index, double item) => _items.Insert(index, item);
        public bool Remove(double item) => _items.Remove(item);
        public void RemoveAt(int index) => _items.RemoveAt(index);
        IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();
    }

    public class M_FakeChain_AxisRotationType
    {
        public string AxisId { get; set; } = "";
        public M_FakeChain_DoubleVector Angle { get; set; } = new M_FakeChain_DoubleVector();
    }

    public class M_FakeChain_AxisRotationListType : IList<M_FakeChain_AxisRotationType>
    {
        private readonly List<M_FakeChain_AxisRotationType> _items = new List<M_FakeChain_AxisRotationType>();
        public int Capacity { get => _items.Capacity; set => _items.Capacity = value; }
        public M_FakeChain_AxisRotationType this[int index] { get => _items[index]; set => _items[index] = value; }
        public int Count => _items.Count;
        public bool IsReadOnly => false;
        public void Add(M_FakeChain_AxisRotationType item) => _items.Add(item);
        public void Clear() => _items.Clear();
        public bool Contains(M_FakeChain_AxisRotationType item) => _items.Contains(item);
        public void CopyTo(M_FakeChain_AxisRotationType[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);
        public IEnumerator<M_FakeChain_AxisRotationType> GetEnumerator() => _items.GetEnumerator();
        public int IndexOf(M_FakeChain_AxisRotationType item) => _items.IndexOf(item);
        public void Insert(int index, M_FakeChain_AxisRotationType item) => _items.Insert(index, item);
        public bool Remove(M_FakeChain_AxisRotationType item) => _items.Remove(item);
        public void RemoveAt(int index) => _items.RemoveAt(index);
        IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();
    }

    public abstract class M_FakeChain_IService
    {
        public virtual void NotifyAxisRotations(string InputSourceClientId, M_FakeChain_AxisRotationListType AxisRotations) { }
    }

    public abstract class M_FakeChain_IClient : IDisposable
    {
        public virtual void ReportAxisRotations(M_FakeChain_AxisRotationListType AxisRotations) { }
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

        public void ReportAxisRotations(M_FakeChain_AxisRotationListType AxisRotations)
            => FakeBus.Deliver(_domain, "FakeMount", _name, toServices: false, c => ((M_FakeChain_IClient)c).ReportAxisRotations(AxisRotations));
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

        public void NotifyAxisRotations(string InputSourceClientId, M_FakeChain_AxisRotationListType AxisRotations)
            => FakeBus.Deliver(_domain, "FakeMount", _name, toServices: true, c => ((M_FakeChain_IService)c).NotifyAxisRotations(InputSourceClientId, AxisRotations));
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
            FakeRuntimeState.OnCreate(name);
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
            FakeRuntimeState.OnCreate(name);
            _membership = FakeBus.Join(domainId, "FakeMount", name, isService: false, callbacks);
            _sender = new M_FakeMount_ClientSender(domainId, name);
        }

        public static M_FakeMount_Client create(int domainId, string name, M_FakeMount_IClient callbacks)
            => new M_FakeMount_Client(domainId, name, callbacks);

        public M_FakeMount_ClientSender send() => _sender;

        public void Dispose() => _membership.Dispose();
    }
}
