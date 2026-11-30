using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace Notitas
{
    public partial class SettingsWindow : Window
    {
        private readonly App _app;
        private Button _recording;

        public SettingsWindow(App app)
        {
            _app = app;
            InitializeComponent();
            AutostartBox.IsChecked = Autostart.Enabled;
            DefaultSwatches.ItemsSource = Palette.All;
            Render();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            Native.SetDarkTitleBar(new WindowInteropHelper(this).Handle, Palette.IsDark);
        }

        private void Render()
        {
            FolderLabel.Text = _app.Store.Folder;
            FolderLabel.ToolTip = _app.Store.Folder;
            ResetButton.Visibility = _app.Config.NotesFolder == null ? Visibility.Collapsed : Visibility.Visible;

            var theme = _app.Config.EffectiveTheme;
            ThemeSystem.IsChecked = theme == "system";
            ThemeLight.IsChecked = theme == "light";
            ThemeDark.IsChecked = theme == "dark";

            HotkeyNewBtn.Content = _app.Config.EffectiveHotkeyNew;
            HotkeyPanelBtn.Content = _app.Config.EffectiveHotkeyPanel;
            HotkeyFrontBtn.Content = _app.Config.EffectiveHotkeyFront;
            HotkeyDesktopBtn.Content = _app.Config.EffectiveHotkeyDesktop;
        }

        private void Change_Click(object sender, RoutedEventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var picked = Native.PickFolder(hwnd, "Elige la carpeta para tus notas", _app.Store.Folder);
            if (picked != null)
            {
                Switch(picked);
                return;
            }
            // Fallback only if COM picker isn't available; if user cancelled PickFolder, it returns null.
        }

        private void Reset_Click(object sender, RoutedEventArgs e) => Switch(null);

        private void Switch(string folder)
        {
            var target = folder ?? Paths.DefaultNotes;
            if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(_app.Store.Folder), StringComparison.OrdinalIgnoreCase)) return;

            var count = _app.Store.Notes.Count(n => n.FilePath != null) + _app.Store.Trash.Count;
            var move = false;
            if (count > 0)
            {
                var answer = MessageBox.Show(this,
                    "¿Mover tus " + count + " notas a la nueva carpeta?\n\nSí: se mueven contigo.\nNo: se quedan donde están y Notitas mostrará lo que haya en la nueva carpeta.",
                    "Notitas", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (answer == MessageBoxResult.Cancel) return;
                move = answer == MessageBoxResult.Yes;
            }

            try
            {
                _app.SwitchFolder(folder, move);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                MessageBox.Show(this, "No se pudo cambiar de carpeta, tus notas siguen donde estaban.\n\n" + ex.Message,
                                "Notitas", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            Render();
        }

        private void Open_Click(object sender, RoutedEventArgs e)
        {
            var folder = _app.Store.Folder;
            if (string.IsNullOrWhiteSpace(folder)) return;
            var fullPath = Path.GetFullPath(folder);
            if (!Directory.Exists(fullPath) || fullPath.Contains("\"")) return;
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + fullPath + "\"") { UseShellExecute = false });
        }

        private void Theme_Click(object sender, RoutedEventArgs e)
        {
            var mode = ThemeDark.IsChecked == true ? "dark" : ThemeLight.IsChecked == true ? "light" : "system";
            _app.SetTheme(mode);
            Native.SetDarkTitleBar(new WindowInteropHelper(this).Handle, Palette.IsDark);
            DefaultSwatches.ItemsSource = null;
            DefaultSwatches.ItemsSource = Palette.All;
        }

        private void DefaultColor_Click(object sender, RoutedEventArgs e)
        {
            if (((FrameworkElement)sender).DataContext is NoteColor color)
            {
                _app.Config.DefaultColor = color.Key;
                _app.Config.Save();
            }
        }

        private void Autostart_Click(object sender, RoutedEventArgs e)
        {
            var want = AutostartBox.IsChecked == true;
            Autostart.Enabled = want;
            if (Autostart.Enabled != want)
            {
                AutostartBox.IsChecked = Autostart.Enabled;
                MessageBox.Show(this, "No se pudo cambiar el inicio automático (puede estar bloqueado por políticas de Windows).",
                                "Notitas", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void Hotkey_Click(object sender, RoutedEventArgs e)
        {
            var btn = (Button)sender;
            _recording = btn;
            btn.Content = "Pulsa combinación…";
            btn.Focus();
        }

        private void Hotkey_KeyDown(object sender, KeyEventArgs e)
        {
            if (_recording != sender) return;
            e.Handled = true;

            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape)
            {
                _recording = null;
                Render();
                return;
            }
            if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt || key == Key.RightAlt
                || key == Key.LeftShift || key == Key.RightShift || key == Key.LWin || key == Key.RWin)
                return;

            var mods = 0;
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) mods |= Native.MOD_CONTROL;
            if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) mods |= Native.MOD_ALT;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) mods |= Native.MOD_SHIFT;
            if ((Keyboard.Modifiers & ModifierKeys.Windows) != 0) mods |= Native.MOD_WIN;
            if (mods == 0) return;

            var label = HotkeySpec.Format(mods, key);
            switch ((string)_recording.Tag)
            {
                case "new": _app.Config.HotkeyNew = label; break;
                case "panel": _app.Config.HotkeyPanel = label; break;
                case "front": _app.Config.HotkeyFront = label; break;
                case "desktop": _app.Config.HotkeyDesktop = label; break;
            }
            _app.Config.Save();
            _app.ReloadHotkeys();
            _recording = null;
            Render();
        }

        private void ResetHotkeys_Click(object sender, RoutedEventArgs e)
        {
            _recording = null;
            _app.Config.HotkeyNew = Config.DefaultHotkeyNew;
            _app.Config.HotkeyPanel = Config.DefaultHotkeyPanel;
            _app.Config.HotkeyFront = Config.DefaultHotkeyFront;
            _app.Config.HotkeyDesktop = Config.DefaultHotkeyDesktop;
            _app.Config.Save();
            _app.ReloadHotkeys();
            Render();
        }

        private void Done_Click(object sender, RoutedEventArgs e) => Close();
    }
}
