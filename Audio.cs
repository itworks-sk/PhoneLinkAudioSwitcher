using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace PhoneLinkAudio
{
    internal sealed class Endpoint
    {
        public readonly string Id;
        public readonly string Name;

        public Endpoint(string id, string name) { Id = id; Name = name; }
        public override string ToString() { return Name; }
    }

    internal sealed class Audio : IDisposable
    {
        private readonly Devices devices = (Devices)new DeviceEnumerator();
        private Policy policy;

        public List<Endpoint> Outputs()
        {
            var results = new List<Endpoint>();
            Collection collection;
            devices.EnumAudioEndpoints(0, 1, out collection);
            try
            {
                uint count;
                collection.GetCount(out count);
                for (uint index = 0; index < count; index++)
                {
                    Device device;
                    collection.Item(index, out device);
                    try
                    {
                        string id;
                        device.GetId(out id);
                        results.Add(new Endpoint(id, ReadName(device, id)));
                    }
                    finally { Release(device); }
                }
            }
            finally { Release(collection); }
            results.Sort((left, right) => StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name));
            return results;
        }

        public string DefaultId(int flow, int role)
        {
            Device device;
            devices.GetDefaultAudioEndpoint(flow, role, out device);
            try
            {
                string id;
                device.GetId(out id);
                return id;
            }
            finally { Release(device); }
        }

        public void SetDefault(string id, int role)
        {
            CheckRoutingAvailable();
            policy.SetDefaultEndpoint(id, role);
        }

        public void CheckRoutingAvailable()
        {
            if (policy == null)
                policy = (Policy)new PolicyClient();
        }

        public bool IsEndpointActive(string id)
        {
            Device device;
            try { devices.GetDevice(id, out device); }
            catch (COMException error)
            {
                if ((uint)error.ErrorCode == 0x80070490)
                    return false;
                throw;
            }
            try
            {
                uint state;
                device.GetState(out state);
                return state == 1;
            }
            finally { Release(device); }
        }

        public bool HasActiveSession(string id, Func<string, string, uint, bool> matches)
        {
            Device device;
            devices.GetDevice(id, out device);
            object managerObject = null;
            Sessions sessions = null;
            try
            {
                var iid = typeof(SessionManager).GUID;
                device.Activate(ref iid, 23, IntPtr.Zero, out managerObject);
                ((SessionManager)managerObject).GetSessionEnumerator(out sessions);
                int count;
                sessions.GetCount(out count);
                for (int index = 0; index < count; index++)
                {
                    object session;
                    sessions.GetSession(index, out session);
                    try
                    {
                        if (MatchesActiveSession((Session)session, matches))
                            return true;
                    }
                    finally { Release(session); }
                }
                return false;
            }
            finally
            {
                Release(sessions);
                Release(managerObject);
                Release(device);
            }
        }

        private static bool MatchesActiveSession(Session session, Func<string, string, uint, bool> matches)
        {
            int state;
            if (session.GetState(out state) < 0 || state != 1)
                return false;
            string name, identity;
            uint pid;
            session.GetDisplayName(out name);
            session.GetSessionIdentifier(out identity);
            session.GetProcessId(out pid);
            return matches(name ?? "", identity ?? "", pid);
        }

        private static string ReadName(Device device, string fallback)
        {
            PropertyStore store;
            device.OpenPropertyStore(0, out store);
            var key = new PropertyKey { Format = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 };
            var value = new PropertyValue();
            try
            {
                store.GetValue(ref key, out value);
                return value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) ?? fallback : fallback;
            }
            finally
            {
                PropVariantClear(ref value);
                Release(store);
            }
        }

        public void Dispose()
        {
            Release(policy);
            Release(devices);
        }

        private static void Release(object instance)
        {
            if (instance != null) Marshal.ReleaseComObject(instance);
        }

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PropertyValue value);

        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey { public Guid Format; public uint Id; }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PropertyValue
        {
            [FieldOffset(0)] public ushort Type;
            [FieldOffset(8)] public IntPtr Pointer;
        }

        [ComImport, Guid("bcde0395-e52f-467c-8e3d-c4579291692e")]
        private class DeviceEnumerator { }

        [ComImport, Guid("a95664d2-9614-4f35-a746-de8db63617e6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface Devices
        {
            void EnumAudioEndpoints(int flow, uint stateMask, out Collection collection);
            void GetDefaultAudioEndpoint(int flow, int role, out Device device);
            void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out Device device);
        }

        [ComImport, Guid("0bd7a1be-7a1a-44db-8397-cc5392387b5e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface Collection
        {
            void GetCount(out uint count);
            void Item(uint index, out Device device);
        }

        [ComImport, Guid("d666063f-1587-4e43-81f1-b948e807363f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface Device
        {
            void Activate(ref Guid iid, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
            void OpenPropertyStore(uint access, out PropertyStore store);
            void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            void GetState(out uint state);
        }

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface PropertyStore
        {
            void GetCount(out uint count);
            void GetAt(uint index, out PropertyKey key);
            void GetValue(ref PropertyKey key, out PropertyValue value);
        }

        [ComImport, Guid("77aa99a0-1bd6-484f-8bc7-2c654c9a9b6f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface SessionManager
        {
            void GetAudioSessionControl();
            void GetSimpleAudioVolume();
            void GetSessionEnumerator(out Sessions sessions);
        }

        [ComImport, Guid("e2f5bb11-0570-40ca-acdd-3aa01277dee8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface Sessions
        {
            void GetCount(out int count);
            void GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
        }

        [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface Session
        {
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetDisplayName();
            void GetIconPath();
            void SetIconPath();
            void GetGroupingParam();
            void SetGroupingParam();
            void RegisterAudioSessionNotification();
            void UnregisterAudioSessionNotification();
            [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string identifier);
            void GetSessionInstanceIdentifier();
            [PreserveSig] int GetProcessId(out uint pid);
        }

        // Windows exposes endpoint selection through this undocumented COM interface.
        [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
        private class PolicyClient { }

        [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface Policy
        {
            void GetMixFormat();
            void GetDeviceFormat();
            void ResetDeviceFormat();
            void SetDeviceFormat();
            void GetProcessingPeriod();
            void SetProcessingPeriod();
            void GetShareMode();
            void SetShareMode();
            void GetPropertyValue();
            void SetPropertyValue();
            void SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        }
    }
}
