using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace DailyReader
{
    internal sealed partial class ReaderWindow
    {
        private void ConfigureControls()
        {
            var titleBar = Part<StackPanel>("TitleBar");
            titleBar.MouseLeftButtonDown += (sender, e) =>
            {
                if (e.ClickCount == 2) ToggleMaximize();
                else DragMove();
            };
            Part<Button>("Minimize").Click += delegate { WindowState = WindowState.Minimized; };
            Part<Button>("Maximize").Click += delegate { ToggleMaximize(); };
            Part<Button>("Hide").Click += delegate { Hide(); };
            StateChanged += delegate
            {
                var expanded = WindowState == WindowState.Maximized;
                Part<TextBlock>("MaxIcon").Text = expanded ? "\uE923" : "\uE922";
                var maximize = Part<Button>("Maximize");
                maximize.ToolTip = expanded ? "Restore" : "Maximize";
                AutomationProperties.SetName(maximize, (string)maximize.ToolTip);
                // The invisible resize frame extends past the work area when maximized.
                root.Margin = expanded ? new Thickness(SystemParameters.WindowResizeBorderThickness.Left +
                    SystemParameters.WindowNonClientFrameThickness.Left) : new Thickness(0);
            };
            Part<Button>("Refresh").Click += async delegate { await LoadReading(true); };
            Part<Button>("ThemeMenu").Click += delegate { ShowAppearanceMenu(); };
            Part<Button>("SizeMenu").Click += delegate { ShowSizeMenu(); };
            Part<Button>("MoreMenu").Click += delegate
            {
                var menu = Menu("MoreMenu");
                var enabled = WindowsIntegration.WidgetStartupEnabled;
                Option(menu, "Start widget at sign-in" + (enabled ? "   ✓" : ""), delegate
                {
                    try
                    {
                        WindowsIntegration.SetWidgetStartup(!enabled);
                        if (!enabled) ShowWidget();
                        SetStatus(enabled ? "Automatic widget startup is off." : "The widget will open when you sign in.");
                    }
                    catch (Exception error) { Alert("Could not change widget startup.", error); }
                }, enabled);
                Option(menu, "Quit Daily Reader", Quit);
                menu.IsOpen = true;
            };
            Part<Button>("OpenLibrary").Click += delegate
            {
                DateTime day;
                OpenLibrary(reading != null && DateTime.TryParseExact(reading.Day, "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out day)
                    ? Library.Source(day) : Library.Source(DateTime.Today));
            };
            Part<Button>("Play").Click += async delegate { await TogglePlayback(); };
            Part<Button>("Stop").Click += delegate { StopSpeech(); };
            Part<Button>("Preview").Click += delegate
            {
                if (previewActive) StopSpeech();
                else if (activePrompt == null) StartSpeech(true);
            };
            schedule.Click += delegate { SaveSchedule(schedule.IsChecked == true, preferences.Minutes); };
            Part<Button>("EditTime").Click += delegate { EditTime(true); };
            Part<Button>("CancelTime").Click += delegate { EditTime(false); };
            Part<Button>("SaveTime").Click += delegate { CommitTime(); };
            Part<Button>("ShowWidget").Click += delegate { ShowWidget(); };
            Part<Button>("Shortcut").Click += delegate { SetUpShortcut(); };
            PreviewKeyDown += KeyboardCommand;

            Part<Border>("ReaderCard").SizeChanged += RoundPicture;
            Part<Grid>("Banner").SizeChanged += (sender, e) =>
            {
                var width = e.NewSize.Width;
                var banner = (Grid)sender;
                var art = Part<Grid>("Artwork");
                art.Width = Math.Min(350, width * .57);
                banner.Height = Math.Max(120, Math.Min(154, art.Width * .49));
                var date = Part<TextBlock>("Date");
                date.FontSize = Math.Max(21, Math.Min(33, width * .047));
                date.LineHeight = Math.Round(date.FontSize * 1.18);
            };
            SizeChanged += delegate
            {
                Part<ColumnDefinition>("SidebarColumn").Width = new GridLength(ActualWidth < 930 ? 267 : 300);
            };
            // Allow the outer viewer to scroll when the pointer is over selectable text.
            commentary.PreviewMouseWheel += (sender, e) =>
            {
                var viewer = Part<ScrollViewer>("Scroll");
                viewer.ScrollToVerticalOffset(viewer.VerticalOffset - e.Delta * .7);
                e.Handled = true;
            };
            ResizeText(0);
            SetStatus("");
        }

        private void ToggleMaximize()
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private static void RoundPicture(object sender, SizeChangedEventArgs args)
        {
            var element = (FrameworkElement)sender;
            var radius = element is Border ? 21 : 13;
            element.Clip = new RectangleGeometry(new Rect(args.NewSize), radius, radius);
        }

        private void ResizeText(int delta)
        {
            preferences.TextSize = Math.Max(11, Math.Min(25, preferences.TextSize + delta));
            double size = preferences.TextSize * 1.25;
            verse.FontSize = size + 7;
            verse.LineHeight = Math.Round((size + 7) * 1.38);
            reference.FontSize = size;
            commentary.FontSize = size;
            TextBlock.SetLineHeight(commentary, Math.Round(size * 1.56));
            if (delta != 0) SavePreferences();
        }

        private void UpdateSpeed()
        {
            preferences.Speed = (int)Math.Round(speed.Value);
            Part<TextBlock>("SpeedLabel").Text = (preferences.Speed / 100.0).ToString("0.00") + "×";
        }

        private void EditTime(bool edit)
        {
            Part<DockPanel>("Clock").Visibility = edit ? Visibility.Collapsed : Visibility.Visible;
            Part<StackPanel>("TimeEditor").Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
            Part<TextBlock>("TimeError").Visibility = Visibility.Collapsed;
            schedule.IsEnabled = !edit;
            if (!edit) return;
            var input = Part<TextBox>("TimeInput");
            input.Text = DateTime.Today.AddMinutes(preferences.Minutes).ToString("h:mm", CultureInfo.InvariantCulture);
            Part<ComboBox>("Meridian").SelectedIndex = preferences.Minutes < 720 ? 0 : 1;
            input.Focus();
            input.SelectAll();
        }

        private void CommitTime()
        {
            var input = Part<TextBox>("TimeInput");
            var meridian = Part<ComboBox>("Meridian").SelectedIndex == 0 ? " AM" : " PM";
            DateTime value;
            if (!DateTime.TryParseExact(input.Text.Trim() + meridian, new[] { "h:mm tt", "hh:mm tt", "h tt" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out value))
            {
                Part<TextBlock>("TimeError").Visibility = Visibility.Visible;
                input.Focus();
                return;
            }
            SaveSchedule(preferences.Schedule, value.Hour * 60 + value.Minute);
        }

        private async void KeyboardCommand(object sender, KeyEventArgs args)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (args.Key == Key.R) { args.Handled = true; await LoadReading(true); }
                else if (args.Key == Key.OemPeriod) { args.Handled = true; StopSpeech(); }
                else if (args.Key == Key.Add || args.Key == Key.OemPlus) { args.Handled = true; ResizeText(1); }
                else if (args.Key == Key.Subtract || args.Key == Key.OemMinus) { args.Handled = true; ResizeText(-1); }
                return;
            }
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            if (Part<StackPanel>("TimeEditor").IsVisible && !Part<ComboBox>("Meridian").IsDropDownOpen)
            {
                if (args.Key == Key.Escape) { args.Handled = true; EditTime(false); }
                else if (args.Key == Key.Return && Part<TextBox>("TimeInput").IsKeyboardFocused)
                { args.Handled = true; CommitTime(); }
                return;
            }
            if (args.Key == Key.Space && !(Keyboard.FocusedElement is ButtonBase) && !voice.IsKeyboardFocusWithin)
            {
                args.Handled = true;
                await TogglePlayback();
            }
        }

        private Popup Menu(string anchor)
        {
            var options = new StackPanel();
            var panel = new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(6),
                CornerRadius = new CornerRadius(16), MinWidth = 178, Margin = new Thickness(6),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = .17 },
                Child = options };
            var button = Part<Button>(anchor);
            var menu = new Popup { Placement = PlacementMode.Bottom, PlacementTarget = button, StaysOpen = false,
                HorizontalOffset = -120, AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade, Child = panel };
            menu.Opened += delegate { options.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)); };
            menu.Closed += delegate { button.Focus(); };
            KeyboardNavigation.SetTabNavigation(options, KeyboardNavigationMode.Cycle);
            options.PreviewKeyDown += (sender, e) =>
            {
                if (e.Key == Key.Escape) { menu.IsOpen = false; e.Handled = true; }
            };
            return menu;
        }

        private static void Option(Popup menu, string name, Action action, bool selected = false)
        {
            var list = (StackPanel)((Border)menu.Child).Child;
            var button = new Button { Content = name, HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(14, 8, 14, 8) };
            if (!selected)
            {
                button.Background = Brushes.Transparent;
                button.SetResourceReference(ForegroundProperty, "Ink");
                button.FontWeight = FontWeights.Normal;
            }
            button.Click += delegate { menu.IsOpen = false; action(); };
            list.Children.Add(button);
        }

        private void ShowSizeMenu()
        {
            var menu = Menu("SizeMenu");
            Option(menu, "Larger text", () => ResizeText(1));
            Option(menu, "Smaller text", () => ResizeText(-1));
            Option(menu, "Default size", () => ResizeText(13 - preferences.TextSize));
            menu.IsOpen = true;
        }

        private void ShowAppearanceMenu()
        {
            var menu = Menu("ThemeMenu");
            foreach (var name in new[] { "System", "Light", "Dark" })
            {
                var selected = name == (preferences.Appearance ?? "System");
                Option(menu, name + (selected ? "   ✓" : ""), delegate
                {
                    preferences.Appearance = name;
                    RefreshTheme();
                    SavePreferences();
                }, selected);
            }
            menu.IsOpen = true;
        }

        private void SystemThemeChanged(object sender, UserPreferenceChangedEventArgs args)
        {
            if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(RefreshTheme));
        }

        private void RefreshTheme()
        {
            var next = Appearance.IsDark(preferences.Appearance);
            if (next == dark) return;
            dark = next;
            Appearance.Apply(dark);
            Appearance.FrameTheme(this, dark);
            if (widget != null) Appearance.FrameTheme(widget, dark);
        }

        private T WidgetPart<T>(string name) where T : class
        {
            return (T)((Grid)widget.Content).FindName(name);
        }

        private void ShowWidget(bool foreground = true)
        {
            if (widget == null)
            {
                widget = new DesktopWidget { Icon = Icon, ShowActivated = foreground };
                widget.SaveFailed += error => Alert("Could not save the widget layout.", error);
                widget.SourceInitialized += delegate { Appearance.FrameTheme(widget, dark); };
                var reflection = (RadialGradientBrush)WidgetPart<Border>("Reflection").Background;
                widget.MouseMove += (sender, e) =>
                {
                    var point = e.GetPosition(widget);
                    reflection.Center = reflection.GradientOrigin = new Point(
                        point.X / widget.ActualWidth, point.Y / widget.ActualHeight);
                };
                widget.MouseLeave += delegate { reflection.Center = reflection.GradientOrigin = new Point(.23, .04); };
                widget.MouseLeftButtonDown += delegate { widget.DragMove(); };
                widget.Closed += delegate { widget = null; };
                WidgetPart<Image>("WidgetIcon").Source = Icon;
                WidgetPart<Button>("CloseWidget").Click += delegate { widget.Close(); };
                WidgetPart<Button>("RefreshWidget").Click += async delegate { await LoadReading(true); };
                WidgetPart<Button>("OpenReader").Click += async delegate { await Dispatch(Launch.Open); };
                WidgetPart<Button>("WidgetPlay").Click += async delegate { await TogglePlayback(); };
                WidgetPart<Button>("WidgetStop").Click += delegate { StopSpeech(); };
            }
            else if (!foreground) return;
            UpdateWidget();
            UpdatePlayback();
            widget.Show();
            if (foreground) widget.Activate();
            else widget.SendToDesktop();
            if (reading == null || reading.Day != Library.Key(DateTime.Today)) RefreshWidget();
        }

        private async void RefreshWidget() { await LoadReading(false); }

        private void UpdateWidget()
        {
            if (widget == null) return;
            var day = reading == null ? Library.Heading(DateTime.Today) : reading.Heading;
            if (reading != null && reading.Day != Library.Key(DateTime.Today)) day += "  •  Saved " + reading.Day;
            WidgetPart<TextBlock>("WidgetDate").Text = day;
            WidgetPart<TextBlock>("WidgetVerse").Text = reading == null ? status.Text : verse.Text;
            WidgetPart<TextBlock>("WidgetReference").Text = reference.Text;
            WidgetPart<ScrollViewer>("VerseScroll").ScrollToTop();
        }
    }
}
