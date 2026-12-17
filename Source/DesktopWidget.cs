using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using Screen = System.Windows.Forms.Screen;

namespace DailyReader
{
    public sealed class WidgetLayout
    {
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public bool Pinned { get; set; }
    }

    internal sealed class DesktopWidget : Window
    {
        private const string LayoutFile = "widget.json";
        private readonly DispatcherTimer saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        private readonly Button pin;
        private readonly TextBlock pinIcon;
        private bool closed;
        public event Action<Exception> SaveFailed;

        public DesktopWidget()
        {
            Title = "Daily Text";
            MinWidth = 314;
            MinHeight = 218;
            Width = 400;
            Height = 282;
            WindowStartupLocation = WindowStartupLocation.Manual;
            ShowInTaskbar = false;
            var content = (Grid)Appearance.View("Widget.xaml");
            Content = content;
            Appearance.ConfigureFrame(this, true);
            pin = (Button)content.FindName("Pin");
            pinIcon = (TextBlock)content.FindName("PinIcon");
            pin.Click += delegate
            {
                SetPin(!Topmost);
                SaveLayout();
            };
            saveTimer.Tick += delegate { SaveLayout(); };
            SourceInitialized += delegate
            {
                ConfigureDesktopWindow();
                var saved = LocalData.Load<WidgetLayout>(LayoutFile);
                FitToScreen(saved);
                SetPin(saved != null && saved.Pinned);
            };
            Loaded += delegate
            {
                LocationChanged += QueueSave;
                SizeChanged += QueueSave;
                SystemEvents.DisplaySettingsChanged += OnDisplayChange;
            };
            Deactivated += delegate { SendToDesktop(); };
            Closing += delegate
            {
                if (saveTimer.IsEnabled) SaveLayout();
            };
            Closed += delegate
            {
                closed = true;
                saveTimer.Stop();
                SystemEvents.DisplaySettingsChanged -= OnDisplayChange;
            };
        }

        private void SetPin(bool pinned)
        {
            Topmost = pinned;
            pin.ToolTip = pinned ? "Unpin widget" : "Keep on top";
            AutomationProperties.SetName(pin, (string)pin.ToolTip);
            pinIcon.Text = pinned ? "\uE77A" : "\uE718";
            pin.SetResourceReference(BackgroundProperty, pinned ? "Primary" : "GlassFill");
            pin.SetResourceReference(ForegroundProperty, pinned ? "PrimaryInk" : "Ink");
        }

        private void QueueSave(object sender, EventArgs args)
        {
            if (WindowState != WindowState.Normal || closed) return;
            saveTimer.Stop();
            saveTimer.Start();
        }

        private WidgetLayout CurrentLayout()
        {
            return new WidgetLayout { Left = Left, Top = Top, Width = ActualWidth, Height = ActualHeight, Pinned = Topmost };
        }

        private void SaveLayout()
        {
            saveTimer.Stop();
            if (WindowState != WindowState.Normal || !IsLoaded) return;
            try { LocalData.Save(LayoutFile, CurrentLayout()); }
            catch (Exception error) { if (SaveFailed != null) SaveFailed(error); }
        }

        private void OnDisplayChange(object sender, EventArgs args)
        {
            if (Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (!closed && WindowState == WindowState.Normal) FitToScreen(CurrentLayout());
            }));
        }

        private void FitToScreen(WidgetLayout saved)
        {
            // Screen working areas use pixels. WPF stores window bounds in device-independent units.
            var transform = PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice;
            var areas = Screen.AllScreens.OrderByDescending(screen => screen.Primary).Select(screen =>
            {
                var bounds = screen.WorkingArea;
                return Rect.Transform(new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height), transform);
            }).ToArray();
            var target = FitBounds(saved, areas);
            Width = target.Width;
            Height = target.Height;
            Left = target.Left;
            Top = target.Top;
        }

        internal static Rect FitBounds(WidgetLayout saved, Rect[] areas)
        {
            var area = areas[0];
            var width = saved == null ? 400 : Math.Max(314, saved.Width);
            var height = saved == null ? 282 : Math.Max(218, saved.Height);
            double best = 0;
            if (saved != null)
            {
                var requested = new Rect(saved.Left, saved.Top, width, height);
                foreach (var screen in areas)
                {
                    var overlap = Rect.Intersect(screen, requested);
                    if (overlap.IsEmpty || overlap.Width * overlap.Height <= best) continue;
                    best = overlap.Width * overlap.Height;
                    area = screen;
                }
            }
            width = Math.Min(width, area.Width);
            height = Math.Min(height, area.Height);
            var left = best > 0 ? saved.Left : area.Right - width - 24;
            var top = best > 0 ? saved.Top : area.Top + 24;
            return new Rect(Math.Max(area.Left, Math.Min(left, area.Right - width)),
                Math.Max(area.Top, Math.Min(top, area.Bottom - height)), width, height);
        }

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

        private void ConfigureDesktopWindow()
        {
            const int style = -16, extendedStyle = -20;
            const int minimizeBox = 0x20000, maximizeBox = 0x10000, toolWindow = 0x80;
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, style, GetWindowLong(handle, style) & ~(minimizeBox | maximizeBox));
            SetWindowLong(handle, extendedStyle, GetWindowLong(handle, extendedStyle) | toolWindow);
        }

        public void SendToDesktop()
        {
            if (closed || !IsVisible || Topmost) return;
            const uint noMove = 2, noSize = 1, noActivate = 16;
            var bottom = new IntPtr(1);
            SetWindowPos(new WindowInteropHelper(this).Handle, bottom, 0, 0, 0, 0, noMove | noSize | noActivate);
        }
    }
}
