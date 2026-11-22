using System;
using System.Collections.Concurrent;
using System.IO;

namespace MusicSync {
    public sealed class MediaChangeTracker : IDisposable {
        private readonly FileSystemWatcher watcher;
        private readonly ConcurrentDictionary<string, byte> paths = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        public bool Overflowed { get; private set; }
        public MediaChangeTracker(string root) {
            watcher = new FileSystemWatcher(root) { IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 65536 };
            watcher.Created += Changed; watcher.Changed += Changed; watcher.Deleted += Changed;
            watcher.Renamed += (s, e) => { paths[e.OldFullPath] = 0; paths[e.FullPath] = 0; };
            watcher.Error += (s, e) => Overflowed = true;
            watcher.EnableRaisingEvents = true;
        }
        private void Changed(object sender, FileSystemEventArgs e) { paths[e.FullPath] = 0; }
        // Keep paths until the run ends, allowing retries of files still being written.
        public string[] Paths { get { return new System.Collections.Generic.List<string>(paths.Keys).ToArray(); } }
        public void Dispose() { watcher.Dispose(); }
    }
}
