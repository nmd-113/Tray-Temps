using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;

namespace TrayTemps
{
    internal static class WmiQueryHelper
    {
        internal static List<ManagementObject> WmiQuery(string query)
        {
            TryWmiQuery(query, out List<ManagementObject> list);
            return list;
        }

        internal static bool TryWmiQuery(string query, out List<ManagementObject> list)
        {
            list = new List<ManagementObject>();

            try
            {
                using (var searcher = new ManagementObjectSearcher(query))
                using (var results = searcher.Get())
                {
                    foreach (ManagementObject obj in results.Cast<ManagementObject>())
                        list.Add(obj);
                }

                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("WmiQuery failed: " + ex);
                DisposeAll(list);
                list.Clear();
                return false;
            }
        }

        internal static List<ManagementObject> WmiQuery(string scopePath, string query)
        {
            var list = new List<ManagementObject>();

            try
            {
                var scope = new ManagementScope(scopePath);
                using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(query)))
                using (var results = searcher.Get())
                {
                    foreach (ManagementObject obj in results.Cast<ManagementObject>())
                        list.Add(obj);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("WmiQuery (scoped) failed: " + ex);
                DisposeAll(list);
                list.Clear();
            }

            return list;
        }

        internal static void DisposeAll(IEnumerable<ManagementObject> objects)
        {
            if (objects == null)
                return;

            foreach (ManagementObject obj in objects)
            {
                try { obj?.Dispose(); }
                catch (Exception ex) { Debug.WriteLine("Disposing WMI object failed: " + ex); }
            }
        }

        internal static T[] Collect<T>(
            Func<string, List<ManagementObject>> query, string statement, Func<ManagementObject, T> snapshot)
        {
            var rows = query(statement);
            try
            {
                return rows.Select(snapshot).ToArray();
            }
            finally
            {
                DisposeAll(rows);
            }
        }

        internal static uint? ReadUInt32(object value) => uint.TryParse(value?.ToString(), out uint number) ? number : (uint?)null;

        internal static ulong? ReadUInt64(object value) => ulong.TryParse(value?.ToString(), out ulong number) ? number : (ulong?)null;
    }
}
