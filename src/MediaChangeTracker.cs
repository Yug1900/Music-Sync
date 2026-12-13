using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;

namespace MusicSync {
    public sealed class MediaChangeTracker : IDisposable {
        private readonly FileSystemWatcher watcher;
        private readonly ConcurrentDictionary<string, byte> paths = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        private int version;
        public int Version => Volatile.Read(ref version);
        private volatile bool overflowed;
        public bool Overflowed => overflowed;
        public MediaChangeTracker(string root) {
            watcher = new FileSystemWatcher(root) { IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 65536 };
            watcher.Created += Changed; watcher.Changed += Changed; watcher.Deleted += Changed;
            watcher.Renamed += (s, e) => { paths[e.OldFullPath] = 0; Changed(s, e); };
            watcher.Error += (s, e) => overflowed = true;
            watcher.EnableRaisingEvents = true;
        }
        private void Changed(object sender, FileSystemEventArgs e) {
            paths[e.FullPath] = 0;
            Interlocked.Increment(ref version);
        }
        // Keep paths until the run ends, allowing retries of files still being written.
        public string[] Paths { get { return new System.Collections.Generic.List<string>(paths.Keys).ToArray(); } }
        public void Dispose() { watcher.Dispose(); }
    }
}
