using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace TrayTemps
{
    internal static class DxgiAdapterInventory
    {
        private static readonly Guid FactoryId = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        private static readonly Regex PciIdentityPattern = new Regex(
            @"^PCI\\VEN_([0-9A-F]{4})&DEV_([0-9A-F]{4})&SUBSYS_([0-9A-F]{8})&REV_([0-9A-F]{2})(?:\\|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        [DllImport("dxgi.dll", ExactSpelling = true)]
        private static extern int CreateDXGIFactory1(ref Guid interfaceId, out IntPtr factory);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int EnumAdapters1(IntPtr factory, uint index, out IntPtr adapter);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetDesc1(IntPtr adapter, out AdapterDescription description);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct AdapterDescription
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Name;
            internal uint Vendor, Device, Subsystem, Revision;
            internal UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
            internal uint LuidLow;
            internal int LuidHigh;
            internal uint Flags;
        }

        internal sealed class Adapter
        {
            internal Adapter(string identity, ulong dedicatedBytes, ulong sharedBytes)
            {
                Identity = identity;
                DedicatedBytes = dedicatedBytes;
                SharedBytes = sharedBytes;
            }

            internal string Identity { get; }
            internal ulong DedicatedBytes { get; }
            internal ulong SharedBytes { get; }
        }

        internal static List<Adapter> Read()
        {
            var result = new List<Adapter>();
            IntPtr factory = IntPtr.Zero;
            try
            {
                Guid interfaceId = FactoryId;
                if (CreateDXGIFactory1(ref interfaceId, out factory) < 0 || factory == IntPtr.Zero)
                    return result;

                // IDXGIFactory1::EnumAdapters1 and IDXGIAdapter1::GetDesc1 follow
                // their inherited COM methods at slots 12 and 10 respectively.
                var enumerate = Marshal.GetDelegateForFunctionPointer<EnumAdapters1>(MethodAddress(factory, 12));
                for (uint index = 0; index < 64; index++)
                {
                    if (enumerate(factory, index, out IntPtr adapter) < 0 || adapter == IntPtr.Zero)
                        break;
                    try
                    {
                        var describe = Marshal.GetDelegateForFunctionPointer<GetDesc1>(MethodAddress(adapter, 10));
                        if (describe(adapter, out AdapterDescription item) >= 0 && (item.Flags & 3) == 0 &&
                            item.Vendor != 0 && item.Device != 0)
                        {
                            result.Add(new Adapter(
                                $"{item.Vendor:X4}:{item.Device:X4}:{item.Subsystem:X8}:{item.Revision:X2}",
                                item.DedicatedVideoMemory.ToUInt64(), item.SharedSystemMemory.ToUInt64()));
                        }
                    }
                    finally
                    {
                        Marshal.Release(adapter);
                    }
                }
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine("Reading DXGI adapter inventory failed: " + error);
                result.Clear();
            }
            finally
            {
                if (factory != IntPtr.Zero)
                    Marshal.Release(factory);
            }

            return result;
        }

        internal static Adapter Match(string pnpId, IEnumerable<string> windowsPnpIds, IEnumerable<Adapter> adapters)
        {
            string identity = GetPciIdentity(pnpId);
            if (identity == null || windowsPnpIds.Count(id => GetPciIdentity(id) == identity) != 1)
                return null;

            var matches = adapters.Where(adapter => adapter.Identity == identity).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }

        private static string GetPciIdentity(string pnpId)
        {
            Match match = PciIdentityPattern.Match(pnpId ?? "");
            return match.Success
                ? string.Join(":", match.Groups.Cast<Group>().Skip(1).Select(part => part.Value.ToUpperInvariant()))
                : null;
        }

        private static IntPtr MethodAddress(IntPtr instance, int slot) =>
            Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size);
    }
}
