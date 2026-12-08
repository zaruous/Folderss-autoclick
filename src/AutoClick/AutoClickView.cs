using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Folderss.Plugins;

namespace AutoClick
{
    /// <summary>
    /// AutoClick 화면. 원본 AutoClick 2.1의 구성(클릭·횟수·단축키·간격·옵션·위치 기록)을 옮기고 예약(시작 시각·종료 시각)을 더했다.
    /// 전역 단축키는 이 창 핸들에 등록하므로 창이 열려 있는 동안만 동작하고, 창을 닫으면 클릭도(예약 대기도) 멈춘다.
    /// </summary>
    internal sealed class AutoClickView : UserControl
    {
        private const int StartHotkeyId = 1;
        private const int RecordHotkeyId = 2;

        /// <summary>버튼으로 시작하면 포인터가 [시작] 버튼 위에 있으므로, 클릭할 곳으로 옮길 시간을 준다.</summary>
        private const int StartDelaySeconds = 3;

        private readonly IPluginManager _manager;
        private readonly AutoClickSettings _settings;
        private readonly DispatcherTimer _progressTimer;
        private readonly DispatcherTimer _countdownTimer;
        private readonly DispatcherTimer _clockTimer;

        private ComboBox _button;
        private ComboBox _clickType;
        private CheckBox _counterEnabled;
        private TextBox _counterLimit;
        private ComboBox _startModifier;
        private ComboBox _startKey;
        private ComboBox _recordModifier;
        private ComboBox _recordKey;
        private TextBox _hours;
        private TextBox _minutes;
        private TextBox _seconds;
        private TextBox _tenths;
        private TextBox _hundredths;
        private TextBox _thousandths;
        private TextBlock _intervalTotal;
        private ScheduleRow _scheduleStart;
        private ScheduleRow _scheduleUntil;
        private CheckBox _freezePointer;
        private CheckBox _keepOnTop;
        private CheckBox _hideWhileClicking;
        private CheckBox _showOnStop;
        private CheckBox _smartClick;
        private TextBlock _pointsTitle;
        private ListBox _points;
        private FrameworkElement _options;
        private Button _startButton;
        private TextBlock _status;
        private TextBlock _clickCount;
        private CheckBox _keepAwake;
        private CheckBox _powerPlan;
        private TextBlock _powerInfo;

        private Window _window;
        private bool _closed;
        private HotkeyHost _hotkeys;
        private ClickRunner _runner;
        private int _lastClicks;
        private int _countdown;
        private bool _hidePending;
        private bool _hiddenByRun;
        private string _runNote;
        private bool _awakeActive;
        private string _powerNote;

        public AutoClickView(IPluginManager manager)
        {
            _manager = manager;
            _settings = AutoClickSettings.Load(manager);

            _progressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _progressTimer.Tick += (s, e) => ShowProgress();
            _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _countdownTimer.Tick += CountdownTimer_Tick;
            _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _clockTimer.Tick += (s, e) => ShowScheduleHints();

            Content = BuildContent();
            RefreshPoints();
            ShowIntervalTotal();
            ShowScheduleHints();
            ShowClickCount();
            UpdateStartButton();
            SetStatus(IdleMessage());

            Loaded += View_Loaded;
        }

        /// <summary>창이 닫혀 클릭·단축키를 모두 정리하고 설정을 저장한 뒤.</summary>
        public event EventHandler Closed;

        /// <summary>창에 붙어 있고 아직 닫히지 않았는지.</summary>
        public bool IsOpen { get { return _window != null && !_closed; } }

        /// <summary>창을 앞으로 가져온다. 클릭 중이라 숨긴 창이면 다시 보인다.</summary>
        public void BringToFront()
        {
            if (!IsOpen)
                return;
            if (!_window.IsVisible)
                _window.Show();
            if (_window.WindowState == WindowState.Minimized)
                _window.WindowState = WindowState.Normal;
            _window.Activate();
        }

        // ── 화면 구성 ──────────────────────────────────────────────

        private UIElement BuildContent()
        {
            _button = Combo(new[] { "왼쪽", "오른쪽", "가운데" }, (int)_settings.Button);
            _clickType = Combo(new[] { "싱글 클릭", "더블 클릭", "이동만 (클릭 안 함)" }, _settings.MoveOnly ? 2 : _settings.DoubleClick ? 1 : 0);
            _clickType.SelectionChanged += (s, e) => UpdateFreezePointerEnabled();
            var click = Section("클릭", Stack(Labeled("마우스", 48, _button), Labeled("방식", 48, _clickType)));

            _counterEnabled = Check("횟수 제한", _settings.CounterEnabled);
            _counterLimit = NumberBox(_settings.CounterLimit, 999999, 72);
            var counter = Section("횟수", Stack(_counterEnabled, Row(_counterLimit, Hint("회 후 멈춤"))));

            _startModifier = ModifierCombo(_settings.StartHotkey);
            _startKey = KeyCombo(_settings.StartHotkey);
            _recordModifier = ModifierCombo(_settings.RecordHotkey);
            _recordKey = KeyCombo(_settings.RecordHotkey);
            foreach (var combo in new[] { _startModifier, _startKey, _recordModifier, _recordKey })
                combo.SelectionChanged += (s, e) => RegisterHotkeys();
            var hotkeys = Section("단축키 (어느 창에서나)", Stack(
                Labeled("시작/중지", 64, Row(_startModifier, Hint("+"), _startKey)),
                Labeled("위치 기록", 64, Row(_recordModifier, Hint("+"), _recordKey))));

            var ms = _settings.IntervalMs;
            _hours = NumberBox(ms / 3600000, 99, 44);
            _minutes = NumberBox(ms / 60000 % 60, 59, 44);
            _seconds = NumberBox(ms / 1000 % 60, 59, 44);
            _tenths = NumberBox(ms / 100 % 10, 9, 36);
            _hundredths = NumberBox(ms / 10 % 10, 9, 36);
            _thousandths = NumberBox(ms % 10, 9, 36);
            _intervalTotal = Hint("");
            foreach (var box in new[] { _hours, _minutes, _seconds, _tenths, _hundredths, _thousandths })
                box.TextChanged += (s, e) => ShowIntervalTotal();
            var interval = Section("클릭 간격", Row(
                Unit(_hours, "시간"), Unit(_minutes, "분"), Unit(_seconds, "초"),
                Unit(_tenths, "1/10초"), Unit(_hundredths, "1/100초"), Unit(_thousandths, "1/1000초"),
                _intervalTotal));

            _scheduleStart = new ScheduleRow("예약 시작", _settings.ScheduleStartEnabled, _settings.ScheduleStartTime);
            _scheduleUntil = new ScheduleRow("종료 시각 (until)", _settings.ScheduleUntilEnabled, _settings.ScheduleUntilTime);
            foreach (var row in new[] { _scheduleStart, _scheduleUntil })
                row.Changed += (s, e) => ScheduleChanged();
            var schedule = Section("예약 (날짜는 오늘이 기본)", Stack(_scheduleStart.View, _scheduleUntil.View));

            _freezePointer = Check("포인터 고정 (시작한 위치에서만 클릭)", _settings.FreezePointer);
            _keepOnTop = Check("항상 위", _settings.KeepOnTop);
            _keepOnTop.Click += (s, e) =>
            {
                if (IsOpen)
                    _window.Topmost = _keepOnTop.IsChecked == true;
            };
            _hideWhileClicking = Check("클릭하는 동안 창 숨기기", _settings.HideWhileClicking);
            _showOnStop = Check("멈추면 창을 앞으로", _settings.ShowOnStop);
            var options = Section("옵션", Stack(_freezePointer, _keepOnTop, _hideWhileClicking, _showOnStop));

            _smartClick = Check("기록한 위치를 차례로 클릭 (Smart Click)", _settings.SmartClick);
            _smartClick.Click += (s, e) => UpdateFreezePointerEnabled();
            UpdateFreezePointerEnabled();
            _pointsTitle = Hint("");
            _pointsTitle.Margin = new Thickness(0, 4, 0, 4);
            _points = new ListBox { Height = 88, SelectionMode = SelectionMode.Extended };
            _points.Loaded += (s, e) => ThemeListBox(_points);
            var buttons = Row(Btn("선택 삭제", RemoveSelectedPoints), Btn("모두 지우기", ClearPoints));
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            var smartPanel = new DockPanel();
            DockPanel.SetDock(_smartClick, Dock.Top);
            DockPanel.SetDock(_pointsTitle, Dock.Top);
            DockPanel.SetDock(buttons, Dock.Bottom);
            smartPanel.Children.Add(_smartClick);
            smartPanel.Children.Add(_pointsTitle);
            smartPanel.Children.Add(buttons);
            smartPanel.Children.Add(_points);
            var smart = Section("위치 기록", smartPanel);

            var settingsArea = new StackPanel();
            settingsArea.Children.Add(Columns(new[] { 1.0, 1.0, 1.35 }, click, counter, hotkeys));
            settingsArea.Children.Add(interval);
            settingsArea.Children.Add(schedule);
            settingsArea.Children.Add(Columns(new[] { 1.0, 1.5 }, options, smart));
            _options = settingsArea;

            _startButton = new Button { MinWidth = 140, FontWeight = FontWeights.SemiBold, Padding = new Thickness(16, 8, 16, 8) };
            _startButton.Click += (s, e) => Toggle(true);
            _clickCount = Hint("");
            _clickCount.Margin = new Thickness(8, 0, 4, 0);
            _status = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(8, 0, 0, 0)
            };
            var bar = new DockPanel { Margin = new Thickness(1, 6, 1, 0) };
            DockPanel.SetDock(_startButton, Dock.Left);
            DockPanel.SetDock(_clickCount, Dock.Right);
            bar.Children.Add(_startButton);
            bar.Children.Add(_clickCount);
            bar.Children.Add(_status);

            // 클릭 실행과 따로 켜고 끄므로 실행 중 잠기는 설정 영역(_options) 밖에 둔다
            _keepAwake = Check("창이 열려 있는 동안 절전·화면 꺼짐 막기 (OS 설정은 바꾸지 않음)", _settings.KeepAwake);
            _keepAwake.Click += (s, e) => KeepAwakeChanged();
            _powerPlan = Check("전원 옵션의 절전·최대 절전 시간을 '안 함'으로 바꾸기 (창을 닫아도 유지, 끄면 원래 값으로)",
                !string.IsNullOrEmpty(_settings.PowerPlanBackup));
            _powerPlan.Click += (s, e) => PowerPlanChanged();
            _powerInfo = Hint("");
            _powerInfo.TextWrapping = TextWrapping.Wrap;
            _powerInfo.Margin = new Thickness(0, 4, 0, 0);
            var power = Section("절전 방지 (Windows)", Stack(_keepAwake, _powerPlan, _powerInfo));
            power.ToolTip = "사용자가 아무것도 하지 않을 때의 자동 절전만 막습니다.\n"
                + "덮개 닫기·전원 단추·시작 메뉴의 절전, 화면 보호기, 회사 정책의 비활성 화면 잠금은 막지 못합니다.\n"
                + "화면 잠금까지 막아야 하면 클릭 방식 '이동만'으로 실행하세요.";

            var root = new DockPanel { Width = 680, Margin = new Thickness(12) };
            DockPanel.SetDock(bar, Dock.Bottom);
            DockPanel.SetDock(power, Dock.Bottom);
            root.Children.Add(bar);
            root.Children.Add(power);
            root.Children.Add(settingsArea);
            return root;
        }

        /// <summary>
        /// WPF 기본 ListBox 템플릿은 잠기면(실행 중 설정 영역을 막을 때) 바탕을 흰색으로 바꾼다.
        /// Folderss 테마는 색만 정하고 템플릿은 그대로 쓰므로, 바탕·테두리를 테마 색에 고정한다.
        /// </summary>
        private static void ThemeListBox(ListBox list)
        {
            var border = list.Template.FindName("Bd", list) as Border;
            if (border == null)
                return;
            border.SetResourceReference(Border.BackgroundProperty, "PanelBackground");
            border.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        }

        private static Border Section(string title, UIElement content)
        {
            var header = Hint(title);
            header.FontWeight = FontWeights.SemiBold;
            header.Margin = new Thickness(0, 0, 0, 6);
            var panel = new DockPanel();
            DockPanel.SetDock(header, Dock.Top);
            panel.Children.Add(header);
            panel.Children.Add(content);

            var border = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(3),
                Child = panel
            };
            border.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            return border;
        }

        private static Grid Columns(double[] weights, params UIElement[] children)
        {
            var grid = new Grid();
            for (var i = 0; i < children.Length; i++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weights[i], GridUnitType.Star) });
                Grid.SetColumn(children[i], i);
                grid.Children.Add(children[i]);
            }
            return grid;
        }

        private static StackPanel Stack(params UIElement[] children)
        {
            var panel = new StackPanel();
            foreach (var child in children)
                panel.Children.Add(child);
            return panel;
        }

        private static StackPanel Row(params UIElement[] children)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var child in children)
                panel.Children.Add(child);
            return panel;
        }

        private static DockPanel Labeled(string label, double labelWidth, UIElement control)
        {
            var text = new TextBlock { Text = label, Width = labelWidth, VerticalAlignment = VerticalAlignment.Center };
            var panel = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            DockPanel.SetDock(text, Dock.Left);
            panel.Children.Add(text);
            panel.Children.Add(control);
            return panel;
        }

        private static StackPanel Unit(TextBox box, string unit)
        {
            var text = Hint(unit);
            text.Margin = new Thickness(4, 0, 12, 0);
            return Row(box, text);
        }

        private static TextBlock Hint(string text)
        {
            var block = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
            block.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryText");
            return block;
        }

        private static CheckBox Check(string text, bool value)
        {
            return new CheckBox { Content = text, IsChecked = value, Margin = new Thickness(0, 3, 0, 3), VerticalAlignment = VerticalAlignment.Center };
        }

        private static Button Btn(string text, Action action)
        {
            var button = new Button { Content = text, Padding = new Thickness(10, 4, 10, 4) };
            button.Click += (s, e) => action();
            return button;
        }

        private static ComboBox Combo(string[] items, int selectedIndex)
        {
            return new ComboBox { ItemsSource = items, SelectedIndex = Math.Clamp(selectedIndex, 0, items.Length - 1), MinWidth = 96 };
        }

        private static ComboBox ModifierCombo(Hotkey hotkey)
        {
            var names = Hotkey.ModifierOptions.Select(o => o.Key).ToArray();
            var index = Hotkey.ModifierOptions.Select(o => o.Value).ToList().IndexOf(hotkey.Modifiers);
            var combo = Combo(names, Math.Max(0, index));
            combo.MinWidth = 92;
            return combo;
        }

        private static ComboBox KeyCombo(Hotkey hotkey)
        {
            var combo = Combo(Enumerable.Range(1, 12).Select(n => "F" + n).ToArray(), hotkey.FunctionKey - 1);
            combo.MinWidth = 64;
            return combo;
        }

        private static Hotkey SelectedHotkey(ComboBox modifier, ComboBox key)
        {
            return new Hotkey(Hotkey.ModifierOptions[Math.Max(0, modifier.SelectedIndex)].Value, key.SelectedIndex + 1);
        }

        /// <summary>숫자만 받는 입력란. ↑↓ 키와 마우스 휠로 1씩 바꾼다. 범위를 벗어난 값은 읽을 때 max로 자른다.</summary>
        private static TextBox NumberBox(int value, int max, double width)
        {
            var box = new TextBox
            {
                Width = width,
                Padding = new Thickness(4, 3, 4, 3),
                HorizontalContentAlignment = HorizontalAlignment.Right,
                MaxLength = max.ToString(CultureInfo.InvariantCulture).Length,
                Tag = max,
                Text = Math.Clamp(value, 0, max).ToString(CultureInfo.InvariantCulture),
                ToolTip = "↑↓ 키나 마우스 휠로 바꿀 수 있습니다"
            };
            box.PreviewTextInput += (s, e) => e.Handled = !e.Text.All(char.IsDigit);
            box.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Up || e.Key == Key.Down)
                {
                    StepNumber(box, e.Key == Key.Up ? 1 : -1);
                    e.Handled = true;
                }
                else if (e.Key == Key.Space)
                {
                    e.Handled = true;
                }
            };
            box.PreviewMouseWheel += (s, e) =>
            {
                StepNumber(box, e.Delta > 0 ? 1 : -1);
                e.Handled = true;
            };
            box.LostFocus += (s, e) => box.Text = ReadNumber(box).ToString(CultureInfo.InvariantCulture);
            return box;
        }

        private static void StepNumber(TextBox box, int delta)
        {
            box.Text = Math.Clamp(ReadNumber(box) + delta, 0, (int)box.Tag).ToString(CultureInfo.InvariantCulture);
            box.CaretIndex = box.Text.Length;
        }

        private static int ReadNumber(TextBox box)
        {
            int value;
            return int.TryParse(box.Text, NumberStyles.None, CultureInfo.InvariantCulture, out value) ? Math.Min(value, (int)box.Tag) : 0;
        }

        /// <summary>
        /// 예약 한 줄: [사용] 날짜 시 분 초 (남은 시간). 날짜는 창을 열 때마다 오늘로 두고, 시·분·초는 저장한 값을 쓴다.
        /// 끄면 날짜·시각 입력을 막는다.
        /// </summary>
        private sealed class ScheduleRow
        {
            private readonly CheckBox _enabled;
            private readonly DatePicker _date;
            private readonly TextBox _hour;
            private readonly TextBox _minute;
            private readonly TextBox _second;
            private readonly FrameworkElement _inputs;

            public ScheduleRow(string label, bool enabled, TimeSpan time)
            {
                _enabled = Check(label, enabled);
                _enabled.Width = 128;
                _date = new DatePicker
                {
                    SelectedDate = DateTime.Today,
                    Width = 120,
                    Margin = new Thickness(0, 0, 10, 0),
                    VerticalContentAlignment = VerticalAlignment.Center,
                    ToolTip = "기본은 오늘입니다"
                };
                _date.SetResourceReference(Control.BackgroundProperty, "ControlBackground");
                _date.SetResourceReference(Control.ForegroundProperty, "PrimaryText");
                _date.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
                _date.Loaded += (s, e) => ThemeDatePicker(_date);
                _hour = NumberBox(time.Hours, 23, 40);
                _minute = NumberBox(time.Minutes, 59, 40);
                _second = NumberBox(time.Seconds, 59, 40);
                HintText = Hint("");
                _inputs = Row(_date, Unit(_hour, "시"), Unit(_minute, "분"), Unit(_second, "초"));
                View = Row(_enabled, _inputs, HintText);
                View.Margin = new Thickness(0, 1, 0, 1);

                _enabled.Click += (s, e) => OnChanged();
                _date.SelectedDateChanged += (s, e) => OnChanged();
                foreach (var box in new[] { _hour, _minute, _second })
                    box.TextChanged += (s, e) => OnChanged();
                _inputs.IsEnabled = enabled;
            }

            public event EventHandler Changed;

            public StackPanel View { get; }

            /// <summary>오른쪽의 남은 시간 안내.</summary>
            public TextBlock HintText { get; }

            public bool IsEnabled { get { return _enabled.IsChecked == true; } }

            public TimeSpan TimeOfDay { get { return new TimeSpan(ReadNumber(_hour), ReadNumber(_minute), ReadNumber(_second)); } }

            /// <summary>고른 날짜 + 시각. 날짜를 지웠으면 null.</summary>
            public DateTime? At { get { return _date.SelectedDate.HasValue ? _date.SelectedDate.Value.Date + TimeOfDay : (DateTime?)null; } }

            /// <summary>
            /// Folderss 테마에는 DatePicker 스타일이 없어서 어두운 테마에서도 안쪽 입력란이 흰 바탕·흰 테두리로 나온다.
            /// 안쪽 입력란을 테마 색에 연결한다. 달력 팝업은 기본 모양 그대로 둔다.
            /// </summary>
            private static void ThemeDatePicker(DatePicker picker)
            {
                var box = picker.Template.FindName("PART_TextBox", picker) as DatePickerTextBox;
                if (box == null)
                    return;
                box.SetResourceReference(Control.BackgroundProperty, "ControlBackground");
                box.SetResourceReference(Control.ForegroundProperty, "PrimaryText");
                box.SetResourceReference(TextBoxBase.CaretBrushProperty, "PrimaryText");
                box.BorderBrush = Brushes.Transparent;
                // 잠기면(실행 중) 반투명 흰 막을 덮는 부분. 어두운 테마에서 밝게 튀므로 쓰지 않는다
                var disabledVisual = picker.Template.FindName("PART_DisabledVisual", picker) as UIElement;
                if (disabledVisual != null)
                    disabledVisual.Visibility = Visibility.Collapsed;
                box.ApplyTemplate();
                // 기본 템플릿 안쪽의 흰 1px 테두리 두 개
                foreach (var name in new[] { "ContentElement", "watermark_decorator" })
                {
                    var border = box.Template.FindName(name, box) as Border;
                    if (border != null)
                        border.BorderBrush = Brushes.Transparent;
                }
            }

            private void OnChanged()
            {
                _inputs.IsEnabled = IsEnabled;
                var changed = Changed;
                if (changed != null)
                    changed(this, EventArgs.Empty);
            }
        }

        // ── 창·단축키 ──────────────────────────────────────────────

        private void View_Loaded(object sender, RoutedEventArgs e)
        {
            if (_window != null)
                return;
            _window = Window.GetWindow(this);
            if (_window == null)
                return;

            _window.Closed += Window_Closed;
            // Windows 설정에서 절전 시간을 바꾸고 돌아오는 경우를 잡는다
            _window.Activated += (s, args) => SyncPowerPlan();
            FitWindow(_window);
            _window.Topmost = _settings.KeepOnTop;
            _hotkeys = new HotkeyHost(HwndSource.FromHwnd(new WindowInteropHelper(_window).Handle));
            RegisterHotkeys();
            _clockTimer.Start();
            if (_keepAwake.IsChecked == true)
                KeepAwakeChanged();
            SyncPowerPlan();
        }

        /// <summary>본체가 900×600으로 띄운 창을 내용 크기로 줄인다. 본체가 잡아 둔 가운데 위치는 유지한다.</summary>
        private static void FitWindow(Window window)
        {
            var centerX = window.Left + window.ActualWidth / 2;
            var centerY = window.Top + window.ActualHeight / 2;
            window.ResizeMode = ResizeMode.CanMinimize;
            window.SizeToContent = SizeToContent.WidthAndHeight;
            window.UpdateLayout();
            window.Left = centerX - window.ActualWidth / 2;
            window.Top = centerY - window.ActualHeight / 2;
        }

        private void RegisterHotkeys()
        {
            if (_hotkeys == null)
                return;

            var start = SelectedHotkey(_startModifier, _startKey);
            var record = SelectedHotkey(_recordModifier, _recordKey);
            _hotkeys.Unregister(StartHotkeyId);
            _hotkeys.Unregister(RecordHotkeyId);

            string problem = null;
            if (start.Equals(record))
            {
                problem = "시작/중지와 위치 기록 단축키가 같습니다. 서로 다르게 정하세요.";
            }
            else
            {
                var error = _hotkeys.Register(StartHotkeyId, start, () => Toggle(false));
                if (error != null)
                    problem = "시작/중지 단축키(" + start + ")를 등록하지 못했습니다: " + error;
                error = _hotkeys.Register(RecordHotkeyId, record, RecordPoint);
                if (error != null)
                    problem = (problem == null ? "" : problem + " / ") + "위치 기록 단축키(" + record + ")를 등록하지 못했습니다: " + error;
            }

            UpdateStartButton();
            if (IsIdle)
                SetStatus(problem ?? IdleMessage());
        }

        private void Window_Closed(object sender, EventArgs e)
        {
            _closed = true;
            _countdownTimer.Stop();
            _progressTimer.Stop();
            _clockTimer.Stop();
            if (_runner != null)
                _runner.Stop();
            if (_hotkeys != null)
            {
                _hotkeys.Dispose();
                _hotkeys = null;
            }
            if (_awakeActive)
            {
                PowerControl.Release();
                _awakeActive = false;
            }

            try
            {
                CollectSettings();
                _settings.Save(_manager);
            }
            catch (Exception ex)
            {
                MessageBox.Show("AutoClick 설정을 저장하지 못했습니다.\n" + ex.Message, "AutoClick", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            var closed = Closed;
            if (closed != null)
                closed(this, EventArgs.Empty);
        }

        // ── 시작·중지 ──────────────────────────────────────────────

        private bool IsIdle { get { return _runner == null && !_countdownTimer.IsEnabled; } }

        /// <summary>
        /// 시작/중지 단축키와 [시작] 버튼. 카운트다운 중이면 취소, 클릭 중이거나 예약 대기 중이면 멈춘다.
        /// 예약 시작을 켜 두었으면 버튼으로 눌러도 카운트다운 없이 바로 예약한다(예약 시각까지 포인터를 옮길 시간이 있다).
        /// </summary>
        private void Toggle(bool fromButton)
        {
            if (_countdownTimer.IsEnabled)
            {
                _countdownTimer.Stop();
                _options.IsEnabled = true;
                UpdateStartButton();
                SetStatus("시작을 취소했습니다.");
            }
            else if (_runner != null)
            {
                _runner.Stop();
                SetStatus(_runner.HasStarted ? "멈추는 중…" : "예약을 취소하는 중…");
            }
            else if (fromButton && !_scheduleStart.IsEnabled)
            {
                CollectSettings();
                DateTime? startAt, stopAt;
                var problem = ValidateStart(out startAt, out stopAt);
                if (problem != null)
                {
                    SetStatus(problem);
                    return;
                }
                _countdown = StartDelaySeconds;
                _options.IsEnabled = false;
                _countdownTimer.Start();
                ShowCountdown();
            }
            else
            {
                StartClicking();
            }
        }

        private void CountdownTimer_Tick(object sender, EventArgs e)
        {
            _countdown--;
            if (_countdown > 0)
            {
                ShowCountdown();
                return;
            }
            _countdownTimer.Stop();
            StartClicking();
        }

        private void ShowCountdown()
        {
            UpdateStartButton();
            SetStatus(_countdown + "초 뒤에 시작합니다. 클릭할 곳으로 마우스를 옮기세요.");
        }

        /// <summary>시작할 수 있는지 확인하고, 예약 시작·종료 시각을 정한다. 문제가 있으면 그 메시지.</summary>
        private string ValidateStart(out DateTime? startAt, out DateTime? stopAt)
        {
            startAt = null;
            stopAt = null;
            if (_settings.IntervalMs < 1)
                return "클릭 간격을 1/1000초 이상으로 정하세요.";
            if (!_settings.MoveOnly && _settings.SmartClick && _settings.Points.Count == 0)
                return "기록한 위치가 없습니다. 클릭할 곳에 마우스를 두고 " + _settings.RecordHotkey + " 키로 기록하세요.";

            var now = DateTime.Now;
            if (_scheduleStart.IsEnabled)
            {
                startAt = _scheduleStart.At;
                if (!startAt.HasValue)
                    return "예약 시작 날짜를 고르세요.";
                if (startAt.Value <= now)
                    return "예약 시작 시각(" + Stamp(startAt.Value) + ")이 이미 지났습니다.";
            }
            if (_scheduleUntil.IsEnabled)
            {
                stopAt = _scheduleUntil.At;
                if (!stopAt.HasValue)
                    return "종료 날짜를 고르세요.";
                if (startAt.HasValue && stopAt.Value <= startAt.Value)
                    return "종료 시각(" + Stamp(stopAt.Value) + ")이 예약 시작 시각(" + Stamp(startAt.Value) + ")보다 뒤여야 합니다.";
                if (stopAt.Value <= now)
                    return "종료 시각(" + Stamp(stopAt.Value) + ")이 이미 지났습니다.";
            }
            return null;
        }

        private void StartClicking()
        {
            CollectSettings();
            DateTime? startAt, stopAt;
            var problem = ValidateStart(out startAt, out stopAt);
            if (problem == null)
            {
                try
                {
                    var job = new ClickJob
                    {
                        Button = _settings.Button,
                        DoubleClick = _settings.DoubleClick,
                        MoveOnly = _settings.MoveOnly,
                        IntervalMs = _settings.IntervalMs,
                        MaxClicks = _settings.CounterEnabled ? _settings.CounterLimit : 0,
                        FreezePointer = !_settings.SmartClick && _settings.FreezePointer,
                        StartAt = startAt,
                        StopAt = stopAt
                    };
                    if (_settings.SmartClick && !_settings.MoveOnly)
                        job.Points = _settings.Points.ToArray();

                    _runner = new ClickRunner(job, Dispatcher, Runner_Finished);
                    _runner.Start();
                }
                catch (Exception ex)
                {
                    _runner = null;
                    problem = "시작하지 못했습니다: " + ex.Message;
                }
            }

            if (problem != null)
            {
                _options.IsEnabled = true;
                UpdateStartButton();
                SetStatus(problem);
                return;
            }

            _lastClicks = 0;
            _runNote = null;
            _options.IsEnabled = false;
            if (_settings.HideWhileClicking && IsOpen && _window.IsVisible)
            {
                // 단축키가 없으면 숨긴 창을 다시 불러올 방법이 없으므로 숨기지 않는다
                if (CanStopByHotkey)
                    _hidePending = true;
                else
                    _runNote = " (단축키가 없어 창을 숨기지 않습니다)";
            }
            ShowProgress();
            _progressTimer.Start();
        }

        private bool CanStopByHotkey { get { return _hotkeys != null && _hotkeys.IsRegistered(StartHotkeyId); } }

        /// <summary>실행 중 0.1초마다: 클릭 수, 버튼, 상태 줄. 예약 대기가 끝나 클릭을 시작하면 그때 창을 숨긴다.</summary>
        private void ShowProgress()
        {
            if (_runner == null)
                return;
            var job = _runner.Job;
            var clicking = _runner.HasStarted || !job.StartAt.HasValue;
            if (_hidePending && clicking && IsOpen)
            {
                _hidePending = false;
                _hiddenByRun = true;
                _window.Hide();
            }

            ShowClickCount();
            UpdateStartButton();

            var hotkey = CanStopByHotkey ? _settings.StartHotkey + " 키나 " : "";
            string text;
            if (!clicking)
            {
                // 취소 방법은 버튼("예약 취소 (F3)")에 나오므로 상태 줄에는 쓰지 않는다(창 너비에 맞춤)
                text = "예약 대기 — " + Stamp(job.StartAt.Value) + "에 시작 (" + FormatDuration(job.StartAt.Value - DateTime.Now) + " 남음)"
                    + (job.StopAt.HasValue ? " · " + Stamp(job.StopAt.Value) + "까지" : "");
            }
            else if (job.StopAt.HasValue)
            {
                text = "클릭 중 — " + Stamp(job.StopAt.Value) + "까지 (" + FormatDuration(job.StopAt.Value - DateTime.Now) + " 남음)"
                    + " · " + hotkey + "[중지]로 멈춤";
            }
            else
            {
                text = "클릭 중 — " + hotkey + "[중지]로 멈춥니다.";
            }
            SetStatus(text + _runNote);
        }

        private void Runner_Finished(ClickRunner runner, string error)
        {
            if (runner != _runner)
                return;
            _runner = null;
            _hidePending = false;
            _lastClicks = runner.Clicks;
            _progressTimer.Stop();
            ShowClickCount();
            _options.IsEnabled = true;
            UpdateStartButton();

            var clicks = runner.Clicks.ToString("N0", CultureInfo.CurrentCulture);
            if (error != null)
                SetStatus("오류로 멈췄습니다: " + error);
            else if (!runner.HasStarted)
                SetStatus("예약을 취소했습니다.");
            else if (runner.ReachedStopTime)
                SetStatus("종료 시각(" + Stamp(runner.Job.StopAt.Value) + ")이 되어 멈췄습니다. " + clicks + "회 클릭했습니다.");
            else if (runner.ReachedLimit)
                SetStatus(clicks + "회 클릭하고 멈췄습니다.");
            else
                SetStatus("멈췄습니다. " + IdleMessage());

            if (!IsOpen)
                return;
            if (_hiddenByRun)
            {
                _hiddenByRun = false;
                _window.Show();
            }
            if (_settings.ShowOnStop)
                BringToFront();
        }

        // ── 위치 기록 ──────────────────────────────────────────────

        private void RecordPoint()
        {
            try
            {
                var point = NativeMethods.GetCursorPosition();
                _settings.Points.Add(point);
                RefreshPoints();
                _points.ScrollIntoView(_points.Items[_points.Items.Count - 1]);
                SetStatus("위치를 기록했습니다: " + point + " — 모두 " + _settings.Points.Count + "개");
            }
            catch (Exception ex)
            {
                SetStatus("위치를 기록하지 못했습니다: " + ex.Message);
            }
        }

        private void RemoveSelectedPoints()
        {
            var indexes = _points.SelectedItems.Cast<object>().Select(item => _points.Items.IndexOf(item)).OrderByDescending(i => i).ToList();
            foreach (var index in indexes)
                _settings.Points.RemoveAt(index);
            RefreshPoints();
        }

        private void ClearPoints()
        {
            _settings.Points.Clear();
            RefreshPoints();
        }

        private void RefreshPoints()
        {
            _points.Items.Clear();
            for (var i = 0; i < _settings.Points.Count; i++)
                _points.Items.Add((i + 1) + ".  " + _settings.Points[i]);
            _pointsTitle.Text = _settings.Points.Count == 0
                ? "기록한 위치가 없습니다. 클릭할 곳에 마우스를 두고 위치 기록 단축키를 누르세요."
                : "기록한 위치 " + _settings.Points.Count + "개 (위에서부터 차례로 클릭)";
        }

        // ── 화면 값 ──────────────────────────────────────────────

        private void CollectSettings()
        {
            _settings.Button = (MouseButtonKind)Math.Max(0, _button.SelectedIndex);
            // 이동만을 고르면 더블 클릭 여부는 바꾸지 않는다(다시 클릭 방식으로 돌아올 때 그대로 쓰도록)
            if (_clickType.SelectedIndex != 2)
                _settings.DoubleClick = _clickType.SelectedIndex == 1;
            _settings.MoveOnly = _clickType.SelectedIndex == 2;
            _settings.IntervalMs = ReadInterval();
            _settings.CounterEnabled = _counterEnabled.IsChecked == true;
            _settings.CounterLimit = Math.Max(1, ReadNumber(_counterLimit));
            _settings.FreezePointer = _freezePointer.IsChecked == true;
            _settings.KeepOnTop = _keepOnTop.IsChecked == true;
            _settings.HideWhileClicking = _hideWhileClicking.IsChecked == true;
            _settings.ShowOnStop = _showOnStop.IsChecked == true;
            _settings.SmartClick = _smartClick.IsChecked == true;
            _settings.StartHotkey = SelectedHotkey(_startModifier, _startKey);
            _settings.RecordHotkey = SelectedHotkey(_recordModifier, _recordKey);
            _settings.ScheduleStartEnabled = _scheduleStart.IsEnabled;
            _settings.ScheduleStartTime = _scheduleStart.TimeOfDay;
            _settings.ScheduleUntilEnabled = _scheduleUntil.IsEnabled;
            _settings.ScheduleUntilTime = _scheduleUntil.TimeOfDay;
            _settings.KeepAwake = _keepAwake.IsChecked == true;
        }

        // ── 절전 방지 ──────────────────────────────────────────────

        private void KeepAwakeChanged()
        {
            string problem = null;
            if (_keepAwake.IsChecked == true)
            {
                try
                {
                    PowerControl.KeepAwake();
                    _awakeActive = true;
                }
                catch (Exception ex)
                {
                    _keepAwake.IsChecked = false;
                    problem = "절전 막기를 켜지 못했습니다: " + ex.Message;
                }
            }
            else if (_awakeActive)
            {
                PowerControl.Release();
                _awakeActive = false;
            }
            ShowPowerInfo(problem);
        }

        /// <summary>
        /// 켜면 원래 값을 바로 저장한다(창을 닫거나 Folderss가 비정상 종료되어도 다음에 열어 끌 수 있게).
        /// 원래 값을 저장하지 못하면 되돌릴 방법이 없으므로 바꾼 값을 곧바로 되돌린다.
        /// </summary>
        private void PowerPlanChanged()
        {
            string problem = null;
            if (_powerPlan.IsChecked == true)
            {
                string backup = null;
                try
                {
                    backup = PowerControl.DisableSleepInPowerPlan();
                    if (PowerControl.GetState(backup) == PowerControl.PlanState.NothingToRestore)
                    {
                        // 원래 모두 '안 함'이라 바꾼 것이 없다. 켜 두면 다음 확인 때 바로 꺼지므로 켜지 않는다
                        _powerPlan.IsChecked = false;
                        problem = "Windows 설정이 이미 절전·최대 절전 '안 함'이라 바꿀 것이 없습니다.";
                    }
                    else
                    {
                        _manager.SetSetting(AutoClickSettings.PowerPlanBackupKey, backup);
                        _settings.PowerPlanBackup = backup;
                    }
                }
                catch (Exception ex)
                {
                    if (backup != null)
                    {
                        try { PowerControl.Restore(backup); } catch (Exception) { }
                    }
                    _powerPlan.IsChecked = false;
                    problem = "전원 옵션을 바꾸지 못했습니다: " + ex.Message;
                }
            }
            else
            {
                try
                {
                    if (PowerControl.IsValidBackup(_settings.PowerPlanBackup))
                        PowerControl.Restore(_settings.PowerPlanBackup);
                    _manager.SetSetting(AutoClickSettings.PowerPlanBackupKey, null);
                    _settings.PowerPlanBackup = null;
                }
                catch (Exception ex)
                {
                    problem = "전원 옵션을 되돌리지 못했습니다: " + ex.Message;
                    // 계획이 지워졌거나 되돌릴 칸이 남지 않았으면 켜 둘 이유가 없다. 아직 0이 남았으면(쓰기 권한 등) 다시 시도할 수 있게 켜 둔다
                    var state = PowerControl.GetState(_settings.PowerPlanBackup);
                    if (state == PowerControl.PlanState.Applied || state == PowerControl.PlanState.Partial || !TryClearPowerPlanBackup(ref problem))
                        _powerPlan.IsChecked = true;
                }
            }
            ShowPowerInfo(problem);
        }

        /// <summary>
        /// 창을 열 때와 창이 활성화될 때 Windows의 실제 절전 값으로 스위치를 맞춘다.
        /// 바꾸어 둔 값을 사용자가 모두 고쳤거나 그 전원 계획을 읽을 수 없으면(삭제 등) 되돌릴 것이 없으므로 끈다.
        /// </summary>
        private void SyncPowerPlan()
        {
            string note = null;
            if (PowerControl.IsValidBackup(_settings.PowerPlanBackup))
            {
                var state = PowerControl.GetState(_settings.PowerPlanBackup);
                if (state == PowerControl.PlanState.NothingToRestore || state == PowerControl.PlanState.Unreadable)
                {
                    note = state == PowerControl.PlanState.Unreadable
                        ? "바꾸어 둔 전원 계획을 읽을 수 없어(삭제 등) 전원 옵션 스위치를 껐습니다."
                        : "Windows 설정에서 절전 시간이 바뀌어 전원 옵션 스위치를 껐습니다.";
                    if (TryClearPowerPlanBackup(ref note))
                        _powerPlan.IsChecked = false;
                }
            }
            // 새로 알릴 것이 없으면 스위치를 바꿀 때 나온 안내를 그대로 둔다(창을 오갈 때마다 지워지지 않게)
            ShowPowerInfo(note ?? _powerNote);
        }

        /// <summary>저장해 둔 원래 값을 지운다. 저장에 실패하면 note에 이유를 붙이고 false.</summary>
        private bool TryClearPowerPlanBackup(ref string note)
        {
            try
            {
                _manager.SetSetting(AutoClickSettings.PowerPlanBackupKey, null);
                _settings.PowerPlanBackup = null;
                return true;
            }
            catch (Exception ex)
            {
                note = (note == null ? "" : note + " / ") + "설정 저장 실패: " + ex.Message;
                return false;
            }
        }

        /// <summary>절전 지원 여부, 막을 수 있는지(정책·요청 무시 설정), 지금 상태를 아래 안내 줄에 보인다. problem은 다음 동기화 때도 유지한다.</summary>
        private void ShowPowerInfo(string problem)
        {
            _powerNote = problem;
            var lines = new System.Collections.Generic.List<string>();
            if (problem != null)
                lines.Add(problem);
            try
            {
                bool canSleep;
                lines.Add(PowerControl.DescribeSleepSupport(out canSleep));

                if (_awakeActive)
                {
                    lines.Add("절전 막기 켜짐 — 창을 닫거나 Folderss를 끄면 저절로 풀립니다.");
                    var overrideNote = PowerControl.CheckRequestOverride();
                    if (overrideNote != null)
                        lines.Add(overrideNote);
                }

                var applied = !string.IsNullOrEmpty(_settings.PowerPlanBackup);
                if (applied)
                {
                    if (!PowerControl.IsValidBackup(_settings.PowerPlanBackup))
                        lines.Add("저장해 둔 원래 전원 값을 읽을 수 없습니다. 끄면 표시만 지우고, 전원 옵션은 Windows 설정에서 직접 고쳐야 합니다.");
                    else if (!PowerControl.IsBackupSchemeActive(_settings.PowerPlanBackup))
                        lines.Add("전원 옵션을 바꾼 뒤 다른 전원 계획으로 바뀌었습니다. 지금 계획에서는 절전될 수 있습니다(껐다 켜면 지금 계획에 적용).");
                    else if (PowerControl.GetState(_settings.PowerPlanBackup) == PowerControl.PlanState.Partial)
                        lines.Add("전원 옵션 바꿈 — 단, 일부 절전 시간을 Windows 설정에서 다시 바꾸어 그 조건에서는 절전합니다. 끄면 남은 '안 함'만 원래 값으로 되돌립니다.");
                    else
                        lines.Add("전원 옵션 바꿈 — 절전·최대 절전 '안 함'. 끄기 전까지 Windows에 남습니다.");
                    _powerPlan.IsEnabled = true;
                }
                else
                {
                    var policy = PowerControl.CheckPowerPlanPolicy();
                    _powerPlan.IsEnabled = policy == null;
                    if (policy != null)
                        lines.Add(policy);
                }
            }
            catch (Exception ex)
            {
                lines.Add("전원 상태를 확인하지 못했습니다: " + ex.Message);
            }
            _powerInfo.Text = string.Join("\n", lines);
        }

        private int ReadInterval()
        {
            return ReadNumber(_hours) * 3600000
                + ReadNumber(_minutes) * 60000
                + ReadNumber(_seconds) * 1000
                + ReadNumber(_tenths) * 100
                + ReadNumber(_hundredths) * 10
                + ReadNumber(_thousandths);
        }

        private void ShowIntervalTotal()
        {
            var ms = ReadInterval();
            if (ms < 1)
                _intervalTotal.Text = "간격이 0입니다";
            else if (ms < 60000)
                _intervalTotal.Text = "= " + (ms / 1000.0).ToString("0.000", CultureInfo.InvariantCulture) + "초";
            else
                _intervalTotal.Text = "= " + TimeSpan.FromMilliseconds(ms).ToString(@"h\:mm\:ss\.fff", CultureInfo.InvariantCulture);
        }

        private void ScheduleChanged()
        {
            ShowScheduleHints();
            UpdateStartButton();
            if (IsIdle)
                SetStatus(IdleMessage());
        }

        /// <summary>예약 줄 오른쪽에 지금부터 얼마 뒤인지 보인다. 1초마다 다시 계산한다.</summary>
        private void ShowScheduleHints()
        {
            var now = DateTime.Now;
            var startAt = _scheduleStart.At;
            _scheduleStart.HintText.Text = Describe(startAt, now, "뒤");

            var untilAt = _scheduleUntil.At;
            if (_scheduleStart.IsEnabled && startAt.HasValue && untilAt.HasValue)
                _scheduleUntil.HintText.Text = untilAt.Value <= startAt.Value
                    ? "시작 시각보다 뒤여야 합니다"
                    : "시작 후 " + FormatDuration(untilAt.Value - startAt.Value) + " 동안";
            else
                _scheduleUntil.HintText.Text = Describe(untilAt, now, "뒤까지");
        }

        private static string Describe(DateTime? at, DateTime now, string suffix)
        {
            if (!at.HasValue)
                return "날짜를 고르세요";
            return at.Value <= now ? "지난 시각입니다" : FormatDuration(at.Value - now) + " " + suffix;
        }

        /// <summary>"1일 2시간 3분", "2시간 3분 4초", "3분 4초", "4초". 초는 올림.</summary>
        private static string FormatDuration(TimeSpan span)
        {
            var total = (long)Math.Max(0, Math.Ceiling(span.TotalSeconds));
            long days = total / 86400, hours = total / 3600 % 24, minutes = total / 60 % 60, seconds = total % 60;
            if (days > 0)
                return days + "일 " + hours + "시간 " + minutes + "분";
            if (hours > 0)
                return hours + "시간 " + minutes + "분 " + seconds + "초";
            if (minutes > 0)
                return minutes + "분 " + seconds + "초";
            return seconds + "초";
        }

        /// <summary>오늘이면 시각만, 다른 날이면 날짜까지.</summary>
        private static string Stamp(DateTime at)
        {
            return at.ToString(at.Date == DateTime.Today ? "HH:mm:ss" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        private void UpdateFreezePointerEnabled()
        {
            // 위치 기록 클릭은 기록한 위치로 옮겨 다니므로 포인터 고정이 의미 없다.
            // 이동만이면 클릭하지 않으므로 마우스 버튼·포인터 고정·위치 기록 클릭이 모두 의미 없다.
            var moveOnly = _clickType.SelectedIndex == 2;
            _button.IsEnabled = !moveOnly;
            _smartClick.IsEnabled = !moveOnly;
            _freezePointer.IsEnabled = !moveOnly && _smartClick.IsChecked != true;
        }

        private void ShowClickCount()
        {
            var clicks = _runner != null ? _runner.Clicks : _lastClicks;
            _clickCount.Text = "클릭 " + clicks.ToString("N0", CultureInfo.CurrentCulture) + "회";
        }

        private void UpdateStartButton()
        {
            var hotkey = SelectedHotkey(_startModifier, _startKey);
            if (_countdownTimer.IsEnabled)
                _startButton.Content = "취소 (" + _countdown + ")";
            else if (_runner != null)
                _startButton.Content = (_runner.HasStarted || !_runner.Job.StartAt.HasValue ? "중지 (" : "예약 취소 (") + hotkey + ")";
            else
                _startButton.Content = (_scheduleStart.IsEnabled ? "예약 (" : "시작 (") + hotkey + ")";
        }

        private string IdleMessage()
        {
            return SelectedHotkey(_startModifier, _startKey) + ": 시작/중지 · "
                + SelectedHotkey(_recordModifier, _recordKey) + ": 위치 기록 · "
                + (_scheduleStart.IsEnabled
                    ? "[예약]을 누르면 예약 시작 시각까지 기다립니다."
                    : "[시작] 버튼은 " + StartDelaySeconds + "초 뒤에 시작합니다.");
        }

        private void SetStatus(string text)
        {
            _status.Text = text;
            _status.ToolTip = text;
        }
    }
}
