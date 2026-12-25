using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace DevMonitor
{
    internal static class Tests
    {
        private static int failures;
        private static int passed;
        private static string sandbox;
        private static string dataDirectory;
        private static string catalogPath;

        private static int Main()
        {
            sandbox = Path.Combine(Path.GetTempPath(), "DevMonitorTests-" + Guid.NewGuid().ToString("N"));
            dataDirectory = Path.Combine(sandbox, "data");
            catalogPath = Path.Combine(sandbox, "hardware.csv");
            Directory.CreateDirectory(sandbox);
            try
            {
                Redirect(typeof(AppIdentity), "DataDirectory", dataDirectory);
                Redirect(typeof(SetupLog), "FilePath", Path.Combine(sandbox, "setup.log"));
                Redirect(typeof(SetupLog), "PreviousFilePath", Path.Combine(sandbox, "setup.old.log"));
                Redirect(typeof(HardwareCatalog), "FilePath", catalogPath);
                if (!IsSandboxed())
                {
                    Console.WriteLine("FAIL paths are not redirected to the temporary folder, nothing was run");
                    return 2;
                }
                RunAll();
            }
            finally
            {
                DeleteSandbox();
            }
            Console.WriteLine("passed " + passed + ", failed " + failures);
            return failures == 0 ? 0 : 1;
        }

        private static void Redirect(Type type, string field, string value)
        {
            type.GetField(field, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).SetValue(null, value);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsSandboxed()
        {
            string[] paths =
            {
                AppIdentity.DataDirectory,
                UserDataPaths.Directory,
                UserDataPaths.Settings,
                UserDataPaths.Position,
                UserDataPaths.History,
                AppSettings.FilePath,
                AppLog.FilePath,
                Private(typeof(AppLog), "PreviousFilePath"),
                SetupLog.FilePath,
                SetupLog.PreviousFilePath,
                Private(typeof(HardwareCatalog), "FilePath"),
                Private(typeof(CrashReportConsent), "FilePath"),
                Private(typeof(UsageConsent), "FilePath"),
                Private(typeof(UsageConsent), "CountersPath")
            };
            foreach (string path in paths)
            {
                if (!path.StartsWith(sandbox + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }

        private static string Private(Type type, string field)
        {
            return (string)type.GetField(field, BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunAll()
        {
            Action[] tests =
            {
                SettingsNoFile,
                SettingsLines,
                SettingsBusyFile,
                SettingsForbiddenFile,
                SettingsPatientLoad,
                SettingsSaveAndLoad,
                SettingsSaveFailures,
                ProfileOptions,
                ProfileAutostartDefault,
                ProfileConsents,
                ProfileWriteFailures,
                ProfileKeepsWithoutReset,
                ProfileReset,
                ProfileResetFailures,
                ProfileSensorMarkers,
                CatalogBrokenLines,
                CatalogFile,
                CatalogShipped,
                MatcherEveryModel,
                MatcherWindowsNames,
                MatcherUnknown,
                HardwareDetected,
                HardwareManual
            };
            foreach (Action test in tests)
            {
                try
                {
                    Clean();
                    test();
                }
                catch (Exception error)
                {
                    Check(false, test.Method.Name + " threw " + error.GetType().Name + ": " + error.Message);
                }
            }
        }

        private static void Clean()
        {
            DeleteTree(dataDirectory);
            if (File.Exists(catalogPath)) File.Delete(catalogPath);
        }

        private static void DeleteSandbox()
        {
            try
            {
                DeleteTree(sandbox);
            }
            catch (IOException error)
            {
                Console.WriteLine("temporary folder left: " + sandbox + ", " + error.Message);
            }
            catch (UnauthorizedAccessException error)
            {
                Console.WriteLine("temporary folder left: " + sandbox + ", " + error.Message);
            }
        }

        private static void DeleteTree(string directory)
        {
            if (!Directory.Exists(directory)) return;
            foreach (string file in Directory.GetFiles(directory, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(directory, true);
        }

        private static void Check(bool condition, string name)
        {
            if (condition) passed++;
            else
            {
                failures++;
                Console.WriteLine("FAIL " + name);
            }
        }

        private static void Equal(object actual, object expected, string name)
        {
            Check(object.Equals(actual, expected), name + ": got [" + (actual ?? "null") + "], expected [" + (expected ?? "null") + "]");
        }

        private static void Write(string path, params string[] lines)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllLines(path, lines, new UTF8Encoding(false));
        }

        private static FileStream Lock(string path, FileShare share)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, share);
        }

        private static void WhileBrieflyHeld(string path, Action action)
        {
            FileStream holder = Lock(path, FileShare.None);
            var release = new Thread(() =>
            {
                Thread.Sleep(400);
                holder.Dispose();
            });
            release.Start();
            try
            {
                action();
            }
            finally
            {
                release.Join();
            }
        }

        private static void WhileDenied(string path, FileSystemRights rights, Action action)
        {
            var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, rights, AccessControlType.Deny);
            FileSecurity security = File.GetAccessControl(path);
            security.AddAccessRule(rule);
            File.SetAccessControl(path, security);
            try
            {
                action();
            }
            finally
            {
                security.RemoveAccessRule(rule);
                File.SetAccessControl(path, security);
            }
        }

        private static string DataFile(string name)
        {
            return Path.Combine(dataDirectory, name);
        }

        private static void SettingsNoFile()
        {
            AppSettings settings = AppSettings.Load();
            Check(settings.CpuProfileName == null && settings.GpuProfileName == null, "no file: no manual choice");
            Check(settings.ReadError == null && !settings.ReadDenied, "no file: no read error");
            Check(!File.Exists(AppSettings.FilePath), "no file: reading does not create it");
            Directory.CreateDirectory(dataDirectory);
            Check(AppSettings.Load().ReadError == null, "folder without the file: no read error");
        }

        private static void SettingsLines()
        {
            Write(AppSettings.FilePath, "cpu", "=nothing", "", "unknownKey=1", "  CPU  =  My = CPU  ", "Gpu=My GPU", "gpu");
            AppSettings settings = AppSettings.Load();
            Equal(settings.CpuProfileName, "My = CPU", "key case, spaces, = inside the value");
            Equal(settings.GpuProfileName, "My GPU", "line without = changes nothing");
            Check(settings.ReadError == null, "junk lines: no read error");
            Write(AppSettings.FilePath, "cpu=first", "cpu=second");
            settings = AppSettings.Load();
            Equal(settings.CpuProfileName, "second", "repeated key: the last one wins");
            Equal(settings.GpuProfileName, null, "missing key stays null");
            Write(AppSettings.FilePath, "gpu=only");
            settings = AppSettings.Load();
            Equal(settings.CpuProfileName, null, "missing cpu key");
            Equal(settings.GpuProfileName, "only", "gpu without cpu");
            Write(AppSettings.FilePath, "cpu=", "cpuName=x", "my gpu=x");
            settings = AppSettings.Load();
            Equal(settings.CpuProfileName, "", "empty value is kept as empty");
            Equal(settings.GpuProfileName, null, "similar keys are not ours");
            File.WriteAllText(AppSettings.FilePath, "cpu=Bom\r\n", new UTF8Encoding(true));
            Equal(AppSettings.Load().CpuProfileName, "Bom", "file with BOM");
        }

        private static void SettingsBusyFile()
        {
            Write(AppSettings.FilePath, "cpu=A");
            using (Lock(AppSettings.FilePath, FileShare.None))
            {
                AppSettings settings = AppSettings.Load();
                Check(!string.IsNullOrEmpty(settings.ReadError), "busy file: ReadError, not silent defaults");
                Check(!settings.ReadDenied, "busy file is not denied");
                Check(settings.ReadAdvice.Contains("занят"), "busy file: advice");
            }
            WhileBrieflyHeld(AppSettings.FilePath, () =>
            {
                AppSettings afterRetry = AppSettings.Load();
                Check(afterRetry.ReadError == null, "briefly busy file: read after retries");
                Equal(afterRetry.CpuProfileName, "A", "briefly busy file: value read");
            });
        }

        private static void SettingsForbiddenFile()
        {
            Write(AppSettings.FilePath, "cpu=A");
            WhileDenied(AppSettings.FilePath, FileSystemRights.ReadData, () =>
            {
                var watch = Stopwatch.StartNew();
                AppSettings settings = AppSettings.Load();
                Check(watch.ElapsedMilliseconds < 1000, "no access: no retries, took " + watch.ElapsedMilliseconds + " ms");
                Check(!string.IsNullOrEmpty(settings.ReadError), "no access: ReadError");
                Check(settings.ReadDenied, "no access: ReadDenied");
                Check(settings.ReadAdvice.Contains("Нет доступа"), "no access: advice");
                var log = new List<string>();
                Check(AppSettings.LoadPatiently(log.Add).ReadDenied && log.Count == 0, "no access: patient load does not retry");
            });
        }

        private static void SettingsPatientLoad()
        {
            var log = new List<string>();
            Check(AppSettings.LoadPatiently(log.Add).ReadError == null && log.Count == 0, "no file: patient load is quiet");
            Write(AppSettings.FilePath, "cpu=A");
            FileStream holder = Lock(AppSettings.FilePath, FileShare.None);
            AppSettings settings = AppSettings.LoadPatiently(line =>
            {
                log.Add(line);
                holder.Dispose();
            });
            holder.Dispose();
            Equal(settings.CpuProfileName, "A", "released file: patient load reads it");
            Check(settings.ReadError == null, "released file: no error left");
            Check(log.Count == 1 && log[0].StartsWith("settings not read: ") && log[0].EndsWith(", retry 1"), "one retry is logged");
            log.Clear();
            var watch = Stopwatch.StartNew();
            using (Lock(AppSettings.FilePath, FileShare.None))
            {
                Check(!string.IsNullOrEmpty(AppSettings.LoadPatiently(log.Add).ReadError), "file held for good: ReadError");
            }
            Equal(log.Count, 10, "file held for good: retries");
            Check(watch.ElapsedMilliseconds > 24000 && watch.ElapsedMilliseconds < 40000, "file held for good: about 30 s, took " + watch.ElapsedMilliseconds + " ms");
        }

        private static void SettingsSaveAndLoad()
        {
            var settings = new AppSettings { CpuProfileName = "Процессор 1", GpuProfileName = "Видеокарта 1" };
            Equal(settings.Save(), null, "first save creates the folder");
            AppSettings read = AppSettings.Load();
            Equal(read.CpuProfileName, "Процессор 1", "saved cpu");
            Equal(read.GpuProfileName, "Видеокарта 1", "saved gpu");
            Equal(File.ReadAllBytes(AppSettings.FilePath)[0], (byte)'c', "saved without BOM");
            settings.CpuProfileName = "2";
            settings.GpuProfileName = "3";
            Equal(settings.Save(), null, "overwrite");
            read = AppSettings.Load();
            Check(read.CpuProfileName == "2" && read.GpuProfileName == "3", "overwrite: new values");
            File.SetAttributes(AppSettings.FilePath, FileAttributes.ReadOnly);
            settings.CpuProfileName = "4";
            Equal(settings.Save(), null, "read-only file is overwritten");
            Equal(AppSettings.Load().CpuProfileName, "4", "read-only file: new value");
        }

        private static void CheckSaveFails(string name)
        {
            byte[] before = File.ReadAllBytes(AppSettings.FilePath);
            string problem = new AppSettings { CpuProfileName = "new", GpuProfileName = "new" }.Save();
            Check(!string.IsNullOrEmpty(problem), name + ": the reason is returned");
            Equal(Convert.ToBase64String(File.ReadAllBytes(AppSettings.FilePath)), Convert.ToBase64String(before), name + ": old file intact");
        }

        private static void SettingsSaveFailures()
        {
            Write(AppSettings.FilePath, "cpu=old");
            using (Lock(AppSettings.FilePath, FileShare.Read))
            {
                CheckSaveFails("file held");
            }
            WhileDenied(AppSettings.FilePath, FileSystemRights.WriteData, () => CheckSaveFails("no write access"));
            Clean();
            Directory.CreateDirectory(AppSettings.FilePath);
            Check(!string.IsNullOrEmpty(new AppSettings().Save()), "folder in place of the file: the reason is returned");
        }

        private static SetupOption Option(List<SetupOption> options, string key)
        {
            SetupOption option = options.Find(item => item.Key == key);
            if (option == null) throw new InvalidOperationException("no option " + key);
            return option;
        }

        private static void CheckOptions(bool hasDriver, bool isUpdate, bool hasShortcut, bool shortcut, bool driver)
        {
            string name = "driver " + hasDriver + ", update " + isUpdate + ", shortcut " + hasShortcut;
            List<SetupOption> options = SetupProfile.OptionsFor(hasDriver, isUpdate, hasShortcut);
            Equal(Option(options, "shortcut").Checked, shortcut, name + ": shortcut box");
            Equal(Option(options, "driver").Checked, driver, name + ": driver box");
            Equal(Option(options, "driver").Enabled, !hasDriver, name + ": driver enabled");
            Equal(Option(options, "driver").Text, hasDriver ? "Драйвер PawnIO уже установлен" : "Установить драйвер PawnIO", name + ": driver text");
            Check(!Option(options, "resetSettings").Checked, name + ": reset unchecked");
            Check(Option(options, "shortcut").Enabled && Option(options, "resetSettings").Enabled, name + ": others enabled");
        }

        private static void ProfileOptions()
        {
            var keys = new List<string>();
            foreach (SetupOption option in SetupProfile.OptionsFor(false, false, false)) keys.Add(option.Key);
            Equal(string.Join(",", keys.ToArray()), "shortcut,driver,resetSettings,crashReports,usageStatistics", "option keys");
            CheckOptions(false, false, false, true, true);
            CheckOptions(false, false, true, true, true);
            CheckOptions(true, false, false, true, false);
            CheckOptions(false, true, false, false, false);
            CheckOptions(false, true, true, true, false);
            CheckOptions(true, true, false, false, false);
            CheckConsentBoxes(false, true, "nothing saved");
            Write(DataFile("crash-reports-consent.txt"), "yes");
            Write(DataFile("usage-statistics.txt"), "off");
            CheckConsentBoxes(true, false, "crash reports given, statistics refused");
            Write(DataFile("usage-statistics.txt"), "on");
            CheckConsentBoxes(true, true, "both given");
            Write(DataFile("usage-statistics.txt"), "what");
            CheckConsentBoxes(true, false, "unknown statistics value is a refusal");
        }

        private static void CheckConsentBoxes(bool crashReports, bool usage, string name)
        {
            foreach (bool isUpdate in new[] { false, true })
            {
                List<SetupOption> options = SetupProfile.OptionsFor(false, isUpdate, false);
                Equal(Option(options, "crashReports").Checked, crashReports, name + ": crash reports box");
                Equal(Option(options, "usageStatistics").Checked, usage, name + ": statistics box");
            }
        }

        private static void ProfileAutostartDefault()
        {
            Func<bool> forbidden = () =>
            {
                throw new InvalidOperationException("autostart state was asked for a new install");
            };
            Check(InstallTarget.AutostartByDefault(null, forbidden), "not registered: autostart on");
            Check(InstallTarget.AutostartByDefault(Path.Combine(sandbox, "absent"), forbidden), "registered folder is gone: autostart on");
            string installed = Path.Combine(sandbox, "installed");
            Directory.CreateDirectory(installed);
            Check(InstallTarget.AutostartByDefault(installed, forbidden), "registration without the program: autostart on");
            File.WriteAllText(Path.Combine(installed, "DevMonitor.install"), "mark");
            Check(InstallTarget.IsUpdate(installed), "marked folder is an update");
            Check(!InstallTarget.AutostartByDefault(installed, () => false), "update: autostart stays off");
            Check(InstallTarget.AutostartByDefault(installed, () => true), "update: autostart stays on");
            DeleteTree(installed);
        }

        private static InstallRequest Request(params string[] options)
        {
            var request = new InstallRequest();
            foreach (string option in options) request.CheckedOptions.Add(option);
            return request;
        }

        private static List<string> Before(params string[] options)
        {
            var notes = new List<string>();
            SetupProfile.BeforeExtract(Request(options), (percent, text) => { }, notes);
            return notes;
        }

        private static void ProfileConsents()
        {
            Check(Before("crashReports", "usageStatistics").Count == 0, "consents given: no notes");
            Check(CrashReportConsent.IsGiven, "crash consent written");
            Equal(File.ReadAllText(DataFile("usage-statistics.txt")), "on", "statistics on");
            Write(DataFile("usage-days.txt"), "counters");
            Write(DataFile("usage-days.txt.tmp"), "counters");
            Before("usageStatistics");
            Check(!CrashReportConsent.IsGiven, "unchecked crash reports removes consent");
            Check(File.Exists(DataFile("usage-days.txt")), "statistics on keeps counters");
            Before("crashReports");
            Check(CrashReportConsent.IsGiven, "crash consent given again");
            Equal(File.ReadAllText(DataFile("usage-statistics.txt")), "off", "statistics off");
            Check(!File.Exists(DataFile("usage-days.txt")) && !File.Exists(DataFile("usage-days.txt.tmp")), "statistics off drops counters");
            string log = File.ReadAllText(SetupLog.FilePath);
            Check(log.Contains("crash reports: True") && log.Contains("usage statistics: False"), "choices are in the setup log");
        }

        private static void CheckRefused(Action action, string name, params string[] mentions)
        {
            try
            {
                action();
                Check(false, name + ": installer refuses");
            }
            catch (InvalidOperationException error)
            {
                foreach (string mention in mentions) Check(error.Message.Contains(mention), name + ": message mentions " + mention + ", got " + error.Message);
                Check(!error.Message.Contains(".)"), name + ": no doubled full stop, got " + error.Message);
            }
        }

        private static void ProfileWriteFailures()
        {
            string consent = DataFile("crash-reports-consent.txt");
            string usage = DataFile("usage-statistics.txt");
            Directory.CreateDirectory(consent);
            CheckRefused(() => Before("crashReports", "usageStatistics"), "crash consent not writable", "отчётах о сбоях", dataDirectory);
            Check(!File.Exists(usage), "crash consent not writable: statistics choice not written");
            Directory.Delete(consent);
            Directory.CreateDirectory(usage);
            CheckRefused(() => Before("usageStatistics"), "usage choice not writable", "статистике использования", dataDirectory);
            Directory.Delete(usage);
            Write(consent, "yes");
            using (Lock(consent, FileShare.Read))
            {
                CheckRefused(() => Before(), "crash consent held", "отчётах о сбоях");
            }
            Write(usage, "on");
            using (Lock(usage, FileShare.Read))
            {
                CheckRefused(() => Before(), "usage choice held", "статистике использования");
            }
        }

        private static readonly string[] KeptFiles = { @"data\2026-01-01.csv", "log.txt", "crash-reports-consent.txt", "usage-statistics.txt", "usage-id.txt" };

        private static void WriteUserData()
        {
            Write(UserDataPaths.Settings, "cpu=A");
            Write(UserDataPaths.Position, "1;2");
            foreach (string name in KeptFiles) Write(DataFile(name), "kept " + name);
        }

        private static void CheckKept(string name)
        {
            foreach (string file in KeptFiles) Check(File.Exists(DataFile(file)) && File.ReadAllText(DataFile(file)).Contains("kept " + file), name + ": " + file + " untouched");
        }

        private static List<string> Reset(params string[] options)
        {
            var notes = new List<string>();
            SetupProfile.ResetData(Request(options), (percent, text) => { }, notes);
            return notes;
        }

        private static void ProfileKeepsWithoutReset()
        {
            WriteUserData();
            Check(Reset("shortcut", "driver", "crashReports").Count == 0, "no reset: no notes");
            Check(File.Exists(UserDataPaths.Settings) && File.Exists(UserDataPaths.Position), "no reset: settings and position stay");
            CheckKept("no reset");
        }

        private static void ProfileReset()
        {
            Check(Reset("resetSettings").Count == 0, "reset on a clean machine: no notes");
            Check(!File.Exists(UserDataPaths.Settings), "reset on a clean machine: nothing created");
            WriteUserData();
            Check(Reset("resetSettings").Count == 0, "reset: no notes");
            Check(!File.Exists(UserDataPaths.Settings), "reset removes settings.txt");
            Check(!File.Exists(UserDataPaths.Position), "reset removes position.txt");
            CheckKept("reset");
            WriteUserData();
            File.SetAttributes(UserDataPaths.Settings, FileAttributes.ReadOnly);
            File.SetAttributes(UserDataPaths.Position, FileAttributes.ReadOnly);
            Check(Reset("resetSettings").Count == 0 && !File.Exists(UserDataPaths.Settings) && !File.Exists(UserDataPaths.Position), "reset removes read-only files");
            WriteUserData();
            WhileBrieflyHeld(UserDataPaths.Settings, () =>
            {
                List<string> notes = Reset("resetSettings");
                Check(notes.Count == 0 && !File.Exists(UserDataPaths.Settings), "briefly busy settings are removed after retries");
            });
        }

        private static void ProfileResetFailures()
        {
            WriteUserData();
            using (Lock(UserDataPaths.Settings, FileShare.None))
            {
                CheckRefused(() => Reset("resetSettings"), "settings held", UserDataPaths.Settings, "файл занят");
            }
            Check(File.Exists(UserDataPaths.Position), "settings not removed: position is not touched");
            WhileDenied(UserDataPaths.Settings, FileSystemRights.Delete, () =>
            {
                var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.DeleteSubdirectoriesAndFiles, AccessControlType.Deny);
                DirectorySecurity security = Directory.GetAccessControl(dataDirectory);
                security.AddAccessRule(rule);
                Directory.SetAccessControl(dataDirectory, security);
                try
                {
                    CheckRefused(() => Reset("resetSettings"), "settings without access", UserDataPaths.Settings, "нет доступа");
                }
                finally
                {
                    security.RemoveAccessRule(rule);
                    Directory.SetAccessControl(dataDirectory, security);
                }
            });
            using (Lock(UserDataPaths.Position, FileShare.None))
            {
                List<string> notes = Reset("resetSettings");
                Check(notes.Count == 1 && notes[0].StartsWith("Положение окна не сброшено") && notes[0].Contains(UserDataPaths.Position), "position held: a note, not a refusal");
                Check(!File.Exists(UserDataPaths.Settings), "position held: settings are removed");
            }
            CheckKept("failed reset");
        }

        private static void ProfileSensorMarkers()
        {
            foreach (bool reset in new[] { false, true })
            {
                SensorGuard.Enter("gpu", "open");
                SensorGuard.Enter("gpu-limits", "read");
                SensorGuard.Enter("cpu", "open");
                if (reset) Reset("resetSettings");
                else Reset();
                Equal(SensorGuard.BlockedStep("gpu"), null, "gpu marker removed, reset " + reset);
                Equal(SensorGuard.BlockedStep("gpu-limits"), null, "gpu limits marker removed, reset " + reset);
                Equal(SensorGuard.BlockedStep("cpu"), "open", "cpu marker stays, reset " + reset);
            }
            SensorGuard.Enter("gpu", "open");
            using (Lock(DataFile("sensor-gpu.pending"), FileShare.None))
            {
                Check(Reset().Count == 0, "held marker does not stop the install");
            }
            Check(File.ReadAllText(SetupLog.FilePath).Contains("sensor-gpu.pending not removed: "), "held marker is in the setup log");
        }

        private const string TestCatalogCpu = "Intel Core i7-12700 / 12700F";

        private static void WriteTestCatalog()
        {
            Write(catalogPath,
                "CPU;" + TestCatalogCpu + ";85;95;a",
                "CPU;Intel Core i7-12700H;85;95;b",
                "CPU;AMD Ryzen 7 5800X;75;85;c",
                "GPU;NVIDIA GeForce RTX 4070;83;87;d",
                "GPU;NVIDIA GeForce RTX 4070 Ti;80;84;e");
        }

        private static void CatalogBrokenLines()
        {
            Write(catalogPath,
                "# CPU;Commented;1;2;x",
                "",
                "CPU;Four fields;85;95",
                "CPU;Six fields;85;95;x;y",
                "NPU;Unknown kind;85;95;x",
                "CPU; ;85;95;x",
                "CPU;No warning;;95;x",
                "CPU;No critical;85;hot;x",
                "CPU;Auto cpu;auto;auto;x",
                "GPU;Half auto;auto;87;x",
                "GPU;Other half;83;auto;x",
                "  cpu ; Good cpu ; 82,5 ; 92.5 ; note  ",
                "Gpu;Good laptop;AUTO; auto ;driver",
                "GPU;Good gpu;83;87;");
            List<HardwareProfile> profiles = HardwareCatalog.Load();
            var names = new List<string>();
            foreach (HardwareProfile profile in profiles) names.Add(profile.Name);
            Equal(string.Join(",", names.ToArray()), "Good cpu,Good laptop,Good gpu", "only whole lines are read");
            if (profiles.Count != 3) return;
            Check(profiles[0].Kind == HardwareKind.Cpu && profiles[0].Zones.Warning == 82.5f && profiles[0].Zones.Critical == 92.5f, "cpu line: kind and degrees");
            Equal(profiles[0].Note, "note", "note is trimmed");
            Check(profiles[1].Kind == HardwareKind.Gpu && profiles[1].UsesDriverLimits, "auto;auto takes driver limits");
            Check(!profiles[2].UsesDriverLimits && profiles[2].Note == "", "empty note");
            Equal(HardwareCatalog.OfKind(profiles, HardwareKind.Gpu).Count, 2, "filter by kind");
            Check(HardwareCatalog.Find(profiles, HardwareKind.Cpu, "GOOD CPU") == profiles[0], "find ignores case");
            Check(HardwareCatalog.Find(profiles, HardwareKind.Gpu, "Good cpu") == null, "find respects kind");
        }

        private static void CatalogFile()
        {
            Equal(HardwareCatalog.Load().Count, 0, "no catalog: empty");
            WriteTestCatalog();
            using (Lock(catalogPath, FileShare.None))
            {
                Equal(HardwareCatalog.Load().Count, 0, "busy catalog: empty, no crash");
            }
            Equal(HardwareCatalog.Load().Count, 5, "test catalog");
        }

        private static List<HardwareProfile> Shipped()
        {
            File.Copy(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\hardware.csv"), catalogPath, true);
            return HardwareCatalog.Load();
        }

        private static IEnumerable<string> Models(string catalogName)
        {
            string[] parts = catalogName.Split('/');
            string first = parts[0].Trim();
            yield return first;
            int cut = Math.Max(first.LastIndexOf(' '), first.LastIndexOf('-'));
            for (int i = 1; i < parts.Length; i++) yield return first.Substring(0, cut + 1) + parts[i].Trim();
        }

        private static void CatalogShipped()
        {
            List<HardwareProfile> profiles = Shipped();
            int dataLines = 0;
            foreach (string line in File.ReadAllLines(catalogPath, Encoding.UTF8))
            {
                if (line.Trim().Length > 0 && !line.Trim().StartsWith("#")) dataLines++;
            }
            Equal(profiles.Count, dataLines, "hardware.csv: every line is read");
            Check(HardwareCatalog.OfKind(profiles, HardwareKind.Cpu).Count > 50 && HardwareCatalog.OfKind(profiles, HardwareKind.Gpu).Count > 30, "hardware.csv: both kinds");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (HardwareProfile profile in profiles)
            {
                foreach (string model in Models(profile.Name)) Check(seen.Add(profile.Kind + " " + model), "hardware.csv: repeated " + model);
                Equal(profile.UsesDriverLimits, profile.Name.EndsWith(" Laptop GPU"), "hardware.csv: driver limits only for laptop GPU, " + profile.Name);
                if (!profile.UsesDriverLimits) Check(profile.Zones.Warning < profile.Zones.Critical && profile.Zones.Warning >= 60 && profile.Zones.Critical <= 110, "hardware.csv: degrees of " + profile.Name);
            }
        }

        private static string Detected(List<HardwareProfile> catalog, HardwareKind kind, params string[] names)
        {
            HardwareProfile profile = HardwareMatcher.Detect(catalog, kind, names);
            return profile == null ? null : profile.Name;
        }

        private static void MatcherEveryModel()
        {
            List<HardwareProfile> catalog = Shipped();
            foreach (HardwareProfile profile in catalog)
            {
                foreach (string model in Models(profile.Name))
                {
                    string windows = model;
                    if (model.StartsWith("Intel Core ")) windows = "13th Gen Intel(R) Core(TM) " + model.Substring("Intel Core ".Length) + " CPU @ 3.40GHz";
                    else if (model.StartsWith("AMD ")) windows = model + " 8-Core Processor               ";
                    Equal(Detected(catalog, profile.Kind, windows), profile.Name, "detect " + windows);
                }
            }
        }

        private static void CheckCpu(List<HardwareProfile> catalog, string windows, string expected)
        {
            Equal(Detected(catalog, HardwareKind.Cpu, windows), expected, "cpu " + windows);
        }

        private static void CheckGpu(List<HardwareProfile> catalog, string windows, string expected)
        {
            Equal(Detected(catalog, HardwareKind.Gpu, windows), expected, "gpu " + windows);
        }

        private static void MatcherWindowsNames()
        {
            List<HardwareProfile> catalog = Shipped();
            CheckCpu(catalog, "12th Gen Intel(R) Core(TM) i7-12700H", "Intel Core i7-12700H");
            CheckCpu(catalog, "12th Gen Intel(R) Core(TM) i7-12700KF", "Intel Core i7-12700K / 12700KF");
            CheckCpu(catalog, "12th Gen Intel(R) Core(TM) i7-12700F", "Intel Core i7-12700 / 12700F");
            CheckCpu(catalog, "13th Gen Intel(R) Core(TM) i7-13700HX", "Intel Core i7-13700HX");
            CheckCpu(catalog, "Intel(R) Core(TM) Ultra 7 265K", "Intel Core Ultra 7 265K / 265KF");
            CheckCpu(catalog, "Intel(R) Core(TM) Ultra 7 265H", "Intel Core Ultra 7 265H");
            CheckCpu(catalog, "Intel(R) CORE(TM) ULTRA 7 265", "Intel Core Ultra 7 265 / 265F");
            CheckCpu(catalog, "Intel(R) Core(TM) i9-14900KS CPU @ 3.20GHz", "Intel Core i9-14900KS");
            CheckCpu(catalog, "AMD Ryzen 7 5800X3D 8-Core Processor", "AMD Ryzen 7 5800X3D");
            CheckCpu(catalog, "AMD Ryzen 5 5600G with Radeon Graphics", "AMD Ryzen 5 5600G");
            CheckCpu(catalog, "AMD   Ryzen 5 7600X   6-Core Processor", "AMD Ryzen 5 7600 / 7600X");
            CheckGpu(catalog, "NVIDIA GeForce RTX 4070", "NVIDIA GeForce RTX 4070");
            CheckGpu(catalog, "NVIDIA GeForce RTX 4070 SUPER", "NVIDIA GeForce RTX 4070 SUPER");
            CheckGpu(catalog, "NVIDIA GeForce RTX 4070 Ti", "NVIDIA GeForce RTX 4070 Ti");
            CheckGpu(catalog, "NVIDIA GeForce RTX 4070 Ti SUPER", "NVIDIA GeForce RTX 4070 Ti SUPER");
            CheckGpu(catalog, "NVIDIA GeForce RTX 4070 Laptop GPU", "NVIDIA GeForce RTX 4070 Laptop GPU");
            CheckGpu(catalog, "NVIDIA GeForce RTX 3070 Ti Laptop GPU", "NVIDIA GeForce RTX 3070 Ti Laptop GPU");
            Equal(Detected(catalog, HardwareKind.Gpu, "Intel(R) UHD Graphics 770", null, "", "NVIDIA GeForce RTX 3060 Ti"), "NVIDIA GeForce RTX 3060 Ti", "other adapters and empty names are skipped");
            Equal(Detected(catalog, HardwareKind.Gpu, "NVIDIA GeForce RTX 3060", "NVIDIA GeForce RTX 3060 Ti"), "NVIDIA GeForce RTX 3060 Ti", "two cards: the longer name");
        }

        private static void MatcherUnknown()
        {
            List<HardwareProfile> catalog = Shipped();
            CheckCpu(catalog, "Intel(R) Core(TM) i7-8700K CPU @ 3.70GHz", null);
            CheckCpu(catalog, "12th Gen Intel(R) Core(TM) i5-12400T", null);
            CheckCpu(catalog, "Intel(R) Core(TM) Ultra 7 265U", null);
            CheckCpu(catalog, "AMD Ryzen 7 5800H with Radeon Graphics", null);
            CheckCpu(catalog, "NVIDIA GeForce RTX 4070", null);
            CheckGpu(catalog, "NVIDIA GeForce RTX 2070", null);
            CheckGpu(catalog, "AMD Radeon RX 7800 XT", null);
            CheckGpu(catalog, "AMD Ryzen 7 5800X", null);
            Equal(Detected(catalog, HardwareKind.Cpu), null, "no names");
            Equal(Detected(catalog, HardwareKind.Cpu, new string[] { null }), null, "unreadable processor name");
            Equal(Detected(new List<HardwareProfile>(), HardwareKind.Cpu, "AMD Ryzen 7 5800X"), null, "empty catalog");
        }

        private static void Select(string cpu, string gpu)
        {
            ActiveHardware.Select(new AppSettings { CpuProfileName = cpu, GpuProfileName = gpu },
                "12th Gen Intel(R) Core(TM) i7-12700H", new[] { "NVIDIA GeForce RTX 4070 Ti" });
        }

        private static void HardwareDetected()
        {
            WriteTestCatalog();
            Select(null, null);
            Equal(ActiveHardware.Cpu.Name, "Intel Core i7-12700H", "detected cpu");
            Equal(ActiveHardware.Gpu.Name, "NVIDIA GeForce RTX 4070 Ti", "detected gpu");
            Check(ActiveHardware.IsCpuInCatalog && ActiveHardware.IsGpuInCatalog, "detected: in catalog");
            Check(!ActiveHardware.IsManualChoice, "detected: not a manual choice");
            Equal(ActiveHardware.Gpu.Zones.Critical, 84f, "detected gpu degrees");
            ActiveHardware.RefreshGpuZones();
            Equal(ActiveHardware.Gpu.Zones.Critical, 84f, "catalog degrees are not refreshed from the driver");
            Check(File.ReadAllText(AppLog.FilePath).Contains("hardware: cpu=Intel Core i7-12700H (detected), gpu=NVIDIA GeForce RTX 4070 Ti (detected)"), "choice is logged");
            Clean();
            Select(null, null);
            Check(!ActiveHardware.IsCpuInCatalog && !ActiveHardware.IsGpuInCatalog, "no catalog: nothing found");
            Check(ActiveHardware.Cpu.Zones == ActiveHardware.DefaultCpuZones && ActiveHardware.Gpu.Zones == ActiveHardware.DefaultGpuZones, "no catalog: default degrees");
            Check(ActiveHardware.Cpu.Zones.Warning == 85f && ActiveHardware.Cpu.Zones.Critical == 95f
                && ActiveHardware.Gpu.Zones.Warning == 83f && ActiveHardware.Gpu.Zones.Critical == 87f, "default degrees");
        }

        private static void HardwareManual()
        {
            WriteTestCatalog();
            Select("amd ryzen 7 5800x", "NVIDIA GeForce RTX 4070");
            Equal(ActiveHardware.Cpu.Name, "AMD Ryzen 7 5800X", "manual cpu wins over detection");
            Equal(ActiveHardware.Gpu.Name, "NVIDIA GeForce RTX 4070", "manual gpu wins over detection");
            Check(ActiveHardware.IsManualChoice, "manual choice");
            Check(File.ReadAllText(AppLog.FilePath).Contains("(from settings), gpu=NVIDIA GeForce RTX 4070 (from settings)"), "manual choice is logged");
            Select(TestCatalogCpu, null);
            Equal(ActiveHardware.Cpu.Name, TestCatalogCpu, "only cpu chosen");
            Equal(ActiveHardware.Gpu.Name, "NVIDIA GeForce RTX 4070 Ti", "gpu still detected");
            Check(ActiveHardware.IsManualChoice, "one manual choice is enough");
            Select(null, "NVIDIA GeForce RTX 4070");
            Check(ActiveHardware.IsManualChoice && ActiveHardware.Cpu.Name == "Intel Core i7-12700H", "only gpu chosen");
            Select("Gone model", "");
            Check(!ActiveHardware.IsCpuInCatalog && !ActiveHardware.IsGpuInCatalog, "unknown manual choice: defaults, not detection");
            Check(ActiveHardware.IsManualChoice, "unknown manual choice is still manual");
        }
    }
}
