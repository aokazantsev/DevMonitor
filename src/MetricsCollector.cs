using System;

namespace DevMonitor
{
    internal sealed class MetricsCollector : IDisposable
    {
        private const int ProcessRefreshTicks = 3;

        private readonly CpuLoadSensor cpuLoad = new CpuLoadSensor();
        private CpuTemperatureSensor cpuTemperature = new CpuTemperatureSensor();
        private NvidiaGpuSensor gpu = new NvidiaGpuSensor();
        private readonly ProcessGroupReader processReader = new ProcessGroupReader();
        private readonly SandboxReader sandboxReader = new SandboxReader();
        private string sandboxKey;
        private string sandboxProblem;
        private int tick;
        private ProcessUsageReport processes;
        private SandboxLease sandbox;

        public MetricsCollector()
        {
            cpuTemperature.Open();
            gpu.Open();
        }

        public string CpuTemperatureProblem
        {
            get { return cpuTemperature.Problem; }
        }

        public string GpuProblem
        {
            get { return gpu.Problem; }
        }

        public void RetrySensors()
        {
            AppLog.Append("sensors: retry requested");
            cpuTemperature.Dispose();
            gpu.Dispose();
            SensorGuard.Leave(CpuTemperatureSensor.GuardName);
            SensorGuard.Leave(NvidiaGpuSensor.GuardName);
            cpuTemperature = new CpuTemperatureSensor();
            gpu = new NvidiaGpuSensor();
            cpuTemperature.Open();
            gpu.Open();
        }

        public MetricsSnapshot Collect()
        {
            if (tick++ % ProcessRefreshTicks == 0)
            {
                processes = processReader.Read();
                sandbox = ReadSandbox();
            }

            var snapshot = new MetricsSnapshot
            {
                CpuLoad = cpuLoad.Read(),
                CpuTemperature = cpuTemperature.Read(),
                Gpu = PowerSource.IsOnBattery() ? new GpuReading { IsPausedOnBattery = true } : gpu.Read(),
                Processes = processes,
                Sandbox = sandbox
            };
            snapshot.HasRam = SystemMemoryReader.TryRead(out snapshot.RamUsedBytes, out snapshot.RamTotalBytes);
            return snapshot;
        }

        private SandboxLease ReadSandbox()
        {
            SandboxLease lease = sandboxReader.Read();
            if (sandboxReader.Problem != sandboxProblem)
            {
                sandboxProblem = sandboxReader.Problem;
                if (sandboxProblem != null) AppLog.Append("sandbox: state not read: " + sandboxProblem);
            }
            if (lease == null && sandboxReader.Absence == null) return null;
            string key = lease == null ? "none: " + sandboxReader.Absence : lease.Key;
            if (key == sandboxKey) return lease;
            sandboxKey = key;
            AppLog.Append("sandbox: " + (lease == null ? "none (" + sandboxReader.Absence + ")" : Describe(lease)));
            return lease;
        }

        private static string Describe(SandboxLease lease)
        {
            return lease.Name + ", thread " + lease.ShortThread
                + (lease.Since.HasValue ? ", since " + lease.Since.Value.ToString("yyyy-MM-dd HH:mm") : "")
                + (lease.IsReady == false ? ", starting" : "")
                + (lease.IsAbandoned ? ", thread closed" : "");
        }

        public void Dispose()
        {
            cpuTemperature.Dispose();
            gpu.Dispose();
        }
    }
}
