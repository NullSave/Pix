using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NullSave.Pix
{

    /// <summary>
    /// Thumbnails in memory, made on a few background threads. Requests go on a stack, so whatever was asked for last
    /// (what's on screen now) is made first, and the oldest requests fall off the bottom when the user scrolls quickly
    /// past them. Thumbnails come from <see cref="ShellThumbnail"/> when Windows has one, otherwise from decoding the
    /// file at reduced size.
    /// </summary>
    internal static class ThumbnailCache
    {

        #region Constants

        private const long MEMORY_BUDGET = 320L * 1024 * 1024;
        private const int MAX_QUEUED = 400;
        private const int WORKER_COUNT = 3;

        #endregion

        #region Nested Types

        private sealed class Entry
        {
            public required string Key;
            public required BitmapSource Bitmap;
            public int Size;
            public long Bytes;
            public LinkedListNode<Entry>? Node;
        }

        private sealed class Job
        {
            public required string Key;
            public required string Path;
            public int Size;
        }

        #endregion

        #region Events

        /// <summary>Raised on the UI thread after one or more thumbnails have been made.</summary>
        public static event EventHandler? Updated;

        #endregion

        #region Fields

        private static readonly int[] m_buckets = [128, 256, 384, 512, 768, 1024];
        private static readonly object m_lock = new();
        private static readonly Dictionary<string, Entry> m_entries = [];
        private static readonly LinkedList<Entry> m_recent = new();
        private static readonly LinkedList<Job> m_queue = new();
        private static readonly Dictionary<string, LinkedListNode<Job>> m_queued = [];
        private static readonly HashSet<string> m_working = [];
        private static readonly HashSet<string> m_failed = [];
        private static long m_bytes;
        private static bool m_started;
        private static bool m_notifyPending;
        private static Dispatcher? m_dispatcher;

        #endregion

        #region Public Methods

        /// <summary>
        /// Returns the best thumbnail held for <paramref name="item"/>, or null. <paramref name="wanted"/> says whether a
        /// (better) one should be requested for a tile <paramref name="pixels"/> device pixels on its long side.
        /// </summary>
        public static BitmapSource? TryGet(PhotoItem item, int pixels, out bool wanted)
        {
            int size = Bucket(pixels);

            lock (m_lock)
            {
                if (m_entries.TryGetValue(item.CacheKey, out var entry))
                {
                    m_recent.Remove(entry.Node!);
                    m_recent.AddFirst(entry.Node!);
                    wanted = entry.Size < size && !m_failed.Contains(item.CacheKey);
                    return entry.Bitmap;
                }

                wanted = !m_failed.Contains(item.CacheKey);
                return null;
            }
        }

        /// <summary>The largest thumbnail held for <paramref name="item"/>, without requesting one.</summary>
        public static BitmapSource? Peek(PhotoItem item)
        {
            lock (m_lock)
            {
                return m_entries.TryGetValue(item.CacheKey, out var entry) ? entry.Bitmap : null;
            }
        }

        /// <summary>Whether making a thumbnail for <paramref name="item"/> has already failed.</summary>
        public static bool HasFailed(PhotoItem item)
        {
            lock (m_lock)
            {
                return m_failed.Contains(item.CacheKey);
            }
        }

        /// <summary>
        /// Asks for a thumbnail of <paramref name="item"/> big enough for <paramref name="pixels"/> device pixels, ahead
        /// of everything asked for earlier. Call on the UI thread.
        /// </summary>
        public static void Request(PhotoItem item, int pixels)
        {
            int size = Bucket(pixels);
            string key = item.CacheKey;

            lock (m_lock)
            {
                if (m_working.Contains(key) || m_failed.Contains(key) || (m_entries.TryGetValue(key, out var entry) && entry.Size >= size))
                {
                    return;
                }

                if (m_queued.TryGetValue(key, out var node))
                {
                    node.Value.Size = Math.Max(node.Value.Size, size);
                    m_queue.Remove(node);
                    m_queue.AddFirst(node);
                    return;
                }

                m_queued[key] = m_queue.AddFirst(new Job { Key = key, Path = item.FilePath, Size = size });
                if (m_queue.Count > MAX_QUEUED)
                {
                    m_queued.Remove(m_queue.Last!.Value.Key);
                    m_queue.RemoveLast();
                }

                EnsureStarted();
                Monitor.Pulse(m_lock);
            }
        }

        #endregion

        #region Private Methods

        private static int Bucket(int pixels)
        {
            foreach (int bucket in m_buckets)
            {
                if (pixels <= bucket)
                {
                    return bucket;
                }
            }

            return m_buckets[^1];
        }

        /// <summary>Starts the worker threads on first use. They're STA because some thumbnail providers need it.</summary>
        private static void EnsureStarted()
        {
            if (m_started)
            {
                return;
            }

            m_started = true;
            m_dispatcher = Dispatcher.CurrentDispatcher;

            for (int i = 0; i < WORKER_COUNT; i++)
            {
                var thread = new Thread(Work) { IsBackground = true, Name = "Pix thumbnails", Priority = ThreadPriority.BelowNormal };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
            }
        }

        private static void Work()
        {
            while (true)
            {
                Job request;
                lock (m_lock)
                {
                    while (m_queue.First == null)
                    {
                        Monitor.Wait(m_lock);
                    }

                    request = m_queue.First.Value;
                    m_queue.RemoveFirst();
                    m_queued.Remove(request.Key);
                    m_working.Add(request.Key);
                }

                BitmapSource? bitmap = null;
                try
                {
                    bitmap = Make(request.Path, request.Size);
                }
                catch (Exception)
                {
                    // Any file can be broken in any way; a thumbnail that fails must never take the app down with it.
                }

                lock (m_lock)
                {
                    m_working.Remove(request.Key);

                    if (bitmap != null)
                    {
                        Store(request.Key, bitmap, request.Size);
                    }
                    else if (m_entries.TryGetValue(request.Key, out var smaller))
                    {
                        // A bigger one can't be made; stop asking and live with the one we have.
                        smaller.Size = int.MaxValue;
                    }
                    else
                    {
                        m_failed.Add(request.Key);
                    }

                    if (!m_notifyPending && m_dispatcher != null)
                    {
                        m_notifyPending = true;
                        m_dispatcher.BeginInvoke(DispatcherPriority.Background, Notify);
                    }
                }
            }
        }

        private static void Notify()
        {
            lock (m_lock)
            {
                m_notifyPending = false;
            }

            Updated?.Invoke(null, EventArgs.Empty);
        }

        private static BitmapSource? Make(string path, int size)
        {
            var bitmap = ShellThumbnail.Get(path, size);
            if (bitmap != null)
            {
                return bitmap;
            }

            // Decoding a cloud-only file would download it just to draw a thumbnail.
            if (!File.Exists(path) || PhotoMetadata.IsCloudOnly(File.GetAttributes(path)))
            {
                return null;
            }

            return Decode(path, size);
        }

        /// <summary>Decodes the file straight to thumbnail size; for JPEG, WIC then skips most of the decoding work.</summary>
        private static BitmapSource Decode(string path, int size)
        {
            using var stream = PhotoMetadata.OpenRead(path);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            int orientation = PhotoMetadata.ReadOrientation(PhotoMetadata.GetMetadata(frame));
            int width = frame.PixelWidth;
            int height = frame.PixelHeight;

            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.StreamSource = stream;
            if (width >= height)
            {
                image.DecodePixelWidth = Math.Min(size, width);
            }
            else
            {
                image.DecodePixelHeight = Math.Min(size, height);
            }
            image.EndInit();

            BitmapSource result = PhotoMetadata.Orient(image, orientation);
            if (!ReferenceEquals(result, image))
            {
                result = new CachedBitmap(result, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            }

            result.Freeze();
            return result;
        }

        private static void Store(string key, BitmapSource bitmap, int size)
        {
            if (m_entries.TryGetValue(key, out var old))
            {
                m_bytes -= old.Bytes;
                m_recent.Remove(old.Node!);
                m_entries.Remove(key);
            }

            var entry = new Entry { Key = key, Bitmap = bitmap, Size = size, Bytes = (long)bitmap.PixelWidth * bitmap.PixelHeight * 4 };
            entry.Node = m_recent.AddFirst(entry);
            m_entries[key] = entry;
            m_bytes += entry.Bytes;

            while (m_bytes > MEMORY_BUDGET && m_recent.Last != null && m_recent.Last != entry.Node)
            {
                var oldest = m_recent.Last.Value;
                m_recent.RemoveLast();
                m_entries.Remove(oldest.Key);
                m_bytes -= oldest.Bytes;
            }
        }

        #endregion

    }

}
