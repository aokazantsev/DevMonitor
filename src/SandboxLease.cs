using System;
using System.Text.RegularExpressions;

namespace DevMonitor
{
    internal sealed class SandboxLease
    {
        private static readonly Regex SessionPrefix = new Regex("^[A-Za-z]+[-_](?=[0-9A-Za-z]{8})");
        private static readonly Regex HexId = new Regex("^[0-9A-Fa-f-]+$");

        public string Name;
        public string Thread;
        public string ThreadTitle;
        public DateTime? Since;
        public bool? IsReady;
        public bool IsAbandoned;
        public string[] Mounts = new string[0];

        public string ShortThread
        {
            get { return ShortId(Thread); }
        }

        public string Key
        {
            get
            {
                return Name + "|" + Thread + "|" + (Since.HasValue ? Since.Value.Ticks.ToString() : "") + "|"
                    + IsReady + "|" + IsAbandoned;
            }
        }

        public static string ShortId(string thread)
        {
            if (string.IsNullOrEmpty(thread)) return "?";
            string rest = SessionPrefix.Replace(thread, "");
            if (rest != thread && !HexId.IsMatch(rest)) return rest.Length > 8 ? rest.Substring(rest.Length - 8) : rest;
            return rest.Length > 8 ? rest.Substring(0, 8) : rest;
        }
    }
}
