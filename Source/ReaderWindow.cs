using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Speech.Synthesis;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using ShapePath = System.Windows.Shapes.Path;

namespace DailyReader
{
    internal enum Launch { Open, Read, Scheduled, Widget, StartupWidget }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] arguments)
        {
            var command = Launch.Open;
            if (arguments.Length != 0)
            {
                if (arguments.Length != 1) return;
                switch (arguments[0].TrimEnd('/').ToLowerInvariant())
                {
                    case "--read-today":
                    case WindowsIntegration.Protocol: command = Launch.Read; break;
                    case "--scheduled": command = Launch.Scheduled; break;
                    case "--widget": command = Launch.Widget; break;
                    case WindowsIntegration.WidgetStartupArgument: command = Launch.StartupWidget; break;
                    default: return;
                }
            }
            var prefix = @"Local\DailyReader-" + WindowsIntegration.UserSid;
            var events = Enum.GetNames(typeof(Launch))
                .Select(name => new EventWaitHandle(false, EventResetMode.AutoReset, prefix + "-" + name)).ToArray();
            try
            {
                bool first;
                using (var mutex = new Mutex(true, prefix, out first))
                {
                    if (!first) { events[(int)command].Set(); return; }
                    Forms.Application.EnableVisualStyles();
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
                    app.Resources.MergedDictionaries.Add((ResourceDictionary)Appearance.View("Styles.xaml"));
                    var window = new ReaderWindow(events);
                    app.MainWindow = window;
                    app.Exit += delegate { window.Cleanup(); };
                    window.Begin(command);
                    app.Run();
                }
            }
            finally { foreach (var signal in events) signal.Dispose(); }
        }
    }

    internal sealed partial class ReaderWindow : Window
    {
        private readonly Preferences preferences = LocalData.Load<Preferences>("settings.json") ?? new Preferences();
        private readonly EventWaitHandle[] signals;
        private readonly Forms.NotifyIcon tray;
        private readonly Forms.ToolStripMenuItem trayPlay = new Forms.ToolStripMenuItem();
        private readonly Forms.ToolStripMenuItem trayStop = new Forms.ToolStripMenuItem("Stop");
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        private readonly Grid root;
        private readonly CheckBox schedule;
        private readonly ComboBox voice;
        private readonly Slider speed;
        private readonly ProgressBar progress;
        private readonly StackPanel sources;
        private readonly TextBlock verse;
        private readonly TextBlock reference;
        private readonly TextBox commentary;
        private readonly TextBlock status;
        private DesktopWidget widget;
        private bool dark;
        private bool speedPending;
        private SpeechSynthesizer speaker;
        private Prompt activePrompt;
        private int spokenLength;
        private Reading reading;
        private Task<bool> loading;
        private CancellationTokenSource illustrations;
        private readonly CancellationTokenSource shutdown = new CancellationTokenSource();
        private bool quitting;
        private bool previewActive;
        private bool starting;
        private bool scheduledPlayback;
        private DateTime lastAlarmAttempt;
        private DateTime observedDay = DateTime.Today;

        public ReaderWindow(EventWaitHandle[] signals)
        {
            this.signals = signals;
            preferences.Minutes = Math.Max(0, Math.Min(1439, preferences.Minutes));
            preferences.TextSize = Math.Max(11, Math.Min(25, preferences.TextSize));
            preferences.Speed = Math.Max(75, Math.Min(140, preferences.Speed));
            Title = "Daily Reader";
            MinWidth = 760;
            MinHeight = 460;
            Width = Math.Min(1080, SystemParameters.WorkArea.Width * .94);
            Height = Math.Min(830, SystemParameters.WorkArea.Height * .94);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Appearance.ConfigureFrame(this, false);
            dark = Appearance.IsDark(preferences.Appearance);
            Appearance.Apply(dark);
            root = (Grid)Appearance.View("Reader.xaml");
            Content = root;
            schedule = Part<CheckBox>("Schedule");
            voice = Part<ComboBox>("Voice");
            speed = Part<Slider>("Speed");
            progress = Part<ProgressBar>("Progress");
            sources = Part<StackPanel>("Sources");
            verse = Part<TextBlock>("Verse");
            reference = Part<TextBlock>("Reference");
            commentary = Part<TextBox>("Commentary");
            status = Part<TextBlock>("Status");
            using (var stream = Appearance.Resource("DailyReader.ico"))
                Icon = new IconBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad)
                    .Frames.OrderByDescending(frame => frame.PixelWidth).First();
            using (var stream = Appearance.Resource("Sunrise.png"))
                Part<Image>("Sunrise").Source = Appearance.Bitmap(stream, 0);
            Part<Image>("Brand").Source = Icon;
            ConfigureControls();
            SyncSchedule();
            speed.Value = preferences.Speed;
            UpdateSpeed();
            speed.ValueChanged += delegate { UpdateSpeed(); speedPending = true; };
            InitializeVoice();
            voice.SelectionChanged += delegate
            {
                if (voice.SelectedItem == null) return;
                preferences.Voice = ((VoiceChoice)voice.SelectedItem).Name;
                SavePreferences();
            };
            trayPlay.Click += async delegate { await TogglePlayback(); };
            trayStop.Click += delegate { StopSpeech(); };
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Open Daily Reader", null, async delegate { await Dispatch(Launch.Open); });
            menu.Items.Add(trayPlay);
            menu.Items.Add(trayStop);
            menu.Items.Add("Desktop widget", null, delegate { ShowWidget(); });
            menu.Items.Add("Quit Daily Reader", null, delegate { Quit(); });
            using (var stream = Appearance.Resource("DailyReader.ico"))
            {
                tray = new Forms.NotifyIcon { Icon = new System.Drawing.Icon(stream, 32, 32),
                    Text = "Daily Reader", ContextMenuStrip = menu, Visible = true };
            }
            tray.DoubleClick += async delegate { await Dispatch(Launch.Open); };
            timer.Tick += OnTick;
            timer.Start();
            Closing += (sender, args) =>
            {
                if (quitting) return;
                args.Cancel = true;
                Hide();
            };
            SourceInitialized += delegate { Appearance.FrameTheme(this, dark); };
            SystemEvents.UserPreferenceChanged += SystemThemeChanged;
            UpdatePlayback();
        }

        private T Part<T>(string name) where T : class { return (T)root.FindName(name); }

        public void Begin(Launch command)
        {
            Dispatcher.BeginInvoke(new Action(async delegate
            {
                if (command == Launch.Open && preferences.Schedule)
                {
                    try { WindowsIntegration.UpdateTask(true, preferences.Minutes); }
                    catch (Exception error) { Alert("Could not update the daily task.", error); }
                }
                if (command == Launch.Open && WindowsIntegration.WidgetStartupEnabled)
                {
                    try { WindowsIntegration.SetWidgetStartup(true); }
                    catch (Exception error) { Alert("Could not update the widget startup shortcut.", error); }
                    ShowWidget(false);
                }
                await Dispatch(command);
            }));
        }

        private async Task Dispatch(Launch command)
        {
            switch (command)
            {
                case Launch.Open:
                    Reveal();
                    if (reading == null || reading.Day != Library.Key(DateTime.Today)) await LoadReading(false);
                    else LoadIllustrationsIfNeeded();
                    break;
                case Launch.Read: await ReadToday(false); break;
                case Launch.Scheduled: await TryAlarm(); break;
                case Launch.Widget: ShowWidget(); break;
                case Launch.StartupWidget: ShowWidget(false); break;
            }
        }

        private async void OnTick(object sender, EventArgs args)
        {
            if (speedPending && !speed.IsMouseCaptureWithin) SavePreferences();
            for (var i = 0; i < signals.Length; i++)
                if (signals[i].WaitOne(0)) await Dispatch((Launch)i);
            if (DateTime.Today != observedDay)
            {
                observedDay = DateTime.Today;
                lastAlarmAttempt = DateTime.MinValue;
                if (IsVisible || widget != null) await LoadReading(false);
            }
            await TryAlarm();
        }

        private async Task TryAlarm()
        {
            var now = DateTime.Now;
            var utc = now.ToUniversalTime();
            if (!preferences.Due(now) || starting || activePrompt != null ||
                utc - lastAlarmAttempt < TimeSpan.FromMinutes(5))
                return;
            lastAlarmAttempt = utc;
            await ReadToday(true);
        }

        private void Reveal()
        {
            Show();
            if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
            Activate();
        }

        private Task<bool> LoadReading(bool refresh)
        {
            if (loading != null && !loading.IsCompleted) return loading;
            loading = LoadReadingCore(refresh);
            return loading;
        }

        private async Task<bool> LoadReadingCore(bool refresh)
        {
            var day = DateTime.Today;
            var key = Library.Key(day);
            var cached = LocalData.Load<Reading>("reading.json");
            if (cached != null && (string.IsNullOrWhiteSpace(cached.Scripture) || string.IsNullOrWhiteSpace(cached.Commentary))) cached = null;
            if (!refresh && cached != null && cached.Day == key)
            {
                ShowReading(cached);
                SetStatus("");
                return true;
            }
            if (reading == null) ShowReading(cached);
            SetStatus("Loading today’s reading…");
            try
            {
                var current = await Library.Today(day, shutdown.Token);
                if (quitting || day != DateTime.Today) return false;
                ShowReading(current);
                SetStatus("");
                try { LocalData.Save("reading.json", current); }
                catch (Exception error) { Alert("Could not save the offline copy.", error); }
                return true;
            }
            catch (Exception error)
            {
                if (quitting) return false;
                var available = reading != null && reading.Day == Library.Key(DateTime.Today);
                SetStatus(available ? "Refresh failed. Showing today's saved reading."
                    : reading != null ? "Today's reading is unavailable. Showing a previous reading."
                    : "Today's reading is unavailable. Select Refresh to try again.");
                Trace.WriteLine(error);
                UpdateDayLabel();
                UpdateWidget();
                UpdatePlayback();
                return available;
            }
        }

        private void ShowReading(Reading value)
        {
            reading = value;
            UpdateDayLabel();
            var split = value == null ? -1 : value.Scripture.LastIndexOf('—');
            verse.Text = value == null ? "Today’s daily text" : split < 0 ? value.Scripture : value.Scripture.Substring(0, split).Trim();
            reference.Text = split < 0 ? "" : "— " + value.Scripture.Substring(split + 1).Trim().TrimEnd('.');
            reference.Visibility = split < 0 ? Visibility.Collapsed : Visibility.Visible;
            commentary.Text = value == null ? "" : value.Commentary;
            Part<StackPanel>("Prose").Visibility = value == null ? Visibility.Collapsed : Visibility.Visible;
            Part<ScrollViewer>("Scroll").ScrollToTop();
            ResetIllustrations();
            LoadIllustrationsIfNeeded();
            UpdateWidget();
            UpdatePlayback();
        }

        private void UpdateDayLabel()
        {
            var heading = reading == null ? Library.Heading(DateTime.Today) : reading.Heading;
            var saved = reading != null && reading.Day != Library.Key(DateTime.Today);
            Part<TextBlock>("Date").Text = heading.Replace(", ", ",\n");
            Part<TextBlock>("DayLabel").Text = saved ? "SAVED  •  " + reading.Day : "TODAY’S READING";
        }

        private void ResetIllustrations()
        {
            if (illustrations != null)
            {
                illustrations.Cancel();
                illustrations.Dispose();
                illustrations = null;
            }
            sources.Children.Clear();
        }

        private void LoadIllustrationsIfNeeded()
        {
            if (!IsVisible || illustrations != null || reading == null || reading.Citations == null || reading.Citations.Count == 0) return;
            illustrations = new CancellationTokenSource();
            foreach (var citation in reading.Citations)
            {
                var url = Library.Resolve(Library.Home, citation.Url);
                if (url == null) continue;
                var section = new StackPanel { Margin = new Thickness(0, 24, 0, 0) };
                sources.Children.Add(section);
                LoadArticle(section, citation, url, illustrations.Token);
            }
        }

        private async void LoadArticle(StackPanel section, Citation citation, Uri url, CancellationToken token)
        {
            var heading = new TextBlock { Text = citation.Label, TextWrapping = TextWrapping.Wrap, FontSize = 15 };
            var link = new Button { Content = heading, HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(0, 7, 0, 7), Background = Brushes.Transparent };
            link.Click += delegate { OpenLibrary(url); };
            section.Children.Add(link);
            var message = new TextBlock { Text = "Loading article pictures…", Style = (Style)FindResource("Hint") };
            section.Children.Add(message);
            try
            {
                var article = await Library.GetArticle(url, token);
                if (token.IsCancellationRequested) return;
                message.Visibility = Visibility.Collapsed;
                if (article.Title.Length > 0) heading.Text = article.Title + "  •  " + citation.Label + "  ↗";
                foreach (var image in article.Pictures)
                {
                    var picture = new Image { Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed,
                        Margin = new Thickness(0, 14, 0, 9) };
                    AutomationProperties.SetName(picture, image.Description);
                    RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
                    picture.SizeChanged += RoundPicture;
                    section.Children.Add(picture);
                    var caption = new TextBlock { Style = (Style)FindResource("Hint"), Visibility = Visibility.Collapsed,
                        Text = image.Caption.Length == 0 ? image.Description : image.Caption };
                    section.Children.Add(caption);
                    var retry = new Button { Content = "Retry picture", HorizontalAlignment = HorizontalAlignment.Left,
                        Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
                    section.Children.Add(retry);
                    retry.Click += async delegate { await LoadPicture(picture, caption, retry, image, token); };
                    await LoadPicture(picture, caption, retry, image, token);
                    if (token.IsCancellationRequested) return;
                }
            }
            catch (Exception error)
            {
                if (token.IsCancellationRequested) return;
                Trace.WriteLine(error);
                message.Text = "Article pictures unavailable. You can still open the source above.";
                message.Visibility = Visibility.Visible;
            }
        }

        private static async Task LoadPicture(Image picture, TextBlock caption, Button retry, Picture image, CancellationToken token)
        {
            retry.IsEnabled = false;
            try
            {
                var bytes = await Library.GetPicture(image.Url, token);
                if (token.IsCancellationRequested) return;
                using (var stream = new MemoryStream(bytes)) picture.Source = Appearance.Bitmap(stream, 1200);
                picture.Visibility = caption.Visibility = Visibility.Visible;
                retry.Visibility = Visibility.Collapsed;
            }
            catch (Exception error)
            {
                if (token.IsCancellationRequested) return;
                Trace.WriteLine(error);
                caption.Visibility = retry.Visibility = Visibility.Visible;
                retry.IsEnabled = true;
            }
        }

        private sealed class VoiceChoice
        {
            public string Name { get; private set; }
            public string Display { get; private set; }
            public string Region { get; private set; }

            public VoiceChoice(VoiceInfo info)
            {
                Name = info.Name;
                Display = Name.Replace("Microsoft ", "").Replace(" Desktop", "");
                Region = info.Culture.EnglishName.Replace("English (", "").TrimEnd(')').ToUpperInvariant();
            }
        }

        private void InitializeVoice()
        {
            try
            {
                speaker = new SpeechSynthesizer();
                var choices = speaker.GetInstalledVoices().Where(item =>
                    item.Enabled && item.VoiceInfo.Culture.TwoLetterISOLanguageName == "en")
                    .Select(item => new VoiceChoice(item.VoiceInfo)).ToList();
                voice.ItemsSource = choices;
                voice.SelectedItem = choices.FirstOrDefault(item => item.Name == preferences.Voice) ?? choices.FirstOrDefault();
                speaker.SpeakProgress += (sender, args) =>
                {
                    if (!quitting && ReferenceEquals(args.Prompt, activePrompt))
                        progress.Value = Math.Min(progress.Maximum, args.CharacterPosition * progress.Maximum / Math.Max(1, spokenLength));
                };
                speaker.SpeakCompleted += (sender, args) =>
                {
                    if (quitting || !ReferenceEquals(args.Prompt, activePrompt)) return;
                    activePrompt = null;
                    previewActive = false;
                    if (args.Error != null && scheduledPlayback)
                    {
                        // Speech can fail after Windows accepts the prompt. Allow a later retry.
                        preferences.LastScheduledDay = null;
                        SavePreferences();
                    }
                    scheduledPlayback = false;
                    if (args.Error != null) Alert("Playback failed.", args.Error);
                    else SetStatus("");
                    UpdatePlayback();
                };
            }
            catch (Exception error) { Trace.WriteLine(error); }
            voice.Visibility = voice.SelectedItem == null ? Visibility.Collapsed : Visibility.Visible;
            Part<TextBlock>("NoVoice").Visibility = voice.SelectedItem == null ? Visibility.Visible : Visibility.Collapsed;
        }

        private async Task TogglePlayback()
        {
            if (activePrompt == null && !starting && reading != null && reading.Day != Library.Key(DateTime.Today))
            {
                StartSpeech(false);
                return;
            }
            if (activePrompt == null) { await ReadToday(false); return; }
            if (speaker.State == SynthesizerState.Paused) speaker.Resume();
            else speaker.Pause();
            UpdatePlayback();
        }

        private async Task ReadToday(bool scheduled)
        {
            if (starting || activePrompt != null) return;
            starting = true;
            UpdatePlayback();
            try
            {
                if ((reading == null || reading.Day != Library.Key(DateTime.Today)) && !await LoadReading(false))
                {
                    if (!scheduled && !IsVisible) tray.ShowBalloonTip(4000, "Daily Reader", status.Text, Forms.ToolTipIcon.Info);
                    return;
                }
                if (reading == null || reading.Day != Library.Key(DateTime.Today) || (scheduled && !preferences.Due(DateTime.Now))) return;
                if (StartSpeech(false) && scheduled)
                {
                    scheduledPlayback = true;
                    preferences.LastScheduledDay = reading.Day;
                    SavePreferences();
                }
            }
            finally { starting = false; UpdatePlayback(); }
        }

        private bool StartSpeech(bool preview)
        {
            if (speaker == null || voice.SelectedItem == null)
            {
                Alert("Install an English desktop speech voice in Windows Settings to use playback.");
                return false;
            }
            StopSpeech();
            try
            {
                speaker.SelectVoice(((VoiceChoice)voice.SelectedItem).Name);
                speaker.Rate = (int)Math.Round(Math.Log(preferences.Speed / 100.0) * 10);
                var prompt = new PromptBuilder(speaker.Voice.Culture);
                if (preview)
                {
                    prompt.AppendText("This is how your reading voice sounds.");
                    spokenLength = 40;
                }
                else
                {
                    var title = "Daily text for " + reading.Heading + ".";
                    var scripture = SpokenText.Normalize(reading.Scripture, false);
                    var commentaryText = SpokenText.Normalize(reading.Commentary, true);
                    prompt.AppendText(title);
                    prompt.AppendBreak(TimeSpan.FromMilliseconds(500));
                    prompt.AppendText(scripture);
                    prompt.AppendBreak(TimeSpan.FromMilliseconds(850));
                    prompt.AppendText(commentaryText);
                    spokenLength = title.Length + scripture.Length + commentaryText.Length;
                }
                activePrompt = speaker.SpeakAsync(prompt);
                previewActive = preview;
                SetStatus("");
                UpdatePlayback();
                return true;
            }
            catch (Exception error) { Alert("Could not start playback.", error); return false; }
        }

        private void StopSpeech()
        {
            if (activePrompt == null) return;
            activePrompt = null;
            previewActive = false;
            scheduledPlayback = false;
            speaker.SpeakAsyncCancelAll();
            if (speaker.State == SynthesizerState.Paused) speaker.Resume();
            SetStatus("");
            UpdatePlayback();
        }

        private void UpdatePlayback()
        {
            var playing = activePrompt != null;
            var paused = playing && speaker.State == SynthesizerState.Paused;
            var name = playing ? (paused ? "Resume" : "Pause")
                : reading != null && reading.Day != Library.Key(DateTime.Today) ? "Read saved text" : "Read aloud now";
            Part<TextBlock>("PlayLabel").Text = trayPlay.Text = name;
            var path = Geometry.Parse(playing && !paused ? "M0 0 H4 V14 H0 Z M8 0 H12 V14 H8 Z" : "M0 0 V14 L12 7 Z");
            Part<ShapePath>("PlayIcon").Data = path;
            var play = Part<Button>("Play");
            AutomationProperties.SetName(play, name);
            play.IsEnabled = trayPlay.Enabled = !starting || playing;
            Part<Button>("Stop").Visibility = progress.Visibility = playing ? Visibility.Visible : Visibility.Collapsed;
            trayStop.Enabled = playing;
            var preview = Part<Button>("Preview");
            preview.IsEnabled = voice.SelectedItem != null && (previewActive || (!playing && !starting));
            Part<TextBlock>("PreviewLabel").Text = previewActive ? "Stop preview" : "Preview voice";
            Part<TextBlock>("PreviewIcon").Text = previewActive ? "\uE71A" : "\uE767";
            AutomationProperties.SetName(preview, Part<TextBlock>("PreviewLabel").Text);
            if (!playing) progress.Value = 0;
            if (widget != null)
            {
                var toggle = WidgetPart<Button>("WidgetPlay");
                toggle.IsEnabled = play.IsEnabled;
                toggle.ToolTip = name;
                AutomationProperties.SetName(toggle, name);
                WidgetPart<ShapePath>("WidgetPlayIcon").Data = path;
                WidgetPart<Button>("WidgetStop").Visibility = progress.Visibility;
            }
        }

        private void SyncSchedule()
        {
            schedule.IsChecked = preferences.Schedule;
            Part<TextBlock>("TimeLabel").Text = DateTime.Today.AddMinutes(preferences.Minutes)
                .ToString("h:mm tt", CultureInfo.InvariantCulture);
        }

        private void SaveSchedule(bool enabled, int minutes)
        {
            var wasEnabled = preferences.Schedule;
            var oldMinutes = preferences.Minutes;
            var oldArmed = preferences.ArmedAt;
            var oldPlayedDay = preferences.LastScheduledDay;
            var changed = wasEnabled != enabled || oldMinutes != minutes;
            try
            {
                if (wasEnabled || enabled) WindowsIntegration.UpdateTask(enabled, minutes);
                preferences.Schedule = enabled;
                preferences.Minutes = minutes;
                if (changed)
                {
                    // Duplicate suppression belongs to the alarm that ran, not every alarm today.
                    preferences.ArmedAt = DateTime.Now;
                    preferences.LastScheduledDay = null;
                }
                try { preferences.Save(); }
                catch
                {
                    if (wasEnabled || enabled) WindowsIntegration.UpdateTask(wasEnabled, oldMinutes);
                    throw;
                }
                if (changed) lastAlarmAttempt = DateTime.MinValue;
                SyncSchedule();
                EditTime(false);
                SetStatus("");
            }
            catch (Exception error)
            {
                preferences.Schedule = wasEnabled;
                preferences.Minutes = oldMinutes;
                preferences.ArmedAt = oldArmed;
                preferences.LastScheduledDay = oldPlayedDay;
                SyncSchedule();
                Alert("Could not save the daily schedule.", error);
            }
        }

        private void SavePreferences()
        {
            speedPending = false;
            try { preferences.Save(); }
            catch (Exception error) { Alert("Could not save preferences.", error); }
        }

        private void SetUpShortcut()
        {
            try
            {
                WindowsIntegration.CreateReadingShortcut();
                MessageBox.Show(this, "Open “Read me the daily text” from Start to play today's reading. You can also use " +
                    "dailytextreader://read-today in an automation, or add a Windows Voice Access shortcut that opens the link.",
                    "Voice shortcut installed", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception error) { Alert("Could not install the voice shortcut.", error); }
        }

        private void OpenLibrary(Uri url)
        {
            try { Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception error) { Alert("Could not open the library.", error); }
        }

        private void SetStatus(string message)
        {
            status.Text = message;
            status.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (reading == null) UpdateWidget();
        }

        private void Alert(string message, Exception error = null)
        {
            if (error != null) Trace.WriteLine(error);
            SetStatus(message);
            if (!IsVisible) tray.ShowBalloonTip(4000, "Daily Reader", message, Forms.ToolTipIcon.Info);
        }

        private void Quit()
        {
            quitting = true;
            Application.Current.Shutdown();
        }

        public void Cleanup()
        {
            quitting = true;
            SystemEvents.UserPreferenceChanged -= SystemThemeChanged;
            timer.Stop();
            if (speedPending) SavePreferences();
            tray.Visible = false;
            tray.ContextMenuStrip.Dispose();
            tray.Icon.Dispose();
            tray.Dispose();
            shutdown.Cancel();
            ResetIllustrations();
            shutdown.Dispose();
            if (speaker != null) speaker.Dispose();
        }
    }
}
