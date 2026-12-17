using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using Microsoft.Win32;

namespace DailyReader
{
    internal static class Appearance
    {
        private const string Personalize = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        public static Stream Resource(string name)
        {
            return typeof(Appearance).Assembly.GetManifestResourceStream(name);
        }

        public static object View(string file)
        {
            using (var stream = Resource(file)) return XamlReader.Load(stream);
        }

        public static BitmapImage Bitmap(Stream stream, int pixelWidth)
        {
            var result = new BitmapImage();
            result.BeginInit();
            result.CacheOption = BitmapCacheOption.OnLoad;
            result.DecodePixelWidth = pixelWidth;
            result.StreamSource = stream;
            result.EndInit();
            result.Freeze();
            return result;
        }

        public static bool IsDark(string mode)
        {
            if (mode == "Light" || mode == "Dark") return mode == "Dark";
            return Equals(Registry.GetValue(Personalize, "AppsUseLightTheme", 1), 0);
        }

        public static void Apply(bool dark)
        {
            var colors = Application.Current.Resources;
            Action<string, string, string> add = (key, day, night) =>
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? night : day));
                brush.Freeze();
                colors[key] = brush;
            };
            add("Canvas", "#F5F3F8", "#1C1A20");
            add("Panel", "#FFFFFF", "#292630");
            add("Field", "#F7F5F9", "#211E27");
            add("Line", "#E5DFEB", "#45404F");
            add("Ink", "#2A2335", "#F4F0FA");
            add("VerseInk", "#42265F", "#ECDFFF");
            add("Muted", "#6C6379", "#C2B9CF");
            add("Primary", "#6843A0", "#C5A8FF");
            add("PrimaryInk", "#FFFFFF", "#281B3F");
            add("Accent", "#6840A1", "#D0B5FF");
            add("Soft", "#F1ECFA", "#413554");
            add("Hover", "#17644398", "#20E2D3FA");
            add("Track", "#D4CEDC", "#5F576D");
            add("Sky", "#FFF0DC", "#352B40");
            add("GlassFill", "#85FFFFFF", "#4A685E80");
            add("Glint", "#C2FFFFFF", "#52FFFFFF");
            var sky = ((SolidColorBrush)colors["Sky"]).Color;
            colors["SkyColor"] = sky;
            colors["SkyFade"] = Color.FromArgb((byte)(dark ? 38 : 0), sky.R, sky.G, sky.B);
            colors["ClearSky"] = Color.FromArgb(0, sky.R, sky.G, sky.B);
            colors["GlassTop"] = ColorConverter.ConvertFromString(dark ? "#AE544477" : "#BCFFFCFF");
            colors["GlassMiddle"] = ColorConverter.ConvertFromString(dark ? "#98251D35" : "#9DE2D6FD");
            colors["GlassEnd"] = ColorConverter.ConvertFromString(dark ? "#B2513A79" : "#ACD7DFFF");
            colors["ReflectionColor"] = ColorConverter.ConvertFromString(dark ? "#35E0DFFF" : "#AEFFFFFF");
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private static bool SetAttribute(Window window, int attribute, int value)
        {
            var handle = new WindowInteropHelper(window).Handle;
            return handle != IntPtr.Zero && DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int)) == 0;
        }

        public static void ConfigureFrame(Window window, bool glass)
        {
            window.WindowStyle = WindowStyle.None;
            window.Background = Brushes.Transparent;
            var modernGlass = glass && HasAcrylic();
            if (glass && !modernGlass)
            {
                window.AllowsTransparency = true;
                ((Border)((Grid)window.Content).FindName("Tint")).SetResourceReference(Border.BackgroundProperty, "Panel");
            }
            WindowChrome.SetWindowChrome(window, new WindowChrome
            {
                CaptionHeight = 0,
                GlassFrameThickness = modernGlass ? new Thickness(-1) : new Thickness(0),
                ResizeBorderThickness = new Thickness(6),
                CornerRadius = new CornerRadius(glass ? 24 : 12),
                UseAeroCaptionButtons = false
            });
            window.SourceInitialized += delegate
            {
                SetAttribute(window, 33, 2); // Rounded DWM window corners.
                if (!modernGlass) return;
                var root = (Grid)window.Content;
                var source = (HwndSource)PresentationSource.FromVisual(window);
                source.CompositionTarget.BackgroundColor = Colors.Transparent;
                if (SetAttribute(window, 38, 3)) // Desktop Acrylic on Windows 11.
                {
                    ((Border)root.FindName("Tint")).CornerRadius = new CornerRadius(8);
                }
                else window.SetResourceReference(Control.BackgroundProperty, "Panel");
            };
        }

        private static bool HasAcrylic()
        {
            int build;
            var value = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild", "");
            return int.TryParse(value as string, out build) && build >= 22621 &&
                !Equals(Registry.GetValue(Personalize, "EnableTransparency", 1), 0);
        }

        public static void FrameTheme(Window window, bool dark)
        {
            SetAttribute(window, 20, dark ? 1 : 0);
        }
    }
}
