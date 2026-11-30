using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Notitas
{
    /// <summary>Runs from the tray and coordinates the note windows, the panel and the store.</summary>
    public partial class App : Application
    {
        private const string InstanceName = @"Local\Notitas.Instance";
        private const string WakeName = @"Local\Notitas.Wake";
        private const string Welcome =
            "Arrastra esta franja para moverme.\n" +
            "Doble clic: me pliego a una línea.\n" +
            "X: me guardo en el panel.\n\n" +
            "Ctrl+Alt+N: nueva nota\n" +
            "Ctrl+Alt+K: panel y tags\n" +
            "Ctrl+Shift+L: lista de tareas";

        private readonly Dictionary<Note, NoteWindow> _windows = new Dictionary<Note, NoteWindow>();
        private readonly List<Note> _cleared = new List<Note>();
        private readonly Dictionary<int, Action> _hotkeys = new Dictionary<int, Action>();
        private Mutex _instance;
        private EventWaitHandle _wake;
        private Forms.NotifyIcon _tray;
        private HwndSource _hotkeyHost;
        private PanelWindow _panel;

        public Config Config { get; private set; }
        public NoteStore Store { get; private set; }
        public bool IsExiting { get; private set; }
        public bool CanRestoreDesktop => _cleared.Count > 0;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            _instance = new Mutex(true, InstanceName, out var first);
            _wake = new EventWaitHandle(false, EventResetMode.AutoReset, WakeName);
            if (!first)
            {
                // Opening the exe again just brings up the running copy.
                _wake.Set();
                Shutdown();
                return;
            }

            DispatcherUnhandledException += OnUnhandled;
            new Thread(WaitForWake) { IsBackground = true }.Start();

            Config = Config.Load();
            ThemeManager.Apply(Config.EffectiveTheme);
            SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;

            Store = new NoteStore();
            Store.Changed += () => _panel?.Refresh();
            Store.NoteRemoved += OnNoteRemoved;
            Store.SaveFailed += message => _tray?.ShowBalloonTip(5000, "Notitas no pudo guardar",
                "Se reintentará solo. " + message, Forms.ToolTipIcon.Warning);
            Store.ConflictDetected += title => _tray?.ShowBalloonTip(5000, "Conflicto de sincronización",
                "Se conservó una copia aparte: " + title, Forms.ToolTipIcon.Info);
            Store.Open(Config.EffectiveNotesFolder);

            _panel = new PanelWindow(this);
            CreateTray();
            RegisterHotkeys();

            foreach (var note in Store.Notes.Where(n => n.OnDesktop).ToList()) ShowNote(note, false);
            ShowWelcomeOnce();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
            UnregisterHotkeys();
            if (_hotkeyHost != null)
            {
                _hotkeyHost.RemoveHook(HotkeyProc);
                _hotkeyHost.Dispose();
            }
            Store?.Dispose();
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Icon?.Dispose();
                _tray.ContextMenuStrip?.Dispose();
                _tray.Dispose();
            }
            _wake?.Dispose();
            _instance?.Dispose();
            base.OnExit(e);
        }

        public void SetTheme(string mode)
        {
            Config.ThemeMode = mode;
            Config.Save();
            ApplyThemeToAllWindows();
        }

        private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category != UserPreferenceCategory.General || Config == null || Config.EffectiveTheme != "system") return;
            Dispatcher.BeginInvoke(new Action(ApplyThemeToAllWindows));
        }

        private void ApplyThemeToAllWindows()
        {
            ThemeManager.Apply(Config.EffectiveTheme);
            foreach (var window in _windows.Values) window.ApplyTheme();
            _panel?.ApplyThemeChrome();
        }

        public void NewNote()
        {
            var note = Store.Create(Config.DefaultColor);
            ShowNote(note, true);
        }

        public void ShowNote(Note note, bool focus)
        {
            note.OnDesktop = true;
            if (!_windows.TryGetValue(note, out var window))
            {
                window = new NoteWindow(this, note);
                window.Closed += (s, e) => OnWindowClosed(note);
                _windows[note] = window;
                window.Show();
            }
            if (focus)
            {
                window.RaiseToFront();
                window.FocusForTyping();
            }
            _cleared.Clear();
        }

        public void HideNote(Note note)
        {
            if (_windows.TryGetValue(note, out var window)) window.Close();
        }

        public void TrashNote(Note note)
        {
            HideNote(note);
            if (Store.Notes.Contains(note)) Store.MoveToTrash(note);
            _cleared.Remove(note);
        }

        public void RestoreNote(Note note) => Store.Restore(note);

        public void DeleteForever(Note note) => Store.DeleteForever(note);

        public void EmptyTrash() => Store.EmptyTrash();

        public void OpenPanel(string tag = null) => _panel.Open(tag);

        public void OpenSettings()
        {
            var dialog = new SettingsWindow(this);
            if (_panel.IsVisible) dialog.Owner = _panel;
            else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.ShowDialog();
        }

        public void Arrange(bool byTag) => Layout.Arrange(_windows.Values.ToList(), byTag);

        public void ToggleDesktop()
        {
            if (_windows.Count > 0)
            {
                var notes = _windows.Keys.ToList();
                foreach (var window in _windows.Values.ToList()) window.Close();
                _cleared.Clear();
                _cleared.AddRange(notes.Where(Store.Notes.Contains));
            }
            else
            {
                foreach (var note in _cleared.ToList()) ShowNote(note, false);
            }
            _panel.Refresh();
        }

        public void ToggleCollapseAll()
        {
            var collapse = _windows.Keys.Any(n => !n.Collapsed);
            foreach (var note in _windows.Keys) note.Collapsed = collapse;
        }

        public void BringAllToFront()
        {
            foreach (var window in _windows.Values) window.RaiseToFront();
        }

        public void SwitchFolder(string folder, bool move)
        {
            var target = folder ?? Paths.DefaultNotes;
            Store.Flush();
            if (move) Store.MoveAllTo(target);

            IsExiting = true;   // Closing windows here must not mark notes as stashed.
            try
            {
                foreach (var window in _windows.Values.ToList()) window.Close();
            }
            finally
            {
                IsExiting = false;
            }

            Config.NotesFolder = folder;
            Config.Save();
            Store.Open(target);
            foreach (var note in Store.Notes.Where(n => n.OnDesktop).ToList()) ShowNote(note, false);
            _panel.Refresh();
        }

        public void ReloadHotkeys()
        {
            UnregisterHotkeys();
            BindConfiguredHotkeys();
            RebuildTrayMenu();
        }

        public IEnumerable<RECT> OtherNoteBounds(NoteWindow self) =>
            _windows.Values.Where(w => w != self && w.IsLoaded).Select(w => w.Bounds);

        private void OnWindowClosed(Note note)
        {
            _windows.Remove(note);
            if (IsExiting || !Store.Notes.Contains(note)) return;

            note.OnDesktop = false;
            if (note.IsBlank)
            {
                if (note.FilePath == null) Store.Forget(note);
                else Store.MoveToTrash(note);
            }
            _panel.Refresh();
        }

        private void OnNoteRemoved(Note note)
        {
            _cleared.Remove(note);
            HideNote(note);
        }

        private void ShowWelcomeOnce()
        {
            if (Config.WelcomeShown) return;
            Config.WelcomeShown = true;
            Config.Save();
            if (Store.Notes.Count > 0) return;

            var note = Store.Create(Config.DefaultColor);
            note.Title = "Hola, soy una notita";
            note.Body = Welcome;
            note.AddTag("notitas");
            ShowNote(note, false);
        }

        private void CreateTray()
        {
            System.Drawing.Icon icon;
            using (var stream = GetResourceStream(new Uri("pack://application:,,,/Notitas;component/Assets/notitas.ico")).Stream)
                icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);

            _tray = new Forms.NotifyIcon
            {
                Icon = icon,
                Text = "Notitas",
                Visible = true,
            };
            RebuildTrayMenu();
            _tray.MouseClick += (s, e) => { if (e.Button == Forms.MouseButtons.Left) OpenPanel(); };
        }

        private void RebuildTrayMenu()
        {
            if (_tray == null) return;
            var old = _tray.ContextMenuStrip;
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Nueva nota\t" + Config.EffectiveHotkeyNew, null, (s, e) => NewNote());
            menu.Items.Add("Abrir panel\t" + Config.EffectiveHotkeyPanel, null, (s, e) => OpenPanel());
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Traer notas al frente\t" + Config.EffectiveHotkeyFront, null, (s, e) => BringAllToFront());
            menu.Items.Add("Ordenar en columnas", null, (s, e) => Arrange(false));
            menu.Items.Add("Ordenar por tag", null, (s, e) => Arrange(true));
            menu.Items.Add("Plegar o desplegar todas", null, (s, e) => ToggleCollapseAll());
            menu.Items.Add("Despejar o devolver notas\t" + Config.EffectiveHotkeyDesktop, null, (s, e) => ToggleDesktop());
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Configuración", null, (s, e) => OpenSettings());
            menu.Items.Add("Salir", null, (s, e) => Quit());
            _tray.ContextMenuStrip = menu;
            old?.Dispose();
        }

        private void RegisterHotkeys()
        {
            var parameters = new HwndSourceParameters("NotitasHotkeys") { ParentWindow = new IntPtr(-3) };
            _hotkeyHost = new HwndSource(parameters);
            _hotkeyHost.AddHook(HotkeyProc);
            BindConfiguredHotkeys();
        }

        private void UnregisterHotkeys()
        {
            if (_hotkeyHost == null) return;
            foreach (var id in _hotkeys.Keys) Native.UnregisterHotKey(_hotkeyHost.Handle, id);
            _hotkeys.Clear();
        }

        private void BindConfiguredHotkeys()
        {
            if (_hotkeyHost == null) return;
            var failed = new List<string>();
            void Bind(int id, string raw, string fallback, Action action)
            {
                if (!HotkeySpec.TryParse(raw, out var spec)) HotkeySpec.TryParse(fallback, out spec);
                _hotkeys[id] = action;
                var modifiers = spec.Modifiers | Native.MOD_NOREPEAT;
                if (!Native.RegisterHotKey(_hotkeyHost.Handle, id, modifiers, KeyInterop.VirtualKeyFromKey(spec.Key)))
                    failed.Add(spec.Label);
            }

            Bind(1, Config.EffectiveHotkeyNew, Config.DefaultHotkeyNew, NewNote);
            Bind(2, Config.EffectiveHotkeyPanel, Config.DefaultHotkeyPanel, () => OpenPanel());
            Bind(3, Config.EffectiveHotkeyFront, Config.DefaultHotkeyFront, BringAllToFront);
            Bind(4, Config.EffectiveHotkeyDesktop, Config.DefaultHotkeyDesktop, ToggleDesktop);

            if (failed.Count > 0)
                _tray?.ShowBalloonTip(5000, "Atajos ocupados",
                    string.Join(", ", failed) + " ya los usa otra aplicación.", Forms.ToolTipIcon.Info);
        }

        private IntPtr HotkeyProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Native.WM_HOTKEY && _hotkeys.TryGetValue(wParam.ToInt32(), out var action))
            {
                action();
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void WaitForWake()
        {
            try
            {
                while (_wake.WaitOne()) Dispatcher.BeginInvoke(new Action(() => OpenPanel()));
            }
            catch (ObjectDisposedException) { }
        }

        private void Quit()
        {
            IsExiting = true;
            Store.Flush();
            foreach (var window in _windows.Values.ToList()) window.Close();
            Store.Flush();
            _panel.Close();
            Shutdown();
        }

        private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            try
            {
                File.AppendAllText(Paths.ErrorLog, DateTime.Now.ToString("s") + " " + e.Exception + Environment.NewLine);
                Store?.Flush();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            e.Handled = true;

            // Without the panel there's no way to use the app, so don't linger invisible in the tray.
            if (_panel != null) return;
            MessageBox.Show("Notitas no pudo iniciar. El detalle está en " + Paths.ErrorLog, "Notitas",
                            MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }
}
