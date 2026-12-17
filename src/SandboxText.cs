using System.Collections.Generic;

namespace DevMonitor
{
    internal static class SandboxText
    {
        public static string[] Describe(SandboxLease lease, ProcessGroupUsage wslVm)
        {
            var lines = new List<string> { "Linux-песочница " + lease.Name };
            string thread = string.IsNullOrWhiteSpace(lease.ThreadTitle)
                ? lease.ShortThread
                : "«" + lease.ThreadTitle.Trim() + "» (" + lease.ShortThread + ")";
            lines.Add("Тред: " + thread + ", " + MetricRowsFormatter.SinceText(lease.Since));
            string memory = wslVm == null || wslVm.Count == 0 ? "—" : MetricRowsFormatter.Gigabytes(wslVm.Bytes);
            lines.Add("Память ВМ WSL: " + memory + (lease.IsReady == false ? ", поднимается" : ""));
            if (lease.Mounts.Length > 0) lines.Add("Папки: " + string.Join(", ", lease.Mounts));
            if (lease.IsAbandoned) lines.Add("Тред закрыт, а песочница не снесена");
            return lines.ToArray();
        }
    }
}
