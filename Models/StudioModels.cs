using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows.Media;

namespace DjGopStudio.Models
{
    public class AudioDeviceItem
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public bool IsDefault { get; set; }
        public override string ToString() => Name;
    }

    public class ChannelModeItem
    {
        public int Channels { get; set; }
        public string Label { get; set; }
        public bool IsActiveInWindows { get; set; }
        public override string ToString() => IsActiveInWindows ? $"{Label} (Activ)" : Label;
    }

    public class WindowRect
    {
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
    }

    public class TrackItem : INotifyPropertyChanged
    {
        private bool _isFavorite;
        private string _displayIndex;
        private string _rowState = "";
        private double? _bpm;
        private string _queueBadge = "⏭+";
        private double _pulseOpacity = 0.0;
        private Brush _pulseBrush = Brushes.Transparent;

        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string FilePath { get; set; }
        public string Title { get; set; }
        public string Extension { get; set; }

        public string DisplayIndex
        {
            get => _displayIndex;
            set { _displayIndex = value; OnPropertyChanged(nameof(DisplayIndex)); }
        }

        public double? Bpm
        {
            get => _bpm;
            set { _bpm = value; OnPropertyChanged(nameof(Bpm)); OnPropertyChanged(nameof(BpmText)); }
        }
        public string BpmText => _bpm.HasValue ? $"{Math.Round(_bpm.Value)} BPM" : "";

        public string QueueBadge
        {
            get => _queueBadge;
            set { _queueBadge = value ?? "⏭+"; OnPropertyChanged(nameof(QueueBadge)); }
        }

        public bool IsFavorite
        {
            get => _isFavorite;
            set { _isFavorite = value; OnPropertyChanged(nameof(IsFavorite)); OnPropertyChanged(nameof(FavIcon)); }
        }
        public string FavIcon => _isFavorite ? "★" : "☆";

        public string RowState
        {
            get => _rowState;
            set { _rowState = value ?? ""; OnPropertyChanged(nameof(RowState)); OnPropertyChanged(nameof(CueIcon)); }
        }
        public string CueIcon => _rowState == "CUE" ? "⏹" : "🎧";

        public double PulseOpacity
        {
            get => _pulseOpacity;
            set { if (Math.Abs(_pulseOpacity - value) > 0.01) { _pulseOpacity = value; OnPropertyChanged(nameof(PulseOpacity)); } }
        }

        public Brush PulseBrush
        {
            get => _pulseBrush;
            set { if (_pulseBrush != value) { _pulseBrush = value; OnPropertyChanged(nameof(PulseBrush)); } }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public class HistoryEntry
    {
        public string Time { get; set; }
        public string Source { get; set; }
        public string Title { get; set; }
        public string FilePath { get; set; }
    }

    public class PadItem : INotifyPropertyChanged
    {
        private string _label;
        private string _filePath;

        public int Index { get; set; }
        public string KeyLabel { get; set; }

        public string Label
        {
            get => _label;
            set { _label = value; OnPropertyChanged(nameof(Label)); }
        }

        public string FilePath
        {
            get => _filePath;
            set { _filePath = value; OnPropertyChanged(nameof(FilePath)); OnPropertyChanged(nameof(HasAudio)); }
        }

        public bool HasAudio => !string.IsNullOrEmpty(FilePath);

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public class CaptureChannelModel : INotifyPropertyChanged
    {
        private float _volume = 1.0f;
        private float _boostDb = 0.0f;
        private bool _isOn;
        private bool _isPttHeld;
        private int _duckPercent = 20;
        private string _monitorDeviceId = "";

        public string DeviceId { get; set; }
        public string Name { get; set; }
        public bool IsLineIn { get; set; }
        public bool IsActive { get; set; } = true;
        public string StateLabel { get; set; } = "ACTIV";

        public float Volume
        {
            get => _volume;
            set
            {
                _volume = Math.Clamp(value, 0f, 1f);
                OnPropertyChanged(nameof(Volume));
                OnPropertyChanged(nameof(VolumePercentText));
            }
        }
        public string VolumePercentText => $"{Math.Round(_volume * 100)}%";

        public float BoostDb
        {
            get => _boostDb;
            set { _boostDb = Math.Clamp(value, 0f, 20f); OnPropertyChanged(nameof(BoostDb)); }
        }

        public bool IsOn
        {
            get => _isOn;
            set { _isOn = value; OnPropertyChanged(nameof(IsOn)); OnPropertyChanged(nameof(OnOffText)); }
        }
        public string OnOffText => IsLineIn ? (_isOn ? "LINE: ON" : "LINE: OFF") : (_isOn ? "MIC: ON" : "MIC: OFF");

        public bool IsPttHeld
        {
            get => _isPttHeld;
            set { _isPttHeld = value; OnPropertyChanged(nameof(IsPttHeld)); }
        }

        public int DuckPercent
        {
            get => _duckPercent;
            set { _duckPercent = value; OnPropertyChanged(nameof(DuckPercent)); }
        }

        public string MonitorDeviceId
        {
            get => _monitorDeviceId;
            set { _monitorDeviceId = value ?? ""; OnPropertyChanged(nameof(MonitorDeviceId)); }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public class EqPresetSlot
    {
        public string Name { get; set; }
        public float[] Bands { get; set; } = new float[10];
    }

    public class StudioSettings
    {
        public string MasterDeviceId { get; set; } = "";
        public int ChannelMode { get; set; } = 2;
        public string P1DeviceId { get; set; } = "";
        public string P2DeviceId { get; set; } = "";
        public string P3DeviceId { get; set; } = "";
        public string PadsDeviceId { get; set; } = "";
        public string PlaylistDeviceId { get; set; } = "";
        public float P1Volume { get; set; } = 1.0f;
        public float P2Volume { get; set; } = 1.0f;
        public float P3Volume { get; set; } = 1.0f;
        public float PadsVolume { get; set; } = 1.0f;
        public float PlaylistVolume { get; set; } = 1.0f;

        public bool P1Random { get; set; }
        public bool P1RepeatList { get; set; } = true;
        public bool P1RepeatOne { get; set; }
        public bool P2Random { get; set; }
        public bool P2RepeatList { get; set; } = true;
        public bool P2RepeatOne { get; set; }
        public int TargetDeck { get; set; } = 1;

        // Default ON on fresh install (exact state saved on close)
        public bool CrossfaderEnabled { get; set; } = true;
        public string CrossfaderCurve { get; set; } = "equal_power";
        public int AutoMixSeconds { get; set; } = 10;
        public bool BpmAutoMixEnabled { get; set; } = true;
        public double FadeInSec { get; set; } = 0;
        public double FadeOutSec { get; set; } = 1.5;

        public bool JingleAutoEnabled { get; set; } = true;
        public int JingleIntervalMin { get; set; } = 5;
        public bool JingleRandom { get; set; }
        public bool JingleDuckEnabled { get; set; } = true;
        public bool JingleListExpanded { get; set; } = true;
        public double JingleListHeight { get; set; } = 140;

        public bool EqEnabled { get; set; } = true;
        public int EqOrganMode { get; set; } = 0;
        public float[] EqBands { get; set; } = new float[10];
        public List<EqPresetSlot> EqSlots { get; set; } = new List<EqPresetSlot>
        {
            new EqPresetSlot { Name = "Mod 1", Bands = new float[] { 4, 3, 1, 0, -1, 1, 3, 4, 4, 3 } },
            new EqPresetSlot { Name = "Mod 2", Bands = new float[] { 6, 5, 2, 0, 0, 0, 1, 2, 2, 2 } },
            new EqPresetSlot { Name = "Mod 3", Bands = new float[] { -2, -1, 1, 3, 4, 3, 1, 0, -1, -2 } },
            new EqPresetSlot { Name = "Mod 4", Bands = new float[] { 5, 4, 1, -2, -1, 2, 4, 5, 5, 4 } },
            new EqPresetSlot { Name = "Mod 5", Bands = new float[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 } }
        };
        public Dictionary<string, float[]> TrackEqPresets { get; set; } = new Dictionary<string, float[]>();
        public Dictionary<string, double?[]> TrackHotCues { get; set; } = new Dictionary<string, double?[]>();
        public Dictionary<string, double> TrackBpmCache { get; set; } = new Dictionary<string, double>();

        public int LightOrganMode { get; set; } = 0;
        public bool ShowLightOrgan { get; set; } = true;
        public bool ShowMicPanel { get; set; } = true;
        public bool ShowPadsPanel { get; set; } = true;
        public bool ShowEqPanel { get; set; } = true;
        public bool ShowAllCaptureDevices { get; set; } = false;
        public bool AutoTitleEnabled { get; set; } = true;
        public string SortBy { get; set; } = "added";

        public double LeftColumnWidth { get; set; } = 460;
        public double OrganHeight { get; set; } = 115;
        public double MicListHeight { get; set; } = 270;
        public double PlaylistHeight { get; set; } = 320;
        public List<string> LeftColumnOrder { get; set; } = new List<string> { "P1", "P2", "Eq", "AutoMix", "P3" };
        public List<string> RightColumnOrder { get; set; } = new List<string> { "Mic", "Pads", "Playlist" };
        public Dictionary<string, WindowRect> FloatingBounds { get; set; } = new Dictionary<string, WindowRect>();

        public List<string> PlaylistPaths { get; set; } = new List<string>();
        public List<string> FavoritePaths { get; set; } = new List<string>();
        public List<string> PriorityQueuePaths { get; set; } = new List<string>();
        public List<HistoryEntry> History { get; set; } = new List<HistoryEntry>();
        public List<string> JinglePaths { get; set; } = new List<string>();
        public List<string> JingleQueuePaths { get; set; } = new List<string>();
        public Dictionary<int, string> PadPaths { get; set; } = new Dictionary<int, string>();
        public Dictionary<int, string> PadLabels { get; set; } = new Dictionary<int, string>();

        public Dictionary<string, string> PlaylistBgPaths { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, string> PlaylistBgFits { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, double> PlaylistBgOpacities { get; set; } = new Dictionary<string, double>();
    }
}
