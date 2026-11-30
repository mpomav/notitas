using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Notitas
{
    public partial class PanelWindow : Window
    {
        private const int ConfettiPieces = 70;

        private readonly App _app;
        private readonly KonamiCode _konami = new KonamiCode();
        private readonly Random _random = new Random();
        private readonly DispatcherTimer _searchTimer;
        private readonly DispatcherTimer _undoTimer;
        private string _tag;
        private Note _lastTrashed;

        public PanelWindow(App app)
        {
            _app = app;
            InitializeComponent();
            _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(70) };
            _searchTimer.Tick += (s, e) => { _searchTimer.Stop(); Refresh(); };
            _undoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _undoTimer.Tick += (s, e) => { _undoTimer.Stop(); _lastTrashed = null; UndoBanner.Visibility = Visibility.Collapsed; };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            ApplyThemeChrome();
        }

        public void ApplyThemeChrome()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero) Native.SetDarkTitleBar(hwnd, Palette.IsDark);
            if (IsVisible) Refresh(forceRebind: true);
        }

        public void Open(string tag)
        {
            if (tag != null) SelectTag(tag);
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            ApplyThemeChrome();
            Refresh();
            SearchBox.Focus();
        }

        public void Refresh(bool forceRebind = false)
        {
            if (!IsVisible) return;
            var store = _app.Store;

            var visible = store.Notes.Where(n => !n.IsBlank).ToList();
            var onDesktop = visible.Count(n => n.OnDesktop);
            AllLabel.Text = "Todas · " + visible.Count;
            DesktopLabel.Text = "En el escritorio · " + onDesktop;
            StoredLabel.Text = "Guardadas · " + (visible.Count - onDesktop);
            TrashLabel.Text = "Papelera · " + store.Trash.Count;
            ClearButton.Content = onDesktop == 0 && _app.CanRestoreDesktop ? "Devolver al escritorio" : "Despejar escritorio";

            var trash = NavTrash.IsChecked == true;
            EmptyTrashButton.Visibility = trash && store.Trash.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            RenderTags();

            var rawQuery = SearchBox.Text.Trim();
            var query = Note.Fold(rawQuery);
            var source = trash ? store.Trash : visible;
            var shown = source
                .Where(n => _tag == null || n.Tags.Contains(_tag))
                .Where(n => NavDesktop.IsChecked != true || n.OnDesktop)
                .Where(n => NavStored.IsChecked != true || !n.OnDesktop)
                .Where(n => query.Length == 0 || Matches(n, query))
                .OrderByDescending(n => n.Updated)
                .ToList();

            if (forceRebind) Cards.ItemsSource = null;
            Cards.ItemsSource = shown;
            EmptyLabel.Text = EasterEggs.SearchReply(query) ?? EmptyMessage(trash, query.Length > 0 || _tag != null);
            EmptyLabel.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            // The panel lives in the tray: closing just tucks it away.
            if (_app.IsExiting) return;
            e.Cancel = true;
            Hide();
        }

        private static string EmptyMessage(bool trash, bool filtering)
        {
            if (filtering) return "Nada coincide con tu búsqueda";
            return trash ? "La papelera está vacía" : "Aún no hay notas. Crea una con Ctrl+Alt+N";
        }

        /// <summary>Supports free text plus operators: #tag, color:mint, is:desktop, is:stored.</summary>
        private static bool Matches(Note note, string query)
        {
            var tokens = query.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var token in tokens)
            {
                if (token.StartsWith("#") && token.Length > 1)
                {
                    var wantTag = token.Substring(1);
                    if (!note.Tags.Any(t => Note.Fold(t).Contains(wantTag))) return false;
                }
                else if (token.StartsWith("color:") && token.Length > 6)
                {
                    var wantColor = token.Substring(6);
                    var nc = Palette.Get(note.Color);
                    if (!nc.Key.Contains(wantColor) && !Note.Fold(nc.Name).Contains(wantColor)) return false;
                }
                else if (token == "is:desktop")
                {
                    if (!note.OnDesktop) return false;
                }
                else if (token == "is:stored")
                {
                    if (note.OnDesktop) return false;
                }
                else
                {
                    if (!note.SearchText.Contains(token)) return false;
                }
            }
            return true;
        }

        private void RenderTags()
        {
            TagsList.Children.Clear();
            foreach (var entry in _app.Store.TagCounts())
            {
                var tag = entry.Key;
                var item = new RadioButton
                {
                    Style = (Style)FindResource("NavItem"),
                    Content = new TextBlock { Text = "#" + tag + " · " + entry.Value, TextTrimming = TextTrimming.CharacterEllipsis },
                    IsChecked = tag == _tag,
                };
                item.Checked += (s, e) => SelectTag(tag);
                TagsList.Children.Add(item);
            }
        }

        private void SelectTag(string tag)
        {
            _tag = tag;
            NavAll.IsChecked = false;
            NavDesktop.IsChecked = false;
            NavStored.IsChecked = false;
            NavTrash.IsChecked = false;
            Refresh();
        }

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            _tag = null;
            if (IsLoaded) Refresh();
        }

        private void Search_Changed(object sender, TextChangedEventArgs e)
        {
            if (!IsLoaded) return;
            // Instant for typical vaults; debounce only on very large vaults so typing never lags.
            if (_app.Store.Notes.Count < 200)
            {
                _searchTimer.Stop();
                Refresh();
            }
            else
            {
                _searchTimer.Stop();
                _searchTimer.Start();
            }
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            var finished = _konami.Feed(e.Key);
            if (finished) ThrowConfetti();
            if (finished || _konami.HoldingLetters) e.Handled = true;

            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.N)
            {
                _app.NewNote();
                e.Handled = true;
                return;
            }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
                return;
            }

            if (e.Key != Key.Escape) return;
            if (SearchBox.Text.Length > 0) SearchBox.Clear();
            else Hide();
            e.Handled = true;
        }

        private void ThrowConfetti()
        {
            for (var i = 0; i < ConfettiPieces; i++)
            {
                var spin = new RotateTransform(_random.Next(360));
                var piece = new Rectangle
                {
                    Width = 13,
                    Height = 13,
                    RadiusX = 2,
                    RadiusY = 2,
                    Fill = Palette.All[_random.Next(Palette.All.Count)].Band,
                    RenderTransform = spin,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                };
                Canvas.SetLeft(piece, _random.NextDouble() * ActualWidth);
                Confetti.Children.Add(piece);

                var seconds = 1.6 + _random.NextDouble() * 1.4;
                var fall = new DoubleAnimation(-20, ActualHeight + 20, TimeSpan.FromSeconds(seconds))
                {
                    BeginTime = TimeSpan.FromSeconds(_random.NextDouble() * 0.8),
                };
                fall.Completed += (s, e) => Confetti.Children.Remove(piece);
                Canvas.SetTop(piece, -20);
                piece.BeginAnimation(Canvas.TopProperty, fall);
                spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(spin.Angle, spin.Angle + 540, TimeSpan.FromSeconds(seconds)));
            }
        }

        private void ShowUndo(Note note)
        {
            _lastTrashed = note;
            UndoLabel.Text = "«" + note.DisplayTitle + "» enviada a la papelera";
            UndoBanner.Visibility = Visibility.Visible;
            _undoTimer.Stop();
            _undoTimer.Start();
        }

        private void UndoTrash_Click(object sender, RoutedEventArgs e)
        {
            _undoTimer.Stop();
            UndoBanner.Visibility = Visibility.Collapsed;
            if (_lastTrashed != null && _app.Store.Trash.Contains(_lastTrashed))
            {
                var note = _lastTrashed;
                _lastTrashed = null;
                _app.RestoreNote(note);
                Refresh();
            }
        }

        private static Note NoteOf(object sender) => (Note)((FrameworkElement)sender).DataContext;

        private void New_Click(object sender, RoutedEventArgs e) => _app.NewNote();
        private void Arrange_Click(object sender, RoutedEventArgs e) => _app.Arrange(false);
        private void ArrangeByTag_Click(object sender, RoutedEventArgs e) => _app.Arrange(true);
        private void Clear_Click(object sender, RoutedEventArgs e) => _app.ToggleDesktop();
        private void Settings_Click(object sender, RoutedEventArgs e) => _app.OpenSettings();

        private void Card_Click(object sender, MouseButtonEventArgs e)
        {
            var note = NoteOf(sender);
            if (!note.Trashed) _app.ShowNote(note, true);
        }

        private void Toggle_Click(object sender, RoutedEventArgs e)
        {
            var note = NoteOf(sender);
            if (note.OnDesktop) _app.HideNote(note);
            else _app.ShowNote(note, false);
            e.Handled = true;
        }

        private void Trash_Click(object sender, RoutedEventArgs e)
        {
            var note = NoteOf(sender);
            _app.TrashNote(note);
            ShowUndo(note);
            e.Handled = true;
        }

        private void Restore_Click(object sender, RoutedEventArgs e)
        {
            _app.RestoreNote(NoteOf(sender));
            e.Handled = true;
        }

        private void DeleteForever_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            var note = NoteOf(sender);
            var answer = MessageBox.Show(this, "¿Eliminar «" + note.DisplayTitle + "» para siempre? Esto no se puede deshacer.",
                                         "Notitas", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer == MessageBoxResult.Yes) _app.DeleteForever(note);
        }

        private void EmptyTrash_Click(object sender, RoutedEventArgs e)
        {
            var count = _app.Store.Trash.Count;
            if (count == 0) return;
            var answer = MessageBox.Show(this, "¿Vaciar la papelera y eliminar " + count + " notas para siempre? Esto no se puede deshacer.",
                                         "Notitas", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer == MessageBoxResult.Yes)
            {
                _app.EmptyTrash();
                Refresh();
            }
        }
    }
}
