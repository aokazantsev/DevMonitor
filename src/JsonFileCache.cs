using System;
using System.Collections.Generic;
using System.IO;

namespace DevMonitor
{
    internal sealed class JsonFileCache
    {
        private string path;
        private DateTime writtenUtc;
        private long length = -1;

        public Dictionary<string, object> Value { get; private set; }

        public bool Holds(FileInfo info)
        {
            return info.FullName == path;
        }

        public bool Matches(FileInfo info)
        {
            return info.FullName == path && info.LastWriteTimeUtc == writtenUtc && info.Length == length;
        }

        public void Store(FileInfo info, Dictionary<string, object> value)
        {
            path = info.FullName;
            writtenUtc = info.LastWriteTimeUtc;
            length = info.Length;
            Value = value;
        }

        public void Clear()
        {
            length = -1;
            Value = null;
        }
    }
}
