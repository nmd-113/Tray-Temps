using System;
using System.Collections.Generic;

namespace TrayTemps
{
    internal sealed class HardwareDiscoveryResult
    {
        // The summary is used at startup. The full report is rendered once from
        // detached snapshots when a dialog requests it.
        private readonly Lazy<string> _details;

        internal HardwareDiscoveryResult(string summary, string details, List<string> displayNames, int count)
            : this(summary, () => details, displayNames, count)
        {
        }

        internal HardwareDiscoveryResult(string summary, Func<string> formatDetails, List<string> displayNames, int count)
        {
            Summary = summary;
            _details = new Lazy<string>(formatDetails);
            DisplayNames = displayNames ?? new List<string>();
            Count = count;
        }

        internal string Summary { get; }
        internal string Details => _details.Value;
        internal List<string> DisplayNames { get; }
        internal int Count { get; }
    }
}
