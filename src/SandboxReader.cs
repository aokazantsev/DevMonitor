using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace DevMonitor
{
    internal sealed class SandboxReader
    {
        private const string StateRootVariable = "AGENTENV_STATE_ROOT";
        private const double StartToleranceSeconds = 5;
        private const double MaxEpochSeconds = 253402300799;
        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private readonly string stateRoot;
        private readonly JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        private readonly JsonFileCache machine = new JsonFileCache();
        private readonly JsonFileCache threads = new JsonFileCache();
        private readonly JsonFileCache owner = new JsonFileCache();

        public SandboxReader() : this(DefaultStateRoot())
        {
        }

        public SandboxReader(string stateRoot)
        {
            this.stateRoot = stateRoot;
        }

        public string Problem { get; private set; }

        public string Absence { get; private set; }

        public static string DefaultStateRoot()
        {
            string configured = Environment.GetEnvironmentVariable(StateRootVariable);
            if (!string.IsNullOrEmpty(configured)) return configured;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dev-state");
        }

        public SandboxLease Read()
        {
            Problem = null;
            Absence = null;
            string machineFile = StatePath("buildq", "machine.json");
            if (machineFile == null) return null;
            Dictionary<string, object> state = Load(machine, machineFile);
            if (state == null)
            {
                if (Problem == null) Absence = "no " + machineFile;
                return null;
            }
            var record = Value(state, "sandbox") as Dictionary<string, object>;
            if (record == null)
            {
                Absence = "no sandbox record in " + machineFile;
                return null;
            }
            string folder = Text(record, "folder");
            bool folderExists = !string.IsNullOrEmpty(folder) && Directory.Exists(folder);
            double? pid = Number(record, "pid");
            if (!folderExists && !StartedAlive(pid, Number(record, "pidAt")))
            {
                Absence = "lease of " + (Text(record, "name") ?? "?") + " is dead: no folder, process " + pid + " gone";
                return null;
            }

            double? since = Number(record, "since");
            var lease = new SandboxLease
            {
                Name = Text(record, "name") ?? "?",
                Thread = Text(record, "thread"),
                Since = ToLocalTime(since)
            };
            if (folderExists) ApplyOwner(lease, Load(owner, Path.Combine(folder, "owner.json")));
            else owner.Clear();
            ApplyThread(lease, since);
            return lease;
        }

        private string StatePath(string module, string file)
        {
            try
            {
                return Path.Combine(stateRoot, module, file);
            }
            catch (ArgumentException error)
            {
                Problem = "state folder " + StateRootVariable + ": " + error.GetType().Name;
                return null;
            }
        }

        private static DateTime? ToLocalTime(double? seconds)
        {
            if (!seconds.HasValue || double.IsNaN(seconds.Value) || seconds.Value < 0 || seconds.Value > MaxEpochSeconds) return null;
            return Epoch.AddSeconds(seconds.Value).ToLocalTime();
        }

        private static void ApplyOwner(SandboxLease lease, Dictionary<string, object> owner)
        {
            if (owner == null) return;
            object ready = Value(owner, "ready");
            lease.IsReady = ready is bool ? (bool)ready : (bool?)null;
            var mounts = Value(owner, "mounts") as IEnumerable;
            if (mounts == null || mounts is string) return;
            var list = new List<string>();
            foreach (object mount in mounts)
            {
                var text = mount as string;
                if (!string.IsNullOrEmpty(text)) list.Add(text);
            }
            lease.Mounts = list.ToArray();
        }

        private void ApplyThread(SandboxLease lease, double? since)
        {
            if (string.IsNullOrEmpty(lease.Thread)) return;
            string threadsFile = StatePath("core", "threads.json");
            if (threadsFile == null) return;
            Dictionary<string, object> registry = Load(threads, threadsFile);
            if (registry == null) return;
            var entry = Value(registry, lease.Thread) as Dictionary<string, object>;
            if (entry == null) return;
            lease.ThreadTitle = Text(entry, "title");
            double? closedAt = Number(entry, "closedAt");
            lease.IsAbandoned = closedAt.HasValue && closedAt.Value >= (since ?? 0);
        }

        private Dictionary<string, object> Load(JsonFileCache cache, string path)
        {
            FileInfo info = null;
            try
            {
                info = new FileInfo(path);
                if (!info.Exists)
                {
                    cache.Clear();
                    return null;
                }
                if (cache.Matches(info)) return cache.Value;
                Dictionary<string, object> value = serializer.DeserializeObject(ReadShared(path)) as Dictionary<string, object>;
                cache.Store(info, value);
                return value;
            }
            catch (Exception error)
            {
                if (!IsReadError(error)) throw;
                Problem = Path.GetFileName(path) + ": " + error.GetType().Name
                    + (error is IOException || error is UnauthorizedAccessException ? ": " + error.Message : "");
                return info != null && cache.Holds(info) ? cache.Value : null;
            }
        }

        private static string ReadShared(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    return reader.ReadToEnd();
                }
            }
        }

        private static bool IsReadError(Exception error)
        {
            return error is IOException || error is UnauthorizedAccessException || error is ArgumentException
                || error is InvalidOperationException || error is NotSupportedException
                || error is System.Security.SecurityException;
        }

        private static bool StartedAlive(double? pid, double? pidAt)
        {
            if (!pid.HasValue || double.IsNaN(pid.Value) || pid.Value <= 0 || pid.Value > int.MaxValue) return false;
            try
            {
                using (Process process = Process.GetProcessById((int)pid.Value))
                {
                    if (process.HasExited) return false;
                    if (!pidAt.HasValue) return true;
                    double started = (process.StartTime.ToUniversalTime() - Epoch).TotalSeconds;
                    return started <= pidAt.Value + StartToleranceSeconds;
                }
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            catch (Win32Exception)
            {
                return false;
            }
        }

        private static object Value(Dictionary<string, object> map, string key)
        {
            object value;
            return map.TryGetValue(key, out value) ? value : null;
        }

        private static string Text(Dictionary<string, object> map, string key)
        {
            return Value(map, key) as string;
        }

        private static double? Number(Dictionary<string, object> map, string key)
        {
            object value = Value(map, key);
            if (value is int || value is long || value is decimal || value is double)
            {
                return Convert.ToDouble(value, CultureInfo.InvariantCulture);
            }
            return null;
        }
    }
}
