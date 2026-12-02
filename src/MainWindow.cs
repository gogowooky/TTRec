using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TTRec
{
    internal sealed class LanguageOption
    {
        public string Code { get; private set; }
        public string Label { get; private set; }

        public LanguageOption(string code, string label)
        {
            Code = code;
            Label = label;
        }

        public override string ToString()
        {
            return Label;
        }
    }

    internal sealed class LevelMeterControl : Control
    {
        private float _peakLevel;
        private float _rmsLevel;

        public LevelMeterControl()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.UserPaint,
                true);
            Height = 20;
        }

        public void SetLevels(float peak, float rms)
        {
            if (peak < 0.0f) peak = 0.0f;
            if (peak > 1.0f) peak = 1.0f;
            if (rms < 0.0f) rms = 0.0f;
            if (rms > 1.0f) rms = 1.0f;

            if (Math.Abs(_peakLevel - peak) > 0.004f || Math.Abs(_rmsLevel - rms) > 0.004f)
            {
                _peakLevel = peak;
                _rmsLevel = rms;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle rect = ClientRectangle;
            if (rect.Width <= 2 || rect.Height <= 2) return;

            using (SolidBrush bgBrush = new SolidBrush(Color.FromArgb(32, 36, 42)))
            {
                g.FillRectangle(bgBrush, rect);
            }

            int innerWidth = rect.Width - 4;
            int innerHeight = rect.Height - 4;

            // Convert linear amplitude slightly nonlinearly (sqrt) for intuitive visual meter sensitivity
            double visualRatio = Math.Sqrt(_peakLevel);
            int barWidth = (int)Math.Round(innerWidth * visualRatio);

            if (barWidth > 0)
            {
                int greenLimit = (int)(innerWidth * 0.70);
                int yellowLimit = (int)(innerWidth * 0.90);

                int greenW = Math.Min(barWidth, greenLimit);
                if (greenW > 0)
                {
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(46, 184, 92)))
                    {
                        g.FillRectangle(b, 2, 2, greenW, innerHeight);
                    }
                }

                if (barWidth > greenLimit)
                {
                    int yellowW = Math.Min(barWidth, yellowLimit) - greenLimit;
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(235, 185, 40)))
                    {
                        g.FillRectangle(b, 2 + greenLimit, 2, yellowW, innerHeight);
                    }
                }

                if (barWidth > yellowLimit)
                {
                    int redW = barWidth - yellowLimit;
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(224, 72, 72)))
                    {
                        g.FillRectangle(b, 2 + yellowLimit, 2, redW, innerHeight);
                    }
                }
            }

            using (Pen borderPen = new Pen(Color.FromArgb(170, 176, 184)))
            {
                g.DrawRectangle(borderPen, 0, 0, rect.Width - 1, rect.Height - 1);
            }
        }
    }

    public sealed class MainWindow : Form
    {
        private readonly SessionController _controller;
        private readonly AppSettings _settings;
        private readonly string _settingsFilePath;
        private readonly Timer _uiTimer;

        private ComboBox _deviceCombo;
        private Button _refreshDevicesButton;
        private TextBox _outputDirTextBox;
        private Button _browseDirButton;
        private ComboBox _engineCombo;
        private ComboBox _languageCombo;

        private Label _recordStatusValueLabel;
        private Label _elapsedLabel;
        private Label _sizeLabel;
        private LevelMeterControl _levelMeter;
        private Label _levelNumericLabel;
        private Label _recogStatusValueLabel;

        private Button _startButton;
        private Button _stopButton;

        private Label _partialTranscriptLabel;
        private TextBox _transcriptTextBox;

        private Label _wavFileValueLabel;
        private Label _txtFileValueLabel;
        private Button _openFolderButton;

        private string _lastSavedWavPath;

        public MainWindow(SessionController controller, AppSettings settings, string settingsFilePath)
        {
            if (controller == null) throw new ArgumentNullException("controller");
            _controller = controller;
            _settings = settings ?? new AppSettings();
            _settingsFilePath = settingsFilePath ?? "";
            _lastSavedWavPath = "";

            InitializeLayout();
            BindEvents();
            PopulateEnginesAndLanguages();
            PopulateDevices();
            UpdateUiFromSnapshot(_controller.GetSnapshot());

            _uiTimer = new Timer();
            _uiTimer.Interval = 60;
            _uiTimer.Tick += OnUiTimerTick;
            _uiTimer.Start();
        }

        private void InitializeLayout()
        {
            Text = "TTRec - PC Sound Recorder & Transcriber";
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Yu Gothic UI", 9.5f, FontStyle.Regular);
            AutoScaleMode = AutoScaleMode.Dpi;
            MinimumSize = new Size(660, 560);
            Size = new Size(720, 610);
            BackColor = Color.FromArgb(248, 249, 251);

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.Padding = new Padding(14);
            root.ColumnCount = 1;
            root.RowCount = 5;
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // Config group
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // Status & Meter group
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // Action buttons
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));  // Transcript box
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // Footer file info

            // 1. Config Panel
            GroupBox configGroup = new GroupBox();
            configGroup.Text = "録音・認識設定";
            configGroup.Dock = DockStyle.Top;
            configGroup.AutoSize = true;
            configGroup.Padding = new Padding(10, 8, 10, 10);

            TableLayoutPanel configGrid = new TableLayoutPanel();
            configGrid.Dock = DockStyle.Top;
            configGrid.AutoSize = true;
            configGrid.ColumnCount = 3;
            configGrid.RowCount = 3;
            configGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 105f));
            configGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            configGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92f));

            // Row 0: Output Device
            Label devLabel = CreateFieldLabel("出力デバイス:");
            _deviceCombo = new ComboBox();
            _deviceCombo.Dock = DockStyle.Fill;
            _deviceCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            _deviceCombo.Margin = new Padding(3, 4, 6, 4);

            _refreshDevicesButton = new Button();
            _refreshDevicesButton.Text = "再読込";
            _refreshDevicesButton.Dock = DockStyle.Fill;
            _refreshDevicesButton.Margin = new Padding(0, 3, 0, 3);
            _refreshDevicesButton.UseVisualStyleBackColor = true;

            configGrid.Controls.Add(devLabel, 0, 0);
            configGrid.Controls.Add(_deviceCombo, 1, 0);
            configGrid.Controls.Add(_refreshDevicesButton, 2, 0);

            // Row 1: Output Directory
            Label dirLabel = CreateFieldLabel("保存先:");
            _outputDirTextBox = new TextBox();
            _outputDirTextBox.Dock = DockStyle.Fill;
            _outputDirTextBox.Margin = new Padding(3, 5, 6, 4);
            _outputDirTextBox.Text = _settings.OutputDirectory;

            _browseDirButton = new Button();
            _browseDirButton.Text = "参照...";
            _browseDirButton.Dock = DockStyle.Fill;
            _browseDirButton.Margin = new Padding(0, 4, 0, 3);
            _browseDirButton.UseVisualStyleBackColor = true;

            configGrid.Controls.Add(dirLabel, 0, 1);
            configGrid.Controls.Add(_outputDirTextBox, 1, 1);
            configGrid.Controls.Add(_browseDirButton, 2, 1);

            // Row 2: Engine & Language
            Label engLabel = CreateFieldLabel("認識エンジン:");
            TableLayoutPanel engineLangRow = new TableLayoutPanel();
            engineLangRow.Dock = DockStyle.Fill;
            engineLangRow.AutoSize = true;
            engineLangRow.Margin = new Padding(0);
            engineLangRow.ColumnCount = 3;
            engineLangRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58f));
            engineLangRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            engineLangRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));

            _engineCombo = new ComboBox();
            _engineCombo.Dock = DockStyle.Fill;
            _engineCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            _engineCombo.Margin = new Padding(3, 4, 10, 2);

            Label langLabel = CreateFieldLabel("言語:");
            langLabel.Margin = new Padding(4, 7, 4, 2);

            _languageCombo = new ComboBox();
            _languageCombo.Dock = DockStyle.Fill;
            _languageCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            _languageCombo.Margin = new Padding(3, 4, 6, 2);

            engineLangRow.Controls.Add(_engineCombo, 0, 0);
            engineLangRow.Controls.Add(langLabel, 1, 0);
            engineLangRow.Controls.Add(_languageCombo, 2, 0);

            configGrid.Controls.Add(engLabel, 0, 2);
            configGrid.Controls.Add(engineLangRow, 1, 2);
            configGrid.SetColumnSpan(engineLangRow, 2);

            configGroup.Controls.Add(configGrid);
            root.Controls.Add(configGroup, 0, 0);

            // 2. Status & Meter Group
            GroupBox statusGroup = new GroupBox();
            statusGroup.Text = "ステータス・入力レベル";
            statusGroup.Dock = DockStyle.Top;
            statusGroup.AutoSize = true;
            statusGroup.Padding = new Padding(10, 8, 10, 10);
            statusGroup.Margin = new Padding(0, 8, 0, 4);

            TableLayoutPanel statusGrid = new TableLayoutPanel();
            statusGrid.Dock = DockStyle.Top;
            statusGrid.AutoSize = true;
            statusGrid.ColumnCount = 4;
            statusGrid.RowCount = 3;
            statusGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 105f));
            statusGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            statusGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            statusGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 95f));

            // Row 0: Recording status + Elapsed + Size
            Label recStatTitle = CreateFieldLabel("録音状態:");
            _recordStatusValueLabel = new Label();
            _recordStatusValueLabel.AutoSize = true;
            _recordStatusValueLabel.Font = new Font("Yu Gothic UI", 10f, FontStyle.Bold);
            _recordStatusValueLabel.Margin = new Padding(3, 5, 8, 4);
            _recordStatusValueLabel.Text = "待機中";

            _elapsedLabel = new Label();
            _elapsedLabel.AutoSize = true;
            _elapsedLabel.Font = new Font("Consolas", 13f, FontStyle.Bold);
            _elapsedLabel.Margin = new Padding(8, 2, 8, 2);
            _elapsedLabel.Text = "00:00:00";

            _sizeLabel = new Label();
            _sizeLabel.AutoSize = false;
            _sizeLabel.Dock = DockStyle.Fill;
            _sizeLabel.TextAlign = ContentAlignment.MiddleRight;
            _sizeLabel.Font = new Font("Consolas", 9.5f, FontStyle.Regular);
            _sizeLabel.ForeColor = Color.FromArgb(90, 96, 105);
            _sizeLabel.Text = "0.0 MB";

            statusGrid.Controls.Add(recStatTitle, 0, 0);
            statusGrid.Controls.Add(_recordStatusValueLabel, 1, 0);
            statusGrid.Controls.Add(_elapsedLabel, 2, 0);
            statusGrid.Controls.Add(_sizeLabel, 3, 0);

            // Row 1: Level Meter
            Label meterTitle = CreateFieldLabel("入力レベル:");
            _levelMeter = new LevelMeterControl();
            _levelMeter.Dock = DockStyle.Fill;
            _levelMeter.Margin = new Padding(3, 5, 6, 5);

            _levelNumericLabel = new Label();
            _levelNumericLabel.Dock = DockStyle.Fill;
            _levelNumericLabel.TextAlign = ContentAlignment.MiddleRight;
            _levelNumericLabel.Font = new Font("Consolas", 9.5f, FontStyle.Regular);
            _levelNumericLabel.Text = "  0 %";

            statusGrid.Controls.Add(meterTitle, 0, 1);
            statusGrid.Controls.Add(_levelMeter, 1, 1);
            statusGrid.SetColumnSpan(_levelMeter, 2);
            statusGrid.Controls.Add(_levelNumericLabel, 3, 1);

            // Row 2: Recognition Status
            Label recogStatTitle = CreateFieldLabel("認識状態:");
            _recogStatusValueLabel = new Label();
            _recogStatusValueLabel.AutoSize = true;
            _recogStatusValueLabel.Margin = new Padding(3, 5, 3, 2);
            _recogStatusValueLabel.ForeColor = Color.FromArgb(70, 76, 86);
            _recogStatusValueLabel.Text = "認識なし（録音専用）";

            statusGrid.Controls.Add(recogStatTitle, 0, 2);
            statusGrid.Controls.Add(_recogStatusValueLabel, 1, 2);
            statusGrid.SetColumnSpan(_recogStatusValueLabel, 3);

            statusGroup.Controls.Add(statusGrid);
            root.Controls.Add(statusGroup, 0, 1);

            // 3. Start / Stop Buttons Row
            FlowLayoutPanel actionPanel = new FlowLayoutPanel();
            actionPanel.Dock = DockStyle.Top;
            actionPanel.AutoSize = true;
            actionPanel.FlowDirection = FlowDirection.LeftToRight;
            actionPanel.Margin = new Padding(0, 6, 0, 6);

            _startButton = new Button();
            _startButton.Text = "●  録音開始";
            _startButton.Size = new Size(165, 38);
            _startButton.Font = new Font("Yu Gothic UI", 10f, FontStyle.Bold);
            _startButton.BackColor = Color.FromArgb(28, 126, 214);
            _startButton.ForeColor = Color.White;
            _startButton.FlatStyle = FlatStyle.Flat;
            _startButton.FlatAppearance.BorderSize = 0;
            _startButton.Margin = new Padding(0, 0, 12, 0);

            _stopButton = new Button();
            _stopButton.Text = "■  停止・保存";
            _stopButton.Size = new Size(165, 38);
            _stopButton.Font = new Font("Yu Gothic UI", 10f, FontStyle.Bold);
            _stopButton.BackColor = Color.FromArgb(215, 219, 224);
            _stopButton.ForeColor = Color.FromArgb(90, 95, 102);
            _stopButton.FlatStyle = FlatStyle.Flat;
            _stopButton.FlatAppearance.BorderSize = 0;
            _stopButton.Enabled = false;

            actionPanel.Controls.Add(_startButton);
            actionPanel.Controls.Add(_stopButton);
            root.Controls.Add(actionPanel, 0, 2);

            // 4. Transcript Display Area
            GroupBox transcriptGroup = new GroupBox();
            transcriptGroup.Text = "リアルタイム文字起こし";
            transcriptGroup.Dock = DockStyle.Fill;
            transcriptGroup.Padding = new Padding(10, 8, 10, 10);
            transcriptGroup.Margin = new Padding(0, 2, 0, 6);

            TableLayoutPanel transcriptGrid = new TableLayoutPanel();
            transcriptGrid.Dock = DockStyle.Fill;
            transcriptGrid.ColumnCount = 1;
            transcriptGrid.RowCount = 2;
            transcriptGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            transcriptGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            _partialTranscriptLabel = new Label();
            _partialTranscriptLabel.AutoSize = true;
            _partialTranscriptLabel.ForeColor = Color.FromArgb(42, 98, 168);
            _partialTranscriptLabel.Margin = new Padding(2, 0, 2, 4);
            _partialTranscriptLabel.Text = "（待機中：録音を開始すると認識テキストがここに逐次表示されます）";

            _transcriptTextBox = new TextBox();
            _transcriptTextBox.Dock = DockStyle.Fill;
            _transcriptTextBox.Multiline = true;
            _transcriptTextBox.ReadOnly = true;
            _transcriptTextBox.ScrollBars = ScrollBars.Vertical;
            _transcriptTextBox.BackColor = Color.White;
            _transcriptTextBox.Font = new Font("Yu Gothic UI", 9.5f, FontStyle.Regular);

            transcriptGrid.Controls.Add(_partialTranscriptLabel, 0, 0);
            transcriptGrid.Controls.Add(_transcriptTextBox, 0, 1);
            transcriptGroup.Controls.Add(transcriptGrid);
            root.Controls.Add(transcriptGroup, 0, 3);

            // 5. Footer: Saved File Names & Open Folder
            TableLayoutPanel footerGrid = new TableLayoutPanel();
            footerGrid.Dock = DockStyle.Top;
            footerGrid.AutoSize = true;
            footerGrid.ColumnCount = 2;
            footerGrid.RowCount = 2;
            footerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            footerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130f));

            _wavFileValueLabel = new Label();
            _wavFileValueLabel.AutoSize = true;
            _wavFileValueLabel.Margin = new Padding(2, 2, 4, 2);
            _wavFileValueLabel.Text = "WAV: （未録音）";

            _txtFileValueLabel = new Label();
            _txtFileValueLabel.AutoSize = true;
            _txtFileValueLabel.Margin = new Padding(2, 2, 4, 2);
            _txtFileValueLabel.ForeColor = Color.FromArgb(95, 102, 112);
            _txtFileValueLabel.Text = "TXT: （録音専用モード）";

            _openFolderButton = new Button();
            _openFolderButton.Text = "保存先を開く";
            _openFolderButton.Dock = DockStyle.Fill;
            _openFolderButton.UseVisualStyleBackColor = true;
            footerGrid.SetRowSpan(_openFolderButton, 2);

            footerGrid.Controls.Add(_wavFileValueLabel, 0, 0);
            footerGrid.Controls.Add(_txtFileValueLabel, 0, 1);
            footerGrid.Controls.Add(_openFolderButton, 1, 0);

            root.Controls.Add(footerGrid, 0, 4);

            Controls.Add(root);
        }

        private static Label CreateFieldLabel(string text)
        {
            Label lbl = new Label();
            lbl.Text = text;
            lbl.AutoSize = true;
            lbl.Margin = new Padding(2, 7, 4, 4);
            return lbl;
        }

        private void BindEvents()
        {
            _refreshDevicesButton.Click += delegate { PopulateDevices(); };
            _browseDirButton.Click += OnBrowseOutputDirectory;
            _engineCombo.SelectedIndexChanged += delegate { UpdateLanguageEnabledState(); };
            _startButton.Click += OnStartClicked;
            _stopButton.Click += OnStopClicked;
            _openFolderButton.Click += OnOpenFolderClicked;

            _controller.StateChanged += OnControllerStateChanged;
            _controller.TranscriptUpdated += OnControllerTranscriptUpdated;
            _controller.NotificationRaised += OnControllerNotificationRaised;
        }

        private void PopulateEnginesAndLanguages()
        {
            _engineCombo.Items.Clear();
            List<TranscriberRegistration> regs = _controller.GetRegisteredTranscribers();
            int selectedEngineIdx = 0;

            for (int i = 0; i < regs.Count; i++)
            {
                _engineCombo.Items.Add(regs[i]);
                if (string.Equals(regs[i].EngineId, _settings.SelectedEngineId, StringComparison.OrdinalIgnoreCase))
                {
                    selectedEngineIdx = i;
                }
            }

            if (_engineCombo.Items.Count > 0)
            {
                _engineCombo.SelectedIndex = selectedEngineIdx;
            }

            _languageCombo.Items.Clear();
            List<SpeechRecognizerLanguageInfo> detectedLangs = WindowsSpeechTranscriber.DetectLanguages();
            if (detectedLangs.Count > 0)
            {
                for (int i = 0; i < detectedLangs.Count; i++)
                {
                    _languageCombo.Items.Add(new LanguageOption(detectedLangs[i].CultureCode, detectedLangs[i].ToString()));
                }
            }
            else
            {
                _languageCombo.Items.Add(new LanguageOption("ja-JP", "日本語 (ja-JP)"));
                _languageCombo.Items.Add(new LanguageOption("en-US", "英語 (en-US)"));
            }

            int selectedLangIdx = 0;
            for (int i = 0; i < _languageCombo.Items.Count; i++)
            {
                LanguageOption opt = (LanguageOption)_languageCombo.Items[i];
                if (string.Equals(opt.Code, _settings.SelectedLanguage, StringComparison.OrdinalIgnoreCase))
                {
                    selectedLangIdx = i;
                    break;
                }
            }
            _languageCombo.SelectedIndex = selectedLangIdx;
            UpdateLanguageEnabledState();
        }

        private void UpdateLanguageEnabledState()
        {
            TranscriberRegistration reg = _engineCombo.SelectedItem as TranscriberRegistration;
            bool isNone = (reg == null || string.Equals(reg.EngineId, "None", StringComparison.OrdinalIgnoreCase));
            _languageCombo.Enabled = !_controller.IsRecording && !isNone;
        }

        private void PopulateDevices()
        {
            string currentSelectedId = _settings.SelectedDeviceId ?? "";
            AudioDeviceInfo currentItem = _deviceCombo.SelectedItem as AudioDeviceInfo;
            if (currentItem != null)
            {
                currentSelectedId = currentItem.Id;
            }

            _deviceCombo.Items.Clear();
            List<AudioDeviceInfo> devices = DeviceManager.GetActiveRenderDevices();

            if (devices.Count == 0)
            {
                _deviceCombo.Items.Add(new AudioDeviceInfo("", "有効な再生デバイスが見つかりません", false, false));
                _deviceCombo.SelectedIndex = 0;
                return;
            }

            int matchIndex = 0;
            for (int i = 0; i < devices.Count; i++)
            {
                _deviceCombo.Items.Add(devices[i]);
                if (string.Equals(devices[i].Id, currentSelectedId, StringComparison.OrdinalIgnoreCase))
                {
                    matchIndex = i;
                }
            }
            _deviceCombo.SelectedIndex = matchIndex;
        }

        private void OnBrowseOutputDirectory(object sender, EventArgs e)
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "録音ファイルの保存先フォルダーを選択してください";
                if (!string.IsNullOrEmpty(_outputDirTextBox.Text) && Directory.Exists(_outputDirTextBox.Text))
                {
                    dlg.SelectedPath = _outputDirTextBox.Text;
                }
                if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(dlg.SelectedPath))
                {
                    _outputDirTextBox.Text = dlg.SelectedPath;
                    SaveCurrentSettings();
                }
            }
        }

        private void OnStartClicked(object sender, EventArgs e)
        {
            try
            {
                string outDir = _outputDirTextBox.Text != null ? _outputDirTextBox.Text.Trim() : "";
                if (string.IsNullOrEmpty(outDir))
                {
                    MessageBox.Show(this, "保存先フォルダーを入力または選択してください。", "TTRec", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                AudioDeviceInfo dev = _deviceCombo.SelectedItem as AudioDeviceInfo;
                string devId = dev != null ? dev.Id : "";

                TranscriberRegistration eng = _engineCombo.SelectedItem as TranscriberRegistration;
                string engId = eng != null ? eng.EngineId : "None";

                LanguageOption lang = _languageCombo.SelectedItem as LanguageOption;
                string langCode = lang != null ? lang.Code : "ja-JP";

                SaveCurrentSettings();
                _transcriptTextBox.Clear();
                _partialTranscriptLabel.Text = string.Equals(engId, "None", StringComparison.OrdinalIgnoreCase)
                    ? "（録音専用モード）"
                    : "（音声認識待機中...）";

                _controller.StartSession(outDir, devId, engId, langCode);
                UpdateUiFromSnapshot(_controller.GetSnapshot());
            }
            catch (Exception ex)
            {
                Diagnostics.LogError("StartSession UI error", ex);
                MessageBox.Show(
                    this,
                    "録音を開始できませんでした。\r\n\r\n" + ex.Message,
                    "録音開始エラー",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        private void OnStopClicked(object sender, EventArgs e)
        {
            try
            {
                _stopButton.Enabled = false;
                Cursor = Cursors.WaitCursor;
                _controller.StopSession();
                SessionSnapshot snap = _controller.GetSnapshot();
                if (!string.IsNullOrEmpty(snap.ActiveWavPath))
                {
                    _lastSavedWavPath = snap.ActiveWavPath;
                }
                UpdateUiFromSnapshot(snap);
            }
            catch (Exception ex)
            {
                Diagnostics.LogError("StopSession UI error", ex);
                MessageBox.Show(
                    this,
                    "停止処理中にエラーが発生しました。\r\n\r\n" + ex.Message,
                    "停止エラー",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private void OnOpenFolderClicked(object sender, EventArgs e)
        {
            try
            {
                string outDir = _outputDirTextBox.Text != null ? _outputDirTextBox.Text.Trim() : "";
                if (string.IsNullOrEmpty(outDir))
                {
                    return;
                }

                if (!Directory.Exists(outDir))
                {
                    Directory.CreateDirectory(outDir);
                }

                if (!string.IsNullOrEmpty(_lastSavedWavPath) && File.Exists(_lastSavedWavPath))
                {
                    Process.Start("explorer.exe", string.Format("/select,\"{0}\"", _lastSavedWavPath));
                }
                else
                {
                    Process.Start("explorer.exe", string.Format("\"{0}\"", outDir));
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "保存先を開けませんでした: " + ex.Message, "TTRec", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OnUiTimerTick(object sender, EventArgs e)
        {
            SessionSnapshot snap = _controller.GetSnapshot();
            UpdateHighFrequencyMetrics(snap);
        }

        private void OnControllerStateChanged(object sender, EventArgs e)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (!IsDisposed)
                    {
                        UpdateUiFromSnapshot(_controller.GetSnapshot());
                    }
                });
            }
            catch
            {
            }
        }

        private void OnControllerTranscriptUpdated(object sender, TranscriptReceivedEventArgs e)
        {
            if (IsDisposed || !IsHandleCreated || e == null || e.Result == null) return;
            TranscriptResult res = e.Result;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (IsDisposed) return;
                    if (res.IsFinal)
                    {
                        _partialTranscriptLabel.Text = "";
                        string line = string.Format(
                            "{0}  {1}{2}",
                            TranscriptStore.FormatTimeMs(res.StartMs),
                            res.Text ?? "",
                            Environment.NewLine);
                        _transcriptTextBox.AppendText(line);
                    }
                    else
                    {
                        _partialTranscriptLabel.Text = "認識中: " + (res.Text ?? "");
                    }
                });
            }
            catch
            {
            }
        }

        private void OnControllerNotificationRaised(object sender, SessionMessageEventArgs e)
        {
            if (IsDisposed || !IsHandleCreated || e == null) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (IsDisposed) return;
                    MessageBox.Show(
                        this,
                        e.Message,
                        "TTRec 通知",
                        MessageBoxButtons.OK,
                        e.IsError ? MessageBoxIcon.Error : MessageBoxIcon.Information);
                });
            }
            catch
            {
            }
        }

        private void UpdateHighFrequencyMetrics(SessionSnapshot snap)
        {
            TimeSpan ts = snap.Elapsed;
            _elapsedLabel.Text = string.Format(
                "{0:00}:{1:00}:{2:00}",
                (int)ts.TotalHours,
                ts.Minutes,
                ts.Seconds);

            double mb = (double)snap.WavBytesWritten / (1024.0 * 1024.0);
            _sizeLabel.Text = string.Format("{0:0.0} MB", mb);

            _levelMeter.SetLevels(snap.PeakLevel, snap.RmsLevel);
            int pct = (int)Math.Round(snap.PeakLevel * 100.0f);
            if (pct > 100) pct = 100;
            _levelNumericLabel.Text = string.Format("{0,3} %", pct);
        }

        private void UpdateUiFromSnapshot(SessionSnapshot snap)
        {
            UpdateHighFrequencyMetrics(snap);

            bool recording = (snap.RecordingState == RecordingSessionState.Recording);
            bool stopping = (snap.RecordingState == RecordingSessionState.Stopping);
            bool busy = recording || stopping;

            _deviceCombo.Enabled = !busy;
            _refreshDevicesButton.Enabled = !busy;
            _outputDirTextBox.Enabled = !busy;
            _browseDirButton.Enabled = !busy;
            _engineCombo.Enabled = !busy;
            UpdateLanguageEnabledState();

            _startButton.Enabled = !busy;
            _startButton.BackColor = !busy
                ? Color.FromArgb(28, 126, 214)
                : Color.FromArgb(190, 200, 212);

            _stopButton.Enabled = recording;
            _stopButton.BackColor = recording
                ? Color.FromArgb(214, 58, 58)
                : Color.FromArgb(215, 219, 224);
            _stopButton.ForeColor = recording
                ? Color.White
                : Color.FromArgb(90, 95, 102);

            if (recording)
            {
                _recordStatusValueLabel.ForeColor = Color.FromArgb(204, 36, 36);
                _recordStatusValueLabel.Text = string.IsNullOrEmpty(snap.ActiveDeviceName)
                    ? "● 録音中"
                    : string.Format("● 録音中 ({0})", TruncateText(snap.ActiveDeviceName, 32));
            }
            else if (snap.RecordingState == RecordingSessionState.Error)
            {
                _recordStatusValueLabel.ForeColor = Color.FromArgb(190, 60, 20);
                _recordStatusValueLabel.Text = snap.RecordingStatusText ?? "エラー";
            }
            else
            {
                _recordStatusValueLabel.ForeColor = Color.FromArgb(45, 52, 64);
                _recordStatusValueLabel.Text = snap.RecordingStatusText ?? "待機中";
            }

            _recogStatusValueLabel.Text = snap.TranscriberStatusText ?? "";
            if (snap.TranscriberState == TranscriberState.Error || snap.TranscriberState == TranscriberState.Delayed)
            {
                _recogStatusValueLabel.ForeColor = Color.FromArgb(195, 85, 15);
            }
            else
            {
                _recogStatusValueLabel.ForeColor = Color.FromArgb(70, 76, 86);
            }

            if (!string.IsNullOrEmpty(snap.ActiveWavPath))
            {
                _lastSavedWavPath = snap.ActiveWavPath;
                _wavFileValueLabel.Text = "WAV: " + Path.GetFileName(snap.ActiveWavPath);
            }

            if (!string.IsNullOrEmpty(snap.ActiveTxtPath))
            {
                string txtName = Path.GetFileName(snap.ActiveTxtPath);
                string baseNoExt = Path.GetFileNameWithoutExtension(snap.ActiveTxtPath);
                _txtFileValueLabel.Text = string.Format("TXT / JSONL: {0} / {1}.jsonl", txtName, baseNoExt);
            }
            else
            {
                _txtFileValueLabel.Text = "TXT: （録音専用モード / 未出力）";
            }
        }

        private static string TruncateText(string value, int maxLen)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxLen) return value ?? "";
            return value.Substring(0, maxLen - 1) + "…";
        }

        private void SaveCurrentSettings()
        {
            _settings.OutputDirectory = _outputDirTextBox.Text != null ? _outputDirTextBox.Text.Trim() : "";

            AudioDeviceInfo dev = _deviceCombo.SelectedItem as AudioDeviceInfo;
            if (dev != null)
            {
                _settings.SelectedDeviceId = dev.Id ?? "";
            }

            TranscriberRegistration eng = _engineCombo.SelectedItem as TranscriberRegistration;
            if (eng != null)
            {
                _settings.SelectedEngineId = eng.EngineId ?? "None";
            }

            LanguageOption lang = _languageCombo.SelectedItem as LanguageOption;
            if (lang != null)
            {
                _settings.SelectedLanguage = lang.Code ?? "ja-JP";
            }

            _settings.Save(_settingsFilePath);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_controller.IsRecording)
            {
                DialogResult res = MessageBox.Show(
                    this,
                    "現在録音中です。録音を停止してWAVファイルを保存してから終了しますか？",
                    "終了の確認",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);

                if (res != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }

                try
                {
                    _controller.StopSession();
                }
                catch
                {
                }
            }

            _uiTimer.Stop();
            SaveCurrentSettings();

            _controller.StateChanged -= OnControllerStateChanged;
            _controller.TranscriptUpdated -= OnControllerTranscriptUpdated;
            _controller.NotificationRaised -= OnControllerNotificationRaised;

            base.OnFormClosing(e);
        }
    }

    public static class AppBootstrap
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        public static void Run(string appRootDirectory)
        {
            try
            {
                SetProcessDPIAware();
            }
            catch
            {
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string root = string.IsNullOrEmpty(appRootDirectory)
                ? AppDomain.CurrentDomain.BaseDirectory
                : appRootDirectory;

            string logDir = Path.Combine(root, "logs");
            Diagnostics.Initialize(logDir);
            Diagnostics.LogInfo("Application starting.");

            string settingsPath = Path.Combine(root, "settings.user.json");
            AppSettings settings = AppSettings.Load(settingsPath);

            using (SessionController controller = new SessionController())
            {
                using (MainWindow window = new MainWindow(controller, settings, settingsPath))
                {
                    Application.Run(window);
                }
            }

            Diagnostics.LogInfo("Application exited normally.");
        }
    }
}
