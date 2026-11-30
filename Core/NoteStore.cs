using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Threading;

namespace Notitas
{
    /// <summary>Owns the notes folder. All members run on the UI thread.</summary>
    public sealed class NoteStore : IDisposable
    {
        private const string TrashFolderName = ".papelera";
        private const long MaxNoteFileBytes = 10L * 1024 * 1024; // 10 MB guard against oversized vault files
        private const int MaxRescanRetries = 5;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private readonly DispatcherTimer _saveTimer;
        private readonly DispatcherTimer _scanTimer;
        private readonly Dictionary<string, NoteLayout> _layout = new Dictionary<string, NoteLayout>();
        private FileSystemWatcher _watcher;
        private bool _layoutDirty;
        private bool _changed;
        private bool _reportedFailure;
        private int _rescanRetries;
        private List<KeyValuePair<string, int>> _tagCountsCache;

        public string Folder { get; private set; }
        public List<Note> Notes { get; } = new List<Note>();
        public List<Note> Trash { get; } = new List<Note>();

        public event Action Changed;
        public event Action<Note> NoteRemoved;
        public event Action<string> SaveFailed;
        public event Action<string> ConflictDetected;

        private string TrashFolder => Path.Combine(Folder, TrashFolderName);

        public NoteStore()
        {
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _saveTimer.Tick += (s, e) => Flush();
            _scanTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            _scanTimer.Tick += (s, e) => { _scanTimer.Stop(); Rescan(); };
            foreach (var entry in Json.ReadLayout()) _layout[entry.Id] = entry;
        }

        public void Open(string folder)
        {
            StopWatching();
            Notes.Clear();
            Trash.Clear();
            Folder = Path.GetFullPath(folder);
            Directory.CreateDirectory(Folder);
            Directory.CreateDirectory(TrashFolder);
            TryHideFolder(TrashFolder);

            var seen = new HashSet<string>();
            var needsSave = false;
            foreach (var path in Directory.GetFiles(Folder, "*.md"))
            {
                var note = TryRead(path);
                if (note == null) continue;
                if (!seen.Add(note.Id))
                {
                    // A file duplicated by hand carries its original's id.
                    note.Id = Guid.NewGuid().ToString("N");
                    note.Dirty = true;
                    needsSave = true;
                }
                Attach(note, Notes);
            }
            foreach (var path in Directory.GetFiles(TrashFolder, "*.md"))
            {
                var note = TryRead(path);
                if (note == null) continue;
                Attach(note, Trash);
                note.Trashed = true;
                note.OnDesktop = false;
            }
            if (needsSave) _saveTimer.Start();
            StartWatching();
        }

        public Note Create(string color)
        {
            var note = new Note { OnDesktop = true };
            note.ApplyLoaded("", "", color, new string[0], DateTime.Now, DateTime.Now, new List<string>());
            Attach(note, Notes);
            return note;
        }

        public void MoveToTrash(Note note)
        {
            Notes.Remove(note);
            note.OnDesktop = false;
            if (note.FilePath == null) { Forget(note); return; }

            if (File.Exists(note.FilePath) || note.Dirty) Save(note);
            if (!File.Exists(note.FilePath)) { Forget(note); return; }

            Directory.CreateDirectory(TrashFolder);
            var target = UniquePath(TrashFolder, Path.GetFileNameWithoutExtension(note.FilePath), null);
            File.Move(note.FilePath, target);
            note.FilePath = target;
            note.LastWriteUtc = File.GetLastWriteTimeUtc(target);
            note.Trashed = true;
            Trash.Add(note);
            MarkChanged();
        }

        public void Restore(Note note)
        {
            Trash.Remove(note);
            if (note.FilePath != null && File.Exists(note.FilePath))
            {
                var target = UniquePath(Folder, FileBaseName(note), null);
                File.Move(note.FilePath, target);
                note.FilePath = target;
                note.LastWriteUtc = File.GetLastWriteTimeUtc(target);
            }
            else
            {
                note.FilePath = null;
                note.Dirty = true;
            }
            note.Trashed = false;
            Notes.Add(note);
            MarkChanged();
        }

        public void DeleteForever(Note note)
        {
            Trash.Remove(note);
            if (note.FilePath != null && File.Exists(note.FilePath) && !IsReparsePoint(note.FilePath))
                File.Delete(note.FilePath);
            Forget(note);
        }

        public void EmptyTrash()
        {
            foreach (var note in Trash.ToList()) DeleteForever(note);
        }

        /// <summary>Drops a note that never reached disk.</summary>
        public void Forget(Note note)
        {
            Notes.Remove(note);
            note.Touched -= OnTouched;
            _layout.Remove(note.Id);
            _tagCountsCache = null;
            MarkChanged();
        }

        public IEnumerable<KeyValuePair<string, int>> TagCounts()
        {
            if (_tagCountsCache == null)
            {
                _tagCountsCache = Notes.SelectMany(n => n.Tags)
                     .GroupBy(t => t)
                     .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
                     .Select(g => new KeyValuePair<string, int>(g.Key, g.Count()))
                     .ToList();
            }
            return _tagCountsCache;
        }

        /// <summary>Copies every note first so a failure part-way leaves the old folder intact.</summary>
        public void MoveAllTo(string folder)
        {
            var fullTarget = Path.GetFullPath(folder);
            var fullCurrent = Path.GetFullPath(Folder);
            if (string.Equals(fullTarget, fullCurrent, StringComparison.OrdinalIgnoreCase)) return;

            var currentPrefix = fullCurrent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (fullTarget.StartsWith(currentPrefix, StringComparison.OrdinalIgnoreCase))
                throw new IOException("La carpeta destino no puede estar dentro de la carpeta actual.");

            Flush();
            StopWatching();
            Directory.CreateDirectory(fullTarget);
            var newTrash = Path.Combine(fullTarget, TrashFolderName);
            Directory.CreateDirectory(newTrash);
            TryHideFolder(newTrash);

            var copied = new List<string>();
            var sources = Notes.Where(n => n.FilePath != null).Concat(Trash)
                               .Where(n => n.FilePath != null && File.Exists(n.FilePath) && !IsReparsePoint(n.FilePath))
                               .ToList();
            try
            {
                foreach (var note in sources)
                {
                    var targetFolder = note.Trashed ? newTrash : fullTarget;
                    var target = UniquePath(targetFolder, Path.GetFileNameWithoutExtension(note.FilePath), null);
                    File.Copy(note.FilePath, target);
                    copied.Add(target);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                foreach (var path in copied)
                {
                    try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { }
                }
                StartWatching();
                throw;
            }
            foreach (var note in sources)
            {
                try { if (File.Exists(note.FilePath)) File.Delete(note.FilePath); } catch (IOException) { }
            }
        }

        public void Flush()
        {
            _saveTimer.Stop();
            foreach (var note in Notes.Where(n => n.Dirty && !(n.FilePath == null && n.IsBlank)).ToList())
            {
                try
                {
                    Save(note);
                    _reportedFailure = false;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    // Stays dirty so the next tick retries; the text is safe in memory.
                    _saveTimer.Start();
                    if (!_reportedFailure) SaveFailed?.Invoke(e.Message);
                    _reportedFailure = true;
                }
            }

            if (_layoutDirty)
            {
                try
                {
                    Json.Write(Paths.Layout, Notes.Concat(Trash).Select(ToLayout).ToList());
                    _layoutDirty = false;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    _saveTimer.Start();
                }
            }

            if (_changed)
            {
                _changed = false;
                Changed?.Invoke();
            }
        }

        private void Save(Note note)
        {
            var serialized = NoteFile.Serialize(note);
            var serializedHash = ComputeHash(serialized);

            var hadFile = note.FilePath != null && File.Exists(note.FilePath);
            if (hadFile && File.GetLastWriteTimeUtc(note.FilePath) != note.LastWriteUtc && note.LastWriteUtc != default(DateTime))
            {
                // Verify actual content hash to avoid false conflicts from FAT32/exFAT/cloud timestamp drift.
                var diskText = ReadTextShared(note.FilePath);
                if (diskText != null)
                {
                    var diskHash = ComputeHash(diskText);
                    if (diskHash != note.LastSyncedHash && diskHash != serializedHash)
                        KeepConflictCopy(note.FilePath, diskText);
                }
            }

            // A file renamed in Obsidian keeps that name until the title changes here.
            var target = hadFile && note.Title == note.SavedTitle
                ? note.FilePath
                : UniquePath(note.Trashed ? TrashFolder : Folder, FileBaseName(note), note.FilePath);

            WriteTextAtomic(target, serialized, hadFile ? note.FilePath : null);
            note.FilePath = target;
            note.LastWriteUtc = File.GetLastWriteTimeUtc(target);
            note.LastSyncedHash = serializedHash;
            note.SavedTitle = note.Title;
            note.Dirty = false;
        }

        /// <summary>Edited both here and outside: the outside text survives as a note of its own.</summary>
        private void KeepConflictCopy(string sourcePath, string diskText)
        {
            var theirs = NoteFile.Parse(diskText, sourcePath);
            theirs.Id = Guid.NewGuid().ToString("N");
            theirs.Title += " (conflicto)";
            var conflictPath = UniquePath(Folder, FileBaseName(theirs), null);
            WriteTextAtomic(conflictPath, NoteFile.Serialize(theirs), null);
            ConflictDetected?.Invoke(theirs.Title);
        }

        /// <summary>Picks up edits made in Obsidian or the file explorer.</summary>
        private void Rescan()
        {
            if (Folder == null || !Directory.Exists(Folder)) return;
            string[] files;
            try { files = Directory.GetFiles(Folder, "*.md"); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return; }

            var known = Notes.Where(n => n.FilePath != null)
                             .GroupBy(n => n.FilePath, StringComparer.OrdinalIgnoreCase)
                             .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var hadTransientFailure = false;

            foreach (var path in files)
            {
                if (IsReparsePoint(path)) continue;

                if (known.TryGetValue(path, out var note))
                {
                    DateTime stamp;
                    try { stamp = File.GetLastWriteTimeUtc(path); }
                    catch (IOException) { hadTransientFailure = true; continue; }

                    if (!note.Dirty && stamp != note.LastWriteUtc)
                    {
                        if (!Reload(note, path)) hadTransientFailure = true;
                    }
                    continue;
                }

                var fresh = TryRead(path);
                if (fresh == null)
                {
                    hadTransientFailure = true;
                    continue;
                }

                var sameId = Notes.FirstOrDefault(n => n.Id == fresh.Id);
                if (sameId != null && !File.Exists(sameId.FilePath))
                {
                    if (!sameId.Dirty)
                    {
                        Reload(sameId, path);
                    }
                    else
                    {
                        // External rename while we have unsaved edits: keep our edits and preserve theirs if different.
                        if (fresh.LastSyncedHash != sameId.LastSyncedHash)
                        {
                            var diskText = ReadTextShared(path);
                            if (diskText != null) KeepConflictCopy(path, diskText);
                        }
                        sameId.FilePath = path;
                        sameId.LastWriteUtc = fresh.LastWriteUtc;
                        MarkChanged();
                    }
                    continue;
                }
                if (sameId != null)
                {
                    // A copy of an existing note, not a rename.
                    fresh.Id = Guid.NewGuid().ToString("N");
                    fresh.Dirty = true;
                }
                Attach(fresh, Notes);
                MarkChanged();
            }

            var present = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
            foreach (var note in Notes.Where(n => n.FilePath != null && !n.Dirty && !present.Contains(n.FilePath)).ToList())
            {
                // Double-check existence to avoid dropping a note during an external atomic replace.
                if (File.Exists(note.FilePath)) continue;
                Forget(note);
                NoteRemoved?.Invoke(note);
            }

            if (hadTransientFailure && _rescanRetries < MaxRescanRetries)
            {
                _rescanRetries++;
                QueueRescan();
            }
            else if (!hadTransientFailure)
            {
                _rescanRetries = 0;
            }

            Flush();
        }

        private bool Reload(Note note, string path)
        {
            var fresh = TryRead(path);
            if (fresh == null) return false;

            if (fresh.LastSyncedHash == note.LastSyncedHash
                && string.Equals(note.FilePath, path, StringComparison.OrdinalIgnoreCase))
            {
                // Timestamp drifted (e.g. cloud sync / FAT32) but content is identical.
                note.LastWriteUtc = fresh.LastWriteUtc;
                return true;
            }

            note.ApplyLoaded(fresh.Title, fresh.Body, fresh.Color, fresh.Tags, fresh.Created, fresh.Updated, fresh.ExtraFrontmatter);
            note.FilePath = path;
            note.LastWriteUtc = fresh.LastWriteUtc;
            note.LastSyncedHash = fresh.LastSyncedHash;
            MarkChanged();
            return true;
        }

        private static Note TryRead(string path)
        {
            if (IsReparsePoint(path)) return null;
            var text = ReadTextShared(path);
            if (text == null) return null;
            try
            {
                var stamp = File.GetLastWriteTimeUtc(path);
                var note = NoteFile.Parse(text, path);
                note.LastWriteUtc = stamp;
                note.LastSyncedHash = ComputeHash(text);
                return note;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return null;
            }
        }

        private static string ReadTextShared(string path)
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists || info.Length > MaxNoteFileBytes) return null;
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                    {
                        return reader.ReadToEnd();
                    }
                }
                catch (FileNotFoundException) { return null; }
                catch (DirectoryNotFoundException) { return null; }
                catch (UnauthorizedAccessException) { return null; }
                catch (IOException)
                {
                    if (attempt == 2) return null;
                    Thread.Sleep(25 * (attempt + 1));
                }
            }
            return null;
        }

        private static void WriteTextAtomic(string targetPath, string content, string existingPath)
        {
            var dir = Path.GetDirectoryName(targetPath);
            var temp = Path.Combine(dir, "." + Path.GetFileName(targetPath) + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
            try
            {
                File.WriteAllText(temp, content, Utf8);
                if (existingPath != null && File.Exists(existingPath))
                {
                    File.Replace(temp, existingPath, null);
                    if (!string.Equals(existingPath, targetPath, StringComparison.OrdinalIgnoreCase))
                        File.Move(existingPath, targetPath);
                }
                else
                {
                    File.Move(temp, targetPath);
                }
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
                throw;
            }
        }

        private static string ComputeHash(string text)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Utf8.GetBytes(text ?? ""));
                return BitConverter.ToString(bytes);
            }
        }

        private static bool IsReparsePoint(string path)
        {
            try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return false; }
        }

        private static void TryHideFolder(string path)
        {
            try { File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }

        private void Attach(Note note, List<Note> into)
        {
            if (_layout.TryGetValue(note.Id, out var entry))
            {
                note.OnDesktop = entry.OnDesktop;
                note.Collapsed = entry.Collapsed;
                note.Topmost = entry.Topmost;
                if (entry.Width > 0) note.Width = entry.Width;
                if (entry.Height > 0) note.Height = entry.Height;
                if (entry.Opacity > 0) note.Opacity = entry.Opacity;
                if (entry.FontSize > 0) note.FontSize = entry.FontSize;
                note.X = entry.X;
                note.Y = entry.Y;
            }
            into.Add(note);
            _tagCountsCache = null;
            note.Touched += OnTouched;
        }

        private void OnTouched(Note note)
        {
            _tagCountsCache = null;
            _layoutDirty = true;
            MarkChanged();
        }

        private void MarkChanged()
        {
            _tagCountsCache = null;
            _changed = true;
            _layoutDirty = true;
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        private static NoteLayout ToLayout(Note note) => new NoteLayout
        {
            Id = note.Id,
            OnDesktop = note.OnDesktop,
            Collapsed = note.Collapsed,
            Topmost = note.Topmost,
            Width = note.Width,
            Height = note.Height,
            X = note.X,
            Y = note.Y,
            Opacity = note.Opacity,
            FontSize = note.FontSize,
        };

        private static string FileBaseName(Note note) => NoteFile.BaseName(note);

        private static string UniquePath(string folder, string baseName, string self)
        {
            var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                       + Path.DirectorySeparatorChar;
            for (var i = 1; ; i++)
            {
                var name = i == 1 ? baseName : baseName + " " + i;
                var path = Path.GetFullPath(Path.Combine(folder, name + ".md"));
                if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new UnauthorizedAccessException("Ruta de nota fuera de la carpeta permitida.");
                if (string.Equals(path, self, StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return path;
            }
        }

        private void StartWatching()
        {
            if (Folder == null || !Directory.Exists(Folder)) return;
            _watcher = new FileSystemWatcher(Folder, "*.md")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024,
                EnableRaisingEvents = true,
            };
            FileSystemEventHandler onChange = (s, e) => QueueRescan();
            _watcher.Created += onChange;
            _watcher.Changed += onChange;
            _watcher.Deleted += onChange;
            _watcher.Renamed += (s, e) => QueueRescan();
            _watcher.Error += (s, e) => RecoverWatcher();
        }

        private void RecoverWatcher() => _scanTimer.Dispatcher.BeginInvoke(new Action(() =>
        {
            StopWatching();
            try { StartWatching(); }
            catch (Exception e) when (e is IOException || e is ArgumentException) { }
            QueueRescan();
        }));

        private void QueueRescan() => _scanTimer.Dispatcher.BeginInvoke(new Action(() =>
        {
            _scanTimer.Stop();
            _scanTimer.Start();
        }));

        private void StopWatching()
        {
            _watcher?.Dispose();
            _watcher = null;
            _scanTimer.Stop();
        }

        public void Dispose()
        {
            StopWatching();
            _saveTimer.Stop();
        }
    }
}
