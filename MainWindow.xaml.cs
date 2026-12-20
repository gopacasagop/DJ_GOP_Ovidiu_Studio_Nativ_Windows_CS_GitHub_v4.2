using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;
using DjGopStudio.Audio;
using DjGopStudio.Controls;
using DjGopStudio.Models;

namespace DjGopStudio
{
    public partial class MainWindow : Window
    {
        private static readonly HashSet<string> AudioExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".wav", ".flac", ".ogg", ".opus", ".m4a", ".aac", ".wma", ".webm", ".aiff", ".aif"
        };

        private static readonly string[] DefaultPadLabels =
        {
            "Semnal Orar", "Promo Emisie", "Pat Muzical", "Stingher", "Știri Flash", "Meteo/Trafic",
            "Tranziție", "Indicație", "Salut", "Concurs", "Cultură", "Sport",
            "Evenimente", "Parteneri", "Generic Start", "Generic Final", "Alertă", "Dedicații",
            "Intervenție", "Publicitate", "Ora Exactă", "Dedicații Live", "Top Hit", "Închidere"
        };

        private static readonly string[] AllModuleKeys = { "P1", "P2", "Eq", "AutoMix", "P3", "Mic", "Pads", "Playlist" };
        private static readonly Brush PulseCyanBrush = FreezeBrush(34, 211, 238);
        private static readonly Brush PulseOrangeBrush = FreezeBrush(251, 146, 60);
        private static readonly Brush PulseAmberBrush = FreezeBrush(251, 191, 36);

        private static Brush FreezeBrush(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        private readonly string _appDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DJ GOP Ovidiu Studio Profesional");

        private StudioSettings _settings = new StudioSettings();
        private bool _isInitializing = true;
        private bool _isFullscreen;
        private string _activeTab = "all";
        private readonly Random _rng = new Random();

        private readonly SpectrumAnalyzer _spectrum = new SpectrumAnalyzer();
        private readonly NativeDeckPlayer _p1;
        private readonly NativeDeckPlayer _p2;
        private readonly NativeDeckPlayer _p3;
        private readonly NativeDeckPlayer _cuePlayer = new NativeDeckPlayer();
        private readonly List<NativeDeckPlayer> _activePads = new List<NativeDeckPlayer>();
        private readonly NativeCaptureController _captureCtrl = new NativeCaptureController();

        private bool _p1StopAfter, _p2StopAfter;
        private double? _p1BaseBpm, _p2BaseBpm;
        private double _p1PitchPct, _p2PitchPct;
        private bool _p1LoopActive, _p2LoopActive;
        private double? _p1LoopIn, _p1LoopOut, _p2LoopIn, _p2LoopOut;
        private DispatcherTimer _p1FadeTimer, _p2FadeTimer;

        private bool _autoMixActive;
        private DispatcherTimer _autoMixTimer;
        private int _jingleRemainingSec = 300;
        private int _secTickCounter = 0;
        private DateTime? _sleepEndUtc = null;

        private readonly List<TrackItem> _allTracks = new List<TrackItem>();
        private readonly ObservableCollection<TrackItem> _visibleTracks = new ObservableCollection<TrackItem>();
        private readonly List<TrackItem> _jingles = new List<TrackItem>();
        private readonly ObservableCollection<TrackItem> _visibleJingles = new ObservableCollection<TrackItem>();
        private int _jingleIndex = -1;
        private readonly List<PadItem> _pads = new List<PadItem>();
        private readonly List<CaptureChannelModel> _captureChannels = new List<CaptureChannelModel>();
        private List<AudioDeviceItem> _outputDevices = new List<AudioDeviceItem>();

        private readonly Slider[] _eqSliders = new Slider[10];
        private readonly EqBandMeter[] _eqMeters = new EqBandMeter[10];
        private readonly DispatcherTimer _uiTimer;
        private string _lastWrittenTitle = "";
        private string _cueActivePath = "";

        private readonly Dictionary<string, Window> _floatingWindows = new Dictionary<string, Window>();
        private Dictionary<string, (ContentControl slot, UIElement panel, string title)> _detachMap;

        public MainWindow()
        {
            InitializeComponent();
            Directory.CreateDirectory(_appDataDir);

            _p1 = new NativeDeckPlayer(_spectrum);
            _p2 = new NativeDeckPlayer(_spectrum);
            _p3 = new NativeDeckPlayer(_spectrum);
            MainLightOrgan.Analyzer = _spectrum;

            // Populate all 15 organ modes into both main organ and independent EQ selector
            foreach (var name in OrganBrushes.ModeNames)
            {
                CmbOrganMode.Items.Add(name);
                CmbEqOrganMode.Items.Add(name);
            }

            _detachMap = new Dictionary<string, (ContentControl, UIElement, string)>
            {
                ["Organ"] = (SlotOrgan, OrganPanel, "🌈 Orgă de Lumini"),
                ["P1"] = (SlotP1, CardP1, "P1 — Player 1"),
                ["P2"] = (SlotP2, CardP2, "P2 — Player 2"),
                ["Eq"] = (SlotEq, EqPanel, "🎚️ Equalizer 10 Benzi"),
                ["AutoMix"] = (SlotAutoMix, AutoMixPanel, "🎚️ Auto-Mix & Crossfader"),
                ["P3"] = (SlotP3, P3Panel, "⚡ P3 Jingles"),
                ["Mic"] = (SlotMic, MicPanel, "🎙️ Microfoane & Line-In"),
                ["Pads"] = (SlotPads, PadsPanel, "📻 Pad-uri Emisie (24)"),
                ["Playlist"] = (SlotPlaylist, PlaylistPanel, "📂 Playlist")
            };

            // Detach all slots from hidden staging grid so they can live in LeftStack / RightStack
            foreach (var k in AllModuleKeys) ModuleStaging.Children.Remove(_detachMap[k].slot);

            LoadSettings();
            BuildEqUi();
            BuildPadsUi();
            LstPlaylist.ItemsSource = _visibleTracks;
            LstP3Jingles.ItemsSource = _visibleJingles;

            RebuildColumns();
            RefreshAudioDevices();
            RestoreStateToUi();

            _p1.TrackEnded += () => Dispatcher.BeginInvoke(new Action(() => OnDeckEnded(1)));
            _p2.TrackEnded += () => Dispatcher.BeginInvoke(new Action(() => OnDeckEnded(2)));
            _p3.TrackEnded += () => Dispatcher.BeginInvoke(new Action(() => { TxtP3Title.Text = "Pregătit"; UpdateCrossfaderAndDucking(); UpdateJingleRowStates(); UpdateNowPlaying(); }));
            _cuePlayer.TrackEnded += () => Dispatcher.BeginInvoke(new Action(StopCue));
            _p1.LoadFailed += (name) => Dispatcher.BeginInvoke(new Action(() => { SetStatus($"⚠️ Eroare redare P1: {name}"); OnDeckEnded(1); }));
            _p2.LoadFailed += (name) => Dispatcher.BeginInvoke(new Action(() => { SetStatus($"⚠️ Eroare redare P2: {name}"); OnDeckEnded(2); }));
            _p3.LoadFailed += (name) => Dispatcher.BeginInvoke(new Action(() => { SetStatus($"⚠️ Eroare jingle P3: {name}"); TxtP3Title.Text = "Pregătit"; UpdateCrossfaderAndDucking(); }));

            _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            _uiTimer.Tick += UiTimer_Tick;
            _uiTimer.Start();

            this.StateChanged += (s, ev) =>
            {
                if (this.WindowState == WindowState.Minimized) { PlaylistBgImage?.Pause(); P3BgImage?.Pause(); }
                else { PlaylistBgImage?.Resume(); P3BgImage?.Resume(); }
            };
            _isInitializing = false;
            UpdateCrossfaderAndDucking();
            SaveSettings();
        }

        private static string FmtMmSs(TimeSpan ts)
        {
            if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
            return $"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}";
        }

        private static string FmtSec(double? sec) => sec.HasValue ? FmtMmSs(TimeSpan.FromSeconds(sec.Value)) : "--:--";

        private static ScrollViewer FindScrollViewer(DependencyObject root)
        {
            if (root == null) return null;
            if (root is ScrollViewer sv) return sv;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            return null;
        }

        private void CenterItemInListBox(ListBox lb, object item)
        {
            if (lb == null || item == null) return;
            int idx = lb.Items.IndexOf(item);
            if (idx < 0) return;
            var sv = FindScrollViewer(lb);
            if (sv == null) { lb.ScrollIntoView(item); return; }
            if (sv.CanContentScroll)
            {
                double target = idx - (sv.ViewportHeight / 2.0) + 0.5;
                sv.ScrollToVerticalOffset(Math.Clamp(target, 0, Math.Max(0, sv.ScrollableHeight)));
            }
            else
            {
                lb.ScrollIntoView(item);
            }
        }

        // ---------------- ABOUT MODAL ----------------
        private void BtnAbout_Click(object sender, RoutedEventArgs e) => AboutOverlay.Visibility = Visibility.Visible;
        private void BtnCloseAbout_Click(object sender, RoutedEventArgs e) => AboutOverlay.Visibility = Visibility.Collapsed;
        private void BtnCopyPhone_Click(object sender, RoutedEventArgs e) { try { Clipboard.SetText("+40 766 517 650"); SetStatus("📋 Număr copiat: +40 766 517 650"); } catch { } }
        private void BtnOpenWhatsApp_Click(object sender, RoutedEventArgs e) { try { Process.Start(new ProcessStartInfo("https://wa.me/40766517650") { UseShellExecute = true }); } catch { } }

        // ---------------- WINDOW CONTROLS ----------------
        private void TopBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) { if (e.ClickCount == 2) ToggleMaximize(); else if (e.LeftButton == MouseButtonState.Pressed) DragMove(); }
        private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void BtnMaximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
        private void ToggleMaximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        private void BtnFullscreen_Click(object sender, RoutedEventArgs e) { _isFullscreen = !_isFullscreen; WindowState = _isFullscreen ? WindowState.Maximized : WindowState.Normal; }
        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            _isInitializing = false;
            SaveSettings();
            _uiTimer?.Stop();
            _autoMixTimer?.Stop();
            _p1FadeTimer?.Stop();
            _p2FadeTimer?.Stop();
            foreach (var key in _floatingWindows.Keys.ToList()) DockPanelBack(key, false);
            PlaylistBgImage?.Dispose();
            P3BgImage?.Dispose();
            _p1.Dispose(); _p2.Dispose(); _p3.Dispose(); _cuePlayer.Dispose();
            StopAllPads();
            _captureCtrl.Dispose();
        }

        // ---------------- REORDER & SWAP COLUMNS ----------------
        private void EnsureValidColumnOrders()
        {
            var left = (_settings.LeftColumnOrder ?? new List<string>()).Where(k => AllModuleKeys.Contains(k)).Distinct().ToList();
            var right = (_settings.RightColumnOrder ?? new List<string>()).Where(k => AllModuleKeys.Contains(k) && !left.Contains(k)).Distinct().ToList();
            foreach (var k in AllModuleKeys)
            {
                if (!left.Contains(k) && !right.Contains(k))
                {
                    if (k == "Mic" || k == "Pads" || k == "Playlist") right.Add(k);
                    else left.Add(k);
                }
            }
            _settings.LeftColumnOrder = left;
            _settings.RightColumnOrder = right;
        }

        private void RebuildColumns()
        {
            EnsureValidColumnOrders();
            LeftStack.Children.Clear();
            RightStack.Children.Clear();
            foreach (var k in _settings.LeftColumnOrder) LeftStack.Children.Add(_detachMap[k].slot);
            foreach (var k in _settings.RightColumnOrder) RightStack.Children.Add(_detachMap[k].slot);
        }

        private void BtnMoveUp_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not string key) return;
            EnsureValidColumnOrders();
            var list = _settings.LeftColumnOrder.Contains(key) ? _settings.LeftColumnOrder : _settings.RightColumnOrder;
            int idx = list.IndexOf(key);
            if (idx > 0) { list.RemoveAt(idx); list.Insert(idx - 1, key); RebuildColumns(); SaveSettings(); }
        }

        private void BtnMoveDown_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not string key) return;
            EnsureValidColumnOrders();
            var list = _settings.LeftColumnOrder.Contains(key) ? _settings.LeftColumnOrder : _settings.RightColumnOrder;
            int idx = list.IndexOf(key);
            if (idx >= 0 && idx < list.Count - 1) { list.RemoveAt(idx); list.Insert(idx + 1, key); RebuildColumns(); SaveSettings(); }
        }

        private void BtnSwapCol_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not string key) return;
            EnsureValidColumnOrders();
            if (_settings.LeftColumnOrder.Remove(key)) _settings.RightColumnOrder.Insert(0, key);
            else if (_settings.RightColumnOrder.Remove(key)) _settings.LeftColumnOrder.Add(key);
            RebuildColumns(); SaveSettings();
            SetStatus($"⇄ Modulul {key} a fost mutat pe partea opusă.");
        }

        // ---------------- RESIZE THUMBS ----------------
        private void ThumbMic_DragDelta(object sender, DragDeltaEventArgs e)
        {
            double next = Math.Clamp(MicScroll.Height + e.VerticalChange, 110, 900);
            MicScroll.Height = next;
            _settings.MicListHeight = next;
        }
        private void ThumbPlaylist_DragDelta(object sender, DragDeltaEventArgs e)
        {
            double next = Math.Clamp(PlaylistBoxWrap.Height + e.VerticalChange, 140, 950);
            PlaylistBoxWrap.Height = next;
            _settings.PlaylistHeight = next;
        }
        private void ThumbJingleList_DragDelta(object sender, DragDeltaEventArgs e)
        {
            double next = Math.Clamp(LstP3Jingles.Height + e.VerticalChange, 70, 500);
            LstP3Jingles.Height = next;
            _settings.JingleListHeight = next;
        }

        // ---------------- DETACHABLE / FLOATING MODULES ----------------
        private void BtnDetach_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not string key || !_detachMap.ContainsKey(key)) return;
            if (_floatingWindows.ContainsKey(key)) DockPanelBack(key, true);
            else DetachPanel(key);
        }

        private void DetachPanel(string key)
        {
            if (_floatingWindows.ContainsKey(key)) return;
            var (slot, panel, title) = _detachMap[key];
            double curW = (panel as FrameworkElement)?.ActualWidth ?? 440;
            double curH = (panel as FrameworkElement)?.ActualHeight ?? 280;

            slot.Content = null;
            slot.Visibility = Visibility.Collapsed;

            if (key == "Organ") { RowOrgan.Height = new GridLength(0); SplitterOrgan.Visibility = Visibility.Collapsed; }
            if (key == "Mic") { MicScroll.Height = double.NaN; ThumbMic.Visibility = Visibility.Collapsed; }
            if (key == "Playlist") { PlaylistBoxWrap.Height = double.NaN; ThumbPlaylist.Visibility = Visibility.Collapsed; }

            var win = new Window
            {
                Title = title,
                Background = new SolidColorBrush(Color.FromRgb(7, 11, 20)),
                Foreground = Brushes.White,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.CanResize,
                MinWidth = 280,
                MinHeight = 120,
                Width = Math.Max(340, curW + 14),
                Height = Math.Max(160, curH + 40),
                Owner = null
            };
            try { win.Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/app.ico")); } catch { }
            WindowChrome.SetWindowChrome(win, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(5), GlassFrameThickness = new Thickness(0) });

            if (_settings.FloatingBounds.TryGetValue(key, out var rect))
            {
                win.WindowStartupLocation = WindowStartupLocation.Manual;
                win.Left = rect.Left; win.Top = rect.Top;
                win.Width = Math.Max(280, rect.Width); win.Height = Math.Max(120, rect.Height);
            }
            else win.WindowStartupLocation = WindowStartupLocation.CenterScreen;

            var grid = new Grid { Margin = new Thickness(4) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var bar = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6, 6, 0, 0),
                Padding = new Thickness(8, 3, 4, 3),
                Cursor = Cursors.SizeAll
            };
            bar.MouseLeftButtonDown += (s, ev) => { if (ev.LeftButton == MouseButtonState.Pressed) win.DragMove(); };

            var barGrid = new Grid();
            barGrid.Children.Add(new TextBlock { Text = title, Foreground = new SolidColorBrush(Color.FromRgb(103, 232, 249)), FontWeight = FontWeights.Bold, FontSize = 10, VerticalAlignment = VerticalAlignment.Center });
            var btnDock = new Button { Content = "↙ Înapoi în consolă", Style = (Style)FindResource("PillBtn"), FontSize = 8, Padding = new Thickness(6, 1, 6, 1), HorizontalAlignment = HorizontalAlignment.Right };
            btnDock.Click += (s, ev) => DockPanelBack(key, true);
            barGrid.Children.Add(btnDock);
            bar.Child = barGrid;

            var host = new Border { Child = panel };
            Grid.SetRow(bar, 0); Grid.SetRow(host, 1);
            grid.Children.Add(bar); grid.Children.Add(host);
            win.Content = grid; win.Tag = host;

            win.Closing += (s, ev) => { if (_floatingWindows.ContainsKey(key)) RestoreDockedPanel(key, win, host); };
            _floatingWindows[key] = win;
            win.Show();
        }

        private void RestoreDockedPanel(string key, Window win, Border host)
        {
            _settings.FloatingBounds[key] = new WindowRect { Left = win.Left, Top = win.Top, Width = win.Width, Height = win.Height };
            if (host != null) host.Child = null;
            var (slot, panel, _) = _detachMap[key];
            slot.Content = panel;
            slot.Visibility = Visibility.Visible;
            if (key == "Organ") { RowOrgan.Height = new GridLength(Math.Clamp(_settings.OrganHeight, 75, 420)); SplitterOrgan.Visibility = Visibility.Visible; }
            if (key == "Mic") { MicScroll.Height = Math.Clamp(_settings.MicListHeight, 110, 900); ThumbMic.Visibility = Visibility.Visible; }
            if (key == "Playlist") { PlaylistBoxWrap.Height = Math.Clamp(_settings.PlaylistHeight, 140, 950); ThumbPlaylist.Visibility = Visibility.Visible; }
            _floatingWindows.Remove(key);
        }

        private void DockPanelBack(string key, bool closeWin)
        {
            if (!_floatingWindows.TryGetValue(key, out var win)) return;
            RestoreDockedPanel(key, win, win.Tag as Border);
            if (closeWin) { try { win.Close(); } catch { } }
        }

        private void BtnResetLayout_Click(object sender, RoutedEventArgs e)
        {
            foreach (var key in _floatingWindows.Keys.ToList()) DockPanelBack(key, true);
            _settings.LeftColumnOrder = new List<string> { "P1", "P2", "Eq", "AutoMix", "P3" };
            _settings.RightColumnOrder = new List<string> { "Mic", "Pads", "Playlist" };
            _settings.LeftColumnWidth = 460;
            _settings.OrganHeight = 115;
            _settings.MicListHeight = 270;
            _settings.PlaylistHeight = 320;
            _settings.JingleListHeight = 140;
            ColLeft.Width = new GridLength(460);
            RowOrgan.Height = new GridLength(115);
            MicScroll.Height = 270;
            PlaylistBoxWrap.Height = 320;
            LstP3Jingles.Height = 140;
            _settings.ShowLightOrgan = _settings.ShowMicPanel = _settings.ShowPadsPanel = _settings.ShowEqPanel = true;
            RebuildColumns();
            ApplyDrawerVisibility();
            SaveSettings();
            SetStatus("↺ Aranjamentul a fost resetat.");
        }

        // ---------------- DRAWER TOGGLES ----------------
        private void BtnToggleOrgan_Click(object sender, RoutedEventArgs e) { _settings.ShowLightOrgan = !_settings.ShowLightOrgan; ApplyDrawerVisibility(); SaveSettings(); }
        private void BtnToggleMic_Click(object sender, RoutedEventArgs e) { _settings.ShowMicPanel = !_settings.ShowMicPanel; ApplyDrawerVisibility(); SaveSettings(); }
        private void BtnTogglePads_Click(object sender, RoutedEventArgs e) { _settings.ShowPadsPanel = !_settings.ShowPadsPanel; ApplyDrawerVisibility(); SaveSettings(); }
        private void BtnToggleEq_Click(object sender, RoutedEventArgs e) { _settings.ShowEqPanel = !_settings.ShowEqPanel; ApplyDrawerVisibility(); SaveSettings(); }

        private void ApplyDrawerVisibility()
        {
            bool showOrganDocked = _settings.ShowLightOrgan && !_floatingWindows.ContainsKey("Organ");
            SlotOrgan.Visibility = showOrganDocked ? Visibility.Visible : Visibility.Collapsed;
            SplitterOrgan.Visibility = SlotOrgan.Visibility;
            if (showOrganDocked) RowOrgan.Height = new GridLength(Math.Clamp(_settings.OrganHeight, 75, 420));
            else RowOrgan.Height = new GridLength(0);

            SlotMic.Visibility = (_settings.ShowMicPanel && !_floatingWindows.ContainsKey("Mic")) ? Visibility.Visible : Visibility.Collapsed;
            SlotPads.Visibility = (_settings.ShowPadsPanel && !_floatingWindows.ContainsKey("Pads")) ? Visibility.Visible : Visibility.Collapsed;
            SlotEq.Visibility = (_settings.ShowEqPanel && !_floatingWindows.ContainsKey("Eq")) ? Visibility.Visible : Visibility.Collapsed;

            BtnTogOrgan.Content = _settings.ShowLightOrgan ? "🌈 Orgă: ON" : "🌈 Orgă: OFF";
            BtnTogMic.Content = _settings.ShowMicPanel ? "🎙️ Mic / Line: ON" : "🎙️ Mic / Line: OFF";
            BtnTogPads.Content = _settings.ShowPadsPanel ? "📻 Pad-uri: ON" : "📻 Pad-uri: OFF";
            BtnTogEq.Content = _settings.ShowEqPanel ? "🎚️ EQ: ON" : "🎚️ EQ: OFF";
        }

        private void CmbOrganMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing || CmbOrganMode.SelectedIndex < 0) return;
            _settings.LightOrganMode = CmbOrganMode.SelectedIndex;
            MainLightOrgan.Mode = _settings.LightOrganMode;
            SaveSettings();
        }

        private void CmbEqOrganMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing || CmbEqOrganMode.SelectedIndex < 0) return;
            _settings.EqOrganMode = CmbEqOrganMode.SelectedIndex;
            SaveSettings();
        }

        // ---------------- SLEEP TIMER ----------------
        private void CmbSleep_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing || CmbSleep.SelectedItem is not ComboBoxItem ci) return;
            if (int.TryParse(ci.Tag?.ToString(), out int mins) && mins > 0) { _sleepEndUtc = DateTime.UtcNow.AddMinutes(mins); TxtSleepBadge.Text = $"{mins}:00"; }
            else { _sleepEndUtc = null; TxtSleepBadge.Text = ""; }
        }

        // ---------------- AUDIO DEVICES ----------------
        private void BtnRefreshDevices_Click(object sender, RoutedEventArgs e) { RefreshAudioDevices(); SetStatus("🔄 Plăcile de sunet Windows au fost actualizate."); }
        private void ChkShowAllCapture_Changed(object sender, RoutedEventArgs e) { if (_isInitializing) return; _settings.ShowAllCaptureDevices = ChkShowAllCapture.IsChecked == true; RefreshCaptureDevicesUi(); SaveSettings(); }
        private void BtnOpenWinSound_Click(object sender, RoutedEventArgs e) { try { Process.Start(new ProcessStartInfo("control.exe", "mmsys.cpl,,1") { UseShellExecute = true }); } catch { } }

        private void RefreshAudioDevices()
        {
            bool prev = _isInitializing; _isInitializing = true;
            _outputDevices = NativeAudioDeviceManager.GetOutputDevices("Implicit Sistem");
            var deckOutputs = NativeAudioDeviceManager.GetOutputDevices("Implicit (Master)");

            BindCombo(CmbMasterDevice, _outputDevices, _settings.MasterDeviceId);
            BindCombo(CmbP1Device, deckOutputs, _settings.P1DeviceId);
            BindCombo(CmbP2Device, deckOutputs, _settings.P2DeviceId);
            BindCombo(CmbP3Device, deckOutputs, _settings.P3DeviceId);
            BindCombo(CmbPadsDevice, deckOutputs, _settings.PadsDeviceId);
            BindCombo(CmbPlaylistDevice, deckOutputs, _settings.PlaylistDeviceId);

            RefreshChannelModes();
            RefreshCaptureDevicesUi();
            _isInitializing = prev;
        }

        private void BindCombo(ComboBox cmb, List<AudioDeviceItem> items, string selectedId)
        {
            cmb.ItemsSource = null; cmb.ItemsSource = items;
            cmb.SelectedItem = items.FirstOrDefault(x => x.Id == (selectedId ?? "")) ?? items.FirstOrDefault();
        }

        private void RefreshChannelModes()
        {
            var modes = NativeAudioDeviceManager.GetSupportedChannelModes(_settings.MasterDeviceId);
            CmbChannels.ItemsSource = modes;
            var match = modes.FirstOrDefault(m => m.Channels == _settings.ChannelMode) ?? modes.FirstOrDefault(m => m.IsActiveInWindows) ?? modes.FirstOrDefault();
            CmbChannels.SelectedItem = match;
            if (match != null) _settings.ChannelMode = match.Channels;
        }

        private void CmbMasterDevice_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            _settings.MasterDeviceId = (CmbMasterDevice.SelectedItem as AudioDeviceItem)?.Id ?? "";
            RefreshChannelModes();
            _p1.RefreshMasterRouting(_settings.MasterDeviceId);
            _p2.RefreshMasterRouting(_settings.MasterDeviceId);
            _p3.RefreshMasterRouting(_settings.MasterDeviceId);
            _cuePlayer.RefreshMasterRouting(_settings.MasterDeviceId);
            SaveSettings();
        }
        private void CmbChannels_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (!_isInitializing && CmbChannels.SelectedItem is ChannelModeItem item) { _settings.ChannelMode = item.Channels; SaveSettings(); } }
        private string GetEffectiveDeckDevice(string deckDevId) => !string.IsNullOrEmpty(deckDevId) ? deckDevId : _settings.PlaylistDeviceId;

        private void CmbP1Device_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (_isInitializing) return; _settings.P1DeviceId = (CmbP1Device.SelectedItem as AudioDeviceItem)?.Id ?? ""; _p1.SetDevice(GetEffectiveDeckDevice(_settings.P1DeviceId), _settings.MasterDeviceId); SaveSettings(); }
        private void CmbP2Device_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (_isInitializing) return; _settings.P2DeviceId = (CmbP2Device.SelectedItem as AudioDeviceItem)?.Id ?? ""; _p2.SetDevice(GetEffectiveDeckDevice(_settings.P2DeviceId), _settings.MasterDeviceId); SaveSettings(); }
        private void CmbP3Device_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (_isInitializing) return; _settings.P3DeviceId = (CmbP3Device.SelectedItem as AudioDeviceItem)?.Id ?? ""; _p3.SetDevice(_settings.P3DeviceId, _settings.MasterDeviceId); SaveSettings(); }
        private void CmbPadsDevice_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (_isInitializing) return; _settings.PadsDeviceId = (CmbPadsDevice.SelectedItem as AudioDeviceItem)?.Id ?? ""; SaveSettings(); }
        private void CmbPlaylistDevice_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (_isInitializing) return; _settings.PlaylistDeviceId = (CmbPlaylistDevice.SelectedItem as AudioDeviceItem)?.Id ?? ""; _cuePlayer.SetDevice(_settings.PlaylistDeviceId, _settings.MasterDeviceId); SaveSettings(); }

        // ---------------- 5 VOLUMES ----------------
        private void SldP1Vol_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (TxtP1Vol == null) return; _settings.P1Volume = (float)(e.NewValue / 100.0); TxtP1Vol.Text = $"{Math.Round(e.NewValue)}%"; _p1.SetVolume(_settings.P1Volume); }
        private void SldP2Vol_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (TxtP2Vol == null) return; _settings.P2Volume = (float)(e.NewValue / 100.0); TxtP2Vol.Text = $"{Math.Round(e.NewValue)}%"; _p2.SetVolume(_settings.P2Volume); }
        private void SldP3Vol_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (TxtP3Vol == null) return; _settings.P3Volume = (float)(e.NewValue / 100.0); TxtP3Vol.Text = $"{Math.Round(e.NewValue)}%"; _p3.SetVolume(_settings.P3Volume); }
        private void SldPadsVol_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (TxtPadsVol == null) return; _settings.PadsVolume = (float)(e.NewValue / 100.0); TxtPadsVol.Text = $"{Math.Round(e.NewValue)}%"; foreach (var p in _activePads) p.SetVolume(_settings.PadsVolume); }
        private void SldPlaylistVol_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (TxtPlaylistVol == null) return; _settings.PlaylistVolume = (float)(e.NewValue / 100.0); TxtPlaylistVol.Text = $"{Math.Round(e.NewValue)}%"; _cuePlayer.SetVolume(_settings.PlaylistVolume); }

        // ---------------- PITCH & BPM ----------------
        private void ApplyDeckPitch(int deck, double pct)
        {
            pct = Math.Clamp(pct, -16.0, 16.0);
            if (deck == 1) { _p1PitchPct = pct; _p1.SetPlaybackRate(1.0 + pct / 100.0); if (SldP1Pitch != null && Math.Abs(SldP1Pitch.Value - pct) > 0.01) SldP1Pitch.Value = pct; if (TxtP1Pitch != null) TxtP1Pitch.Text = $"{(pct > 0 ? "+" : "")}{pct:0.0}%"; }
            else { _p2PitchPct = pct; _p2.SetPlaybackRate(1.0 + pct / 100.0); if (SldP2Pitch != null && Math.Abs(SldP2Pitch.Value - pct) > 0.01) SldP2Pitch.Value = pct; if (TxtP2Pitch != null) TxtP2Pitch.Text = $"{(pct > 0 ? "+" : "")}{pct:0.0}%"; }
            UpdateDeckBpmLabel(deck);
        }
        private void UpdateDeckBpmLabel(int deck)
        {
            var baseBpm = deck == 1 ? _p1BaseBpm : _p2BaseBpm;
            var pct = deck == 1 ? _p1PitchPct : _p2PitchPct;
            var lbl = deck == 1 ? TxtP1Bpm : TxtP2Bpm;
            if (lbl != null) lbl.Text = baseBpm.HasValue ? $"{baseBpm.Value * (1.0 + pct / 100.0):0.0} BPM" : "-- BPM";
        }
        private void SldP1Pitch_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (!_isInitializing) ApplyDeckPitch(1, e.NewValue); }
        private void SldP2Pitch_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (!_isInitializing) ApplyDeckPitch(2, e.NewValue); }
        private void BtnPitchReset_Click(object sender, RoutedEventArgs e) { if ((sender as Button)?.Tag is string s && int.TryParse(s, out int d)) ApplyDeckPitch(d, 0); }

        private void BtnMixBpm_Click(object sender, RoutedEventArgs e)
        {
            _settings.BpmAutoMixEnabled = !_settings.BpmAutoMixEnabled;
            BtnMixBpm.Content = _settings.BpmAutoMixEnabled ? "🥁 Mix BPM: ON" : "🥁 Mix BPM: OFF";
            BtnMixBpm.Foreground = _settings.BpmAutoMixEnabled ? (Brush)FindResource("AccentEmerald") : (Brush)FindResource("TextMain");
            SaveSettings();
        }
        private void BtnSyncBpm_Click(object sender, RoutedEventArgs e)
        {
            int master = _p1.IsPlaying ? 1 : (_p2.IsPlaying ? 2 : _settings.TargetDeck);
            int slave = master == 1 ? 2 : 1;
            var bm = master == 1 ? _p1BaseBpm : _p2BaseBpm;
            var bs = slave == 1 ? _p1BaseBpm : _p2BaseBpm;
            if (!bm.HasValue || !bs.HasValue || bs.Value <= 0) { SetStatus("⚡ Ambele deck-uri au nevoie de BPM detectat."); return; }
            double targetBpm = bm.Value * (1.0 + (master == 1 ? _p1PitchPct : _p2PitchPct) / 100.0);
            ApplyDeckPitch(slave, Math.Clamp(((targetBpm / bs.Value) - 1.0) * 100.0, -16.0, 16.0));
        }

        // ---------------- HOT CUES & LOOP ----------------
        private void RefreshHotCuesUi(int deck)
        {
            string path = (deck == 1 ? _p1.CurrentFile : _p2.CurrentFile) ?? "";
            _settings.TrackHotCues.TryGetValue(path.ToLowerInvariant(), out var cues);
            var btns = deck == 1 ? new[] { BtnP1Cue0, BtnP1Cue1, BtnP1Cue2, BtnP1Cue3 } : new[] { BtnP2Cue0, BtnP2Cue1, BtnP2Cue2, BtnP2Cue3 };
            var accent = (Brush)FindResource(deck == 1 ? "AccentCyan" : "AccentOrange");
            var defBd = (Brush)FindResource("BorderStrong");
            for (int i = 0; i < 4; i++)
            {
                double? val = (cues != null && cues.Length > i) ? cues[i] : null;
                btns[i].Content = $"C{i + 1} {FmtSec(val)}";
                btns[i].BorderBrush = val.HasValue ? accent : defBd;
                btns[i].Foreground = val.HasValue ? accent : (Brush)FindResource("TextMuted");
            }
        }
        private void BtnHotCue_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not string tag) return;
            var parts = tag.Split(':'); int deck = int.Parse(parts[0]), idx = int.Parse(parts[1]);
            var player = deck == 1 ? _p1 : _p2;
            if (string.IsNullOrEmpty(player.CurrentFile)) return;
            string key = player.CurrentFile.ToLowerInvariant();
            if (!_settings.TrackHotCues.TryGetValue(key, out var cues) || cues == null || cues.Length != 4) { cues = new double?[4]; _settings.TrackHotCues[key] = cues; }
            if (cues[idx].HasValue) { player.SeekSeconds(cues[idx].Value); if (!player.IsPlaying) player.Play(); }
            else { cues[idx] = Math.Round(player.CurrentTime.TotalSeconds, 2); RefreshHotCuesUi(deck); SaveSettings(); }
        }
        private void BtnHotCue_RightClick(object sender, MouseButtonEventArgs e)
        {
            if ((sender as Button)?.Tag is not string tag) return;
            var parts = tag.Split(':'); int deck = int.Parse(parts[0]), idx = int.Parse(parts[1]);
            string path = (deck == 1 ? _p1.CurrentFile : _p2.CurrentFile) ?? "";
            if (_settings.TrackHotCues.TryGetValue(path.ToLowerInvariant(), out var cues) && cues != null && cues.Length > idx) { cues[idx] = null; RefreshHotCuesUi(deck); SaveSettings(); }
        }
        private void BtnClearCues_Click(object sender, RoutedEventArgs e)
        {
            int deck = int.Parse((sender as Button).Tag.ToString());
            _settings.TrackHotCues.Remove(((deck == 1 ? _p1.CurrentFile : _p2.CurrentFile) ?? "").ToLowerInvariant());
            RefreshHotCuesUi(deck); SaveSettings();
        }

        private void RefreshLoopUi(int deck)
        {
            bool act = deck == 1 ? _p1LoopActive : _p2LoopActive;
            (deck == 1 ? BtnP1LoopIn : BtnP2LoopIn).BorderBrush = (deck == 1 ? _p1LoopIn : _p2LoopIn).HasValue ? (Brush)FindResource("AccentEmerald") : (Brush)FindResource("BorderStrong");
            (deck == 1 ? BtnP1LoopOut : BtnP2LoopOut).BorderBrush = (deck == 1 ? _p1LoopOut : _p2LoopOut).HasValue ? (Brush)FindResource("AccentAmber") : (Brush)FindResource("BorderStrong");
            (deck == 1 ? BtnP1LoopExit : BtnP2LoopExit).BorderBrush = act ? (Brush)FindResource("AccentRose") : (Brush)FindResource("BorderStrong");
        }
        private void BtnLoopBeat_Click(object sender, RoutedEventArgs e)
        {
            var parts = (sender as Button).Tag.ToString().Split(':');
            int deck = int.Parse(parts[0]); double beats = double.Parse(parts[1], CultureInfo.InvariantCulture);
            var player = deck == 1 ? _p1 : _p2;
            if (string.IsNullOrEmpty(player.CurrentFile)) return;
            double bpm = ((deck == 1 ? _p1BaseBpm : _p2BaseBpm) ?? 120.0) * player.PlaybackRate;
            double start = player.CurrentTime.TotalSeconds;
            double end = Math.Min(player.TotalTime.TotalSeconds - 0.05, start + (60.0 / Math.Max(40, bpm)) * beats);
            if (deck == 1) { _p1LoopIn = start; _p1LoopOut = end; _p1LoopActive = true; } else { _p2LoopIn = start; _p2LoopOut = end; _p2LoopActive = true; }
            RefreshLoopUi(deck);
        }
        private void BtnLoopIn_Click(object sender, RoutedEventArgs e) { int d = int.Parse((sender as Button).Tag.ToString()); double c = (d == 1 ? _p1 : _p2).CurrentTime.TotalSeconds; if (d == 1) _p1LoopIn = c; else _p2LoopIn = c; RefreshLoopUi(d); }
        private void BtnLoopOut_Click(object sender, RoutedEventArgs e)
        {
            int d = int.Parse((sender as Button).Tag.ToString()); double c = (d == 1 ? _p1 : _p2).CurrentTime.TotalSeconds;
            if (d == 1) { if (!_p1LoopIn.HasValue) _p1LoopIn = Math.Max(0, c - 2); if (c > _p1LoopIn + 0.05) { _p1LoopOut = c; _p1LoopActive = true; } }
            else { if (!_p2LoopIn.HasValue) _p2LoopIn = Math.Max(0, c - 2); if (c > _p2LoopIn + 0.05) { _p2LoopOut = c; _p2LoopActive = true; } }
            RefreshLoopUi(d);
        }
        private void BtnLoopExit_Click(object sender, RoutedEventArgs e) { int d = int.Parse((sender as Button).Tag.ToString()); if (d == 1) { _p1LoopActive = false; _p1LoopIn = _p1LoopOut = null; } else { _p2LoopActive = false; _p2LoopIn = _p2LoopOut = null; } RefreshLoopUi(d); }

        // ---------------- CROSSFADER, AUTO-MIX & FADES ----------------
        private void SldCrossfader_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (!_isInitializing) UpdateCrossfaderAndDucking(); }
        private void BtnXfCenter_Click(object sender, RoutedEventArgs e) => SldCrossfader.Value = 50;
        private void BtnXfToggle_Click(object sender, RoutedEventArgs e) { _settings.CrossfaderEnabled = !_settings.CrossfaderEnabled; UpdateXfToggleUi(); UpdateCrossfaderAndDucking(); SaveSettings(); }
        private void UpdateXfToggleUi()
        {
            BtnXfToggle.Content = _settings.CrossfaderEnabled ? "Crossfader: ON" : "Crossfader: OFF";
            BtnXfToggle.Foreground = _settings.CrossfaderEnabled ? (Brush)FindResource("AccentEmerald") : (Brush)FindResource("TextMuted");
            SldCrossfader.Opacity = _settings.CrossfaderEnabled ? 1.0 : 0.45;
        }
        private void CmbAutoMix_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (!_isInitializing && CmbAutoMix.SelectedItem is ComboBoxItem ci && int.TryParse(ci.Tag?.ToString(), out int sec)) { _settings.AutoMixSeconds = sec; TxtXfInfo.Text = sec > 0 ? $"Auto-Mix ({sec}s)" : "Crossfade manual"; SaveSettings(); } }
        private void CmbXfCurve_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (!_isInitializing && CmbXfCurve.SelectedItem is ComboBoxItem ci) { _settings.CrossfaderCurve = ci.Tag?.ToString() ?? "equal_power"; UpdateCrossfaderAndDucking(); SaveSettings(); } }
        private void CmbFadeIn_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (!_isInitializing && CmbFadeIn.SelectedItem is ComboBoxItem ci && double.TryParse(ci.Tag?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double v)) { _settings.FadeInSec = v; SaveSettings(); } }
        private void CmbFadeOut_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (!_isInitializing && CmbFadeOut.SelectedItem is ComboBoxItem ci && double.TryParse(ci.Tag?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double v)) { _settings.FadeOutSec = v; SaveSettings(); } }

        private void UpdateCrossfaderAndDucking()
        {
            float duckMult = 1.0f;
            foreach (var ch in _captureChannels) if (ch.IsPttHeld) duckMult = Math.Min(duckMult, ch.DuckPercent / 100f);
            if (_p3.IsPlaying && _settings.JingleDuckEnabled) duckMult = Math.Min(duckMult, 0.22f);

            float xf1 = 1f, xf2 = 1f;
            if (_settings.CrossfaderEnabled && SldCrossfader != null)
            {
                double pos = SldCrossfader.Value / 100.0;
                if (_settings.CrossfaderCurve == "equal_power")
                {
                    xf1 = pos <= 0.02 ? 1f : (pos >= 0.98 ? 0f : (float)Math.Cos(pos * 0.5 * Math.PI));
                    xf2 = pos <= 0.02 ? 0f : (pos >= 0.98 ? 1f : (float)Math.Sin(pos * 0.5 * Math.PI));
                }
                else { xf1 = pos <= 0.5 ? 1f : (float)Math.Max(0, 1.0 - (pos - 0.5) * 2.0); xf2 = pos >= 0.5 ? 1f : (float)Math.Max(0, pos * 2.0); }
            }
            if (TxtXfLeft != null) TxtXfLeft.Text = $"P1 {Math.Round(xf1 * 100)}%";
            if (TxtXfRight != null) TxtXfRight.Text = $"{Math.Round(xf2 * 100)}% P2";
            _p1.SetExternalMultiplier(xf1 * duckMult);
            _p2.SetExternalMultiplier(xf2 * duckMult);
            _p3.SetExternalMultiplier(1.0f);
        }

        private void FadeOutDeck(int deck, double sec)
        {
            var player = deck == 1 ? _p1 : _p2;
            if (!player.IsPlaying) return;
            var timer = deck == 1 ? _p1FadeTimer : _p2FadeTimer; timer?.Stop();
            int steps = Math.Max(8, (int)(sec * 10)); int tick = 0; float start = player.GetFadeMultiplier();
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (s, e) => { tick++; player.SetFadeMultiplier(start * Math.Max(0f, 1f - (float)tick / steps)); if (tick >= steps) { timer.Stop(); player.Stop(); UpdateNowPlaying(); } };
            if (deck == 1) _p1FadeTimer = timer; else _p2FadeTimer = timer; timer.Start();
        }
        private void ApplyFadeIn(int deck)
        {
            if (_settings.FadeInSec <= 0) return;
            var player = deck == 1 ? _p1 : _p2;
            var timer = deck == 1 ? _p1FadeTimer : _p2FadeTimer; timer?.Stop();
            player.SetFadeMultiplier(0.02f);
            int steps = Math.Max(8, (int)(_settings.FadeInSec * 10)); int tick = 0;
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (s, e) => { tick++; player.SetFadeMultiplier(Math.Min(1f, (float)tick / steps)); if (tick >= steps) timer.Stop(); };
            if (deck == 1) _p1FadeTimer = timer; else _p2FadeTimer = timer; timer.Start();
        }
        private void BtnP1Fade_Click(object sender, RoutedEventArgs e) => FadeOutDeck(1, _settings.FadeOutSec);
        private void BtnP2Fade_Click(object sender, RoutedEventArgs e) => FadeOutDeck(2, _settings.FadeOutSec);

        private void StartAutoMix(int fromDeck)
        {
            if (_autoMixActive || _settings.AutoMixSeconds <= 0) return;
            int toDeck = fromDeck == 1 ? 2 : 1;
            var next = PickNextTrack(toDeck, true);
            if (next == null) return;

            _autoMixActive = true; BtnCancelMix.Visibility = Visibility.Visible;
            int fadeSec = _settings.AutoMixSeconds;
            TxtXfInfo.Text = $"Mix P{fromDeck} → P{toDeck} ({fadeSec}s)...";

            LoadTrackOnDeck(toDeck, next, true);
            if (_settings.BpmAutoMixEnabled)
            {
                var bm = fromDeck == 1 ? _p1BaseBpm : _p2BaseBpm;
                var bs = toDeck == 1 ? _p1BaseBpm : _p2BaseBpm;
                if (bm.HasValue && bs.HasValue && bs.Value > 0) ApplyDeckPitch(toDeck, Math.Clamp(((bm.Value / bs.Value) - 1.0) * 100.0, -16.0, 16.0));
            }

            double startXf = SldCrossfader.Value, targetXf = toDeck == 1 ? 0 : 100;
            int steps = Math.Max(20, fadeSec * 10); int tick = 0;
            _autoMixTimer?.Stop();
            _autoMixTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _autoMixTimer.Tick += (s, e) =>
            {
                tick++; SldCrossfader.Value = startXf + (targetXf - startXf) * Math.Min(1.0, (double)tick / steps);
                UpdateCrossfaderAndDucking();
                if (tick >= steps) { _autoMixTimer.Stop(); _autoMixActive = false; BtnCancelMix.Visibility = Visibility.Collapsed; if (fromDeck == 1) _p1.Stop(); else _p2.Stop(); ApplyDeckPitch(toDeck, 0); TxtXfInfo.Text = $"Auto-Mix ({fadeSec}s)"; UpdateRowStates(); }
            };
            _autoMixTimer.Start();
        }
        private void BtnCancelMix_Click(object sender, RoutedEventArgs e) { _autoMixTimer?.Stop(); _autoMixActive = false; BtnCancelMix.Visibility = Visibility.Collapsed; TxtXfInfo.Text = "Auto-Mix anulat"; }

        // ---------------- DECK FLAGS ----------------
        private void BtnP1Rnd_Click(object sender, RoutedEventArgs e) { _settings.P1Random = !_settings.P1Random; UpdateDeckFlagUi(); SaveSettings(); }
        private void BtnP1Rep_Click(object sender, RoutedEventArgs e) { _settings.P1RepeatList = !_settings.P1RepeatList; UpdateDeckFlagUi(); SaveSettings(); }
        private void BtnP1Rep1_Click(object sender, RoutedEventArgs e) { _settings.P1RepeatOne = !_settings.P1RepeatOne; UpdateDeckFlagUi(); SaveSettings(); }
        private void BtnP1StopAfter_Click(object sender, RoutedEventArgs e) { _p1StopAfter = !_p1StopAfter; UpdateDeckFlagUi(); }
        private void BtnTarget1_Click(object sender, RoutedEventArgs e) { _settings.TargetDeck = 1; UpdateDeckFlagUi(); SaveSettings(); }
        private void BtnP2Rnd_Click(object sender, RoutedEventArgs e) { _settings.P2Random = !_settings.P2Random; UpdateDeckFlagUi(); SaveSettings(); }
        private void BtnP2Rep_Click(object sender, RoutedEventArgs e) { _settings.P2RepeatList = !_settings.P2RepeatList; UpdateDeckFlagUi(); SaveSettings(); }
        private void BtnP2Rep1_Click(object sender, RoutedEventArgs e) { _settings.P2RepeatOne = !_settings.P2RepeatOne; UpdateDeckFlagUi(); SaveSettings(); }
        private void BtnP2StopAfter_Click(object sender, RoutedEventArgs e) { _p2StopAfter = !_p2StopAfter; UpdateDeckFlagUi(); }
        private void BtnTarget2_Click(object sender, RoutedEventArgs e) { _settings.TargetDeck = 2; UpdateDeckFlagUi(); SaveSettings(); }

        private void UpdateDeckFlagUi()
        {
            var cyan = (Brush)FindResource("AccentCyan"); var orange = (Brush)FindResource("AccentOrange");
            var emerald = (Brush)FindResource("AccentEmerald"); var amber = (Brush)FindResource("AccentAmber"); var muted = (Brush)FindResource("TextMuted");
            BtnP1Rnd.Foreground = _settings.P1Random ? cyan : muted; BtnP1Rep.Foreground = _settings.P1RepeatList ? emerald : muted;
            BtnP1Rep1.Foreground = _settings.P1RepeatOne ? amber : muted; BtnP1StopAfter.Foreground = _p1StopAfter ? orange : muted;
            BtnTarget1.BorderBrush = _settings.TargetDeck == 1 ? cyan : (Brush)FindResource("BorderStrong");
            BtnP2Rnd.Foreground = _settings.P2Random ? orange : muted; BtnP2Rep.Foreground = _settings.P2RepeatList ? emerald : muted;
            BtnP2Rep1.Foreground = _settings.P2RepeatOne ? amber : muted; BtnP2StopAfter.Foreground = _p2StopAfter ? orange : muted;
            BtnTarget2.BorderBrush = _settings.TargetDeck == 2 ? orange : (Brush)FindResource("BorderStrong");
        }

        // ---------------- DECK TRANSPORT ----------------
        private TrackItem PickNextTrack(int deck, bool isAuto)
        {
            if (isAuto && ((deck == 1 && _p1StopAfter) || (deck == 2 && _p2StopAfter))) { if (deck == 1) _p1StopAfter = false; else _p2StopAfter = false; UpdateDeckFlagUi(); return null; }
            while (_settings.PriorityQueuePaths.Count > 0)
            {
                string qPath = _settings.PriorityQueuePaths[0]; _settings.PriorityQueuePaths.RemoveAt(0);
                var found = _allTracks.FirstOrDefault(t => string.Equals(t.FilePath, qPath, StringComparison.OrdinalIgnoreCase));
                UpdateTabCounts(); if (_activeTab == "queue" || _activeTab == "all") RefreshPlaylistView(); SaveSettings();
                if (found != null) return found;
            }
            var pool = _activeTab == "fav" ? _allTracks.Where(t => t.IsFavorite).ToList() : _allTracks;
            if (pool.Count == 0) return null;
            bool rnd = deck == 1 ? _settings.P1Random : _settings.P2Random;
            bool rep = deck == 1 ? _settings.P1RepeatList : _settings.P2RepeatList;
            int idx = pool.FindIndex(t => t.FilePath == (deck == 1 ? _p1 : _p2).CurrentFile);
            if (rnd) { if (pool.Count == 1) return pool[0]; int r = _rng.Next(pool.Count); if (r == idx) r = (r + 1) % pool.Count; return pool[r]; }
            if (idx < 0) return pool[0];
            if (idx + 1 < pool.Count) return pool[idx + 1];
            return (rep || !isAuto) ? pool[0] : null;
        }

        private void OnDeckEnded(int deck)
        {
            var player = deck == 1 ? _p1 : _p2;
            if ((deck == 1 ? _settings.P1RepeatOne : _settings.P2RepeatOne) && !string.IsNullOrEmpty(player.CurrentFile)) { player.Seek(0); player.Play(); return; }
            if (!_autoMixActive) { var next = PickNextTrack(deck, true); if (next != null) LoadTrackOnDeck(deck, next, true); else { player.Stop(); UpdateRowStates(); UpdateNowPlaying(); } }
        }

        private void LoadTrackOnDeck(int deck, TrackItem item, bool autoPlay)
        {
            if (item == null || !File.Exists(item.FilePath)) return;
            var player = deck == 1 ? _p1 : _p2;
            ApplyDeckPitch(deck, 0);
            if (deck == 1) { _p1LoopActive = false; _p1LoopIn = _p1LoopOut = null; } else { _p2LoopActive = false; _p2LoopIn = _p2LoopOut = null; }

            player.SetDeviceTarget(GetEffectiveDeckDevice(deck == 1 ? _settings.P1DeviceId : _settings.P2DeviceId), _settings.MasterDeviceId);
            player.Load(item.FilePath, _settings.MasterDeviceId, autoPlay);
            if (autoPlay) ApplyFadeIn(deck);

            string lowerKey = item.Title.ToLowerInvariant();
            if (_settings.TrackEqPresets.TryGetValue(lowerKey, out var savedEq) && savedEq != null && savedEq.Length == 10)
            { for (int i = 0; i < 10; i++) _eqSliders[i].Value = savedEq[i]; TxtEqSong.Text = $"🎵 {item.Title}"; }
            else TxtEqSong.Text = "Master EQ";
            player.UpdateEq(_settings.EqBands, _settings.EqEnabled);

            if (deck == 1) TxtP1Title.Text = item.Title; else TxtP2Title.Text = item.Title;
            RefreshHotCuesUi(deck); RefreshLoopUi(deck);

            string pathKey = item.FilePath.ToLowerInvariant();
            if (_settings.TrackBpmCache.TryGetValue(pathKey, out double cachedBpm))
            { item.Bpm = cachedBpm; if (deck == 1) _p1BaseBpm = cachedBpm; else _p2BaseBpm = cachedBpm; UpdateDeckBpmLabel(deck); }
            else
            {
                if (deck == 1) _p1BaseBpm = null; else _p2BaseBpm = null; UpdateDeckBpmLabel(deck);
                string fp = item.FilePath;
                BpmDetector.DetectAsync(fp).ContinueWith(t => { if (t.Result.HasValue) Dispatcher.Invoke(() => { _settings.TrackBpmCache[fp.ToLowerInvariant()] = t.Result.Value; item.Bpm = t.Result.Value; if ((deck == 1 ? _p1.CurrentFile : _p2.CurrentFile) == fp) { if (deck == 1) _p1BaseBpm = t.Result.Value; else _p2BaseBpm = t.Result.Value; UpdateDeckBpmLabel(deck); } }); });
            }

            if (autoPlay) RecordHistory(item.Title, $"P{deck}", item.FilePath);
            UpdateRowStates();
            if (_activeTab == "all" || _activeTab == "fav") CenterItemInListBox(LstPlaylist, item);
            UpdateNowPlaying();
        }

        private void RecordHistory(string title, string source, string path)
        {
            _settings.History.Insert(0, new HistoryEntry { Time = DateTime.Now.ToString("HH:mm"), Source = source, Title = title, FilePath = path });
            if (_settings.History.Count > 200) _settings.History.RemoveRange(200, _settings.History.Count - 200);
            UpdateTabCounts(); if (_activeTab == "history") RefreshPlaylistView();
        }

        private void StepDeck(int deck, int dir)
        {
            if (_allTracks.Count == 0) return;
            if (dir > 0) { var next = PickNextTrack(deck, false); if (next != null) LoadTrackOnDeck(deck, next, true); return; }
            int idx = _allTracks.FindIndex(t => t.FilePath == (deck == 1 ? _p1 : _p2).CurrentFile);
            LoadTrackOnDeck(deck, _allTracks[idx > 0 ? idx - 1 : _allTracks.Count - 1], true);
        }
        private void ToggleDeckPlay(int deck)
        {
            var player = deck == 1 ? _p1 : _p2;
            if (string.IsNullOrEmpty(player.CurrentFile)) { var first = PickNextTrack(deck, false); if (first != null) LoadTrackOnDeck(deck, first, true); return; }
            if (player.IsPlaying) player.Pause(); else { ApplyFadeIn(deck); player.Play(); }
            UpdateNowPlaying();
        }

        private void BtnP1Play_Click(object sender, RoutedEventArgs e) => ToggleDeckPlay(1);
        private void BtnP1Stop_Click(object sender, RoutedEventArgs e) { _p1FadeTimer?.Stop(); _p1.Stop(); UpdateNowPlaying(); }
        private void BtnP1Prev_Click(object sender, RoutedEventArgs e) => StepDeck(1, -1);
        private void BtnP1Next_Click(object sender, RoutedEventArgs e) => StepDeck(1, 1);
        private void SldP1Seek_MouseUp(object sender, MouseButtonEventArgs e) => _p1.Seek(SldP1Seek.Value / 1000.0);
        private void BtnP2Play_Click(object sender, RoutedEventArgs e) => ToggleDeckPlay(2);
        private void BtnP2Stop_Click(object sender, RoutedEventArgs e) { _p2FadeTimer?.Stop(); _p2.Stop(); UpdateNowPlaying(); }
        private void BtnP2Prev_Click(object sender, RoutedEventArgs e) => StepDeck(2, -1);
        private void BtnP2Next_Click(object sender, RoutedEventArgs e) => StepDeck(2, 1);
        private void SldP2Seek_MouseUp(object sender, MouseButtonEventArgs e) => _p2.Seek(SldP2Seek.Value / 1000.0);

        // ---------------- P3 JINGLES + ATTACHED PLAYLIST ----------------
        private void BtnP3Add_Click(object sender, RoutedEventArgs e) { var dlg = new OpenFileDialog { Multiselect = true, Filter = "Fișiere Audio|*.mp3;*.wav;*.flac;*.ogg;*.m4a;*.aac;*.wma" }; if (dlg.ShowDialog() == true) AddJinglePaths(dlg.FileNames, true); }
        private void BtnP3AddFolder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog { Title = "Selectează dosarul cu jingle-uri P3" };
            if (dlg.ShowDialog() == true) { try { AddJinglePaths(Directory.EnumerateFiles(dlg.FolderName, "*.*", SearchOption.AllDirectories).Where(f => AudioExts.Contains(Path.GetExtension(f))), true); } catch { } }
        }
        private void BtnP3Save_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog { Filter = "M3U8 Playlist|*.m3u8|JSON Playlist|*.json", FileName = $"Jingles_DJ_GOP_{DateTime.Now:yyyy-MM-dd}.m3u8" };
            if (dlg.ShowDialog() != true) return;
            try
            {
                if (dlg.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(_jingles.Select(j => j.FilePath).ToList(), new JsonSerializerOptions { WriteIndented = true }));
                else { var lines = new List<string> { "#EXTM3U" }; lines.AddRange(_jingles.Select(j => j.FilePath)); File.WriteAllLines(dlg.FileName, lines); }
                SetStatus($"💾 Lista Jingles salvată ({_jingles.Count}).");
            }
            catch { }
        }
        private void AddJinglePaths(IEnumerable<string> paths, bool shouldSave)
        {
            if (paths == null) return;
            var existing = new HashSet<string>(_jingles.Select(j => j.FilePath), StringComparer.OrdinalIgnoreCase);
            foreach (var p in paths.ToList())
            {
                if (string.IsNullOrWhiteSpace(p) || !File.Exists(p) || existing.Contains(p)) continue;
                existing.Add(p);
                _jingles.Add(new TrackItem { FilePath = p, Title = Path.GetFileNameWithoutExtension(p), Extension = Path.GetExtension(p).TrimStart('.').ToUpperInvariant() });
            }
            RefreshJinglesView(); UpdateTabCounts();
            if (_activeTab == "jingles") RefreshPlaylistView();
            if (shouldSave) SaveSettings();
        }
        private void RefreshJinglesView()
        {
            _visibleJingles.Clear();
            for (int i = 0; i < _jingles.Count; i++) { _jingles[i].DisplayIndex = $"J{i + 1:00}"; _visibleJingles.Add(_jingles[i]); }
            UpdateJingleRowStates();
        }
        private void UpdateJingleRowStates()
        {
            foreach (var j in _jingles)
            {
                j.RowState = (_p3.IsPlaying && j.FilePath == _p3.CurrentFile) ? "CUE" : "";
                int qp = _settings.JingleQueuePaths.FindIndex(p => string.Equals(p, j.FilePath, StringComparison.OrdinalIgnoreCase));
                j.QueueBadge = qp >= 0 ? $"#{qp + 1}" : "⏭+";
                if (!_p3.IsPlaying || j.FilePath != _p3.CurrentFile) j.PulseOpacity = 0;
            }
        }
        private void BtnP3ToggleList_Click(object sender, RoutedEventArgs e)
        {
            _settings.JingleListExpanded = !_settings.JingleListExpanded;
            ApplyJingleListVisibility(); SaveSettings();
        }
        private void ApplyJingleListVisibility()
        {
            P3ListWrap.Visibility = _settings.JingleListExpanded ? Visibility.Visible : Visibility.Collapsed;
            BtnP3ToggleList.Content = _settings.JingleListExpanded ? "▲ Listă" : "▼ Listă";
        }
        private void BtnP3Clear_Click(object sender, RoutedEventArgs e) { _p3.Stop(); _jingles.Clear(); _settings.JingleQueuePaths.Clear(); _jingleIndex = -1; TxtP3Title.Text = "Pregătit"; RefreshJinglesView(); UpdateTabCounts(); if (_activeTab == "jingles") RefreshPlaylistView(); SaveSettings(); }
        private void PlayNextJingle()
        {
            while (_settings.JingleQueuePaths.Count > 0)
            {
                string qp = _settings.JingleQueuePaths[0]; _settings.JingleQueuePaths.RemoveAt(0);
                var found = _jingles.FirstOrDefault(j => string.Equals(j.FilePath, qp, StringComparison.OrdinalIgnoreCase));
                UpdateJingleRowStates(); SaveSettings();
                if (found != null) { PlayJingleItem(found); return; }
            }
            if (_jingles.Count == 0) return;
            if (_settings.JingleRandom && _jingles.Count > 1) { int r = _rng.Next(_jingles.Count); if (r == _jingleIndex) r = (r + 1) % _jingles.Count; _jingleIndex = r; }
            else _jingleIndex = (_jingleIndex + 1) % _jingles.Count;
            PlayJingleItem(_jingles[_jingleIndex]);
        }
        private void PlayJingleItem(TrackItem j)
        {
            if (j == null || !File.Exists(j.FilePath)) return;
            _jingleIndex = _jingles.IndexOf(j);
            _p3.SetDevice(_settings.P3DeviceId, _settings.MasterDeviceId);
            _p3.Load(j.FilePath, _settings.MasterDeviceId, true);
            _p3.UpdateEq(_settings.EqBands, _settings.EqEnabled);
            TxtP3Title.Text = $"⚡ {j.Title}";
            RecordHistory(j.Title, "P3", j.FilePath);
            UpdateCrossfaderAndDucking();
            UpdateJingleRowStates();
            CenterItemInListBox(LstP3Jingles, j);
            if (_activeTab == "jingles") CenterItemInListBox(LstPlaylist, j);
            UpdateNowPlaying();
        }
        private void BtnP3Play_Click(object sender, RoutedEventArgs e) => PlayNextJingle();
        private void BtnP3Stop_Click(object sender, RoutedEventArgs e) { _p3.Stop(); TxtP3Title.Text = "Oprit"; UpdateCrossfaderAndDucking(); UpdateJingleRowStates(); UpdateNowPlaying(); }
        private void BtnP3Auto_Click(object sender, RoutedEventArgs e) { _settings.JingleAutoEnabled = !_settings.JingleAutoEnabled; BtnP3Auto.Content = _settings.JingleAutoEnabled ? "⏱ Auto: ON" : "⏱ Auto: OFF"; BtnP3Auto.Foreground = _settings.JingleAutoEnabled ? (Brush)FindResource("AccentOrange") : (Brush)FindResource("TextMain"); SaveSettings(); }
        private void TxtP3Interval_TextChanged(object sender, TextChangedEventArgs e) { if (!_isInitializing && int.TryParse(TxtP3Interval.Text, out int v)) { _settings.JingleIntervalMin = Math.Clamp(v, 1, 60); _jingleRemainingSec = _settings.JingleIntervalMin * 60; TxtP3Countdown.Text = FmtMmSs(TimeSpan.FromSeconds(_jingleRemainingSec)); SaveSettings(); } }
        private void BtnP3Order_Click(object sender, RoutedEventArgs e) { _settings.JingleRandom = !_settings.JingleRandom; BtnP3Order.Content = _settings.JingleRandom ? "🔀Rnd" : "🔁Ord"; SaveSettings(); }
        private void BtnP3Duck_Click(object sender, RoutedEventArgs e) { _settings.JingleDuckEnabled = !_settings.JingleDuckEnabled; BtnP3Duck.Foreground = _settings.JingleDuckEnabled ? (Brush)FindResource("AccentCyan") : (Brush)FindResource("TextMuted"); UpdateCrossfaderAndDucking(); SaveSettings(); }
        private void LstP3Jingles_MouseDoubleClick(object sender, MouseButtonEventArgs e) { if (LstP3Jingles.SelectedItem is TrackItem j) PlayJingleItem(j); }
        private void BtnJinglePlayRow_Click(object sender, RoutedEventArgs e) { if ((sender as Button)?.Tag is TrackItem j) PlayJingleItem(j); }
        private void BtnJingleQueue_Click(object sender, RoutedEventArgs e) { if ((sender as Button)?.Tag is TrackItem j) { _settings.JingleQueuePaths.Add(j.FilePath); UpdateJingleRowStates(); SaveSettings(); SetStatus($"⏭ Jingle în Urmează: {j.Title}"); } }
        private void BtnJingleDelRow_Click(object sender, RoutedEventArgs e) { if ((sender as Button)?.Tag is TrackItem j) { _jingles.Remove(j); _settings.JingleQueuePaths.RemoveAll(p => string.Equals(p, j.FilePath, StringComparison.OrdinalIgnoreCase)); RefreshJinglesView(); UpdateTabCounts(); if (_activeTab == "jingles") RefreshPlaylistView(); SaveSettings(); } }

        // ---------------- EQUALIZER ----------------
        private void BuildEqUi()
        {
            EqPresetsGrid.Children.Clear();
            for (int s = 0; s < 5; s++)
            {
                var slot = _settings.EqSlots[s];
                var g = new Grid { Margin = new Thickness(1) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var btnLoad = new Button { Style = (Style)FindResource("PillBtn"), Content = slot.Name, FontSize = 8, Padding = new Thickness(2) };
                btnLoad.Click += (sender, e) => { for (int b = 0; b < 10; b++) _eqSliders[b].Value = slot.Bands[b]; ApplyEqToDecks(); };
                var btnSave = new Button { Style = (Style)FindResource("PillBtn"), Content = "💾", FontSize = 8, Padding = new Thickness(2), Foreground = (Brush)FindResource("AccentAmber") };
                btnSave.Click += (sender, e) => { Array.Copy(_settings.EqBands, slot.Bands, 10); SaveSettings(); SetStatus($"💾 EQ salvat în {slot.Name}"); };
                Grid.SetColumn(btnSave, 1); g.Children.Add(btnLoad); g.Children.Add(btnSave);
                EqPresetsGrid.Children.Add(g);
            }

            EqGrid.Children.Clear();
            for (int i = 0; i < 10; i++)
            {
                int idx = i;
                var cell = new Border { Background = (Brush)FindResource("BgDeep"), BorderBrush = (Brush)FindResource("BorderStrong"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Margin = new Thickness(1) };
                var root = new Grid();
                var meter = new EqBandMeter { IsHitTestVisible = false, Opacity = 0.60 };
                _eqMeters[idx] = meter; root.Children.Add(meter);

                var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                var lblDb = new TextBlock { Text = "0", FontFamily = new FontFamily("Consolas"), FontSize = 7, Foreground = Brushes.LightSkyBlue, HorizontalAlignment = HorizontalAlignment.Center };
                var sld = new Slider { Orientation = Orientation.Vertical, Minimum = -12, Maximum = 12, Value = _settings.EqBands[idx], Height = 60, HorizontalAlignment = HorizontalAlignment.Center };
                var btnP = new Button { Content = "+", FontSize = 8, Padding = new Thickness(0), Height = 12, Width = 20, Background = Brushes.Transparent, Foreground = Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
                var btnM = new Button { Content = "-", FontSize = 8, Padding = new Thickness(0), Height = 12, Width = 20, Background = Brushes.Transparent, Foreground = Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
                btnP.Click += (s, e) => sld.Value = Math.Min(12, sld.Value + 1);
                btnM.Click += (s, e) => sld.Value = Math.Max(-12, sld.Value - 1);
                sld.ValueChanged += (s, e) => { int val = (int)Math.Round(e.NewValue); _settings.EqBands[idx] = val; lblDb.Text = val > 0 ? $"+{val}" : val.ToString(); ApplyEqToDecks(); };
                var lblFreq = new TextBlock { Text = EqualizerSampleProvider.Labels[idx], FontFamily = new FontFamily("Consolas"), FontSize = 7, Foreground = Brushes.LightGray, HorizontalAlignment = HorizontalAlignment.Center };
                _eqSliders[idx] = sld;
                sp.Children.Add(btnP); sp.Children.Add(lblDb); sp.Children.Add(sld); sp.Children.Add(lblFreq); sp.Children.Add(btnM);
                root.Children.Add(sp); cell.Child = root; EqGrid.Children.Add(cell);
            }
            UpdateEqButtonUi();
        }
        private void BtnEqPower_Click(object sender, RoutedEventArgs e) { _settings.EqEnabled = !_settings.EqEnabled; UpdateEqButtonUi(); ApplyEqToDecks(); SaveSettings(); }
        private void BtnEqFlat_Click(object sender, RoutedEventArgs e) { for (int i = 0; i < 10; i++) _eqSliders[i].Value = 0; ApplyEqToDecks(); SaveSettings(); }
        private void BtnEqSaveSong_Click(object sender, RoutedEventArgs e)
        {
            string fp = _p1.IsPlaying ? _p1.CurrentFile : (_p2.IsPlaying ? _p2.CurrentFile : _p1.CurrentFile);
            if (string.IsNullOrEmpty(fp)) return;
            string name = Path.GetFileNameWithoutExtension(fp);
            _settings.TrackEqPresets[name.ToLowerInvariant()] = (float[])_settings.EqBands.Clone();
            TxtEqSong.Text = $"🎵 {name}"; SaveSettings(); SetStatus($"💾 EQ salvat pentru: {name}");
        }
        private void UpdateEqButtonUi() { BtnEqPower.Content = _settings.EqEnabled ? "⏻ EQ: ON" : "⏻ EQ: OFF"; BtnEqPower.Foreground = _settings.EqEnabled ? (Brush)FindResource("AccentCyan") : (Brush)FindResource("TextMain"); }
        private void ApplyEqToDecks() { _p1.UpdateEq(_settings.EqBands, _settings.EqEnabled); _p2.UpdateEq(_settings.EqBands, _settings.EqEnabled); _p3.UpdateEq(_settings.EqBands, _settings.EqEnabled); }

        // ---------------- PADS (24) ----------------
        private void BuildPadsUi()
        {
            PadsGrid.Children.Clear(); _pads.Clear();
            for (int i = 0; i < 24; i++)
            {
                int idx = i; string key = i < 8 ? $"F{i + 1}" : $"P{i + 1:00}";
                var pad = new PadItem { Index = idx, KeyLabel = key, Label = _settings.PadLabels.TryGetValue(idx, out var lbl) ? lbl : DefaultPadLabels[idx], FilePath = _settings.PadPaths.TryGetValue(idx, out var pth) ? pth : "" };
                _pads.Add(pad);
                var btn = new Button { Style = (Style)FindResource("PillBtn"), Margin = new Thickness(1.5), Height = 26, FontSize = 9, Content = $"{key} · {pad.Label}", BorderBrush = pad.HasAudio ? (Brush)FindResource("AccentEmerald") : (Brush)FindResource("BorderStrong"), ToolTip = "Click: Redă | Click dreapta: Încarcă audio" };
                btn.Click += (s, e) => TriggerPad(pad);
                btn.MouseRightButtonUp += (s, e) =>
                {
                    var dlg = new OpenFileDialog { Filter = "Fișiere Audio|*.mp3;*.wav;*.flac;*.ogg;*.m4a;*.aac;*.wma" };
                    if (dlg.ShowDialog() == true)
                    {
                        pad.FilePath = dlg.FileName; pad.Label = Path.GetFileNameWithoutExtension(dlg.FileName);
                        if (pad.Label.Length > 13) pad.Label = pad.Label.Substring(0, 13) + "…";
                        _settings.PadPaths[idx] = pad.FilePath; _settings.PadLabels[idx] = pad.Label;
                        btn.Content = $"{key} · {pad.Label}"; btn.BorderBrush = (Brush)FindResource("AccentEmerald"); SaveSettings();
                    }
                };
                PadsGrid.Children.Add(btn);
            }
        }
        private void TriggerPad(PadItem pad)
        {
            if (string.IsNullOrEmpty(pad.FilePath) || !File.Exists(pad.FilePath)) { SetStatus($"Pad {pad.KeyLabel} gol. Click dreapta pentru a alege un sunet."); return; }
            var p = new NativeDeckPlayer(_spectrum); p.SetDevice(_settings.PadsDeviceId, _settings.MasterDeviceId); p.SetVolume(_settings.PadsVolume);
            p.TrackEnded += () => Dispatcher.Invoke(() => { _activePads.Remove(p); p.Dispose(); });
            p.Load(pad.FilePath, _settings.MasterDeviceId, true); _activePads.Add(p);
        }
        private void BtnStopPads_Click(object sender, RoutedEventArgs e) => StopAllPads();
        private void StopAllPads() { foreach (var p in _activePads.ToList()) p.Dispose(); _activePads.Clear(); }

        // ---------------- MICROFOANE & LINE-IN / AUX (10 NORMAL, 25+ RESIZED) ----------------
        private void RefreshCaptureDevicesUi()
        {
            _captureCtrl.Dispose(); _captureChannels.Clear(); CaptureChannelsPanel.Children.Clear();
            var devices = NativeAudioDeviceManager.GetCaptureDevices(_settings.ShowAllCaptureDevices).Take(25).ToList();
            if (devices.Count == 0) { CaptureChannelsPanel.Children.Add(new TextBlock { Text = "Nu s-au găsit microfoane/Line-In. Bifează 'Arată și dezactivate' sau apasă '⚙️ Sunet Windows'.", Foreground = Brushes.SlateGray, FontSize = 9, Margin = new Thickness(4) }); return; }

            var monitorChoices = new List<AudioDeviceItem> { new AudioDeviceItem { Id = "", Name = "Monitor: OPRIT" } };
            monitorChoices.AddRange(_outputDevices.Where(d => !string.IsNullOrEmpty(d.Id)));

            foreach (var ch in devices)
            {
                _captureChannels.Add(ch);
                if (ch.IsActive) _captureCtrl.SyncChannel(ch);

                var card = new Border { Background = (Brush)FindResource("BgDeep"), BorderBrush = !ch.IsActive ? Brushes.DimGray : (ch.IsLineIn ? (Brush)FindResource("AccentEmerald") : (Brush)FindResource("AccentRose")), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(0, 0, 0, 2), Opacity = ch.IsActive ? 1.0 : 0.65 };
                var wp = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                wp.Children.Add(new TextBlock { Text = ch.IsLineIn ? "🔌 LINE" : "🎙️ MIC", Foreground = ch.IsLineIn ? (Brush)FindResource("AccentEmerald") : (Brush)FindResource("AccentRose"), FontWeight = FontWeights.Bold, FontSize = 8, Width = 40, VerticalAlignment = VerticalAlignment.Center });
                wp.Children.Add(new TextBlock { Text = ch.IsActive ? ch.Name : $"[{ch.StateLabel}] {ch.Name}", FontSize = 9, Width = 160, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = ch.Name, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });

                if (ch.IsActive)
                {
                    var btnOn = new Button { Style = (Style)FindResource("PillBtn"), Content = ch.OnOffText, FontSize = 8, Padding = new Thickness(4, 0, 4, 0), Width = 58, Foreground = ch.IsOn ? (Brush)FindResource("AccentEmerald") : (Brush)FindResource("TextMuted"), Margin = new Thickness(0, 0, 2, 0) };
                    btnOn.Click += (s, e) => { ch.IsOn = !ch.IsOn; btnOn.Content = ch.OnOffText; btnOn.Foreground = ch.IsOn ? (Brush)FindResource("AccentEmerald") : (Brush)FindResource("TextMuted"); _captureCtrl.SyncChannel(ch); };

                    var btnPtt = new Button { Style = (Style)FindResource("PillBtn"), Content = "🗣️ PTT", FontSize = 8, Padding = new Thickness(4, 0, 4, 0), Width = 46, Margin = new Thickness(0, 0, 2, 0) };
                    btnPtt.PreviewMouseLeftButtonDown += (s, e) => { ch.IsPttHeld = true; btnPtt.Foreground = (Brush)FindResource("AccentRose"); _captureCtrl.SyncChannel(ch); UpdateCrossfaderAndDucking(); };
                    void rel() { if (!ch.IsPttHeld) return; ch.IsPttHeld = false; btnPtt.Foreground = (Brush)FindResource("TextMain"); _captureCtrl.SyncChannel(ch); UpdateCrossfaderAndDucking(); }
                    btnPtt.PreviewMouseLeftButtonUp += (s, e) => rel();
                    btnPtt.MouseLeave += (s, e) => rel();

                    var cmbDuck = new ComboBox { Width = 48, FontSize = 8, Margin = new Thickness(0, 0, 3, 0) };
                    foreach (int pct in new[] { 10, 15, 20, 25 }) cmbDuck.Items.Add($"{pct}%");
                    cmbDuck.SelectedItem = "20%";
                    cmbDuck.SelectionChanged += (s, e) => { if (cmbDuck.SelectedItem is string str && int.TryParse(str.TrimEnd('%'), out int v)) { ch.DuckPercent = v; UpdateCrossfaderAndDucking(); } };

                    var volLbl = new TextBlock { Text = ch.VolumePercentText, FontFamily = new FontFamily("Consolas"), FontSize = 8, Width = 26, VerticalAlignment = VerticalAlignment.Center };
                    var sldVol = new Slider { Minimum = 0, Maximum = 100, Value = ch.Volume * 100, Width = 54, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 2, 0) };
                    sldVol.ValueChanged += (s, e) => { ch.Volume = (float)(e.NewValue / 100.0); volLbl.Text = ch.VolumePercentText; _captureCtrl.SyncChannel(ch); };

                    var vu = new ProgressBar { Width = 34, Height = 6, Minimum = 0, Maximum = 100, Foreground = (Brush)FindResource("AccentEmerald"), Background = Brushes.Black, Tag = ch.DeviceId, Margin = new Thickness(2, 0, 2, 0) };
                    var cmbMon = new ComboBox { Width = 108, FontSize = 8, ItemsSource = monitorChoices, SelectedIndex = 0 };
                    cmbMon.SelectionChanged += (s, e) => { ch.MonitorDeviceId = (cmbMon.SelectedItem as AudioDeviceItem)?.Id ?? ""; _captureCtrl.RestartMonitor(ch); };

                    wp.Children.Add(btnOn); wp.Children.Add(btnPtt); wp.Children.Add(cmbDuck); wp.Children.Add(sldVol); wp.Children.Add(volLbl);
                    if (!ch.IsLineIn)
                    {
                        var boostLbl = new TextBlock { Text = "+0dB", FontFamily = new FontFamily("Consolas"), FontSize = 8, Foreground = (Brush)FindResource("AccentAmber"), Width = 24, VerticalAlignment = VerticalAlignment.Center };
                        var sldBoost = new Slider { Minimum = 0, Maximum = 20, Value = 0, Width = 38, VerticalAlignment = VerticalAlignment.Center };
                        sldBoost.ValueChanged += (s, e) => { ch.BoostDb = (float)e.NewValue; boostLbl.Text = $"+{Math.Round(e.NewValue)}dB"; _captureCtrl.SyncChannel(ch); };
                        wp.Children.Add(sldBoost); wp.Children.Add(boostLbl);
                    }
                    wp.Children.Add(vu); wp.Children.Add(cmbMon);
                    card.Tag = vu;
                }
                else wp.Children.Add(new TextBlock { Text = "Inactiv în Windows — conectează mufa sau activează din '⚙️ Sunet Windows'", Foreground = Brushes.Goldenrod, FontSize = 8, VerticalAlignment = VerticalAlignment.Center });

                card.Child = wp; CaptureChannelsPanel.Children.Add(card);
            }
        }

        // ---------------- PLAYLIST ----------------
        private void TabAll_Click(object sender, RoutedEventArgs e) { _activeTab = "all"; UpdateTabCounts(); RefreshPlaylistView(); ApplyPlaylistBackground(); }
        private void TabFav_Click(object sender, RoutedEventArgs e) { _activeTab = "fav"; UpdateTabCounts(); RefreshPlaylistView(); ApplyPlaylistBackground(); }
        private void TabQueue_Click(object sender, RoutedEventArgs e) { _activeTab = "queue"; UpdateTabCounts(); RefreshPlaylistView(); ApplyPlaylistBackground(); }
        private void TabHistory_Click(object sender, RoutedEventArgs e) { _activeTab = "history"; UpdateTabCounts(); RefreshPlaylistView(); ApplyPlaylistBackground(); }
        private void TabJingles_Click(object sender, RoutedEventArgs e) { _activeTab = "jingles"; UpdateTabCounts(); RefreshPlaylistView(); ApplyPlaylistBackground(); }

        private void UpdateTabCounts()
        {
            TabAll.Content = $"Toate ({_allTracks.Count})";
            TabFav.Content = $"★ Fav ({_allTracks.Count(t => t.IsFavorite)})";
            TabQueue.Content = $"⏭ Urmează ({_settings.PriorityQueuePaths.Count})";
            TabHistory.Content = $"Istoric ({_settings.History.Count})";
            TabJingles.Content = $"Jingles ({_jingles.Count})";
            TxtP3Count.Text = $"({_jingles.Count})";
            var def = (Brush)FindResource("BorderStrong");
            TabAll.BorderBrush = _activeTab == "all" ? (Brush)FindResource("AccentCyan") : def;
            TabFav.BorderBrush = _activeTab == "fav" ? (Brush)FindResource("AccentAmber") : def;
            TabQueue.BorderBrush = _activeTab == "queue" ? (Brush)FindResource("AccentAmber") : def;
            TabHistory.BorderBrush = _activeTab == "history" ? (Brush)FindResource("AccentCyan") : def;
            TabJingles.BorderBrush = _activeTab == "jingles" ? (Brush)FindResource("AccentAmber") : def;
        }

        private void CmbSort_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (!_isInitializing && CmbSort.SelectedItem is ComboBoxItem ci) { _settings.SortBy = ci.Tag?.ToString() ?? "added"; RefreshPlaylistView(); SaveSettings(); } }
        private void BtnAddFiles_Click(object sender, RoutedEventArgs e) { var dlg = new OpenFileDialog { Multiselect = true, Filter = "Fișiere Audio|*.mp3;*.wav;*.flac;*.ogg;*.opus;*.m4a;*.aac;*.wma;*.webm;*.aiff;*.aif" }; if (dlg.ShowDialog() == true) AddTrackPaths(dlg.FileNames, true); }
        private void BtnAddFolder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog { Title = "Selectează dosarul cu muzică" };
            if (dlg.ShowDialog() == true) { try { AddTrackPaths(Directory.EnumerateFiles(dlg.FolderName, "*.*", SearchOption.AllDirectories).Where(f => AudioExts.Contains(Path.GetExtension(f))), true); } catch { } }
        }
        private void BtnImportPlaylist_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Filter = "Liste Redare|*.m3u8;*.m3u;*.pls;*.json;*.txt" };
            if (dlg.ShowDialog() != true) return;
            var paths = new List<string>();
            try
            {
                if (dlg.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) { var arr = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(dlg.FileName)); if (arr != null) paths.AddRange(arr); }
                else
                {
                    foreach (var raw in File.ReadAllLines(dlg.FileName))
                    {
                        var line = raw.Trim();
                        if (string.IsNullOrEmpty(line) || line.StartsWith("#") || line.StartsWith("[")) continue;
                        if (line.StartsWith("File", StringComparison.OrdinalIgnoreCase) && line.Contains("=")) line = line.Substring(line.IndexOf('=') + 1).Trim();
                        else if (line.StartsWith("Title", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Length", StringComparison.OrdinalIgnoreCase)) continue;
                        paths.Add(line);
                    }
                }
            }
            catch { }
            AddTrackPaths(paths, true);
        }
        private void BtnSavePlaylist_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog { Filter = "M3U8 Playlist|*.m3u8|JSON Playlist|*.json", FileName = $"Playlist_DJ_GOP_{DateTime.Now:yyyy-MM-dd}.m3u8" };
            if (dlg.ShowDialog() != true) return;
            try
            {
                if (dlg.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(_allTracks.Select(t => t.FilePath).ToList(), new JsonSerializerOptions { WriteIndented = true }));
                else { var lines = new List<string> { "#EXTM3U" }; lines.AddRange(_allTracks.Select(t => t.FilePath)); File.WriteAllLines(dlg.FileName, lines); }
                SetStatus($"💾 Playlist salvat ({_allTracks.Count} piese).");
            }
            catch { }
        }

        private void AddTrackPaths(IEnumerable<string> paths, bool shouldSave)
        {
            if (paths == null) return;
            var favSet = new HashSet<string>(_settings.FavoritePaths ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            var existing = new HashSet<string>(_allTracks.Select(t => t.FilePath), StringComparer.OrdinalIgnoreCase);
            int added = 0;
            foreach (var p in paths.ToList())
            {
                if (string.IsNullOrWhiteSpace(p) || !File.Exists(p) || !AudioExts.Contains(Path.GetExtension(p)) || existing.Contains(p)) continue;
                existing.Add(p);
                double? bpm = _settings.TrackBpmCache.TryGetValue(p.ToLowerInvariant(), out double b) ? b : null;
                _allTracks.Add(new TrackItem { FilePath = p, Title = Path.GetFileNameWithoutExtension(p), Extension = Path.GetExtension(p).TrimStart('.').ToUpperInvariant(), IsFavorite = favSet.Contains(p), Bpm = bpm });
                added++;
            }
            UpdateTabCounts(); RefreshPlaylistView();
            if (shouldSave) SaveSettings();
            if (added > 0 && shouldSave) SetStatus($"✅ Adăugate {added} piese.");
        }

        private void BtnClearPlaylist_Click(object sender, RoutedEventArgs e) { _allTracks.Clear(); _settings.PriorityQueuePaths.Clear(); UpdateTabCounts(); RefreshPlaylistView(); SaveSettings(); }
        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e) { BtnSearchClear.Visibility = string.IsNullOrEmpty(TxtSearch.Text) ? Visibility.Collapsed : Visibility.Visible; RefreshPlaylistView(); }
        private void BtnSearchClear_Click(object sender, RoutedEventArgs e) { TxtSearch.Text = ""; }

        private void RefreshPlaylistView()
        {
            string q = (TxtSearch?.Text ?? "").Trim();
            _visibleTracks.Clear();
            if (_activeTab == "queue")
            {
                for (int i = 0; i < _settings.PriorityQueuePaths.Count; i++)
                { var t = _allTracks.FirstOrDefault(x => string.Equals(x.FilePath, _settings.PriorityQueuePaths[i], StringComparison.OrdinalIgnoreCase)); if (t != null) { t.DisplayIndex = $"#{i + 1}"; _visibleTracks.Add(t); } }
                UpdateRowStates(); return;
            }
            if (_activeTab == "history")
            {
                foreach (var h in _settings.History) _visibleTracks.Add(new TrackItem { DisplayIndex = h.Time, Title = $"[{h.Source}] {h.Title}", FilePath = h.FilePath, Extension = "" });
                return;
            }
            IEnumerable<TrackItem> src = _activeTab == "jingles" ? _jingles : (_activeTab == "fav" ? _allTracks.Where(t => t.IsFavorite) : _allTracks);
            if (!string.IsNullOrEmpty(q)) src = src.Where(t => t.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            if (_settings.SortBy == "name_asc") src = src.OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase);
            else if (_settings.SortBy == "name_desc") src = src.OrderByDescending(t => t.Title, StringComparer.CurrentCultureIgnoreCase);
            else if (_settings.SortBy == "bpm_asc") src = src.OrderBy(t => t.Bpm ?? 9999);
            else if (_settings.SortBy == "bpm_desc") src = src.OrderByDescending(t => t.Bpm ?? 0);

            int idx = 1;
            foreach (var t in src) { t.DisplayIndex = idx.ToString("00"); _visibleTracks.Add(t); idx++; }
            UpdateRowStates();
        }

        private void UpdateRowStates()
        {
            var qList = _activeTab == "jingles" ? _settings.JingleQueuePaths : _settings.PriorityQueuePaths;
            var qMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < qList.Count; i++)
                if (!qMap.ContainsKey(qList[i])) qMap[qList[i]] = i + 1;

            foreach (var t in _visibleTracks)
            {
                string nextState = (!string.IsNullOrEmpty(_cueActivePath) && t.FilePath == _cueActivePath) ? "CUE"
                    : (t.FilePath == _p1.CurrentFile ? "P1" : (t.FilePath == _p2.CurrentFile ? "P2" : ""));
                if (t.RowState != nextState) t.RowState = nextState;
                string nextBadge = qMap.TryGetValue(t.FilePath ?? "", out int qp) ? $"#{qp}" : "⏭+";
                if (t.QueueBadge != nextBadge) t.QueueBadge = nextBadge;
                if (nextState == "" && t.PulseOpacity > 0) t.PulseOpacity = 0;
            }
        }

        private void StopCue() { _cuePlayer.Stop(); _cueActivePath = ""; UpdateRowStates(); }
        private void BtnRowCue_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not TrackItem t) return;
            if (_cuePlayer.IsPlaying && _cueActivePath == t.FilePath) { StopCue(); SetStatus("⏹ Pre-ascultare oprită."); return; }
            _cueActivePath = t.FilePath;
            _cuePlayer.SetDevice(_settings.PlaylistDeviceId, _settings.MasterDeviceId);
            _cuePlayer.SetVolume(_settings.PlaylistVolume);
            _cuePlayer.Load(t.FilePath, _settings.MasterDeviceId, true);
            UpdateRowStates(); SetStatus($"🎧 Pre-ascultare: {t.Title}");
        }
        private void BtnStopCue_Click(object sender, RoutedEventArgs e) => StopCue();

        private void BtnRowQueue_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not TrackItem t) return;
            if (_activeTab == "jingles") { _settings.JingleQueuePaths.Add(t.FilePath); UpdateJingleRowStates(); }
            else _settings.PriorityQueuePaths.Add(t.FilePath);
            UpdateTabCounts(); UpdateRowStates(); SaveSettings();
            SetStatus($"⏭ Adăugat în Urmează: {t.Title}");
        }
        private void LstPlaylist_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (LstPlaylist.SelectedItem is not TrackItem item) return;
            if (_activeTab == "jingles") PlayJingleItem(item);
            else LoadTrackOnDeck(_settings.TargetDeck == 2 ? 2 : 1, item, true);
        }
        private void BtnRowP1_Click(object sender, RoutedEventArgs e) { if ((sender as Button)?.Tag is TrackItem t) LoadTrackOnDeck(1, t, true); }
        private void BtnRowP2_Click(object sender, RoutedEventArgs e) { if ((sender as Button)?.Tag is TrackItem t) LoadTrackOnDeck(2, t, true); }
        private void BtnRowFav_Click(object sender, RoutedEventArgs e) { if ((sender as Button)?.Tag is TrackItem t) { t.IsFavorite = !t.IsFavorite; UpdateTabCounts(); if (_activeTab == "fav") RefreshPlaylistView(); SaveSettings(); } }
        private void BtnRowDel_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not TrackItem t) return;
            if (_activeTab == "jingles") { _jingles.Remove(t); RefreshJinglesView(); }
            else if (_activeTab == "queue") _settings.PriorityQueuePaths.Remove(t.FilePath);
            else { _allTracks.Remove(t); _settings.PriorityQueuePaths.RemoveAll(p => string.Equals(p, t.FilePath, StringComparison.OrdinalIgnoreCase)); }
            UpdateTabCounts(); RefreshPlaylistView(); SaveSettings();
        }

        // ---------------- UI TIMER (ORGAN, EQ, PULSES, LOOP, AUTO-MIX, P3 TIMER) ----------------
        private void UiTimer_Tick(object sender, EventArgs e)
        {
            TxtClock.Text = DateTime.Now.ToString("HH:mm:ss");
            bool anyPlaying = _p1.IsPlaying || _p2.IsPlaying || _p3.IsPlaying || _activePads.Any(p => p.IsPlaying);
            _spectrum.Update(anyPlaying);

            if (_settings.ShowLightOrgan)
            {
                MainLightOrgan.RenderFrame();
                TxtBass.Text = $"{Math.Round(_spectrum.Bass * 100)}%";
                TxtMid.Text = $"{Math.Round(_spectrum.Mid * 100)}%";
                TxtHigh.Text = $"{Math.Round(_spectrum.High * 100)}%";
            }
            if (_settings.ShowEqPanel)
                for (int b = 0; b < 10; b++) _eqMeters[b]?.SetValues(_spectrum.EqBands[b], _spectrum.EqPeaks[b], _settings.EqOrganMode);

            var cCyan = Color.FromRgb(34, 211, 238);
            var cOrange = Color.FromRgb(251, 146, 60);
            var cAmber = Color.FromRgb(251, 191, 36);

            UpdateDeckUi(1, _p1, CardP1, BtnP1Play, TxtP1Cur, TxtP1Rem, SldP1Seek, VuP1, cCyan);
            UpdateDeckUi(2, _p2, CardP2, BtnP2Play, TxtP2Cur, TxtP2Rem, SldP2Seek, VuP2, cOrange);

            // P3 Jingles pulse
            if (_p3.IsPlaying) ApplyPanelPulse(P3Panel, cAmber, _p3.VuPeak);
            else { P3Panel.BorderBrush = (Brush)FindResource("AccentAmber"); P3Panel.Background = (Brush)FindResource("BgPanel"); }

            // Auto-Mix pulse matching the active player color
            if (_p1.IsPlaying || _p2.IsPlaying)
            {
                bool useP1 = _p1.IsPlaying && (!_p2.IsPlaying || SldCrossfader.Value <= 50);
                ApplyPanelPulse(AutoMixPanel, useP1 ? cCyan : cOrange, useP1 ? _p1.VuPeak : _p2.VuPeak);
            }
            else { AutoMixPanel.BorderBrush = (Brush)FindResource("AccentPurple"); AutoMixPanel.Background = (Brush)FindResource("BgPanel"); }

            // Pulse active rows in Playlist & Jingles
            double p1Op = _p1.IsPlaying ? Math.Clamp(0.08 + _p1.VuPeak * 0.42, 0.08, 0.50) : 0;
            double p2Op = _p2.IsPlaying ? Math.Clamp(0.08 + _p2.VuPeak * 0.42, 0.08, 0.50) : 0;
            double p3Op = _p3.IsPlaying ? Math.Clamp(0.10 + _p3.VuPeak * 0.45, 0.10, 0.55) : 0;

            foreach (var t in _visibleTracks)
            {
                if (t.FilePath == _p1.CurrentFile && _p1.IsPlaying) { t.PulseBrush = PulseCyanBrush; t.PulseOpacity = p1Op; }
                else if (t.FilePath == _p2.CurrentFile && _p2.IsPlaying) { t.PulseBrush = PulseOrangeBrush; t.PulseOpacity = p2Op; }
                else if (t.FilePath == _p3.CurrentFile && _p3.IsPlaying) { t.PulseBrush = PulseAmberBrush; t.PulseOpacity = p3Op; }
                else if (t.PulseOpacity > 0) t.PulseOpacity = 0;
            }
            foreach (var j in _visibleJingles)
            {
                if (j.FilePath == _p3.CurrentFile && _p3.IsPlaying) { j.PulseBrush = PulseAmberBrush; j.PulseOpacity = p3Op; }
                else if (j.PulseOpacity > 0) j.PulseOpacity = 0;
            }

            foreach (Border card in CaptureChannelsPanel.Children.OfType<Border>())
                if (card.Tag is ProgressBar vu && vu.Tag is string devId) vu.Value = Math.Min(100, _captureCtrl.GetPeak(devId) * 100);

            _secTickCounter++;
            if (_secTickCounter >= 25)
            {
                _secTickCounter = 0;
                if (_settings.JingleAutoEnabled && _jingles.Count > 0 && !_p3.IsPlaying)
                {
                    _jingleRemainingSec = Math.Max(0, _jingleRemainingSec - 1);
                    TxtP3Countdown.Text = FmtMmSs(TimeSpan.FromSeconds(_jingleRemainingSec));
                    if (_jingleRemainingSec <= 0) { _jingleRemainingSec = _settings.JingleIntervalMin * 60; PlayNextJingle(); }
                }
                if (_sleepEndUtc.HasValue)
                {
                    var rem = _sleepEndUtc.Value - DateTime.UtcNow;
                    if (rem <= TimeSpan.Zero) { _sleepEndUtc = null; TxtSleepBadge.Text = ""; CmbSleep.SelectedIndex = 0; FadeOutDeck(1, 3.0); FadeOutDeck(2, 3.0); _p3.Stop(); }
                    else TxtSleepBadge.Text = FmtMmSs(rem);
                }
            }
        }

        private static void ApplyPanelPulse(Border card, Color accent, float pk)
        {
            byte alpha = (byte)Math.Clamp(120 + pk * 135, 120, 255);
            var bdCol = Color.FromArgb(alpha, accent.R, accent.G, accent.B);
            if (card.BorderBrush is SolidColorBrush bdBrush && !bdBrush.IsFrozen) bdBrush.Color = bdCol;
            else card.BorderBrush = new SolidColorBrush(bdCol);

            byte bgA = (byte)Math.Clamp(16 + pk * 30, 16, 46);
            var bgCol = Color.FromRgb(
                (byte)(17 + accent.R * bgA / 255),
                (byte)(22 + accent.G * bgA / 255),
                (byte)(39 + accent.B * bgA / 255));
            if (card.Background is SolidColorBrush bgBrush && !bgBrush.IsFrozen) bgBrush.Color = bgCol;
            else card.Background = new SolidColorBrush(bgCol);
        }

        private void UpdateDeckUi(int deck, NativeDeckPlayer p, Border card, Button playBtn, TextBlock curTxt, TextBlock remTxt, Slider seek, ProgressBar vu, Color accent)
        {
            playBtn.Content = p.IsPlaying ? "⏸ Pauză" : "▶ Play";
            var cur = p.CurrentTime; var tot = p.TotalTime; var rem = tot > cur ? tot - cur : TimeSpan.Zero;
            curTxt.Text = FmtMmSs(cur); remTxt.Text = $"-{FmtMmSs(rem)}";
            remTxt.Foreground = (p.IsPlaying && tot.TotalSeconds > 20 && rem.TotalSeconds <= 15) ? Brushes.OrangeRed : Brushes.SlateGray;
            if (tot.TotalSeconds > 0 && !seek.IsMouseCaptureWithin) seek.Value = (cur.TotalSeconds / tot.TotalSeconds) * 1000.0;
            float pk = p.VuPeak; vu.Value = Math.Min(100, pk * 100);

            if (p.IsPlaying)
            {
                bool lAct = deck == 1 ? _p1LoopActive : _p2LoopActive;
                var lIn = deck == 1 ? _p1LoopIn : _p2LoopIn;
                var lOut = deck == 1 ? _p1LoopOut : _p2LoopOut;
                if (lAct && lIn.HasValue && lOut.HasValue && cur.TotalSeconds >= lOut.Value) p.SeekSeconds(lIn.Value);
                ApplyPanelPulse(card, accent, pk);
                if (_settings.AutoMixSeconds > 0 && !_autoMixActive && tot.TotalSeconds > _settings.AutoMixSeconds + 2 && rem.TotalSeconds <= _settings.AutoMixSeconds)
                    StartAutoMix(deck);
            }
            else { card.BorderBrush = (Brush)FindResource("BorderSubtle"); card.Background = (Brush)FindResource("BgPanel"); }
        }

        private void BtnAutoTitle_Click(object sender, RoutedEventArgs e) { _settings.AutoTitleEnabled = !_settings.AutoTitleEnabled; BtnAutoTitle.Content = _settings.AutoTitleEnabled ? "🎵 Auto-Titlu: ON" : "🎵 Auto-Titlu: OFF"; if (_settings.AutoTitleEnabled) UpdateNowPlaying(); SaveSettings(); }

        private void UpdateNowPlaying()
        {
            if (!_settings.AutoTitleEnabled) return;
            string title = "";
            if (_p3.IsPlaying && !string.IsNullOrEmpty(_p3.CurrentFile)) title = Path.GetFileNameWithoutExtension(_p3.CurrentFile);
            else if (_p1.IsPlaying && !string.IsNullOrEmpty(_p1.CurrentFile)) title = Path.GetFileNameWithoutExtension(_p1.CurrentFile);
            else if (_p2.IsPlaying && !string.IsNullOrEmpty(_p2.CurrentFile)) title = Path.GetFileNameWithoutExtension(_p2.CurrentFile);
            if (string.IsNullOrWhiteSpace(title) || title == _lastWrittenTitle) return;
            _lastWrittenTitle = title;
            try { string tmp = Path.Combine(_appDataDir, "now_playing.tmp"); string dst = Path.Combine(_appDataDir, "now_playing.txt"); File.WriteAllText(tmp, title); File.Move(tmp, dst, true); } catch { }
        }

        // ---------------- PLAYLIST & P3 BACKGROUNDS (STATIC + ANIMATED GIF) ----------------
        private bool _updatingBgUi;

        private string GetBgPath(string key) => (_settings.PlaylistBgPaths != null && _settings.PlaylistBgPaths.TryGetValue(key, out var p)) ? (p ?? "") : "";
        private string GetBgFit(string key) => (_settings.PlaylistBgFits != null && _settings.PlaylistBgFits.TryGetValue(key, out var f) && !string.IsNullOrEmpty(f)) ? f : "UniformToFill";
        private double GetBgOpacity(string key, double defVal) => (_settings.PlaylistBgOpacities != null && _settings.PlaylistBgOpacities.TryGetValue(key, out var v)) ? Math.Clamp(v, 0.0, 1.0) : defVal;

        private void ApplyPlaylistBackground()
        {
            if (PlaylistBgImage == null) return;
            string key = _activeTab ?? "all";
            string path = GetBgPath(key);
            string fit = GetBgFit(key);
            double op = GetBgOpacity(key, 0.18);

            PlaylistBgImage.LoadImage(path, true);
            PlaylistBgImage.StretchMode = (fit == "Uniform") ? Stretch.Uniform : Stretch.UniformToFill;
            PlaylistBgImage.BgOpacity = op;

            _updatingBgUi = true;
            if (BtnPlaylistBgFit != null) BtnPlaylistBgFit.Content = (fit == "Uniform") ? "⤡ Întreagă" : "⤢ Umple";
            if (SldPlaylistBgOp != null) SldPlaylistBgOp.Value = Math.Round(op * 100);
            if (TxtPlaylistBgOp != null) TxtPlaylistBgOp.Text = $"{Math.Round(op * 100)}%";
            _updatingBgUi = false;
        }

        private void ApplyP3Background()
        {
            if (P3BgImage == null) return;
            const string key = "p3";
            string path = GetBgPath(key);
            string fit = GetBgFit(key);
            double op = GetBgOpacity(key, 0.20);

            P3BgImage.LoadImage(path, false);
            P3BgImage.StretchMode = (fit == "Uniform") ? Stretch.Uniform : Stretch.UniformToFill;
            P3BgImage.BgOpacity = op;

            _updatingBgUi = true;
            if (BtnP3BgFit != null) BtnP3BgFit.Content = (fit == "Uniform") ? "⤡ Întreagă" : "⤢ Umple";
            if (SldP3BgOp != null) SldP3BgOp.Value = Math.Round(op * 100);
            if (TxtP3BgOp != null) TxtP3BgOp.Text = $"{Math.Round(op * 100)}%";
            _updatingBgUi = false;
        }

        private void PickBackgroundFor(string key, bool isP3)
        {
            var dlg = new OpenFileDialog
            {
                Title = isP3 ? "Alege poză sau GIF pentru lista P3 Jingles" : $"Alege poză sau GIF pentru tab-ul '{key}'",
                Filter = PlaylistBackgroundControl.FileDialogFilter
            };
            if (dlg.ShowDialog() != true) return;
            _settings.PlaylistBgPaths[key] = dlg.FileName;
            if (isP3) ApplyP3Background(); else ApplyPlaylistBackground();
            SaveSettings();
            SetStatus($"🖼️ Fundal actualizat: {Path.GetFileName(dlg.FileName)}");
        }

        private void BtnPlaylistBg_Click(object sender, RoutedEventArgs e) => PickBackgroundFor(_activeTab ?? "all", false);
        private void BtnPlaylistBg_RightClick(object sender, MouseButtonEventArgs e)
        {
            _settings.PlaylistBgPaths.Remove(_activeTab ?? "all");
            ApplyPlaylistBackground();
            SaveSettings();
            SetStatus("🖼️ Fundalul playlistului a fost resetat la logo-ul implicit.");
        }
        private void BtnPlaylistBgFit_Click(object sender, RoutedEventArgs e)
        {
            string key = _activeTab ?? "all";
            _settings.PlaylistBgFits[key] = GetBgFit(key) == "Uniform" ? "UniformToFill" : "Uniform";
            ApplyPlaylistBackground();
            SaveSettings();
        }
        private void SldPlaylistBgOp_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isInitializing || _updatingBgUi) return;
            string key = _activeTab ?? "all";
            double op = Math.Clamp(e.NewValue / 100.0, 0.0, 1.0);
            _settings.PlaylistBgOpacities[key] = op;
            if (PlaylistBgImage != null) PlaylistBgImage.BgOpacity = op;
            if (TxtPlaylistBgOp != null) TxtPlaylistBgOp.Text = $"{Math.Round(e.NewValue)}%";
            SaveSettings();
        }

        private void BtnP3Bg_Click(object sender, RoutedEventArgs e) => PickBackgroundFor("p3", true);
        private void BtnP3Bg_RightClick(object sender, MouseButtonEventArgs e)
        {
            _settings.PlaylistBgPaths.Remove("p3");
            ApplyP3Background();
            SaveSettings();
            SetStatus("🖼️ Fundalul listei P3 Jingles a fost eliminat.");
        }
        private void BtnP3BgFit_Click(object sender, RoutedEventArgs e)
        {
            _settings.PlaylistBgFits["p3"] = GetBgFit("p3") == "Uniform" ? "UniformToFill" : "Uniform";
            ApplyP3Background();
            SaveSettings();
        }
        private void SldP3BgOp_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isInitializing || _updatingBgUi) return;
            double op = Math.Clamp(e.NewValue / 100.0, 0.0, 1.0);
            _settings.PlaylistBgOpacities["p3"] = op;
            if (P3BgImage != null) P3BgImage.BgOpacity = op;
            if (TxtP3BgOp != null) TxtP3BgOp.Text = $"{Math.Round(e.NewValue)}%";
            SaveSettings();
        }

        // ---------------- SETTINGS (BUG FIXED: NO SAVE DURING INIT!) ----------------
        private void RestoreStateToUi()
        {
            ColLeft.Width = new GridLength(Math.Clamp(_settings.LeftColumnWidth, 320, 780));
            RowOrgan.Height = new GridLength(_settings.ShowLightOrgan ? Math.Clamp(_settings.OrganHeight, 75, 420) : 0);
            MicScroll.Height = Math.Clamp(_settings.MicListHeight, 110, 900);
            PlaylistBoxWrap.Height = Math.Clamp(_settings.PlaylistHeight, 140, 950);
            LstP3Jingles.Height = Math.Clamp(_settings.JingleListHeight, 70, 500);

            SldP1Vol.Value = _settings.P1Volume * 100; SldP2Vol.Value = _settings.P2Volume * 100;
            SldP3Vol.Value = _settings.P3Volume * 100; SldPadsVol.Value = _settings.PadsVolume * 100;
            SldPlaylistVol.Value = _settings.PlaylistVolume * 100;
            ChkShowAllCapture.IsChecked = _settings.ShowAllCaptureDevices;

            CmbOrganMode.SelectedIndex = Math.Clamp(_settings.LightOrganMode, 0, OrganBrushes.ModeNames.Length - 1);
            MainLightOrgan.Mode = CmbOrganMode.SelectedIndex;
            CmbEqOrganMode.SelectedIndex = Math.Clamp(_settings.EqOrganMode, 0, OrganBrushes.ModeNames.Length - 1);

            TxtP3Interval.Text = _settings.JingleIntervalMin.ToString();
            _jingleRemainingSec = _settings.JingleIntervalMin * 60;
            TxtP3Countdown.Text = FmtMmSs(TimeSpan.FromSeconds(_jingleRemainingSec));
            BtnP3Auto.Content = _settings.JingleAutoEnabled ? "⏱ Auto: ON" : "⏱ Auto: OFF";
            BtnP3Auto.Foreground = _settings.JingleAutoEnabled ? (Brush)FindResource("AccentOrange") : (Brush)FindResource("TextMain");
            BtnP3Order.Content = _settings.JingleRandom ? "🔀Rnd" : "🔁Ord";
            BtnP3Duck.Foreground = _settings.JingleDuckEnabled ? (Brush)FindResource("AccentCyan") : (Brush)FindResource("TextMuted");
            BtnMixBpm.Content = _settings.BpmAutoMixEnabled ? "🥁 Mix BPM: ON" : "🥁 Mix BPM: OFF";
            BtnMixBpm.Foreground = _settings.BpmAutoMixEnabled ? (Brush)FindResource("AccentEmerald") : (Brush)FindResource("TextMain");

            SelectByTag(CmbAutoMix, _settings.AutoMixSeconds.ToString());
            TxtXfInfo.Text = _settings.AutoMixSeconds > 0 ? $"Auto-Mix ({_settings.AutoMixSeconds}s)" : "Crossfade manual";
            SelectByTag(CmbXfCurve, _settings.CrossfaderCurve);
            SelectByTag(CmbFadeIn, _settings.FadeInSec.ToString(CultureInfo.InvariantCulture));
            SelectByTag(CmbFadeOut, _settings.FadeOutSec.ToString(CultureInfo.InvariantCulture));
            SelectByTag(CmbSort, _settings.SortBy);
            CmbSleep.SelectedIndex = 0;

            BtnAutoTitle.Content = _settings.AutoTitleEnabled ? "🎵 Auto-Titlu: ON" : "🎵 Auto-Titlu: OFF";
            UpdateXfToggleUi(); UpdateDeckFlagUi(); ApplyDrawerVisibility(); ApplyJingleListVisibility();
            ApplyPlaylistBackground();
            ApplyP3Background();

            // Copy lists before restoring so nothing can mutate them!
            var savedJingles = (_settings.JinglePaths ?? new List<string>()).ToList();
            var savedPlaylist = (_settings.PlaylistPaths ?? new List<string>()).ToList();
            AddJinglePaths(savedJingles, false);
            AddTrackPaths(savedPlaylist, false);
        }

        private static void SelectByTag(ComboBox cmb, string tag)
        {
            foreach (ComboBoxItem ci in cmb.Items) if (ci.Tag?.ToString() == tag) { cmb.SelectedItem = ci; return; }
            if (cmb.Items.Count > 0) cmb.SelectedIndex = 0;
        }

        private void LoadSettings()
        {
            try
            {
                string pathV4 = Path.Combine(_appDataDir, "settings_native_v4.json");
                string pathV3 = Path.Combine(_appDataDir, "settings_native_v3.json");
                string chosen = File.Exists(pathV4) ? pathV4 : (File.Exists(pathV3) ? pathV3 : null);
                if (chosen != null)
                {
                    var loaded = JsonSerializer.Deserialize<StudioSettings>(File.ReadAllText(chosen));
                    if (loaded != null) _settings = loaded;
                }
            }
            catch { }
        }

        private void SaveSettings()
        {
            if (_isInitializing) return;
            try
            {
                if (ColLeft.ActualWidth > 100) _settings.LeftColumnWidth = ColLeft.ActualWidth;
                if (_settings.ShowLightOrgan && !_floatingWindows.ContainsKey("Organ") && RowOrgan.ActualHeight > 50)
                    _settings.OrganHeight = RowOrgan.ActualHeight;
                if (!_floatingWindows.ContainsKey("Mic") && MicScroll.ActualHeight > 60)
                    _settings.MicListHeight = MicScroll.ActualHeight;
                if (!_floatingWindows.ContainsKey("Playlist") && PlaylistBoxWrap.ActualHeight > 60)
                    _settings.PlaylistHeight = PlaylistBoxWrap.ActualHeight;
                if (_settings.JingleListExpanded && LstP3Jingles.ActualHeight > 40)
                    _settings.JingleListHeight = LstP3Jingles.ActualHeight;

                _settings.PlaylistPaths = _allTracks.Select(t => t.FilePath).ToList();
                _settings.FavoritePaths = _allTracks.Where(t => t.IsFavorite).Select(t => t.FilePath).ToList();
                _settings.JinglePaths = _jingles.Select(j => j.FilePath).ToList();

                string tmp = Path.Combine(_appDataDir, "settings_native_v4.tmp");
                string dst = Path.Combine(_appDataDir, "settings_native_v4.json");
                File.WriteAllText(tmp, JsonSerializer.Serialize(_settings));
                File.Move(tmp, dst, true);
            }
            catch { }
        }

        private void SetStatus(string msg) { if (TxtStatus != null) TxtStatus.Text = msg; }
    }
}
