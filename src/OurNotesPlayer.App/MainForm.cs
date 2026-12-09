using OurNotesPlayer.Core.Catalog;
using OurNotesPlayer.Core.Charts;
using OurNotesPlayer.Core.Devices;
using OurNotesPlayer.Core.Importing;
using OurNotesPlayer.Core.Playback;
using System.Drawing.Drawing2D;

namespace OurNotesPlayer.App;

internal sealed class MainForm : Form
{
    private static readonly object LogFileLock = new();
    private static readonly string LogFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OurNotesPlayer-OpenSource",
        "latest.log");
    private static readonly Color CanvasColor = Color.FromArgb(243, 247, 248);
    private static readonly Color CardColor = Color.White;
    private static readonly Color PrimaryColor = Color.FromArgb(38, 157, 166);
    private static readonly Color PrimaryHoverColor = Color.FromArgb(28, 133, 143);
    private static readonly Color TextColor = Color.FromArgb(27, 47, 54);
    private static readonly Color MutedTextColor = Color.FromArgb(100, 119, 125);
    private static readonly Color SoftBorderColor = Color.FromArgb(218, 229, 232);
    private static readonly Color SoftPrimaryColor = Color.FromArgb(232, 247, 247);

    private readonly TextBox _resourceRoot = new() { Width = 470, ReadOnly = true };
    private readonly TextBox _adbPath = new() { Width = 470, ReadOnly = true };
    private readonly ComboBox _device = new() { Width = 360, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _search = new() { Width = 260, PlaceholderText = "输入歌曲名、乐队或 ID" };
    private readonly ComboBox _song = new() { Width = 470, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _difficulty = new() { Width = 150, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox _dryRun = new() { Text = "安全预演（不向设备发送触摸）", AutoSize = true };
    private readonly NumericUpDown _screenWidth = Number(1920, 320, 7680);
    private readonly NumericUpDown _screenHeight = Number(1080, 240, 4320);
    private readonly NumericUpDown _laneLeft = Number(155.1m, 0, 7680, 1);
    private readonly NumericUpDown _laneRight = Number(1764.6m, 0, 7680, 1);
    private readonly NumericUpDown _judgmentY = Number(895.5m, 0, 4320, 1);
    private readonly NumericUpDown _offset = Number(0, -5000, 5000, 1);
    private readonly NumericUpDown _automaticOffset = Number(0, -500, 500, 1);
    private readonly NumericUpDown _delay = Number(3000, 0, 30000, 1);
    private readonly CheckBox _automaticStart = new() { Text = "自动识别开局（推荐）", AutoSize = true, Checked = true };
    private readonly NumericUpDown _tapDuration = Number(35, 1, 500, 1);
    private readonly NumericUpDown _flickDuration = Number(30, 1, 1000, 1);
    private readonly CheckBox _naturalization = new() { Text = "启用参考核心自然化", AutoSize = true };
    private readonly NumericUpDown _timingJitterMilliseconds = Number(6, 0, 12, 1);
    private readonly NumericUpDown _positionJitterPercent = Number(10, 0, 25, 1);
    private readonly NumericUpDown _greatRatioPercent = Number(0, 0, 5, 1);
    private readonly Button _reloadLibrary = new() { Text = "载入曲库", AutoSize = true };
    private readonly Button _refreshDevices = new() { Text = "刷新设备", AutoSize = true };
    private readonly Button _connectMuMu = new() { Text = "一键连接 MuMu", AutoSize = true };
    private readonly Button _preview = new() { Text = "解析谱面", AutoSize = true };
    private readonly Button _scanCharts = new() { Text = "刷新曲目列表", AutoSize = true };
    private readonly Button _downloadChart = new() { Text = "下载选中谱面", AutoSize = true };
    private readonly Button _play = new() { Text = "等待开局并演奏", AutoSize = true };
    private readonly Button _stop = new() { Text = "停止", AutoSize = true, Enabled = false };
    private readonly Button _toggleAdvanced = new() { Text = "显示高级校准", AutoSize = true };
    private readonly Label _deviceStatus = new() { Text = "尚未连接设备", AutoSize = true };
    private readonly Label _runStatus = new() { Text = "准备就绪", AutoSize = true };
    private readonly FlowLayoutPanel _advancedPanel = new();
    private readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, Dock = DockStyle.Fill, Font = new Font("Consolas", 9F) };
    private readonly ProgressBar _progress = new() { Dock = DockStyle.Fill, Maximum = 1000 };
    private readonly Label _summary = new() { AutoSize = true, Text = "尚未载入谱面" };

    private IReadOnlyList<Song> _songs = [];
    private ChartIndex? _chartIndex;
    private ChartOverrides? _overrides;
    private CancellationTokenSource? _playbackCancellation;
    private bool _chartImportRunning;

    public MainForm()
    {
        Text = "OurNotesPlayer — Windows 开源版";
        Width = 1440;
        Height = 900;
        MinimumSize = new Size(1180, 760);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = CanvasColor;
        ForeColor = TextColor;
        Font = new Font("Microsoft YaHei UI", 9.25F);
        InitializeLogFile();
        BuildUi();
        LoadSettings(AppSettings.Load());
        WireEvents();
        Shown += async (_, _) =>
        {
            await LoadLibraryAsync();
        };
        FormClosing += (_, _) =>
        {
            _playbackCancellation?.Cancel();
            CaptureSettings().Save();
        };
    }

    private void BuildUi()
    {
        SuspendLayout();

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = CanvasColor,
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 108));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);

        var header = new GradientTableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            Padding = new Padding(32, 14, 30, 12),
            GradientStart = Color.FromArgb(23, 72, 79),
            GradientEnd = Color.FromArgb(31, 124, 132),
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var heading = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            BackColor = Color.Transparent,
        };
        heading.Controls.Add(new Label
        {
            Text = "OurNotes Player",
            Font = new Font("Microsoft YaHei UI", 21F, FontStyle.Bold),
            ForeColor = Color.White,
            AutoSize = true,
            Margin = Padding.Empty,
        });
        heading.Controls.Add(new Label
        {
            Text = "专注谱面演奏 · 自动同步 · 本地曲库",
            Font = new Font("Microsoft YaHei UI", 9.5F),
            ForeColor = Color.FromArgb(205, 235, 237),
            AutoSize = true,
            Margin = new Padding(2, 4, 0, 0),
        });
        header.Controls.Add(heading, 0, 0);
        header.Controls.Add(new Label
        {
            Text = "1920 × 1080",
            AutoSize = true,
            ForeColor = Color.FromArgb(221, 246, 247),
            BackColor = Color.FromArgb(38, 108, 116),
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold),
            Padding = new Padding(12, 7, 12, 7),
            Margin = new Padding(12, 16, 8, 0),
        }, 1, 0);
        StyleStatusPill(_runStatus);
        _runStatus.Margin = new Padding(4, 16, 0, 0);
        header.Controls.Add(_runStatus, 2, 0);
        root.Controls.Add(header, 0, 0);

        var splitter = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Size = new Size(1400, 720),
            Panel1MinSize = 650,
            Panel2MinSize = 360,
            SplitterDistance = 830,
            FixedPanel = FixedPanel.None,
            IsSplitterFixed = false,
            SplitterWidth = 10,
            BackColor = CanvasColor,
            Padding = new Padding(18, 12, 18, 18),
        };
        splitter.Panel1.BackColor = CanvasColor;
        splitter.Panel2.BackColor = CanvasColor;
        root.Controls.Add(splitter, 0, 1);

        var left = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            Padding = new Padding(0, 0, 8, 8),
            BackColor = CanvasColor,
        };
        splitter.Panel1.Controls.Add(left);

        StyleButton(_connectMuMu, primary: true);
        _connectMuMu.Text = "连接 MuMu";
        StyleButton(_refreshDevices);
        _refreshDevices.Text = "刷新";
        StyleButton(_reloadLibrary);
        _reloadLibrary.Text = "重新载入曲库";
        StyleButton(_preview);
        _preview.Text = "检查谱面";
        StyleButton(_scanCharts);
        StyleButton(_downloadChart);
        StyleButton(_play, primary: true);
        _play.Text = "开始演奏";
        StyleButton(_stop, danger: true);
        StyleButton(_toggleAdvanced, quiet: true);

        StyleInput(_device);
        StyleInput(_search);
        StyleInput(_song);
        StyleInput(_difficulty);
        foreach (var input in new Control[]
        {
            _screenWidth, _screenHeight, _laneLeft, _laneRight, _judgmentY,
            _offset, _automaticOffset, _delay,
            _tapDuration, _flickDuration, _timingJitterMilliseconds, _positionJitterPercent, _greatRatioPercent, _resourceRoot, _adbPath,
        }) StyleInput(input);
        foreach (var checkBox in new[] { _automaticStart, _naturalization, _dryRun })
        {
            checkBox.Font = new Font("Microsoft YaHei UI", 9.25F);
            checkBox.ForeColor = TextColor;
        }
        _device.Width = 390;
        _search.Width = 390;
        _song.Width = 500;
        _summary.ForeColor = MutedTextColor;
        _summary.MaximumSize = new Size(630, 0);
        _summary.Padding = new Padding(12, 9, 12, 9);
        _summary.BackColor = Color.FromArgb(247, 250, 251);
        _summary.Tag = "wrap";
        _deviceStatus.ForeColor = PrimaryHoverColor;
        _deviceStatus.Font = new Font(Font.FontFamily, 9.5F, FontStyle.Bold);
        _deviceStatus.Padding = new Padding(10, 7, 10, 7);
        _deviceStatus.BackColor = SoftPrimaryColor;
        _deviceStatus.Tag = "wrap";

        var deviceCard = CreateCard(
            "1  连接设备",
            "自动发现运行中的 MuMu，并读取分辨率与多点触控能力。",
            _deviceStatus,
            Row("设备", _device),
            Actions(_connectMuMu, _refreshDevices));
        left.Controls.Add(deviceCard);

        var chartCard = CreateCard(
            "2  选择谱面",
            "刷新曲目列表后，下载与游戏一致的曲目和难度。",
            Actions(_scanCharts, _downloadChart),
            Row("搜索", _search),
            Row("歌曲", _song),
            Row("难度", _difficulty, _preview),
            _summary);
        left.Controls.Add(chartCard);

        _dryRun.Text = "安全预演（不向游戏发送触摸）";
        _dryRun.ForeColor = TextColor;
        _naturalization.Text = "参考项目自然化";
        var jitterHint = InfoText("原生策略：时机每 1.5 秒缓慢漂移，同时手势共用小抖动；落点只在音符安全区内移动，并避开附近音符的认领区。GREAT 仅从孤立普通点击中选取，0% 表示不故意降低判定。", 630);
        _automaticStart.ForeColor = TextColor;
        var autoStartHint = InfoText("首音轨迹拟合同步由 OurNotes-Auto v0.1.3 提供。ChissaQAQ 开发，按 AGPL-3.0 免费开源。", 630);
        var upstream = new LinkLabel { Text = "OurNotes-Auto 源码", AutoSize = true };
        upstream.LinkClicked += (_, _) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            "https://github.com/ChissaQAQ/OurNotes-Auto") { UseShellExecute = true });
        var timingUnit = InfoText("自动模式使用 1920×1080；轨迹校准正值延后，负值提前。", 630);

        _advancedPanel.FlowDirection = FlowDirection.TopDown;
        _advancedPanel.WrapContents = false;
        _advancedPanel.AutoSize = true;
        _advancedPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _advancedPanel.Visible = false;
        _advancedPanel.Margin = new Padding(0, 4, 0, 0);
        _advancedPanel.Controls.Add(Row("画面尺寸", _screenWidth, "×", _screenHeight));
        _advancedPanel.Controls.Add(Row("轨道边界", _laneLeft, "至", _laneRight));
        _advancedPanel.Controls.Add(Row("判定线 Y", _judgmentY));
        _advancedPanel.Controls.Add(Row("点击时长", _tapDuration, "划动时长", _flickDuration));
        _advancedPanel.Controls.Add(Row("手动倒计时", _delay, "总偏移", _offset));
        _advancedPanel.Controls.Add(Row("资源目录", _resourceRoot, _reloadLibrary));
        _advancedPanel.Controls.Add(Row("ADB", _adbPath));

        var runCard = CreateCard(
            "3  同步并运行",
            "先在助手中开始等待，再到游戏内按正常流程开始；助手会自动捕捉开局，不需要手动卡倒计时。",
            _automaticStart,
            autoStartHint,
            upstream,
            timingUnit,
            Row("轨迹校准 ms", _automaticOffset),
            _naturalization,
            Row("时机漂移 ±ms", _timingJitterMilliseconds, "落点幅度 %", _positionJitterPercent),
            Row("孤立点击 GREAT %", _greatRatioPercent),
            jitterHint,
            _dryRun,
            _toggleAdvanced,
            _advancedPanel);
        left.Controls.Add(runCard);

        _play.MinimumSize = new Size(168, 42);
        _stop.MinimumSize = new Size(92, 42);

        void ResizeCards()
        {
            var width = Math.Max(600, left.ClientSize.Width - left.Padding.Horizontal - 24);
            foreach (Control control in left.Controls)
            {
                control.MinimumSize = new Size(width, 0);
                control.MaximumSize = new Size(width, 0);
                ResizeWrappedContent(control, Math.Max(320, width - 48));
            }
        }
        left.SizeChanged += (_, _) => ResizeCards();
        ResizeCards();

        var right = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 5,
            ColumnCount = 1,
            Padding = new Padding(18, 18, 18, 16),
            BackColor = CardColor,
            Margin = Padding.Empty,
        };
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        right.Controls.Add(new Label
        {
            Text = "运行监视",
            Font = new Font(Font.FontFamily, 14F, FontStyle.Bold),
            ForeColor = TextColor,
            AutoSize = true,
            Margin = new Padding(2, 2, 0, 3),
        }, 0, 0);
        right.Controls.Add(InfoText("设备、谱面、同步和调度信息会实时显示在这里。", 520), 0, 1);
        _log.BorderStyle = BorderStyle.None;
        _log.BackColor = Color.FromArgb(247, 250, 251);
        _log.ForeColor = Color.FromArgb(64, 87, 94);
        _log.Margin = new Padding(2, 14, 2, 12);
        right.Controls.Add(_log, 0, 2);
        _progress.Margin = new Padding(2, 0, 2, 0);
        _progress.Style = ProgressBarStyle.Continuous;
        right.Controls.Add(_progress, 0, 3);
        var playbackActions = Actions(_play, _stop);
        playbackActions.Dock = DockStyle.Fill;
        playbackActions.Padding = new Padding(0, 6, 0, 0);
        right.Controls.Add(playbackActions, 0, 4);
        right.Paint += (_, e) => DrawCardBorder(right, e.Graphics);
        splitter.Panel2.Controls.Add(right);

        ResumeLayout(performLayout: true);
    }

    private void WireEvents()
    {
        _reloadLibrary.Click += async (_, _) => await LoadLibraryAsync();
        _refreshDevices.Click += async (_, _) => await RefreshDevicesAsync();
        _connectMuMu.Click += async (_, _) => await ConnectMuMuAsync();
        _scanCharts.Click += async (_, _) => await ImportChartsAsync(null);
        _downloadChart.Click += async (_, _) =>
        {
            if (_song.SelectedItem is Song song && _difficulty.SelectedItem is DifficultyItem difficulty)
                await ImportChartsAsync((song.MusicId, difficulty.Value));
            else
                Log("请先刷新曲目列表并选择歌曲和难度。");
        };
        _search.TextChanged += (_, _) => FilterSongs();
        _song.SelectedIndexChanged += (_, _) => RefreshDifficulties();
        _preview.Click += (_, _) =>
        {
            try { LoadPlan(); }
            catch (Exception exception) { Log($"解析谱面失败：{exception.Message}"); }
        };
        _play.Click += async (_, _) => await PlayAsync();
        _stop.Click += (_, _) => _playbackCancellation?.Cancel();
        _automaticStart.CheckedChanged += (_, _) => UpdateStartModeUi();
        _naturalization.CheckedChanged += (_, _) => UpdateNaturalizationUi();
        _toggleAdvanced.Click += (_, _) =>
        {
            _advancedPanel.Visible = !_advancedPanel.Visible;
            _toggleAdvanced.Text = _advancedPanel.Visible ? "收起高级校准" : "显示高级校准";
        };
        UpdateStartModeUi();
        UpdateNaturalizationUi();
    }

    private void UpdateStartModeUi()
    {
        _delay.Enabled = !_automaticStart.Checked;
        _offset.Enabled = !_automaticStart.Checked;
        _automaticOffset.Enabled = _automaticStart.Checked;
        _play.Text = _automaticStart.Checked ? "等待开局并演奏" : "倒计时并演奏";
    }

    private void UpdateNaturalizationUi()
    {
        var enabled = _naturalization.Checked && _playbackCancellation is null;
        _timingJitterMilliseconds.Enabled = enabled;
        _positionJitterPercent.Enabled = enabled;
        _greatRatioPercent.Enabled = enabled;
    }

    private async Task LoadLibraryAsync()
    {
        try
        {
            ReloadCatalog();
            Log($"本地曲库已载入：{_songs.Count} 首歌曲，不依赖外部 AutoOurNotes 目录。");
            _runStatus.Text = $"曲库 {_songs.Count} 首";
            await RefreshDevicesAsync();
        }
        catch (Exception exception)
        {
            Log($"载入曲库失败：{exception.Message}");
        }
    }

    private void ReloadCatalog(string? preferredDifficulty = null)
    {
        var resourceRoot = _resourceRoot.Text.Trim();
        _chartIndex = ChartIndex.Build(resourceRoot);
        var songs = ImportedSongCatalog.Merge(resourceRoot, SongCatalog.Load(resourceRoot)).ToList();
        var knownIds = songs.Select(song => song.Id).ToHashSet();
        foreach (var songId in _chartIndex.SongIds.Where(songId => !knownIds.Contains(songId)))
        {
            var difficulties = _chartIndex.GetDifficulties(songId)
                .ToDictionary(value => value, _ => 0d, StringComparer.OrdinalIgnoreCase);
            songs.Add(new Song(
                songId,
                songId,
                "本地谱面",
                songId.ToString("D4"),
                [$"新曲目 {songId:D3}"],
                difficulties));
        }
        _songs = songs.OrderBy(song => song.Id).ToArray();
        _overrides = ChartOverrides.Load(resourceRoot);
        FilterSongs();
        if (preferredDifficulty is not null)
        {
            for (var index = 0; index < _difficulty.Items.Count; index++)
                if (_difficulty.Items[index] is DifficultyItem item && item.Value == preferredDifficulty)
                    _difficulty.SelectedIndex = index;
        }
    }

    private async Task ImportChartsAsync((int MusicId, string Difficulty)? selection)
    {
        if (_chartImportRunning || _playbackCancellation is not null) return;
        _chartImportRunning = true;
        _scanCharts.Enabled = false;
        _downloadChart.Enabled = false;
        try
        {
            _runStatus.Text = selection is null ? "正在刷新曲目列表" : "正在下载谱面";
            var result = await ChartSiteImporter.ScanAndImportAsync(_resourceRoot.Text.Trim(), selection);
            var currentSong = _song.SelectedItem as Song;
            ReloadCatalog(currentSong?.MusicId == selection?.MusicId ? selection?.Difficulty : null);
            foreach (var error in result.Errors) Log($"谱面站：{error}");
            _runStatus.Text = result.Errors.Count > 0 ? "谱面获取失败，请查看日志"
                : selection is null ? $"曲目列表已刷新 · {result.Listed} 份可选谱面"
                : result.Unchanged > 0 ? "本地谱面已是最新" : "选中谱面已保存";
        }
        catch (Exception exception)
        {
            Log($"谱面站连接失败：{exception.Message}");
            _runStatus.Text = "谱面站连接失败，请查看日志";
        }
        finally
        {
            _chartImportRunning = false;
            _scanCharts.Enabled = _playbackCancellation is null;
            _downloadChart.Enabled = _playbackCancellation is null;
        }
    }

    private async Task RefreshDevicesAsync(string? preferredSerial = null)
    {
        try
        {
            _device.Items.Clear();
            if (!File.Exists(_adbPath.Text.Trim()))
            {
                Log("ADB 不存在；安全预演仍可使用。");
                _deviceStatus.Text = "未找到内置 ADB，可使用安全预演";
                return;
            }
            var devices = await new AdbClient(_adbPath.Text.Trim()).ListDevicesAsync();
            foreach (var device in devices) _device.Items.Add(device);
            if (_device.Items.Count > 0)
            {
                var preferredIndex = preferredSerial is null
                    ? -1
                    : devices.ToList().FindIndex(device => device.Serial.Equals(preferredSerial, StringComparison.OrdinalIgnoreCase));
                _device.SelectedIndex = preferredIndex >= 0 ? preferredIndex : 0;
            }
            Log($"发现 {_device.Items.Count} 个 ADB 设备。");
            _deviceStatus.Text = _device.Items.Count switch
            {
                0 => "没有发现在线设备",
                1 => "发现 1 个设备，等待连接检查",
                _ => $"发现 {_device.Items.Count} 个设备，请确认目标实例",
            };
        }
        catch (Exception exception)
        {
            Log($"刷新设备失败：{exception.Message}");
            _deviceStatus.Text = "设备刷新失败，请查看运行记录";
        }
    }

    private async Task ConnectMuMuAsync()
    {
        _connectMuMu.Enabled = false;
        _connectMuMu.Text = "正在连接…";
        _deviceStatus.Text = "正在发现 MuMu…";
        try
        {
            var adb = new AdbClient(_adbPath.Text.Trim());
            var managerPath = MuMuManagerClient.FindRunningInstallation();
            var targets = new List<(string Serial, string Description)>();

            if (managerPath is not null)
            {
                Log($"已找到 MuMuManager：{managerPath}");
                var manager = new MuMuManagerClient(managerPath);
                var instances = await manager.GetInstancesAsync();
                foreach (var instance in instances.Where(instance => instance.IsRunning))
                {
                    targets.Add((instance.Serial, $"实例 {instance.Index}“{instance.Name}” Android {instance.AndroidVersion}"));
                }
            }
            else
            {
                Log("未找到运行中的 MuMuManager，回退尝试常见单开端口 7555 和 16384。");
                targets.Add(("127.0.0.1:7555", "常见端口"));
                targets.Add(("127.0.0.1:16384", "MuMu 12 常见端口"));
            }

            if (targets.Count == 0) throw new InvalidOperationException("没有发现已完成启动的 MuMu 实例。请先进入 MuMu 桌面后重试。");

            var connectedSerials = new List<string>();
            foreach (var target in targets.DistinctBy(target => target.Serial))
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                    var result = await adb.ConnectAsync(target.Serial, timeout.Token);
                    Log($"MuMu {target.Description}：{result}");
                    if (!result.Contains("failed", StringComparison.OrdinalIgnoreCase) &&
                        !result.Contains("cannot", StringComparison.OrdinalIgnoreCase))
                    {
                        connectedSerials.Add(target.Serial);
                    }
                }
                catch (Exception exception)
                {
                    Log($"连接 {target.Serial} 失败：{exception.Message}");
                }
            }

            if (connectedSerials.Count == 0) throw new InvalidOperationException("没有可连接的 MuMu ADB 实例。");
            var candidates = new List<(string Serial, AndroidScreenSize Screen)>();
            foreach (var serial in connectedSerials.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var candidateAdb = new AdbClient(_adbPath.Text.Trim(), serial);
                    candidates.Add((serial, (await candidateAdb.GetScreenSizeAsync()).AsLandscape()));
                }
                catch (Exception exception)
                {
                    Log($"读取 MuMu {serial} 分辨率失败：{exception.Message}");
                }
            }
            if (candidates.Count == 0) throw new InvalidOperationException("已连接 MuMu，但无法读取任何实例的画面尺寸。");
            var selected = candidates.FirstOrDefault(candidate => candidate.Screen.Width == 1920 && candidate.Screen.Height == 1080);
            if (selected == default) selected = candidates[0];
            var connectedSerial = selected.Serial;
            Log($"选择 MuMu {connectedSerial}：{selected.Screen.Width}×{selected.Screen.Height}" +
                (selected.Screen.Width == 1920 && selected.Screen.Height == 1080 ? "（优先匹配目标分辨率）。" : "。"));
            await RefreshDevicesAsync(connectedSerial);

            var deviceAdb = new AdbClient(_adbPath.Text.Trim(), connectedSerial);
            var screen = selected.Screen;
            ApplyScreenSize(screen);
            Log($"已读取 MuMu 横屏尺寸：{screen.Width}×{screen.Height}，并等比更新轨道与判定线坐标。");
            _deviceStatus.Text = $"已连接 MuMu · {screen.Width}×{screen.Height}";

            await ProbeMinitouchAsync(deviceAdb, screen);
            CaptureSettings().Save();
        }
        catch (Exception exception)
        {
            Log($"MuMu 一键连接失败：{exception.Message}");
            _deviceStatus.Text = "连接失败，请查看运行记录";
        }
        finally
        {
            _connectMuMu.Text = "一键连接 MuMu";
            _connectMuMu.Enabled = true;
        }
    }

    private void ApplyScreenSize(AndroidScreenSize screen)
    {
        var oldWidth = Math.Max(1m, _screenWidth.Value);
        var oldHeight = Math.Max(1m, _screenHeight.Value);
        var newWidth = Math.Clamp((decimal)screen.Width, _screenWidth.Minimum, _screenWidth.Maximum);
        var newHeight = Math.Clamp((decimal)screen.Height, _screenHeight.Minimum, _screenHeight.Maximum);
        var scaleX = newWidth / oldWidth;
        var scaleY = newHeight / oldHeight;

        _laneLeft.Value = Math.Clamp(_laneLeft.Value * scaleX, _laneLeft.Minimum, _laneLeft.Maximum);
        _laneRight.Value = Math.Clamp(_laneRight.Value * scaleX, _laneRight.Minimum, _laneRight.Maximum);
        _judgmentY.Value = Math.Clamp(_judgmentY.Value * scaleY, _judgmentY.Minimum, _judgmentY.Maximum);
        _screenWidth.Value = newWidth;
        _screenHeight.Value = newHeight;
    }

    private async Task ProbeMinitouchAsync(AdbClient adb, AndroidScreenSize screen)
    {
        Log("正在检查 MuMu 的 minitouch 多点触控通道（不会发送点击）…");
        try
        {
            await using var probe = new MinitouchTouchSink(
                adb,
                _resourceRoot.Text.Trim(),
                screen.Width,
                screen.Height,
                Log);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            await probe.ConnectAsync(timeout.Token);
            Log("MuMu minitouch 检查通过，可以发送高精度多点触控。");
            _deviceStatus.Text += " · 多点触控就绪";
        }
        catch (Exception exception)
        {
            Log($"MuMu 已连接，但 minitouch 检查失败：{exception.Message}");
            Log("自动模式可使用 MuMu IPC。手动触控需配置可用的 minitouch。");
            _deviceStatus.Text += " · minitouch 未就绪";
        }
    }

    private void FilterSongs()
    {
        var query = _search.Text.Trim();
        var filtered = _songs.Where(song =>
            query.Length == 0 ||
            song.Id.ToString().Contains(query, StringComparison.OrdinalIgnoreCase) ||
            song.Artist.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            song.Titles.Any(title => title.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();

        var selectedId = (_song.SelectedItem as Song)?.Id;
        _song.BeginUpdate();
        _song.Items.Clear();
        foreach (var song in filtered) _song.Items.Add(song);
        _song.EndUpdate();
        if (_song.Items.Count > 0)
        {
            var restored = selectedId is int id ? filtered.ToList().FindIndex(song => song.Id == id) : -1;
            _song.SelectedIndex = restored >= 0 ? restored : 0;
        }
    }

    private void RefreshDifficulties()
    {
        _difficulty.Items.Clear();
        if (_song.SelectedItem is not Song song || _chartIndex is null) return;
        var localDifficulties = _chartIndex.GetDifficulties(song.Id);
        foreach (var difficulty in new[] { "easy", "normal", "hard", "expert", "special" })
        {
            var isLocal = localDifficulties.Contains(difficulty);
            var hasLevel = song.Difficulties.TryGetValue(difficulty, out var value);
            if (!isLocal && !hasLevel) continue;
            var level = hasLevel ? $"  Lv.{value:0.#}" : string.Empty;
            var status = isLocal ? "" : " · 待下载";
            _difficulty.Items.Add(new DifficultyItem(difficulty, $"{difficulty.ToUpperInvariant()}{level}{status}"));
        }
        if (_difficulty.Items.Count > 0) _difficulty.SelectedIndex = Math.Min(3, _difficulty.Items.Count - 1);
    }

    private PlaybackPlan LoadPlan()
    {
        if (_song.SelectedItem is not Song song || _difficulty.SelectedItem is not DifficultyItem difficulty || _chartIndex is null)
        {
            throw new InvalidOperationException("请先选择歌曲和难度。");
        }

        var path = _chartIndex.GetPath(song.Id, difficulty.Value);
        var chart = SsmcReader.Read(path);
        var warnings = new List<string>();
        var adjustments = _overrides?.Resolve(song.Id, difficulty.Value, chart, warnings);
        var plan = PlaybackPlanBuilder.Build(chart, BuildOptions(), adjustments, warnings);
        _summary.Text = $"{song.DisplayTitle} / {difficulty.Value}：{chart.Notes.Count} 条记录，{plan.Commands.Count} 个触控命令，" +
            $"首音 {plan.FirstCommandSeconds:F3}s，总长 {plan.DurationSeconds:F1}s";
        Log($"谱面解析完成：{Path.GetFileName(path)}");
        foreach (var warning in plan.Warnings) Log($"警告：{warning}");
        return plan;
    }

    private async Task PlayAsync()
    {
        try
        {
            if (_chartImportRunning) throw new InvalidOperationException("请等待谱面下载完成。");
            var autoPlayback = _automaticStart.Checked && !_dryRun.Checked;
            var plan = autoPlayback ? null : LoadPlan();
            _playbackCancellation = new CancellationTokenSource();
            SetRunning(true);
            CaptureSettings().Save();

            AdbClient? deviceAdb = null;
            if (!_dryRun.Checked)
            {
                if (_device.SelectedItem is not AdbDevice device || device.State != "device")
                {
                    throw new InvalidOperationException("自动同步或真实演奏需要一个在线 ADB 设备。请先连接 MuMu。");
                }
                deviceAdb = new AdbClient(_adbPath.Text.Trim(), device.Serial);
            }

            if (autoPlayback)
            {
                await PlayWithReferenceCoreAsync(deviceAdb!, _playbackCancellation.Token);
                Log("演奏完成。");
                _runStatus.Text = "演奏完成";
                return;
            }

            ITouchSink sink;
            if (_dryRun.Checked)
            {
                sink = new DryRunTouchSink(Log);
            }
            else
            {
                var options = BuildOptions();
                sink = new MinitouchTouchSink(
                    deviceAdb!,
                    _resourceRoot.Text.Trim(),
                    options.ScreenWidth,
                    options.ScreenHeight,
                    Log);
            }

            await using (sink)
            {
                _runStatus.Text = "正在预热触控";
                Log($"正在预热 {sink.Name}；这一步完成后才会进入同步监测。");
                await sink.ConnectAsync(_playbackCancellation.Token);

                var startDelay = TimeSpan.FromMilliseconds((double)_delay.Value);
                Log(_automaticStart.Checked
                    ? $"安全预演不启动原项目触控核心，改用 {_delay.Value} ms 倒计时。"
                    : $"使用手动备用模式，{_delay.Value} ms 后开始演奏。");
                _runStatus.Text = $"倒计时 {_delay.Value:0} ms";

                var progress = new Progress<PlaybackProgress>(value =>
                {
                    _progress.Value = value.DurationSeconds <= 0 ? 0 : Math.Clamp((int)(value.PositionSeconds / value.DurationSeconds * 1000), 0, 1000);
                    _runStatus.Text = value.DurationSeconds <= 0
                        ? "正在演奏"
                        : $"演奏中 {value.PositionSeconds:0.0}/{value.DurationSeconds:0.0}s";
                });
                await HighResolutionScheduler.PlayAsync(
                    plan!,
                    sink,
                    startDelay,
                    progress,
                    _playbackCancellation.Token);
            }
            Log("演奏完成。");
            _runStatus.Text = "演奏完成";
        }
        catch (OperationCanceledException)
        {
            Log("演奏已停止，活动触点已释放。");
            _runStatus.Text = "已停止";
        }
        catch (Exception exception)
        {
            Log($"演奏失败：{exception}");
            _runStatus.Text = $"演奏失败：{DescribePlaybackFailure(exception)}";
        }
        finally
        {
            _playbackCancellation?.Dispose();
            _playbackCancellation = null;
            SetRunning(false);
        }
    }

    private async Task PlayWithReferenceCoreAsync(AdbClient deviceAdb, CancellationToken cancellationToken)
    {
        if (_song.SelectedItem is not Song song || _difficulty.SelectedItem is not DifficultyItem difficulty ||
            _device.SelectedItem is not AdbDevice device)
            throw new InvalidOperationException("请先选择在线设备、歌曲和难度。");

        var managerPath = MuMuManagerClient.FindRunningInstallation()
            ?? throw new InvalidOperationException("找不到运行中的 MuMuManager。");
        var manager = new MuMuManagerClient(managerPath);
        var instance = (await manager.GetInstancesAsync(cancellationToken))
            .FirstOrDefault(value => value.IsRunning && value.Serial.Equals(device.Serial, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"MuMuManager 中找不到 {device.Serial} 对应的运行实例。");

        _runStatus.Text = "启动参考项目原生核心";
        Log("正在启动参考项目的完整 parser → planner → executor 链路；不再使用丢失语义的 SSMC 播放计划。");
        var timingJitter = _naturalization.Checked ? (double)_timingJitterMilliseconds.Value : 0d;
        var positionJitter = _naturalization.Checked ? (double)_positionJitterPercent.Value / 100d : 0d;
        var greatRatio = _naturalization.Checked ? (double)_greatRatioPercent.Value / 100d : 0d;
        Log(_naturalization.Checked
            ? $"参考核心自然化：时机漂移 ±{timingJitter:0.0} ms，落点幅度 {positionJitter:P0}，孤立点击 GREAT {greatRatio:P1}。"
            : "参考核心自然化已关闭：时机、落点和判定随机均为 0。");
        await ReferencePlaybackEngine.PlayAsync(
            _resourceRoot.Text.Trim(), managerPath, instance.Index, _adbPath.Text.Trim(), device.Serial,
            song.MusicId, difficulty.Value, song.DisplayTitle, (double)_automaticOffset.Value,
            timingJitter, positionJitter, greatRatio,
            (double)_tapDuration.Value, (double)_flickDuration.Value, Log,
            () =>
            {
                if (IsDisposed) return;
                BeginInvoke(() => _runStatus.Text = "参考核心等待首音");
            }, cancellationToken);
    }

    private static string DescribePlaybackFailure(Exception exception)
    {
        var message = exception.GetBaseException().Message;
        if (message.StartsWith("First-note trajectory was not trustworthy", StringComparison.Ordinal))
            return "首音轨迹波动过大";
        if (message.Contains("inferred song start", StringComparison.OrdinalIgnoreCase))
            return "未识别到真正的首音";
        if (exception is TimeoutException) return "等待首音超时";
        return string.IsNullOrWhiteSpace(message) ? exception.GetType().Name : message;
    }

    private PlaybackPlanOptions BuildOptions() => new()
    {
        ScreenWidth = (int)_screenWidth.Value,
        ScreenHeight = (int)_screenHeight.Value,
        LaneLeftX = (double)_laneLeft.Value,
        LaneRightX = (double)_laneRight.Value,
        JudgmentY = (double)_judgmentY.Value,
        TimingOffsetMilliseconds = (double)_offset.Value,
        TapDurationMilliseconds = (double)_tapDuration.Value,
        FlickDurationMilliseconds = (double)_flickDuration.Value,
        PositionJitterEnabled = _naturalization.Checked,
        PositionJitterPixels = LegacyPositionJitterPixels(),
    };

    private void SetRunning(bool running)
    {
        _play.Enabled = !running;
        _preview.Enabled = !running;
        _reloadLibrary.Enabled = !running;
        _refreshDevices.Enabled = !running;
        _connectMuMu.Enabled = !running;
        _scanCharts.Enabled = !running && !_chartImportRunning;
        _downloadChart.Enabled = !running && !_chartImportRunning;
        _automaticStart.Enabled = !running;
        _naturalization.Enabled = !running;
        _automaticOffset.Enabled = !running && _automaticStart.Checked;
        UpdateNaturalizationUi();
        _stop.Enabled = running;
        if (!running) _progress.Value = 0;
        if (running) _runStatus.Text = "准备演奏";
    }

    private void Log(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}";
        try
        {
            lock (LogFileLock) File.AppendAllText(LogFilePath, line);
        }
        catch
        {
            // Diagnostics must never break playback or the UI.
        }
        if (InvokeRequired)
        {
            BeginInvoke(() => _log.AppendText(line));
            return;
        }
        _log.AppendText(line);
    }

    private static void InitializeLogFile()
    {
        try
        {
            var directory = Path.GetDirectoryName(LogFilePath)!;
            Directory.CreateDirectory(directory);
            File.AppendAllText(
                LogFilePath,
                $"{Environment.NewLine}OurNotesPlayer session {DateTime.Now:yyyy-MM-dd HH:mm:ss}{Environment.NewLine}");
        }
        catch
        {
            // The in-window log remains available if the profile directory is read-only.
        }
    }

    private void LoadSettings(AppSettings settings)
    {
        _resourceRoot.Text = Path.Combine(AppContext.BaseDirectory, "resources");
        _adbPath.Text = Path.Combine(_resourceRoot.Text, "adb", "adb.exe");
        _screenWidth.Value = settings.ScreenWidth;
        _screenHeight.Value = settings.ScreenHeight;
        _laneLeft.Value = settings.LaneLeft;
        _laneRight.Value = settings.LaneRight;
        _judgmentY.Value = settings.JudgmentY;
        _offset.Value = settings.TimingOffsetMilliseconds;
        _automaticOffset.Value = Math.Clamp(
            settings.TrajectoryTimingOffsetMilliseconds,
            _automaticOffset.Minimum,
            _automaticOffset.Maximum);
        _delay.Value = settings.StartDelayMilliseconds;
        _automaticStart.Checked = settings.AutomaticStartEnabled;
        _tapDuration.Value = settings.TapDurationMilliseconds;
        _flickDuration.Value = settings.FlickDurationMilliseconds;
        _naturalization.Checked = settings.NaturalizationEnabled;
        _timingJitterMilliseconds.Value = Math.Clamp(
            settings.TimingJitterMilliseconds,
            _timingJitterMilliseconds.Minimum,
            _timingJitterMilliseconds.Maximum);
        _positionJitterPercent.Value = Math.Clamp(
            settings.PositionJitterPercent,
            _positionJitterPercent.Minimum,
            _positionJitterPercent.Maximum);
        _greatRatioPercent.Value = Math.Clamp(
            settings.GreatRatioPercent,
            _greatRatioPercent.Minimum,
            _greatRatioPercent.Maximum);
        _dryRun.Checked = settings.DryRun;
    }

    private AppSettings CaptureSettings() => new()
    {
        ScreenWidth = (int)_screenWidth.Value,
        ScreenHeight = (int)_screenHeight.Value,
        LaneLeft = _laneLeft.Value,
        LaneRight = _laneRight.Value,
        JudgmentY = _judgmentY.Value,
        TimingOffsetMilliseconds = _offset.Value,
        TrajectoryTimingOffsetMilliseconds = _automaticOffset.Value,
        StartDelayMilliseconds = _delay.Value,
        AutomaticStartEnabled = _automaticStart.Checked,
        TapDurationMilliseconds = _tapDuration.Value,
        FlickDurationMilliseconds = _flickDuration.Value,
        NaturalizationEnabled = _naturalization.Checked,
        TimingJitterMilliseconds = _timingJitterMilliseconds.Value,
        PositionJitterPercent = _positionJitterPercent.Value,
        GreatRatioPercent = _greatRatioPercent.Value,
        DryRun = _dryRun.Checked,
    };

    private int LegacyPositionJitterPixels() => _naturalization.Checked
        ? Math.Clamp((int)Math.Round((double)_positionJitterPercent.Value * 0.64d), 0, PlaybackPlanOptions.MaxPositionJitterPixels)
        : 0;

    private static NumericUpDown Number(decimal value, decimal minimum, decimal maximum, int decimals = 0)
    {
        // NumericUpDown defaults to a maximum of 100. Configure the allowed
        // range before assigning larger defaults such as a 1920px width.
        return new NumericUpDown
        {
            Minimum = minimum,
            Maximum = maximum,
            Value = value,
            DecimalPlaces = decimals,
            Increment = decimals == 0 ? 1 : 0.1m,
            Width = 95,
        };
    }

    private TableLayoutPanel CreateCard(string title, string subtitle, params Control[] controls)
    {
        var card = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowOnly,
            ColumnCount = 1,
            RowCount = controls.Length + 2,
            Padding = new Padding(22, 18, 22, 20),
            Margin = new Padding(0, 0, 0, 16),
            BackColor = CardColor,
            Width = 670,
        };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var heading = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = Padding.Empty,
        };
        var step = title.Length > 0 && char.IsDigit(title[0]) ? title[..1] : "•";
        var headingText = title.Length > 1 && char.IsDigit(title[0]) ? title[1..].Trim() : title;
        heading.Controls.Add(new Label
        {
            Text = step,
            AutoSize = false,
            Size = new Size(30, 30),
            TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font(Font.FontFamily, 10F, FontStyle.Bold),
            ForeColor = Color.White,
            BackColor = PrimaryColor,
            Margin = new Padding(0, 0, 10, 0),
        });
        heading.Controls.Add(new Label
        {
            Text = headingText,
            Font = new Font(Font.FontFamily, 13F, FontStyle.Bold),
            ForeColor = TextColor,
            AutoSize = true,
            Margin = new Padding(0, 3, 0, 0),
        });
        card.Controls.Add(heading, 0, 0);
        card.Controls.Add(InfoText(subtitle, 630), 0, 1);
        for (var index = 0; index < controls.Length; index++)
        {
            controls[index].Margin = new Padding(0, index == 0 ? 14 : 5, 0, 2);
            card.Controls.Add(controls[index], 0, index + 2);
        }
        card.Paint += (_, e) => DrawCardSurface(card, e.Graphics);
        return card;
    }

    private static Label InfoText(string text, int maximumWidth) => new()
    {
        Text = text,
        ForeColor = MutedTextColor,
        AutoSize = true,
        MaximumSize = new Size(maximumWidth, 0),
        Margin = new Padding(0, 2, 0, 2),
        Tag = "wrap",
    };

    private static FlowLayoutPanel Actions(params Control[] controls)
    {
        var panel = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Margin = Padding.Empty,
            Tag = "wrap-row",
        };
        panel.Controls.AddRange(controls);
        return panel;
    }

    private static void StyleInput(Control control)
    {
        control.BackColor = Color.White;
        control.ForeColor = TextColor;
        control.Font = new Font("Microsoft YaHei UI", 9.25F);
        control.Margin = new Padding(3, 3, 8, 3);
        if (control is TextBox textBox) textBox.BorderStyle = BorderStyle.FixedSingle;
        if (control is ComboBox comboBox) comboBox.FlatStyle = FlatStyle.Flat;
    }

    private static void StyleButton(Button button, bool primary = false, bool danger = false, bool quiet = false)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = quiet ? 0 : 1;
        button.Cursor = Cursors.Hand;
        button.AutoSize = true;
        button.Font = new Font("Microsoft YaHei UI", 9.25F, primary ? FontStyle.Bold : FontStyle.Regular);
        button.Padding = new Padding(14, 7, 14, 7);
        button.Margin = new Padding(0, 2, 8, 2);

        if (primary)
        {
            button.BackColor = PrimaryColor;
            button.ForeColor = Color.White;
            button.FlatAppearance.BorderColor = PrimaryColor;
            button.FlatAppearance.MouseOverBackColor = PrimaryHoverColor;
        }
        else if (danger)
        {
            button.BackColor = Color.FromArgb(255, 246, 246);
            button.ForeColor = Color.FromArgb(184, 75, 75);
            button.FlatAppearance.BorderColor = Color.FromArgb(242, 203, 203);
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(255, 235, 235);
        }
        else if (quiet)
        {
            button.BackColor = CardColor;
            button.ForeColor = PrimaryHoverColor;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(235, 247, 249);
        }
        else
        {
            button.BackColor = Color.White;
            button.ForeColor = TextColor;
            button.FlatAppearance.BorderColor = SoftBorderColor;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(240, 248, 249);
        }
    }

    private static void StyleStatusPill(Label label)
    {
        label.BackColor = Color.FromArgb(221, 244, 238);
        label.ForeColor = Color.FromArgb(25, 106, 88);
        label.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
        label.Padding = new Padding(13, 7, 13, 7);
        label.AutoSize = true;
    }

    private static void DrawCardSurface(Control control, Graphics graphics)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var accent = new SolidBrush(PrimaryColor);
        graphics.FillRectangle(accent, 0, 0, 5, control.ClientSize.Height);
        using var pen = new Pen(SoftBorderColor);
        graphics.DrawRectangle(pen, 0, 0, Math.Max(0, control.ClientSize.Width - 1), Math.Max(0, control.ClientSize.Height - 1));
    }

    private static void DrawCardBorder(Control control, Graphics graphics)
    {
        using var pen = new Pen(SoftBorderColor);
        graphics.DrawRectangle(pen, 0, 0, Math.Max(0, control.ClientSize.Width - 1), Math.Max(0, control.ClientSize.Height - 1));
    }

    private static void ResizeWrappedContent(Control root, int width)
    {
        foreach (Control child in root.Controls)
        {
            if (Equals(child.Tag, "wrap")) child.MaximumSize = new Size(width, 0);
            if (Equals(child.Tag, "wrap-row")) child.MaximumSize = new Size(width, 0);
            ResizeWrappedContent(child, width);
        }
    }

    private static FlowLayoutPanel Row(string label, params Control[] controls)
    {
        var panel = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Margin = new Padding(0, 3, 0, 3),
            Tag = "wrap-row",
        };
        panel.Controls.Add(new Label
        {
            Text = label,
            Width = 92,
            ForeColor = MutedTextColor,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0, 8, 6, 3),
        });
        foreach (var control in controls) panel.Controls.Add(control);
        return panel;
    }

    private static FlowLayoutPanel Row(string firstLabel, Control first, string secondLabel, Control second)
    {
        var panel = Row(firstLabel, first);
        panel.Controls.Add(new Label
        {
            Text = secondLabel,
            AutoSize = true,
            ForeColor = MutedTextColor,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(12, 8, 4, 3),
        });
        panel.Controls.Add(second);
        return panel;
    }

    private sealed class GradientTableLayoutPanel : TableLayoutPanel
    {
        public Color GradientStart { get; init; }
        public Color GradientEnd { get; init; }

        public GradientTableLayoutPanel()
        {
            DoubleBuffered = true;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            using var brush = new LinearGradientBrush(ClientRectangle, GradientStart, GradientEnd, 0F);
            e.Graphics.FillRectangle(brush, ClientRectangle);
        }
    }

    private sealed record DifficultyItem(string Value, string Label)
    {
        public override string ToString() => Label;
    }
}
