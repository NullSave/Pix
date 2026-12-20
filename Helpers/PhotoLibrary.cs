using System.Collections.Concurrent;
using System.IO;
using System.Windows.Threading;

namespace NullSave.Pix
{

    /// <summary>
    /// Every photo in the gallery's folders. What was found last time is kept in an index file, so the gallery fills
    /// instantly at startup; a scan then runs in the background and only opens files that are new or changed. Folders are
    /// watched, so photos added or removed outside Pix show up within a couple of seconds.
    /// </summary>
    internal sealed class PhotoLibrary : IDisposable
    {

        #region Constants

        private const uint INDEX_MAGIC = 0x31584950;  // "PIX1"
        private const int INDEX_VERSION = 1;
        private const int READ_THREADS = 4;

        #endregion

        #region Events

        /// <summary>Raised on the UI thread when <see cref="Items"/> changes.</summary>
        public event EventHandler? Changed;

        /// <summary>Raised on the UI thread when <see cref="IsScanning"/> or <see cref="Status"/> changes.</summary>
        public event EventHandler? StatusChanged;

        #endregion

        #region Fields

        private static readonly string m_indexPath = Path.Combine(Settings.CacheFolder, "library.idx");

        private readonly Dispatcher m_dispatcher = Dispatcher.CurrentDispatcher;
        private readonly DispatcherTimer m_publishTimer;
        private readonly DispatcherTimer m_rescanTimer;
        private readonly List<FileSystemWatcher> m_watchers = [];
        private Dictionary<string, PhotoItem> m_known = new(StringComparer.OrdinalIgnoreCase);
        private ConcurrentDictionary<string, PhotoItem>? m_found;
        private CancellationTokenSource? m_scanCancel;
        private string[] m_roots = [];
        private bool m_loaded;
        private bool m_rescanQueued;
        private int m_toRead;
        private int m_read;
        private int m_foundNew;

        #endregion

        #region Constructors

        /// <summary>Creates the library; call <see cref="Start"/> to load the index and scan.</summary>
        public PhotoLibrary()
        {
            m_publishTimer = new DispatcherTimer(DispatcherPriority.Background, m_dispatcher) { Interval = TimeSpan.FromMilliseconds(400) };
            m_publishTimer.Tick += (_, _) => PublishProgress();
            m_rescanTimer = new DispatcherTimer(DispatcherPriority.Background, m_dispatcher) { Interval = TimeSpan.FromSeconds(2) };
            m_rescanTimer.Tick += (_, _) =>
            {
                m_rescanTimer.Stop();
                Rescan();
            };
        }

        #endregion

        #region Properties

        /// <summary>Every known photo, in no particular order. Replaced, never modified, when the library changes.</summary>
        public IReadOnlyList<PhotoItem> Items { get; private set; } = [];

        /// <summary>Whether a scan is running.</summary>
        public bool IsScanning => m_scanCancel != null;

        /// <summary>Whether the index has been read, so an empty <see cref="Items"/> really means no photos.</summary>
        public bool IsLoaded => m_loaded;

        /// <summary>A short progress message while scanning, such as "Reading 120 of 3,400 new photos"; null otherwise.</summary>
        public string? Status
        {
            get
            {
                if (!IsScanning)
                {
                    return null;
                }

                int toRead = Volatile.Read(ref m_toRead);
                return toRead > 0 ? $"Reading {Volatile.Read(ref m_read):N0} of {toRead:N0} new photos" : "Looking for photos";
            }
        }

        #endregion

        #region Public Methods

        /// <summary>Loads the saved index in the background, then scans <paramref name="roots"/>.</summary>
        public async void Start(IEnumerable<string> roots)
        {
            m_roots = roots.ToArray();
            var known = await Task.Run(ReadIndex);

            // Only keep what's under the current folders: a folder removed while Pix was closed shouldn't flash up.
            m_known = known.Where(p => UnderAnyRoot(p.Key, m_roots)).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
            m_loaded = true;
            Items = m_known.Values.ToArray();
            Changed?.Invoke(this, EventArgs.Empty);
            Rescan();
        }

        /// <summary>Switches to a new set of folders and rescans.</summary>
        public void SetRoots(IEnumerable<string> roots)
        {
            m_roots = roots.ToArray();
            m_known = m_known.Where(p => UnderAnyRoot(p.Key, m_roots)).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
            Items = m_known.Values.ToArray();
            Changed?.Invoke(this, EventArgs.Empty);
            Rescan();
        }

        /// <summary>Looks through the folders again. Cheap: unchanged files are recognised by size and date and not opened.</summary>
        public void Rescan()
        {
            if (!m_loaded)
            {
                return;
            }

            if (m_scanCancel != null)
            {
                // Let the running scan finish what it has read, then start over.
                m_rescanQueued = true;
                m_scanCancel.Cancel();
                return;
            }

            Watch();
            RunScan();
        }

        /// <summary>Drops a photo Pix has just deleted, without waiting for the folder watcher to notice.</summary>
        public void Remove(string path)
        {
            if (m_known.Remove(path))
            {
                m_found?.TryRemove(path, out _);
                Items = Items.Where(p => !p.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase)).ToArray();
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            m_scanCancel?.Cancel();
            foreach (var watcher in m_watchers)
            {
                watcher.Dispose();
            }
            m_watchers.Clear();
        }

        #endregion

        #region Private Methods

        private async void RunScan()
        {
            var cancel = new CancellationTokenSource();
            var found = new ConcurrentDictionary<string, PhotoItem>(StringComparer.OrdinalIgnoreCase);
            var known = m_known;
            var roots = m_roots;
            bool completed = false;

            m_scanCancel = cancel;
            m_found = found;
            m_toRead = 0;
            m_read = 0;
            m_foundNew = 0;
            m_publishTimer.Start();
            StatusChanged?.Invoke(this, EventArgs.Empty);

            try
            {
                await Task.Run(() => Scan(roots, known, found, cancel.Token), cancel.Token);
                completed = true;
            }
            catch (OperationCanceledException)
            { }

            m_publishTimer.Stop();
            m_scanCancel = null;
            m_found = null;

            if (completed)
            {
                m_known = new Dictionary<string, PhotoItem>(found, StringComparer.OrdinalIgnoreCase);
            }
            else
            {
                // Keep everything still known plus whatever this scan read before it was stopped.
                foreach (var pair in found)
                {
                    m_known[pair.Key] = pair.Value;
                }
            }

            Items = m_known.Values.ToArray();
            Changed?.Invoke(this, EventArgs.Empty);
            StatusChanged?.Invoke(this, EventArgs.Empty);

            var snapshot = Items;
            _ = Task.Run(() => WriteIndex(snapshot));

            if (m_rescanQueued)
            {
                m_rescanQueued = false;
                Rescan();
            }
        }

        private void Scan(string[] roots, Dictionary<string, PhotoItem> known, ConcurrentDictionary<string, PhotoItem> found, CancellationToken cancel)
        {
            var toRead = new List<FileInfo>();
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
                ReturnSpecialDirectories = false
            };

            foreach (string root in roots)
            {
                if (!Directory.Exists(root))
                {
                    // An unplugged drive or offline share: keep what was known rather than forgetting it.
                    foreach (var pair in known.Where(p => UnderRoot(p.Key, root)))
                    {
                        found.TryAdd(pair.Key, pair.Value);
                    }
                    continue;
                }

                try
                {
                    foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options))
                    {
                        cancel.ThrowIfCancellationRequested();

                        if (!ImageFormats.IsSupported(file.Name) || found.ContainsKey(file.FullName))
                        {
                            continue;
                        }

                        bool cloudOnly = PhotoMetadata.IsCloudOnly(file.Attributes);
                        if (known.TryGetValue(file.FullName, out var item) && item.Size == file.Length && item.ModifiedUtc == file.LastWriteTimeUtc &&
                            (item.HasMetadata || cloudOnly))
                        {
                            found[file.FullName] = item;
                        }
                        else if (cloudOnly)
                        {
                            found[file.FullName] = PhotoItem.FromFile(file);
                            m_foundNew = 1;
                        }
                        else
                        {
                            toRead.Add(file);
                        }
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                { }
            }

            m_toRead = toRead.Count;
            Parallel.ForEach(toRead, new ParallelOptions { MaxDegreeOfParallelism = READ_THREADS, CancellationToken = cancel }, file =>
            {
                found[file.FullName] = ReadItem(file);
                Interlocked.Increment(ref m_read);
                Volatile.Write(ref m_foundNew, 1);
            });
        }

        private static PhotoItem ReadItem(FileInfo file)
        {
            try
            {
                var (width, height, taken) = PhotoMetadata.ReadBasics(file.FullName);
                return new PhotoItem(file.FullName, file.Length, file.LastWriteTimeUtc, taken, width, height, true);
            }
            catch (Exception e) when (PhotoMetadata.IsReadFailure(e) || e is FileFormatException)
            {
                // Can't read it now; mark it read anyway so every scan doesn't try again. A change to the file retries.
                return new PhotoItem(file.FullName, file.Length, file.LastWriteTimeUtc, null, 0, 0, true);
            }
        }

        /// <summary>While scanning, shows newly found photos alongside everything already known.</summary>
        private void PublishProgress()
        {
            var found = m_found;
            if (found == null)
            {
                return;
            }

            // Only rebuild when the scan has turned up something new; files it recognised are already showing.
            if (Interlocked.Exchange(ref m_foundNew, 0) == 1)
            {
                var merged = new Dictionary<string, PhotoItem>(m_known, StringComparer.OrdinalIgnoreCase);
                foreach (var pair in found)
                {
                    merged[pair.Key] = pair.Value;
                }

                Items = merged.Values.ToArray();
                Changed?.Invoke(this, EventArgs.Empty);
            }

            StatusChanged?.Invoke(this, EventArgs.Empty);
        }

        private void Watch()
        {
            var wanted = m_roots.Where(Directory.Exists).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var watcher in m_watchers.Where(w => !wanted.Contains(w.Path)).ToList())
            {
                watcher.Dispose();
                m_watchers.Remove(watcher);
            }

            foreach (string root in wanted.Where(r => !m_watchers.Any(w => w.Path.Equals(r, StringComparison.OrdinalIgnoreCase))))
            {
                try
                {
                    var watcher = new FileSystemWatcher(root)
                    {
                        IncludeSubdirectories = true,
                        InternalBufferSize = 64 * 1024,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
                    };
                    FileSystemEventHandler changed = (_, e) => OnFolderChanged(e.FullPath);
                    watcher.Created += changed;
                    watcher.Deleted += changed;
                    watcher.Changed += changed;
                    watcher.Renamed += (_, e) => OnFolderChanged(e.FullPath);
                    watcher.Error += (_, _) => OnFolderChanged(null);
                    watcher.EnableRaisingEvents = true;
                    m_watchers.Add(watcher);
                }
                catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
                { }
            }
        }

        private void OnFolderChanged(string? path)
        {
            // Ignore churn in files Pix doesn't show, such as a sidecar or temp file being written next to a photo.
            if (path != null && Path.HasExtension(path) && !ImageFormats.IsSupported(path))
            {
                return;
            }

            m_dispatcher.BeginInvoke(() =>
            {
                m_rescanTimer.Stop();
                m_rescanTimer.Start();
            });
        }

        private static bool UnderAnyRoot(string path, string[] roots)
        {
            return roots.Any(root => UnderRoot(path, root));
        }

        private static bool UnderRoot(string path, string root)
        {
            string prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static Dictionary<string, PhotoItem> ReadIndex()
        {
            var items = new Dictionary<string, PhotoItem>(StringComparer.OrdinalIgnoreCase);

            try
            {
                if (!File.Exists(m_indexPath))
                {
                    return items;
                }

                using var reader = new BinaryReader(new BufferedStream(File.OpenRead(m_indexPath), 1 << 16));
                if (reader.ReadUInt32() != INDEX_MAGIC || reader.ReadInt32() != INDEX_VERSION)
                {
                    return items;
                }

                int count = reader.ReadInt32();
                for (int i = 0; i < count; i++)
                {
                    string path = reader.ReadString();
                    long size = reader.ReadInt64();
                    long modified = reader.ReadInt64();
                    long taken = reader.ReadInt64();
                    int width = reader.ReadInt32();
                    int height = reader.ReadInt32();
                    bool hasMetadata = reader.ReadBoolean();
                    items[path] = new PhotoItem(path, size, new DateTime(modified, DateTimeKind.Utc), taken == 0 ? null : new DateTime(taken), width, height, hasMetadata);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // A damaged index only costs a full scan.
                items.Clear();
            }

            return items;
        }

        private static void WriteIndex(IReadOnlyList<PhotoItem> items)
        {
            string temp = m_indexPath + ".tmp";

            try
            {
                Directory.CreateDirectory(Settings.CacheFolder);
                using (var writer = new BinaryWriter(new BufferedStream(File.Create(temp), 1 << 16)))
                {
                    writer.Write(INDEX_MAGIC);
                    writer.Write(INDEX_VERSION);
                    writer.Write(items.Count);
                    foreach (var item in items)
                    {
                        writer.Write(item.FilePath);
                        writer.Write(item.Size);
                        writer.Write(item.ModifiedUtc.Ticks);
                        writer.Write(item.Taken?.Ticks ?? 0);
                        writer.Write(item.Width);
                        writer.Write(item.Height);
                        writer.Write(item.HasMetadata);
                    }
                }

                File.Move(temp, m_indexPath, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { }
        }

        #endregion

    }

}
