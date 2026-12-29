using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Ellipse = System.Windows.Shapes.Ellipse;
using Microsoft.Win32;

namespace DshTaskHud
{
    /// <summary>
    /// Desktop task island for DeepSeek Harness (and later other AI sources).
    /// Collapsed: three status count pills (needs you / done / running).
    /// Hover: sections ordered needs-you -> completed -> running, grouped by
    /// source, scrollable, with acknowledgement, sounds and a context menu.
    /// </summary>
    public sealed class HudWindow : Window
    {
        private int _port;
        private readonly HttpClient _http;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();

        private readonly Border _card;
        private readonly TextBlock _titleLabel;
        private readonly TextBlock _staleLabel;
        private readonly StackPanel _pillPanel;
        private readonly StackPanel _railPanel;
        private TextBlock _railAttentionText;
        private TextBlock _railCompletedText;
        private TextBlock _railRunningText;
        private Border _pillAttention;
        private Border _pillCompleted;
        private Border _pillRunning;
        private TextBlock _pillAttentionText;
        private TextBlock _pillCompletedText;
        private TextBlock _pillRunningText;
        private Ellipse _pillAttentionDot;
        private Ellipse _pillCompletedDot;
        private Ellipse _pillRunningDot;
        private readonly ScrollViewer _scroll;
        private readonly StackPanel _sectionsPanel;
        private readonly StackPanel _cardStack;
        private readonly StackPanel _headerPanel;
        private readonly TextBlock _footer;
        private readonly DispatcherTimer _poll;
        private readonly DispatcherTimer _tick;
        private readonly List<TimerBinding> _timerBindings = new List<TimerBinding>();
        private readonly ContextMenu _menu;
        private readonly MenuItem _recenterItem;
        private readonly MenuItem _previewItem;
        private readonly MenuItem _soundItem;
        private readonly MenuItem _markAllViewedItem;
        private readonly MenuItem _autostartItem;
        private readonly MenuItem _quitItem;

        // Merged rows used for rendering (DSH + Doubao).
        private List<Dictionary<string, object>> _attention = new List<Dictionary<string, object>>();
        private List<Dictionary<string, object>> _completed = new List<Dictionary<string, object>>();
        private List<Dictionary<string, object>> _running = new List<Dictionary<string, object>>();
        private string _sectionsSignature = "";
        private bool _expanded;
        private bool _stale;
        private bool _shownOnce;
        private bool _soundEnabled = true;
        private string _doneCue = "";
        private string _attentionCue = "";
        private bool _cuePrimed;
        private string _primarySessionId = "";
        private string _primarySource = "deepseek";
        private DispatcherTimer _collapseTimer;

        // DSH provider state (from the Host bridge).
        private readonly List<Dictionary<string, object>> _dshAttention = new List<Dictionary<string, object>>();
        private readonly List<Dictionary<string, object>> _dshCompleted = new List<Dictionary<string, object>>();
        private readonly List<Dictionary<string, object>> _dshRunning = new List<Dictionary<string, object>>();
        private string _dshNotice = "";
        private bool _dshConnected;
        private bool _dshHadData;
        private long _dshUpdatedAt;
        private DateTime _dshLastOk = DateTime.MinValue;
        private DateTime _dshOfflineAt = DateTime.MinValue;
        private DateTime _portProbeAt = DateTime.MinValue;
        private DateTime _dshFailSince = DateTime.MinValue;
        private bool _polling;

        // Doubao provider state (from the visible-window UIA adapter).
        private string _dbActiveId = "";
        private string _dbActiveTitle = "";
        private bool _dbRunning;
        private bool _dbWaiting;
        private bool _snapLeft;
        private bool _snapRight;
        private bool _snapTop;
        private bool _snapBottom;
        private string _dbWaitKey = "";
        private string _dbWaitingDetail = "";
        private string _dbDetail = "";
        private long _dbStartedAt;
        private long _dbWaitingSince;
        private long _dbDownSince;
        private readonly Dictionary<string, Dictionary<string, object>> _dbCompletedMap = new Dictionary<string, Dictionary<string, object>>();
        private readonly Dictionary<string, Dictionary<string, object>> _dbFrozenMap = new Dictionary<string, Dictionary<string, object>>();
        private readonly Dictionary<string, Dictionary<string, object>> _dbFrozenAttMap = new Dictionary<string, Dictionary<string, object>>();
        private readonly HashSet<string> _doubaoAcked = new HashSet<string>();

        private const double CollapsedHeight = 92;
        private const double ExpandedChrome = 40;
        private const double ExpandedWidth = 620;
        /** Width of the minimized right-edge rail (window frame; the card itself is 32 DIP narrower). */
        private const double RightRailWidth = 86;
        /** Gap between the window frame and a snapped desktop edge (the card itself has a 16 DIP margin). */
        private const double EdgeGap = 8;
        /** Distance from an edge within which a drag snaps to it. */
        private const double SnapThreshold = 36;

        private static readonly Brush CardBrush = Frozen("#F0131620");
        private static readonly Brush CardAttention = Frozen("#F01F1710");
        private static readonly Brush TextPrimary = Frozen("#FFF5F7FA");
        private static readonly Brush TextMuted = Frozen("#FF9BA3AF");
        private static readonly Brush Green = Frozen("#FF22C55E");
        private static readonly Brush Amber = Frozen("#FFF59E0B");
        private static readonly Brush Blue = Frozen("#FF4A9EFF");
        private static readonly Brush Red = Frozen("#FFFF5A5F");
        private static readonly Brush BorderNormal = Frozen("#26FFFFFF");
        private static readonly Brush BorderAttention = Frozen("#B3F59E0B");
        private static readonly Brush RowHover = Frozen("#1AFFFFFF");
        private static readonly Brush RowSeparator = Frozen("#1FFFFFFF");
        private static readonly Brush PillAmberBg = Frozen("#33F59E0B");
        private static readonly Brush PillAmberBorder = Frozen("#66F59E0B");
        private static readonly Brush PillGreenBg = Frozen("#3322C55E");
        private static readonly Brush PillGreenBorder = Frozen("#6622C55E");
        private static readonly Brush PillBlueBg = Frozen("#334A9EFF");
        private static readonly Brush PillBlueBorder = Frozen("#664A9EFF");
        private static readonly Brush SectionAmberBg = Frozen("#1AF59E0B");
        private static readonly Brush SectionAmberBorder = Frozen("#40F59E0B");
        private static readonly Brush SectionGreenBg = Frozen("#1A22C55E");
        private static readonly Brush SectionGreenBorder = Frozen("#4022C55E");
        private static readonly Brush SectionBlueBg = Frozen("#1A4A9EFF");
        private static readonly Brush SectionBlueBorder = Frozen("#404A9EFF");
        private static readonly Brush SourceDeepSeek = Frozen("#FF7CC4FF");
        private static readonly Brush SourceDoubao = Frozen("#FFFFB86C");

        private sealed class TimerBinding
        {
            public TextBlock Block;
            public long Start;
            public long Fixed;
            public bool IsFixed;
        }

        public HudWindow(int port)
        {
            _port = port;
            _http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(3000) };
            LoadSettings();

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.Manual;
            Width = ExpandedWidth;
            Height = CollapsedHeight;
            Title = "DSH Task HUD";
            FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");

            _titleLabel = new TextBlock
            {
                Text = "AI 任务",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(6, 0, 0, 6),
                Visibility = Visibility.Collapsed,
            };
            _staleLabel = new TextBlock
            {
                Text = "状态待确认 · 提醒暂不可用",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = Amber,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
            };
            _pillPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _pillAttention = CreatePill("需你处理 0", out _pillAttentionText, out _pillAttentionDot, Amber, PillAmberBg, PillAmberBorder);
            _pillCompleted = CreatePill("已完成 0", out _pillCompletedText, out _pillCompletedDot, Green, PillGreenBg, PillGreenBorder);
            _pillRunning = CreatePill("正在进行 0", out _pillRunningText, out _pillRunningDot, Blue, PillBlueBg, PillBlueBorder);
            _pillPanel.Children.Add(_pillAttention);
            _pillPanel.Children.Add(_pillCompleted);
            _pillPanel.Children.Add(_pillRunning);

            _railPanel = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
            };
            _railAttentionText = AddRailRow(_railPanel, "需你处理", Amber, _railPanel.Children.Count == 0);
            _railCompletedText = AddRailRow(_railPanel, "已完成", Green, false);
            _railRunningText = AddRailRow(_railPanel, "正在进行", Blue, false);

            _headerPanel = new StackPanel();
            _headerPanel.Children.Add(_titleLabel);
            _headerPanel.Children.Add(_staleLabel);
            _headerPanel.Children.Add(_pillPanel);
            _headerPanel.Children.Add(_railPanel);

            _sectionsPanel = new StackPanel();
            _scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = 352,
                Visibility = Visibility.Collapsed,
                Margin = new Thickness(0, 10, 0, 0),
                Content = _sectionsPanel,
            };
            _footer = new TextBlock
            {
                Text = "完成提醒保留 5 分钟",
                FontSize = 10,
                Foreground = TextMuted,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 6, 2, 0),
                Visibility = Visibility.Collapsed,
            };

            _cardStack = new StackPanel();
            _cardStack.Children.Add(_headerPanel);
            _cardStack.Children.Add(_scroll);
            _cardStack.Children.Add(_footer);

            _card = new Border
            {
                CornerRadius = new CornerRadius(20),
                Background = CardBrush,
                BorderBrush = BorderNormal,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 10, 14, 10),
                Child = _cardStack,
                Margin = new Thickness(16),
                Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 28, ShadowDepth = 6, Opacity = 0.5 },
                Cursor = Cursors.Hand,
                ToolTip = "悬停展开全部任务 · 双击跳到当前会话 · 拖动到屏幕边缘自动吸附 · 右键更多",
            };
            ToolTipService.SetInitialShowDelay(_card, 3000);
            ToolTipService.SetShowDuration(_card, 5000);

            _card.MouseLeftButtonDown += OnMouseDown;
            _card.MouseEnter += (s, e) =>
            {
                _card.Opacity = 1;
                Expand();
            };
            _card.MouseLeave += (s, e) =>
            {
                _card.Opacity = 0.96;
                ScheduleCollapse();
            };

            var root = new Grid { Background = Brushes.Transparent };
            root.Children.Add(_card);
            Content = root;

            _menu = new ContextMenu();
            _recenterItem = new MenuItem { Header = "回到顶部居中" };
            _recenterItem.Click += (s, e) => PositionTopCenter();
            _previewItem = new MenuItem { Header = "试听提示音" };
            _previewItem.Click += (s, e) => PreviewCues();
            _soundItem = new MenuItem { Header = "提示音", IsCheckable = true, IsChecked = _soundEnabled };
            _soundItem.Click += (s, e) =>
            {
                _soundEnabled = _soundItem.IsChecked;
                SaveSettings();
            };
            _markAllViewedItem = new MenuItem { Header = "已完成全部标为已查看" };
            _markAllViewedItem.Click += (s, e) => MarkAllViewed();
            _autostartItem = new MenuItem { Header = "开机自启动", IsCheckable = true };
            _autostartItem.Click += (s, e) =>
            {
                SetAutostart(_autostartItem.IsChecked);
            };
            _quitItem = new MenuItem { Header = "退出" };
            _quitItem.Click += (s, e) => Application.Current.Shutdown();
            _menu.Items.Add(_recenterItem);
            _menu.Items.Add(_previewItem);
            _menu.Items.Add(_soundItem);
            _menu.Items.Add(_markAllViewedItem);
            _menu.Items.Add(new Separator());
            _menu.Items.Add(_autostartItem);
            _menu.Items.Add(new Separator());
            _menu.Items.Add(_quitItem);
            _menu.Opened += (s, e) =>
            {
                _soundItem.IsChecked = _soundEnabled;
                _autostartItem.IsChecked = IsAutostartEnabled();
                _markAllViewedItem.IsEnabled = _completed.Count > 0;
            };
            _card.ContextMenu = _menu;

            _poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
            _poll.Tick += async (s, e) => await PollAsync();
            _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _tick.Tick += (s, e) => UpdateTimers();

            Loaded += OnLoaded;
            Closed += (s, e) =>
            {
                _poll.Stop();
                _tick.Stop();
            };
        }

        private Border CreatePill(string text, out TextBlock label, out Ellipse dot, Brush fg, Brush bg, Brush border)
        {
            dot = new Ellipse { Width = 8, Height = 8, Fill = fg, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            label = new TextBlock
            {
                Text = text,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = fg,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(dot);
            row.Children.Add(label);
            return new Border
            {
                CornerRadius = new CornerRadius(15),
                Background = bg,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(11, 6, 11, 6),
                Margin = new Thickness(4, 0, 4, 0),
                Child = row,
                Cursor = Cursors.Hand,
            };
        }

        private TextBlock AddRailRow(StackPanel panel, string tip, Brush color, bool first)
        {
            var dot = new Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = color,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 2),
            };
            var text = new TextBlock
            {
                Text = "0",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = color,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                ToolTip = tip,
            };
            var row = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, first ? 0 : 4, 0, 4),
                ToolTip = tip,
            };
            row.Children.Add(dot);
            row.Children.Add(text);
            panel.Children.Add(row);
            return text;
        }

        private static Brush Frozen(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }

        private static string SettingsDir
        {
            get
            {
                return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DSH Task HUD");
            }
        }

        private void LoadSettings()
        {
            try
            {
                var path = System.IO.Path.Combine(SettingsDir, "settings.json");
                if (!File.Exists(path)) return;
                var data = _json.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
                object value;
                if (data != null && data.TryGetValue("sound", out value) && value is bool) _soundEnabled = (bool)value;
            }
            catch
            {
                /* defaults apply */
            }
        }

        private void SaveSettings()
        {
            try
            {
                Directory.CreateDirectory(SettingsDir);
                var data = new Dictionary<string, object>();
                data["sound"] = _soundEnabled;
                File.WriteAllText(System.IO.Path.Combine(SettingsDir, "settings.json"), _json.Serialize(data), new UTF8Encoding(false));
            }
            catch
            {
                /* settings are best effort */
            }
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int style = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
            Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, style | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            PositionTopCenter();
            Hide();
            _poll.Start();
            _tick.Start();
            StartDoubaoProbe();
        }

        /// <summary>
        /// Doubao has no local state API; a background UIA scan watches the
        /// visible conversation once per second and posts results to the UI.
        /// </summary>
        private void StartDoubaoProbe()
        {
            Task.Run(async () =>
            {
                while (true)
                {
                    DoubaoObservation observation = null;
                    try
                    {
                        observation = DoubaoUia.Scan();
                    }
                    catch
                    {
                        /* scanner is best effort */
                    }
                    try
                    {
                        var ignored = Dispatcher.BeginInvoke(new Action(() =>
                        {
                            try
                            {
                                ApplyDoubao(observation);
                            }
                            catch
                            {
                                /* keep the UI alive */
                            }
                        }));
                    }
                    catch
                    {
                        /* dispatcher is shutting down */
                    }
                    try
                    {
                        await Task.Delay(1000);
                    }
                    catch
                    {
                        /* ignore */
                    }
                }
            });
        }

        private bool IsRightDock()
        {
            return _snapRight && !_snapLeft;
        }

        private void PositionTopCenter()
        {
            _snapLeft = false;
            _snapRight = false;
            _snapTop = true;
            _snapBottom = false;
            UpdateCardOrientation();
            UpdateWindowSize();
            var area = SystemParameters.WorkArea;
            Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
            Top = area.Top + EdgeGap;
        }

        private void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                e.Handled = true;
                JumpTo(_primarySessionId, _primarySource);
                return;
            }
            var beforeLeft = Left;
            var beforeTop = Top;
            try
            {
                DragMove();
            }
            catch
            {
                /* drag cancelled */
            }
            if (Math.Abs(Left - beforeLeft) > 0.5 || Math.Abs(Top - beforeTop) > 0.5)
            {
                SnapAfterDrag();
            }
        }

        /// <summary>Clamp the window into the work area and snap it to any nearby edge.</summary>
        private void SnapAfterDrag()
        {
            var area = SystemParameters.WorkArea;
            var maxLeft = Math.Max(area.Left, area.Right - Width);
            var maxTop = Math.Max(area.Top, area.Bottom - Height);
            Left = Math.Min(Math.Max(Left, area.Left), maxLeft);
            Top = Math.Min(Math.Max(Top, area.Top), maxTop);

            var leftDistance = Left - area.Left;
            var rightDistance = area.Right - (Left + Width);
            var topDistance = Top - area.Top;
            var bottomDistance = area.Bottom - (Top + Height);
            _snapLeft = leftDistance <= SnapThreshold;
            _snapRight = rightDistance <= SnapThreshold;
            _snapTop = topDistance <= SnapThreshold;
            _snapBottom = bottomDistance <= SnapThreshold;
            // A tiny screen can put both opposite edges in range; keep the nearer one.
            if (_snapLeft && _snapRight)
            {
                if (leftDistance <= rightDistance) _snapRight = false;
                else _snapLeft = false;
            }
            if (_snapTop && _snapBottom)
            {
                if (topDistance <= bottomDistance) _snapBottom = false;
                else _snapTop = false;
            }
            UpdateCardOrientation();
            UpdateWindowSize();
        }

        /// <summary>
        /// A bottom-docked island expands upward: show the sections above the
        /// pill row so the header stays under the pointer and hover does not
        /// oscillate.
        /// </summary>
        private void UpdateCardOrientation()
        {
            if (_cardStack == null) return;
            var bottomDocked = _snapBottom && !_snapTop && !IsRightDock();
            if (bottomDocked)
            {
                if (_cardStack.Children.Count == 3 && ReferenceEquals(_cardStack.Children[0], _scroll)) return;
                _cardStack.Children.Clear();
                _cardStack.Children.Add(_scroll);
                _cardStack.Children.Add(_footer);
                _cardStack.Children.Add(_headerPanel);
            }
            else
            {
                if (_cardStack.Children.Count == 3 && ReferenceEquals(_cardStack.Children[0], _headerPanel)) return;
                _cardStack.Children.Clear();
                _cardStack.Children.Add(_headerPanel);
                _cardStack.Children.Add(_scroll);
                _cardStack.Children.Add(_footer);
            }
        }

        /// <summary>Keep the snapped edges attached while the window grows/shrinks or is moved.</summary>
        private void RepositionForSnap()
        {
            var area = SystemParameters.WorkArea;
            if (_snapLeft) Left = area.Left + EdgeGap;
            else if (_snapRight) Left = area.Right - Width - EdgeGap;

            if (_snapTop)
            {
                Top = area.Top + EdgeGap;
            }
            else if (_snapBottom)
            {
                Top = area.Bottom - Height - EdgeGap;
            }
            else if (Top + Height > area.Bottom - EdgeGap)
            {
                // Free-floating window expanded near the bottom: keep it inside the desktop.
                Top = Math.Max(area.Top + EdgeGap, area.Bottom - Height - EdgeGap);
            }
        }

        private async Task PollAsync()
        {
            if (_polling) return;
            _polling = true;
            try
            {
                var now = DateTime.Now;
                if (_port <= 0)
                {
                    if ((now - _portProbeAt).TotalMilliseconds < 1500) return;
                    _portProbeAt = now;
                    _port = await FindBridgePortAsync();
                    if (_port <= 0)
                    {
                        RegisterDshFailure();
                        return;
                    }
                }

                string body;
                try
                {
                    body = await _http.GetStringAsync("http://127.0.0.1:" + _port + "/widget/state");
                }
                catch
                {
                    RegisterDshFailure();
                    // A single slow or dropped response must not flip the island to
                    // "offline"; only a sustained outage may do that. After a while
                    // re-probe in case the Host bridge moved to another port.
                    if (_dshFailSince != DateTime.MinValue && (DateTime.Now - _dshFailSince).TotalSeconds >= 8) _port = 0;
                    return;
                }

                Dictionary<string, object> state;
                try
                {
                    state = _json.Deserialize<Dictionary<string, object>>(body);
                }
                catch
                {
                    return;
                }
                ApplyDsh(state);
            }
            finally
            {
                _polling = false;
            }
        }

        /// <summary>
        /// Record one failed DSH poll. The visible "offline" notice is delayed
        /// so a brief Host event-loop stall (a slow tool result, GC, etc.) does
        /// not flash "DSH 未连接" while the bridge is actually alive.
        /// </summary>
        private void RegisterDshFailure()
        {
            var now = DateTime.Now;
            if (_dshFailSince == DateTime.MinValue) _dshFailSince = now;
            if ((now - _dshFailSince).TotalSeconds < 12) return;
            if (_dshConnected || (_dshHadData && _dshOfflineAt == DateTime.MinValue))
            {
                _dshOfflineAt = now;
                Log("dsh connection lost after sustained poll failures");
            }
            _dshConnected = false;
            UpdateMergedAndRender();
        }

        private async Task<int> FindBridgePortAsync()
        {
            for (var candidate = 47654; candidate < 47674; candidate += 1)
            {
                try
                {
                    var health = await _http.GetStringAsync("http://127.0.0.1:" + candidate + "/health");
                    if (health != null && health.IndexOf("dsh-task-hud", StringComparison.Ordinal) >= 0) return candidate;
                }
                catch
                {
                    /* try the next port */
                }
            }
            return 0;
        }

        private void MarkDshUnavailable()
        {
            if (_dshConnected || (_dshHadData && _dshOfflineAt == DateTime.MinValue)) _dshOfflineAt = DateTime.Now;
            _dshConnected = false;
            UpdateMergedAndRender();
        }

        private void ApplyDsh(Dictionary<string, object> state)
        {
            var updatedAt = Num(state, "updatedAt", 0);
            if (updatedAt <= 0)
            {
                RegisterDshFailure();
                return;
            }

            var wasConnected = _dshConnected;
            _dshFailSince = DateTime.MinValue;
            _dshConnected = true;
            _dshHadData = true;
            _dshUpdatedAt = updatedAt;
            _dshLastOk = DateTime.Now;
            _dshOfflineAt = DateTime.MinValue;
            if (!wasConnected) Log("dsh connection restored");
            _dshAttention.Clear();
            _dshAttention.AddRange(DictList(state, "attention"));
            _dshCompleted.Clear();
            _dshCompleted.AddRange(DictList(state, "completed"));
            _dshRunning.Clear();
            _dshRunning.AddRange(DictList(state, "running"));

            // DSH sound cues: per-request waiting cue (cooldown-merged in the browser)
            // and per-completion cue.
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var attentionCue = Str(state, "attentionCue");
            var attentionCueAt = Num(state, "attentionCueAt", 0);
            var doneCue = Str(state, "doneCue");
            var doneCueAt = Num(state, "doneCueAt", 0);
            if (!_cuePrimed)
            {
                _attentionCue = attentionCue;
                _doneCue = doneCue;
                _cuePrimed = true;
                if (_soundEnabled && attentionCue.Length > 0 && attentionCueAt > 0 && now - attentionCueAt <= 10000) PlayCue("attention.wav", false);
                if (_soundEnabled && doneCue.Length > 0 && doneCueAt > 0 && now - doneCueAt <= 5000) PlayCue("done.wav", false);
            }
            else
            {
                if (attentionCue.Length > 0 && attentionCue != _attentionCue)
                {
                    _attentionCue = attentionCue;
                    if (_soundEnabled) PlayCue("attention.wav", false);
                }
                if (doneCue.Length > 0 && doneCue != _doneCue)
                {
                    _doneCue = doneCue;
                    if (_soundEnabled) PlayCue("done.wav", false);
                }
            }
            UpdateMergedAndRender();
        }

        private static Dictionary<string, object> NewRow()
        {
            return new Dictionary<string, object>();
        }

        private Dictionary<string, object> BuildDoubaoAttentionRow()
        {
            if (!_dbWaiting || _dbActiveId.Length == 0) return null;
            var row = NewRow();
            row["key"] = _dbWaitKey;
            row["source"] = "doubao";
            row["sessionId"] = _dbActiveId;
            row["title"] = _dbActiveTitle;
            row["project"] = "";
            row["detail"] = _dbWaitingDetail;
            row["kind"] = "waiting";
            row["attentionKey"] = _dbWaitKey;
            row["startedAt"] = _dbWaitingSince;
            row["waitingSince"] = _dbWaitingSince;
            return row;
        }

        private List<Dictionary<string, object>> BuildDoubaoRunningRows()
        {
            var list = new List<Dictionary<string, object>>();
            if (_dbRunning && !_dbWaiting && _dbActiveId.Length > 0)
            {
                var row = NewRow();
                row["source"] = "doubao";
                row["sessionId"] = _dbActiveId;
                row["title"] = _dbActiveTitle;
                row["project"] = "";
                row["detail"] = _dbDetail.Length > 0 ? _dbDetail : "正在工作中";
                row["startedAt"] = _dbStartedAt > 0 ? _dbStartedAt : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                list.Add(row);
            }
            foreach (var frozen in _dbFrozenMap.Values) list.Add(frozen);
            return list;
        }

        private void ClearDoubaoCompleted(string id)
        {
            var remove = new List<string>();
            foreach (var pair in _dbCompletedMap)
            {
                if (Str(pair.Value, "sessionId") == id) remove.Add(pair.Key);
            }
            foreach (var key in remove) _dbCompletedMap.Remove(key);
        }

        private void FreezeActive(string reason)
        {
            if (_dbActiveId.Length == 0) return;
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (_dbWaiting && _dbWaitKey.Length > 0)
            {
                var waiting = NewRow();
                waiting["key"] = _dbWaitKey;
                waiting["source"] = "doubao";
                waiting["sessionId"] = _dbActiveId;
                waiting["title"] = _dbActiveTitle;
                waiting["project"] = "";
                waiting["detail"] = _dbWaitingDetail + "（已切换会话）";
                waiting["kind"] = "waiting";
                waiting["attentionKey"] = _dbWaitKey;
                waiting["startedAt"] = _dbWaitingSince;
                waiting["waitingSince"] = _dbWaitingSince;
                waiting["frozenAt"] = now;
                _dbFrozenAttMap[_dbActiveId] = waiting;
            }
            else if (_dbRunning)
            {
                var row = NewRow();
                row["source"] = "doubao";
                row["sessionId"] = _dbActiveId;
                row["title"] = _dbActiveTitle;
                row["project"] = "";
                row["detail"] = reason;
                row["startedAt"] = _dbStartedAt > 0 ? _dbStartedAt : now;
                row["frozenAt"] = now;
                _dbFrozenMap[_dbActiveId] = row;
            }
            _dbRunning = false;
            _dbWaiting = false;
            _dbWaitKey = "";
            _dbWaitingDetail = "";
            _dbDetail = "";
            _dbStartedAt = 0;
            _dbWaitingSince = 0;
            _dbDownSince = 0;
            _dbActiveId = "";
            _dbActiveTitle = "";
        }

        private string _dbLastLog = "";

        private void Log(string message)
        {
            try
            {
                var home = Environment.GetEnvironmentVariable("DSH_HOME");
                if (string.IsNullOrEmpty(home)) home = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dsh");
                var dir = System.IO.Path.Combine(home, "cache", "dsh-task-hud");
                Directory.CreateDirectory(dir);
                File.AppendAllText(System.IO.Path.Combine(dir, "widget.log"), DateTime.Now.ToString("s") + " " + message + Environment.NewLine);
            }
            catch
            {
                /* diagnostics only */
            }
        }

        private void ApplyDoubao(DoubaoObservation obs)
        {
            if (obs == null) return;
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (!obs.Found)
            {
                if (_dbActiveId.Length > 0) FreezeActive("状态待确认（豆包窗口不可用）");
                UpdateMergedAndRender();
                return;
            }

            var id = obs.ConversationId ?? "";
            var title = obs.Title ?? "";
            if (id.Length == 0) id = "title:" + title;

            if (id != _dbActiveId)
            {
                if (_dbActiveId.Length > 0) FreezeActive("状态待确认（已切换会话）");
                var wasFrozenRunning = _dbFrozenMap.ContainsKey(id);
                _dbFrozenMap.Remove(id);
                _dbFrozenAttMap.Remove(id);
                _dbActiveId = id;
                _dbActiveTitle = title;
                _dbRunning = wasFrozenRunning;
                _dbWaiting = false;
                _dbWaitKey = "";
                _dbWaitingDetail = "";
                _dbDetail = "";
                _dbStartedAt = wasFrozenRunning ? now : 0;
                _dbWaitingSince = 0;
                _dbDownSince = 0;
            }
            else
            {
                _dbActiveTitle = title;
            }

            if (obs.Waiting)
            {
                ClearDoubaoCompleted(id);
                _dbRunning = true;
                if (_dbStartedAt == 0) _dbStartedAt = now;
                if (!_dbWaiting || (obs.WaitingKey ?? "") != _dbWaitKey)
                {
                    _dbWaiting = true;
                    _dbWaitKey = obs.WaitingKey ?? (id + ":wait");
                    _dbWaitingSince = now;
                    _dbWaitingDetail = obs.Detail ?? "待你确认";
                    _dbDownSince = 0;
                    if (_soundEnabled) PlayCue("attention.wav", false);
                }
                else
                {
                    _dbWaitingDetail = obs.Detail ?? _dbWaitingDetail;
                }
            }
            else if (obs.Running)
            {
                ClearDoubaoCompleted(id);
                _dbRunning = true;
                _dbWaiting = false;
                _dbWaitKey = "";
                _dbWaitingDetail = "";
                _dbDownSince = 0;
                _dbDetail = obs.Detail ?? "正在工作中";
                if (_dbStartedAt == 0) _dbStartedAt = now;
            }
            else
            {
                _dbWaiting = false;
                _dbWaitKey = "";
                _dbWaitingDetail = "";
                if (_dbRunning)
                {
                    if (_dbDownSince == 0) _dbDownSince = now;
                    if (now - _dbDownSince >= 1500)
                    {
                        var completedAt = now;
                        var key = id + ":" + completedAt;
                        var row = NewRow();
                        row["key"] = key;
                        row["source"] = "doubao";
                        row["sessionId"] = id;
                        row["title"] = _dbActiveTitle;
                        row["project"] = "";
                        row["detail"] = "已完成，结果已准备好";
                        row["completedAt"] = completedAt;
                        row["durationMs"] = Math.Max(0, completedAt - (_dbStartedAt > 0 ? _dbStartedAt : completedAt));
                        _dbCompletedMap[key] = row;
                        if (_soundEnabled) PlayCue("done.wav", false);
                        _dbRunning = false;
                        _dbStartedAt = 0;
                        _dbDownSince = 0;
                    }
                }
            }
            var signature = "doubao found=" + (obs.Found ? "1" : "0") + " id=" + id + " active=" + _dbActiveId + " running=" + (_dbRunning ? "1" : "0") +
                " waiting=" + (_dbWaiting ? "1" : "0") + " detail=" + (obs.Detail ?? "");
            if (signature != _dbLastLog)
            {
                _dbLastLog = signature;
                Log(signature);
            }
            UpdateMergedAndRender();
        }

        private void UpdateMergedAndRender()
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var dshFresh = _dshConnected && _dshUpdatedAt > 0 && now - _dshUpdatedAt <= 75000;
            if (dshFresh) _dshNotice = "";
            else if (_dshConnected && _dshUpdatedAt > 0) _dshNotice = "DSH 状态待确认 · 提醒暂不可用";
            else if (_dshHadData && _dshOfflineAt != DateTime.MinValue && (DateTime.Now - _dshOfflineAt).TotalSeconds < 120) _dshNotice = "DSH 未连接 · 仅监控豆包";
            else _dshNotice = "";
            if (!_dshConnected && _dshOfflineAt != DateTime.MinValue && (DateTime.Now - _dshOfflineAt).TotalSeconds >= 120) _dshHadData = false;

            var expired = new List<string>();
            foreach (var pair in _dbCompletedMap)
            {
                var completedAt = Num(pair.Value, "completedAt", 0);
                if (now - completedAt > 300000 || _doubaoAcked.Contains(pair.Key)) expired.Add(pair.Key);
            }
            foreach (var key in expired) _dbCompletedMap.Remove(key);

            var expiredFrozen = new List<string>();
            foreach (var pair in _dbFrozenMap)
            {
                var frozenAt = Num(pair.Value, "frozenAt", 0);
                if (frozenAt > 0 && now - frozenAt > 600000) expiredFrozen.Add(pair.Key);
            }
            foreach (var key in expiredFrozen) _dbFrozenMap.Remove(key);
            var expiredFrozenAtt = new List<string>();
            foreach (var pair in _dbFrozenAttMap)
            {
                var frozenAt = Num(pair.Value, "frozenAt", 0);
                if (frozenAt > 0 && now - frozenAt > 600000) expiredFrozenAtt.Add(pair.Key);
            }
            foreach (var key in expiredFrozenAtt) _dbFrozenAttMap.Remove(key);

            var attention = new List<Dictionary<string, object>>();
            if (dshFresh) attention.AddRange(_dshAttention);
            var waiting = BuildDoubaoAttentionRow();
            if (waiting != null) attention.Add(waiting);
            foreach (var frozen in _dbFrozenAttMap.Values) attention.Add(frozen);

            var completed = new List<Dictionary<string, object>>();
            if (dshFresh) completed.AddRange(_dshCompleted);
            foreach (var row in _dbCompletedMap.Values) completed.Add(row);
            completed.Sort((left, right) => Num(right, "completedAt", 0).CompareTo(Num(left, "completedAt", 0)));

            var running = new List<Dictionary<string, object>>();
            if (dshFresh) running.AddRange(_dshRunning);
            running.AddRange(BuildDoubaoRunningRows());

            _attention = attention;
            _completed = completed;
            _running = running;

            var focus = attention.Count > 0 ? attention[0] : (running.Count > 0 ? running[0] : (completed.Count > 0 ? completed[0] : null));
            _primarySessionId = focus != null ? Str(focus, "sessionId") : "";
            _primarySource = focus != null && Str(focus, "source").Length > 0 ? Str(focus, "source") : "deepseek";

            var total = attention.Count + completed.Count + running.Count;
            if (total == 0)
            {
                if (_dshNotice.Length > 0)
                {
                    ShowStale(_dshNotice);
                    return;
                }
                HideCapsule();
                return;
            }

            _stale = false;
            _staleLabel.Visibility = Visibility.Collapsed;
            UpdateChromeVisibility();
            UpdatePills(attention.Count, completed.Count, running.Count);
            var hasAttention = attention.Count > 0;
            _card.BorderBrush = hasAttention ? BorderAttention : BorderNormal;
            _card.BorderThickness = new Thickness(hasAttention ? 1.4 : 1);
            _card.Background = hasAttention ? CardAttention : CardBrush;
            ShowCapsule();
            RebuildSections();
            UpdateWindowSize();
        }

        private static string Str(Dictionary<string, object> state, string key)
        {
            object value;
            return state != null && state.TryGetValue(key, out value) && value != null ? Convert.ToString(value, CultureInfo.InvariantCulture) : "";
        }

        private static long Num(Dictionary<string, object> state, string key, long fallback)
        {
            object value;
            if (state == null || !state.TryGetValue(key, out value) || value == null) return fallback;
            try
            {
                return Convert.ToInt64(value, CultureInfo.InvariantCulture);
            }
            catch
            {
                return fallback;
            }
        }

        private static List<Dictionary<string, object>> DictList(Dictionary<string, object> state, string key)
        {
            var list = new List<Dictionary<string, object>>();
            object raw;
            if (state == null || !state.TryGetValue(key, out raw) || raw == null) return list;
            var sequence = raw as System.Collections.IEnumerable;
            if (sequence == null || raw is string) return list;
            foreach (var item in sequence)
            {
                var dict = item as Dictionary<string, object>;
                if (dict != null) list.Add(dict);
            }
            return list;
        }

        private void UpdatePills(int attention, int completed, int running)
        {
            _pillAttentionText.Text = "需你处理 " + attention;
            _pillCompletedText.Text = "已完成 " + completed;
            _pillRunningText.Text = "正在进行 " + running;
            _pillAttention.Opacity = attention > 0 ? 1 : 0.35;
            _pillCompleted.Opacity = completed > 0 ? 1 : 0.35;
            _pillRunning.Opacity = running > 0 ? 1 : 0.35;
            _railAttentionText.Text = attention.ToString(CultureInfo.InvariantCulture);
            _railCompletedText.Text = completed.ToString(CultureInfo.InvariantCulture);
            _railRunningText.Text = running.ToString(CultureInfo.InvariantCulture);
            _railAttentionText.Opacity = attention > 0 ? 1 : 0.35;
            _railCompletedText.Opacity = completed > 0 ? 1 : 0.35;
            _railRunningText.Opacity = running > 0 ? 1 : 0.35;
        }

        /// <summary>Switch between the horizontal pill row and the minimized right-edge rail.</summary>
        private void UpdateChromeVisibility()
        {
            if (_stale) return;
            var railMode = IsRightDock() && !_expanded;
            _titleLabel.Visibility = _expanded ? Visibility.Visible : Visibility.Collapsed;
            _pillPanel.Visibility = railMode ? Visibility.Collapsed : Visibility.Visible;
            _railPanel.Visibility = railMode ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowStale(string notice)
        {
            _stale = true;
            _staleLabel.Text = string.IsNullOrEmpty(notice) ? "状态待确认 · 提醒暂不可用" : notice;
            _titleLabel.Visibility = Visibility.Visible;
            _staleLabel.Visibility = Visibility.Visible;
            _pillPanel.Visibility = Visibility.Collapsed;
            _railPanel.Visibility = Visibility.Collapsed;
            _scroll.Visibility = Visibility.Collapsed;
            _footer.Visibility = Visibility.Collapsed;
            _expanded = false;
            _card.BorderBrush = BorderAttention;
            _card.Background = CardAttention;
            _card.BorderThickness = new Thickness(1.4);
            if (!_shownOnce)
            {
                PositionTopCenter();
                Show();
                _shownOnce = true;
            }
            else if (Visibility != Visibility.Visible) Show();
            Width = ExpandedWidth;
            Height = CollapsedHeight;
            RepositionForSnap();
        }

        private void ShowCapsule()
        {
            if (!_shownOnce)
            {
                PositionTopCenter();
                Show();
                _shownOnce = true;
            }
            else if (Visibility != Visibility.Visible)
            {
                Show();
            }
        }

        private void HideCapsule()
        {
            Collapse();
            if (_shownOnce && Visibility == Visibility.Visible) Hide();
        }

        private void Expand()
        {
            if (_stale) return;
            var total = _attention.Count + _completed.Count + _running.Count;
            if (total == 0) return;
            if (_collapseTimer != null)
            {
                _collapseTimer.Stop();
                _collapseTimer = null;
            }
            if (_expanded) return;
            _expanded = true;
            _scroll.Visibility = Visibility.Visible;
            _footer.Visibility = Visibility.Visible;
            UpdateWindowSize();
        }

        private void ScheduleCollapse()
        {
            if (_collapseTimer != null) return;
            _collapseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _collapseTimer.Tick += (s, e) =>
            {
                _collapseTimer.Stop();
                _collapseTimer = null;
                // Hover expansion from the right-edge rail hides the rail
                // element the pointer was over; WPF may report IsMouseOver
                // false until the next mouse move even though the pointer is
                // still inside the newly expanded window. Check geometry too.
                if (_expanded && !_card.IsMouseOver && !IsPointerInsideWindow()) Collapse();
            };
            _collapseTimer.Start();
        }

        private bool IsPointerInsideWindow()
        {
            try
            {
                var point = Mouse.GetPosition(this);
                return point.X >= 0 && point.Y >= 0 && point.X <= ActualWidth && point.Y <= ActualHeight;
            }
            catch
            {
                return false;
            }
        }

        private void Collapse()
        {
            _expanded = false;
            _scroll.Visibility = Visibility.Collapsed;
            _footer.Visibility = Visibility.Collapsed;
            UpdateWindowSize();
        }

        private void UpdateWindowSize()
        {
            var railMode = IsRightDock() && !_expanded && !_stale;
            if (railMode)
            {
                Width = RightRailWidth;
                UpdateChromeVisibility();
                _railPanel.Measure(new Size(100, double.PositiveInfinity));
                Height = Math.Max(96, 56 + _railPanel.DesiredSize.Height);
            }
            else
            {
                Width = ExpandedWidth;
                Height = _expanded ? CollapsedHeight + _scroll.Height + ExpandedChrome : CollapsedHeight;
                UpdateChromeVisibility();
            }
            RepositionForSnap();
        }

        private void RebuildSections()
        {
            var signature = new StringBuilder();
            signature.Append(_dshNotice).Append('|');
            AppendSignature(signature, _attention);
            signature.Append('|');
            AppendSignature(signature, _completed);
            signature.Append('|');
            AppendSignature(signature, _running);
            var next = signature.ToString();
            if (next == _sectionsSignature) return;
            _sectionsSignature = next;

            _sectionsPanel.Children.Clear();
            _timerBindings.Clear();
            if (_dshNotice.Length > 0)
            {
                _sectionsPanel.Children.Add(BuildNotice(_dshNotice));
            }
            if (_attention.Count > 0)
            {
                _sectionsPanel.Children.Add(BuildSection(_attention, "attention", Amber, SectionAmberBg, SectionAmberBorder, "需要你处理", false));
            }
            if (_completed.Count > 0)
            {
                _sectionsPanel.Children.Add(BuildSection(_completed, "completed", Green, SectionGreenBg, SectionGreenBorder, "已完成", true));
            }
            if (_running.Count > 0)
            {
                _sectionsPanel.Children.Add(BuildSection(_running, "running", Blue, SectionBlueBg, SectionBlueBorder, "正在进行", false));
            }
            _sectionsPanel.Measure(new Size(558, double.PositiveInfinity));
            var desired = _sectionsPanel.DesiredSize.Height;
            _scroll.Height = Math.Min(352, Math.Max(60, desired + 2));
            if (_expanded) UpdateWindowSize();
        }

        private Border BuildNotice(string text)
        {
            return new Border
            {
                Background = SectionAmberBg,
                BorderBrush = SectionAmberBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 0, 8),
                Child = new TextBlock
                {
                    Text = text,
                    FontSize = 10.5,
                    Foreground = Amber,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            };
        }

        private static void AppendSignature(StringBuilder builder, List<Dictionary<string, object>> rows)
        {
            foreach (var row in rows)
            {
                builder.Append(Str(row, "key")).Append('|')
                    .Append(Str(row, "source")).Append('|')
                    .Append(Str(row, "sessionId")).Append('|')
                    .Append(Str(row, "title")).Append('|')
                    .Append(Str(row, "project")).Append('|')
                    .Append(Str(row, "detail")).Append('|')
                    .Append(Str(row, "kind")).Append('|')
                    .Append(Num(row, "startedAt", 0)).Append('|')
                    .Append(Num(row, "waitingSince", 0)).Append('|')
                    .Append(Num(row, "completedAt", 0)).Append('|')
                    .Append(Num(row, "durationMs", -1)).Append('\u0001');
            }
        }

        private Border BuildSection(List<Dictionary<string, object>> rows, string kind, Brush color, Brush bg, Brush border, string title, bool showAck)
        {
            var stack = new StackPanel();
            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var headerText = new TextBlock
            {
                Text = title + " " + rows.Count,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = color,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(headerText, 0);
            header.Children.Add(headerText);
            if (showAck)
            {
                var ack = new Button
                {
                    Content = "已查看",
                    FontSize = 10,
                    Foreground = TextMuted,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(4, 1, 4, 1),
                    Cursor = Cursors.Hand,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                ack.Click += (s, e) =>
                {
                    e.Handled = true;
                    MarkAllViewed();
                };
                Grid.SetColumn(ack, 1);
                header.Children.Add(ack);
            }
            stack.Children.Add(header);

            var sourceOrder = new List<string>();
            var groups = new Dictionary<string, List<Dictionary<string, object>>>();
            foreach (var row in rows)
            {
                var source = Str(row, "source");
                if (source.Length == 0) source = "deepseek";
                if (!groups.ContainsKey(source))
                {
                    groups[source] = new List<Dictionary<string, object>>();
                    sourceOrder.Add(source);
                }
                groups[source].Add(row);
            }
            foreach (var source in sourceOrder)
            {
                var sourceColor = SourceColor(source);
                var groupHeader = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 2) };
                groupHeader.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = sourceColor, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
                groupHeader.Children.Add(new TextBlock
                {
                    Text = SourceLabel(source) + " " + groups[source].Count,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = sourceColor,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                stack.Children.Add(groupHeader);
                foreach (var row in groups[source])
                {
                    stack.Children.Add(BuildRow(row, kind, color));
                }
            }

            return new Border
            {
                Background = bg,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 8),
                Child = stack,
            };
        }

        private UIElement BuildRow(Dictionary<string, object> row, string sectionKind, Brush sectionColor)
        {
            var kind = Str(row, "kind");
            var detailColor = TextMuted;
            var dotColor = sectionColor;
            if (sectionKind == "attention")
            {
                if (kind == "error")
                {
                    dotColor = Red;
                    detailColor = Red;
                }
                else
                {
                    dotColor = Amber;
                    detailColor = Amber;
                }
            }
            else if (sectionKind == "completed")
            {
                dotColor = Green;
                detailColor = TextMuted;
            }
            else
            {
                dotColor = Blue;
                detailColor = TextMuted;
            }

            var dotHolder = new Grid { Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0) };
            dotHolder.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = dotColor, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left });
            Grid.SetColumn(dotHolder, 0);

            var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var line1 = new Grid();
            line1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var project = Str(row, "project");
            if (project.Length > 0)
            {
                var projectText = new TextBlock
                {
                    Text = project,
                    FontSize = 10,
                    Foreground = TextMuted,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0),
                    MaxWidth = 120,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                Grid.SetColumn(projectText, 0);
                line1.Children.Add(projectText);
            }
            var titleText = new TextBlock
            {
                Text = Str(row, "title"),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = sectionKind == "completed" ? TextMuted : TextPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(titleText, 1);
            line1.Children.Add(titleText);
            content.Children.Add(line1);
            content.Children.Add(new TextBlock
            {
                Text = Str(row, "detail"),
                FontSize = 10.5,
                Foreground = detailColor,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0),
            });
            Grid.SetColumn(content, 1);

            var timeText = new TextBlock
            {
                FontSize = 11,
                Foreground = sectionKind == "attention" ? Amber : TextMuted,
                FontFamily = new FontFamily("Consolas, Cascadia Mono, Segoe UI"),
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(8, 3, 0, 0),
                MinWidth = 40,
                TextAlignment = TextAlignment.Right,
            };
            var binding = new TimerBinding { Block = timeText };
            if (sectionKind == "completed")
            {
                binding.IsFixed = true;
                binding.Fixed = Num(row, "durationMs", 0);
            }
            else if (sectionKind == "attention")
            {
                binding.Start = Num(row, "waitingSince", 0);
                if (binding.Start <= 0) binding.Start = Num(row, "startedAt", 0);
            }
            else
            {
                binding.Start = Num(row, "startedAt", 0);
            }
            if (binding.Start <= 0 && !binding.IsFixed) binding.Start = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _timerBindings.Add(binding);
            UpdateTimer(binding);
            Grid.SetColumn(timeText, 2);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(dotHolder);
            grid.Children.Add(content);
            grid.Children.Add(timeText);

            var border = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 6, 8, 6),
                Background = Brushes.Transparent,
                Child = grid,
                Cursor = Cursors.Hand,
            };
            var sessionId = Str(row, "sessionId");
            var source = Str(row, "source");
            var completionKey = Str(row, "key");
            border.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                if (sectionKind == "completed" && completionKey.Length > 0)
                {
                    AcknowledgeRow(row);
                }
                JumpTo(sessionId, source);
            };
            border.MouseEnter += (s, e) => border.Background = RowHover;
            border.MouseLeave += (s, e) => border.Background = Brushes.Transparent;
            return border;
        }

        private void UpdateTimers()
        {
            foreach (var binding in _timerBindings) UpdateTimer(binding);
        }

        private void UpdateTimer(TimerBinding binding)
        {
            var elapsed = binding.IsFixed
                ? binding.Fixed
                : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - binding.Start;
            if (elapsed < 0) elapsed = 0;
            binding.Block.Text = FormatDuration(elapsed);
        }

        private static string FormatDuration(long ms)
        {
            if (ms < 0) ms = 0;
            var total = TimeSpan.FromMilliseconds(ms);
            var minutes = (int)total.TotalMinutes;
            var seconds = total.Seconds;
            if (minutes >= 60) return string.Format("{0}:{1:00}:{2:00}", minutes / 60, minutes % 60, seconds);
            return string.Format("{0}:{1:00}", minutes, seconds);
        }

        private static Brush SourceColor(string source)
        {
            return source == "doubao" ? SourceDoubao : SourceDeepSeek;
        }

        private static string SourceLabel(string source)
        {
            return source == "doubao" ? "豆包工作" : "DeepSeek";
        }

        private void AcknowledgeRow(Dictionary<string, object> row)
        {
            var key = Str(row, "key");
            if (key.Length == 0) return;
            if (Str(row, "source") == "doubao")
            {
                _doubaoAcked.Add(key);
                UpdateMergedAndRender();
                return;
            }
            var ignored = AcknowledgeKey(key);
        }

        private async Task AcknowledgeKey(string key)
        {
            var keys = new List<string>();
            keys.Add(key);
            await Acknowledge(keys);
        }

        private void MarkAllViewed()
        {
            var keys = new List<string>();
            foreach (var row in _completed)
            {
                var key = Str(row, "key");
                if (key.Length == 0) continue;
                if (Str(row, "source") == "doubao") _doubaoAcked.Add(key);
                else keys.Add(key);
            }
            if (keys.Count > 0)
            {
                var ignored = Acknowledge(keys);
            }
            UpdateMergedAndRender();
        }

        private async Task Acknowledge(List<string> keys)
        {
            if (keys.Count == 0) return;
            try
            {
                var data = new Dictionary<string, object>();
                data["keys"] = keys;
                var payload = _json.Serialize(data);
                await _http.PostAsync("http://127.0.0.1:" + _port + "/ack", new StringContent(payload, Encoding.UTF8, "text/plain"));
            }
            catch
            {
                /* next poll may still show it; harmless */
            }
        }

        private void JumpTo(string sessionId, string source)
        {
            if (string.IsNullOrEmpty(sessionId)) return;
            if (source == "doubao")
            {
                Native.ActivateWindowByTitle("豆包");
                DoubaoUia.ActivateConversation(sessionId);
                return;
            }
            Native.ActivateDshWindow();
            var ignored = PostFocus(sessionId, source);
        }

        private async Task PostFocus(string sessionId, string source)
        {
            try
            {
                var data = new Dictionary<string, object>();
                data["sessionId"] = sessionId;
                data["source"] = source;
                var payload = _json.Serialize(data);
                await _http.PostAsync("http://127.0.0.1:" + _port + "/focus", new StringContent(payload, Encoding.UTF8, "text/plain"));
            }
            catch
            {
                /* the Host will retry on the next poll */
            }
        }

        private void PreviewCues()
        {
            PlayCue("attention.wav", true);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                PlayCue("done.wav", true);
            };
            timer.Start();
        }

        private void PlayCue(string file, bool force)
        {
            if (!_soundEnabled && !force) return;
            var home = Environment.GetEnvironmentVariable("DSH_HOME");
            if (string.IsNullOrEmpty(home)) home = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dsh");
            var dir = System.IO.Path.Combine(home, "cache", "dsh-task-hud");
            var path = System.IO.Path.Combine(dir, file);
            var exists = false;
            var played = false;
            var note = string.Empty;
            try
            {
                exists = File.Exists(path);
                if (exists)
                {
                    // SND_FILENAME | SND_ASYNC | SND_NODEFAULT
                    played = Native.PlaySound(path, IntPtr.Zero, 0x00020000 | 0x0001 | 0x0002);
                }
            }
            catch (Exception error)
            {
                note = error.Message;
            }
            try
            {
                Directory.CreateDirectory(dir);
                File.AppendAllText(
                    System.IO.Path.Combine(dir, "widget.log"),
                    DateTime.Now.ToString("s") + " cue " + file + " exists=" + exists + " played=" + played + (force ? " preview" : string.Empty) +
                    (note.Length > 0 ? " error=" + note : string.Empty) + Environment.NewLine);
            }
            catch
            {
                /* diagnostics only */
            }
            if (played) return;
            try
            {
                if (exists)
                {
                    var player = new System.Media.SoundPlayer(path);
                    player.Play();
                }
            }
            catch
            {
                /* audio is best effort */
            }
        }

        private static bool IsAutostartEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    return key != null && key.GetValue("DSH Task HUD") != null;
                }
            }
            catch
            {
                return false;
            }
        }

        private static void SetAutostart(bool enabled)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key == null) return;
                    if (enabled)
                    {
                        // Launch the island itself: it monitors Doubao on its own
                        // and discovers the DSH bridge when DSH is running.
                        var exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
                        key.SetValue("DSH Task HUD", "\"" + exe + "\"");
                    }
                    else
                    {
                        key.DeleteValue("DSH Task HUD", false);
                    }
                }
            }
            catch
            {
                /* registry is best effort */
            }
        }
    }

    internal static class Native
    {
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        private const int SW_RESTORE = 9;

        [System.Runtime.InteropServices.DllImport("winmm.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        public static extern bool PlaySound(string sound, IntPtr module, uint flags);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr hWnd, int command);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint attach, uint attachTo, bool flag);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        public static void ActivateDshWindow()
        {
            ActivateWindowByTitle("DeepSeek Harness", "DeepSeek");
        }

        public static void ActivateWindowByTitle(string titleContains)
        {
            ActivateWindowByTitle(titleContains, null);
        }

        private static void ActivateWindowByTitle(string titleContains, string processContains)
        {
            IntPtr target = IntPtr.Zero;
            EnumWindows((hWnd, lParam) =>
            {
                if (!IsWindowVisible(hWnd)) return true;
                var buffer = new StringBuilder(512);
                GetWindowText(hWnd, buffer, buffer.Capacity);
                var title = buffer.ToString();
                if (title.IndexOf(titleContains, StringComparison.OrdinalIgnoreCase) < 0) return true;
                if (processContains != null)
                {
                    uint pid;
                    GetWindowThreadProcessId(hWnd, out pid);
                    try
                    {
                        if (System.Diagnostics.Process.GetProcessById((int)pid).ProcessName.IndexOf(processContains, StringComparison.OrdinalIgnoreCase) < 0) return true;
                    }
                    catch
                    {
                        return true;
                    }
                }
                target = hWnd;
                return false;
            }, IntPtr.Zero);

            if (target == IntPtr.Zero) return;
            ShowWindowAsync(target, SW_RESTORE);
            var foreground = GetForegroundWindow();
            uint foregroundThread = 0;
            if (foreground != IntPtr.Zero)
            {
                uint ignored;
                foregroundThread = GetWindowThreadProcessId(foreground, out ignored);
            }
            uint currentThread = GetCurrentThreadId();
            if (foregroundThread != 0) AttachThreadInput(foregroundThread, currentThread, true);
            SetForegroundWindow(target);
            if (foregroundThread != 0) AttachThreadInput(foregroundThread, currentThread, false);
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            var port = 47654;
            if (args.Length > 0) int.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out port);
            if (port <= 0) port = 47654;

            var logDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dsh", "cache", "dsh-task-hud");
            try
            {
                System.IO.Directory.CreateDirectory(logDir);
                System.IO.File.AppendAllText(System.IO.Path.Combine(logDir, "widget.log"), DateTime.Now.ToString("s") + " start port=" + port + Environment.NewLine);
            }
            catch { }

            try
            {
                bool created;
                using (var mutex = new Mutex(true, "Global\\DshTaskHudWidget", out created))
                {
                    if (!created) return;

                    try
                    {
                        System.IO.File.WriteAllText(System.IO.Path.Combine(logDir, "widget.pid"), System.Diagnostics.Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture));
                    }
                    catch
                    {
                        /* pid is only used by the Host to avoid duplicate launches */
                    }

                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.Run(new HudWindow(port));
                }
            }
            catch (Exception error)
            {
                try
                {
                    System.IO.File.AppendAllText(System.IO.Path.Combine(logDir, "widget.log"), DateTime.Now.ToString("s") + " FATAL " + error + Environment.NewLine);
                }
                catch { }
            }
        }
    }
}
