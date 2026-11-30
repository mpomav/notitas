using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Notitas
{
    public partial class NoteWindow : Window
    {
        private const double HeaderHeight = 32;
        private const double MinExpandedHeight = 130;
        private const string PinOff = "";
        private const string PinOn = "";

        private static readonly TimeSpan RainbowWindow = TimeSpan.FromSeconds(30);
        private static readonly Regex UrlPattern = new Regex(@"https?://[^\s<>""')]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly App _app;
        private readonly HashSet<string> _triedColors = new HashSet<string>();
        private DateTime _firstTry;
        private IntPtr _hwnd;

        public Note Note { get; }

        public NoteWindow(App app, Note note)
        {
            _app = app;
            Note = note;
            DataContext = note;
            InitializeComponent();

            Swatches.ItemsSource = Palette.All;
            BodyBox.Tag = EasterEggs.BodyHint(DateTime.Now);
            Width = note.Width;
            Topmost = note.Topmost;
            Opacity = note.Opacity;
            ApplyColor();
            ApplyPin();
            ApplyCollapsed();
            RenderTags();
            note.PropertyChanged += OnNoteChanged;
        }

        public RECT Bounds
        {
            get { Native.GetWindowRect(_hwnd, out var rect); return rect; }
        }

        public int Px(double dips) => (int)Math.Round(dips * VisualTreeHelper.GetDpi(this).DpiScaleX);

        public void MoveTo(int x, int y)
        {
            Native.Move(_hwnd, x, y);
            CaptureGeometry();
        }

        public void RaiseToFront()
        {
            Topmost = true;
            Topmost = Note.Topmost;
        }

        public void ApplyTheme()
        {
            ApplyColor();
            Swatches.ItemsSource = null;
            Swatches.ItemsSource = Palette.All;
            RenderTags();
        }

        public void FocusForTyping()
        {
            Show();
            Activate();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (Note.Collapsed) return;
                BodyBox.Focus();
                BodyBox.CaretIndex = BodyBox.Text.Length;
            }), DispatcherPriority.Input);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            _hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(_hwnd).AddHook(WndProc);

            // No maximize box means dragging to the screen top can't blow a note up full screen.
            Native.ChangeStyle(_hwnd, Native.GWL_STYLE, 0, Native.WS_MAXIMIZEBOX | Native.WS_MINIMIZEBOX);
            Native.ChangeStyle(_hwnd, Native.GWL_EXSTYLE, Native.WS_EX_TOOLWINDOW, 0);
            Native.RoundCorners(_hwnd);

            var size = Bounds;
            POINT place;
            if (Note.X.HasValue && Note.Y.HasValue)
                place = Layout.KeepOnScreen(RECT.At(Note.X.Value, Note.Y.Value, size.Width, size.Height));
            else
                place = Layout.FreeSpot(size, _app.OtherNoteBounds(this), Px(10));
            MoveTo(place.X, place.Y);
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            CaptureGeometry();
            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            if (_hwnd != IntPtr.Zero) HwndSource.FromHwnd(_hwnd)?.RemoveHook(WndProc);
            Note.PropertyChanged -= OnNoteChanged;
            base.OnClosed(e);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Native.WM_MOVING)
            {
                // Holding Alt moves the note freely.
                if ((Native.GetAsyncKeyState(Native.VK_MENU) & 0x8000) != 0) return IntPtr.Zero;
                var rect = System.Runtime.InteropServices.Marshal.PtrToStructure<RECT>(lParam);
                Layout.Snap(ref rect, _app.OtherNoteBounds(this), Native.WorkAreaOf(rect), Px(14), Px(10));
                System.Runtime.InteropServices.Marshal.StructureToPtr(rect, lParam, false);
                handled = true;
                return (IntPtr)1;
            }
            if (msg == Native.WM_EXITSIZEMOVE) CaptureGeometry();
            return IntPtr.Zero;
        }

        private void CaptureGeometry()
        {
            if (_hwnd == IntPtr.Zero) return;
            var rect = Bounds;
            Note.X = rect.Left;
            Note.Y = rect.Top;
            Note.Width = ActualWidth > 0 ? ActualWidth : Note.Width;
            if (!Note.Collapsed && ActualHeight > 0) Note.Height = ActualHeight;
            Note.TouchLayout();
        }

        private void OnNoteChanged(object sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(Note.Color): ApplyColor(); break;
                case nameof(Note.Tags): RenderTags(); break;
                case nameof(Note.Collapsed): ApplyCollapsed(); break;
                case nameof(Note.Topmost): Topmost = Note.Topmost; ApplyPin(); break;
                case nameof(Note.Opacity): Opacity = Note.Opacity; break;
            }
        }

        private void ApplyColor()
        {
            var color = Palette.Get(Note.Color);
            Background = color.Paper;
            Header.Background = color.Band;
        }

        private void ApplyPin()
        {
            PinButton.Content = Note.Topmost ? PinOn : PinOff;
            PinButton.ToolTip = Note.Topmost ? "Fijada encima de todo (clic para soltar)" : "Fijar encima de las demás ventanas";
        }

        private void ApplyCollapsed()
        {
            var collapsed = Note.Collapsed;
            Editor.Visibility = TagsHost.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            CollapsedLabel.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
            ApplyCat();
            if (collapsed)
            {
                MinHeight = MaxHeight = Height = HeaderHeight;
            }
            else
            {
                MaxHeight = double.PositiveInfinity;
                MinHeight = MinExpandedHeight;
                Height = Math.Max(Note.Height, MinExpandedHeight);
            }
        }

        private void RenderTags()
        {
            while (TagsHost.Children.Count > 1) TagsHost.Children.RemoveAt(0);
            foreach (var tag in Note.Tags) TagsHost.Children.Insert(TagsHost.Children.Count - 1, MakeChip(tag));
            ApplyCat();
        }

        private void ApplyCat()
        {
            Cat.Visibility = !Note.Collapsed && Note.Tags.Contains("gato") ? Visibility.Visible : Visibility.Collapsed;
        }

        private void CountColor(string key)
        {
            var now = DateTime.UtcNow;
            if (_triedColors.Count == 0 || now - _firstTry > RainbowWindow)
            {
                _triedColors.Clear();
                _firstTry = now;
            }
            _triedColors.Add(key);
            if (_triedColors.Count < Palette.All.Count) return;
            _triedColors.Clear();
            ShowRainbow();
        }

        private void ShowRainbow()
        {
            var slide = new TranslateTransform();
            var rainbow = new LinearGradientBrush
            {
                SpreadMethod = GradientSpreadMethod.Repeat,
                RelativeTransform = slide,
            };
            for (var i = 0; i < Palette.All.Count; i++)
                rainbow.GradientStops.Add(new GradientStop(Palette.All[i].Band.Color, (double)i / Palette.All.Count));
            rainbow.GradientStops.Add(new GradientStop(Palette.All[0].Band.Color, 1));
            Header.Background = rainbow;

            var run = new DoubleAnimation(0, 1, TimeSpan.FromSeconds(1.5)) { RepeatBehavior = new RepeatBehavior(3) };
            run.Completed += (s, e) => ApplyColor();
            slide.BeginAnimation(TranslateTransform.XProperty, run);
        }

        private UIElement MakeChip(string tag)
        {
            var label = new TextBlock
            {
                Text = "#" + tag,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = "Ver notas con este tag",
            };
            label.MouseLeftButtonUp += (s, e) => _app.OpenPanel(tag);

            var remove = new Button
            {
                Style = (Style)FindResource("IconButton"),
                Content = "",
                FontSize = 7,
                Width = 15,
                Height = 15,
                Margin = new Thickness(3, 0, -3, 0),
                ToolTip = "Quitar tag",
                Opacity = 0.55,
            };
            remove.Click += (s, e) => Note.RemoveTag(tag);

            return new Border
            {
                Background = (Brush)FindResource("Chip"),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(8, 1, 6, 2),
                Margin = new Thickness(0, 2, 4, 2),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { label, remove } },
            };
        }

        private void Header_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                Note.Collapsed = !Note.Collapsed;
                e.Handled = true;
                return;
            }
            DragMove();
        }

        private void New_Click(object sender, RoutedEventArgs e) => _app.NewNote();
        private void Stash_Click(object sender, RoutedEventArgs e) => Close();
        private void More_Click(object sender, RoutedEventArgs e) => MorePopup.IsOpen = true;
        private void Pin_Click(object sender, RoutedEventArgs e) => Note.Topmost = !Note.Topmost;

        private void Checklist_Click(object sender, RoutedEventArgs e)
        {
            MorePopup.IsOpen = false;
            if (Note.Collapsed) Note.Collapsed = false;
            BodyBox.Focus();
            ToggleChecklistAtCaret();
        }

        private void Collapse_Click(object sender, RoutedEventArgs e)
        {
            MorePopup.IsOpen = false;
            Note.Collapsed = !Note.Collapsed;
        }

        private void Panel_Click(object sender, RoutedEventArgs e)
        {
            MorePopup.IsOpen = false;
            _app.OpenPanel();
        }

        private void Trash_Click(object sender, RoutedEventArgs e)
        {
            MorePopup.IsOpen = false;
            _app.TrashNote(Note);
        }

        private void Swatch_Click(object sender, RoutedEventArgs e)
        {
            Note.Color = ((NoteColor)((FrameworkElement)sender).DataContext).Key;
            MorePopup.IsOpen = false;
            CountColor(Note.Color);
        }

        private void TitleBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            BodyBox.Focus();
            e.Handled = true;
        }

        private void BodyBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            var mods = Keyboard.Modifiers;

            if (mods == ModifierKeys.Control)
            {
                switch (e.Key)
                {
                    case Key.B: WrapSelection("**"); e.Handled = true; return;
                    case Key.I: WrapSelection("*"); e.Handled = true; return;
                    case Key.Return:
                        if (ToggleCheckboxStateAtCaret()) { e.Handled = true; return; }
                        break;
                    case Key.OemPlus:
                    case Key.Add:
                        Note.FontSize += 1;
                        e.Handled = true;
                        return;
                    case Key.OemMinus:
                    case Key.Subtract:
                        Note.FontSize -= 1;
                        e.Handled = true;
                        return;
                    case Key.D0:
                    case Key.NumPad0:
                        Note.FontSize = Note.DefaultFontSize;
                        e.Handled = true;
                        return;
                }
            }
            else if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.L)
            {
                ToggleChecklistAtCaret();
                e.Handled = true;
                return;
            }
            else if (mods == ModifierKeys.None && e.Key == Key.Return)
            {
                if (TryContinueListOnEnter()) { e.Handled = true; return; }
            }
        }

        private void BodyBox_PreviewMouseUp(object sender, MouseButtonEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            var index = BodyBox.GetCharacterIndexFromPoint(e.GetPosition(BodyBox), false);
            if (index < 0 || index >= BodyBox.Text.Length) return;

            var text = BodyBox.Text;
            foreach (Match match in UrlPattern.Matches(text))
            {
                if (index >= match.Index && index <= match.Index + match.Length)
                {
                    if (Uri.TryCreate(match.Value, UriKind.Absolute, out var uri)
                        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                    {
                        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                        e.Handled = true;
                    }
                    break;
                }
            }
        }

        private void WrapSelection(string marker)
        {
            var start = BodyBox.SelectionStart;
            var length = BodyBox.SelectionLength;
            var selected = BodyBox.SelectedText;
            var text = BodyBox.Text;
            var replacement = marker + selected + marker;
            BodyBox.Text = text.Substring(0, start) + replacement + text.Substring(start + length);
            BodyBox.SelectionStart = length > 0 ? start + marker.Length : start + marker.Length;
            BodyBox.SelectionLength = length;
        }

        private void ToggleChecklistAtCaret()
        {
            var text = BodyBox.Text;
            var caret = BodyBox.CaretIndex;
            var lineStart = text.LastIndexOf('\n', Math.Max(0, caret - 1)) + 1;
            var lineEnd = text.IndexOf('\n', caret);
            if (lineEnd < 0) lineEnd = text.Length;
            var line = text.Substring(lineStart, lineEnd - lineStart);

            string updated;
            int delta;
            if (line.StartsWith("- [ ] ") || line.StartsWith("- [x] ") || line.StartsWith("- [X] "))
            {
                updated = line.Substring(6);
                delta = -6;
            }
            else if (line.StartsWith("- "))
            {
                updated = "- [ ] " + line.Substring(2);
                delta = 4;
            }
            else
            {
                updated = "- [ ] " + line;
                delta = 6;
            }

            BodyBox.Text = text.Substring(0, lineStart) + updated + text.Substring(lineEnd);
            BodyBox.CaretIndex = Math.Max(lineStart, Math.Min(BodyBox.Text.Length, caret + delta));
        }

        private bool ToggleCheckboxStateAtCaret()
        {
            var text = BodyBox.Text;
            var caret = BodyBox.CaretIndex;
            var lineStart = text.LastIndexOf('\n', Math.Max(0, caret - 1)) + 1;
            var lineEnd = text.IndexOf('\n', caret);
            if (lineEnd < 0) lineEnd = text.Length;
            var line = text.Substring(lineStart, lineEnd - lineStart);

            string updated = null;
            if (line.StartsWith("- [ ] ")) updated = "- [x] " + line.Substring(6);
            else if (line.StartsWith("- [x] ") || line.StartsWith("- [X] ")) updated = "- [ ] " + line.Substring(6);
            if (updated == null) return false;

            BodyBox.Text = text.Substring(0, lineStart) + updated + text.Substring(lineEnd);
            BodyBox.CaretIndex = Math.Min(BodyBox.Text.Length, caret);
            return true;
        }

        private bool TryContinueListOnEnter()
        {
            if (BodyBox.SelectionLength > 0) return false;
            var text = BodyBox.Text;
            var caret = BodyBox.CaretIndex;
            var lineStart = text.LastIndexOf('\n', Math.Max(0, caret - 1)) + 1;
            var lineEnd = text.IndexOf('\n', caret);
            if (lineEnd < 0) lineEnd = text.Length;
            var line = text.Substring(lineStart, lineEnd - lineStart).TrimEnd('\r');

            string prefix = null;
            if (line.StartsWith("- [ ] ") || line.StartsWith("- [x] ") || line.StartsWith("- [X] ")) prefix = "- [ ] ";
            else if (line.StartsWith("- ")) prefix = "- ";
            if (prefix == null) return false;

            // Pressing Enter on an empty bullet/checkbox exits list mode cleanly.
            if (line.Length <= prefix.Length)
            {
                BodyBox.Text = text.Substring(0, lineStart) + text.Substring(lineEnd);
                BodyBox.CaretIndex = lineStart;
                return true;
            }

            var insert = Environment.NewLine + prefix;
            BodyBox.Text = text.Substring(0, caret) + insert + text.Substring(caret);
            BodyBox.CaretIndex = caret + insert.Length;
            return true;
        }

        private void TagBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            var open = TagPopup.IsOpen && TagSuggestions.Items.Count > 0;
            switch (e.Key)
            {
                case Key.Enter:
                case Key.Tab when TagBox.Text.Length > 0:
                case Key.OemComma:
                case Key.Space:
                    CommitTag(TagSuggestions.SelectedItem as string ?? TagBox.Text);
                    e.Handled = true;
                    break;
                case Key.Down when open:
                    TagSuggestions.SelectedIndex = Math.Min(TagSuggestions.SelectedIndex + 1, TagSuggestions.Items.Count - 1);
                    e.Handled = true;
                    break;
                case Key.Up when open:
                    TagSuggestions.SelectedIndex = Math.Max(TagSuggestions.SelectedIndex - 1, -1);
                    e.Handled = true;
                    break;
                case Key.Escape:
                    TagPopup.IsOpen = false;
                    e.Handled = true;
                    break;
                case Key.Back when TagBox.Text.Length == 0 && Note.Tags.Count > 0:
                    Note.RemoveTag(Note.Tags.Last());
                    e.Handled = true;
                    break;
            }
        }

        private void TagBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            var typed = Note.NormalizeTag(TagBox.Text);
            var matches = typed.Length == 0
                ? new string[0]
                : _app.Store.TagCounts()
                      .Select(t => t.Key)
                      .Where(t => t.Contains(typed) && !Note.Tags.Contains(t))
                      .Take(6)
                      .ToArray();
            TagSuggestions.ItemsSource = matches;
            TagPopup.IsOpen = matches.Length > 0;
        }

        private void TagBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (TagBox.Text.Trim().Length > 0) CommitTag(TagBox.Text);
            TagPopup.IsOpen = false;
        }

        private void TagSuggestions_Click(object sender, MouseButtonEventArgs e)
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is string tag) CommitTag(tag);
        }

        private void CommitTag(string text)
        {
            Note.AddTag(text);
            TagBox.Clear();
            TagPopup.IsOpen = false;
        }
    }
}
