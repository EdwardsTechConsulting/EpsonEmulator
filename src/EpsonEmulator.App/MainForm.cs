using EpsonEmulator.Core;
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace EpsonEmulator.App
{
    public sealed class MainForm : Form
    {
        private readonly TcpPrinterServer _server = new TcpPrinterServer();
        private readonly ListBox _history = new ListBox();
        private readonly RichTextBox _preview = new RichTextBox();
        private readonly TextBox _bindAddress = new TextBox();
        private readonly NumericUpDown _port = new NumericUpDown();
        private readonly TextBox _outputDirectory = new TextBox();
        private readonly Label _status = new Label();
        private readonly TextBox _details = new TextBox();
        private readonly TextBox _activity = new TextBox();
        private readonly Button _start = new Button();
        private readonly Button _stop = new Button();
        private readonly Button _browse = new Button();
        private readonly Button _openJson = new Button();
        private readonly Button _previousTicket = new Button();
        private readonly Button _nextTicket = new Button();
        private readonly ComboBox _ticketSelector = new ComboBox();
        private readonly ComboBox _mode = new ComboBox();
        private readonly TabControl _tabs = new TabControl();
        private readonly ToastSetupPanel _toastSetup = new ToastSetupPanel();
        private readonly CheckBox _captureWire = new CheckBox();
        private readonly Button _replay = new Button();
        private readonly AppSettings _settings;
        private JsonJobWriter _jobWriter;
        private ReceiptJob _selectedJob;

        public MainForm()
        {
            _settings = AppSettings.Load();
            Text = "Epson Emulator - ESC/POS TCP Listener";
            Width = 1000;
            Height = 650;
            MinimumSize = new Size(900, 560);

            _bindAddress.Text = _settings.BindAddress;
            _port.Minimum = 1;
            _port.Maximum = 65535;
            _port.Value = Math.Max((int)_port.Minimum, Math.Min((int)_port.Maximum, _settings.Port));
            _outputDirectory.Text = _settings.OutputDirectory;
            _captureWire.Checked = _settings.CaptureWireTraffic;

            BuildLayout();
            WireEvents();
            _mode.SelectedIndex = _settings.ToastMode ? 1 : 0;
            UpdateControls();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Saving runs on listener workers. Dispose waits for them before the window disappears.
            _server.Dispose();
            SaveSettings();
            base.OnFormClosing(e);
        }

        private void BuildLayout()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(10) };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 104));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 140));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            Controls.Add(root);

            var top = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 8, RowCount = 2 };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 55));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            top.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            top.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
            root.Controls.Add(top, 0, 0);

            top.Controls.Add(new Label { Text = "Bind", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 0);
            top.Controls.Add(_bindAddress, 1, 0);
            top.Controls.Add(new Label { Text = "Port", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 2, 0);
            top.Controls.Add(_port, 3, 0);
            _mode.DropDownStyle = ComboBoxStyle.DropDownList;
            _mode.Items.AddRange(new object[] { "General TCP", "Toast (TM-L90)" });
            _mode.Dock = DockStyle.Fill;
            top.Controls.Add(_mode, 4, 0);
            _start.Text = "Start";
            _stop.Text = "Stop";
            top.Controls.Add(_start, 5, 0);
            top.Controls.Add(_stop, 6, 0);
            _openJson.Text = "Open JSON";
            top.Controls.Add(_openJson, 7, 0);

            top.Controls.Add(new Label { Text = "Output", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 1);
            _outputDirectory.Dock = DockStyle.Fill;
            top.SetColumnSpan(_outputDirectory, 4);
            top.Controls.Add(_outputDirectory, 1, 1);
            _browse.Text = "Browse";
            top.Controls.Add(_browse, 5, 1);

            _details.Multiline = true;
            _details.Dock = DockStyle.Fill;
            _details.ReadOnly = true;
            _details.ScrollBars = ScrollBars.Vertical;
            top.SetColumnSpan(_details, 2);
            top.Controls.Add(_details, 6, 1);

            var body = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 330 };
            _tabs.Dock = DockStyle.Fill;
            var receiptsTab = new TabPage("Receipts");
            var toastTab = new TabPage("Toast setup");
            receiptsTab.Controls.Add(body);
            toastTab.Controls.Add(_toastSetup);
            _tabs.TabPages.Add(receiptsTab);
            _tabs.TabPages.Add(toastTab);
            root.Controls.Add(_tabs, 0, 1);
            Shown += (sender, args) => body.SplitterDistance = body.ClientSize.Width / 3;

            _history.Dock = DockStyle.Fill;
            _history.Font = new Font(FontFamily.GenericMonospace, 9);
            _history.HorizontalScrollbar = true;
            var historyPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0) };
            historyPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            historyPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var historyTools = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
            _replay.Text = "Replay file";
            _replay.Width = 90;
            _captureWire.Text = "Save full captures";
            _captureWire.AutoSize = true;
            _captureWire.Margin = new Padding(5, 7, 0, 0);
            historyTools.Controls.Add(_replay);
            historyTools.Controls.Add(_captureWire);
            historyPanel.Controls.Add(historyTools, 0, 0);
            historyPanel.Controls.Add(_history, 0, 1);
            body.Panel1.Controls.Add(historyPanel);

            var receiptPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0) };
            receiptPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            receiptPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.Panel2.Controls.Add(receiptPanel);
            var navigation = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0) };
            navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 82));
            navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 82));
            _previousTicket.Text = "Previous";
            _nextTicket.Text = "Next";
            _previousTicket.Dock = DockStyle.Fill;
            _nextTicket.Dock = DockStyle.Fill;
            _ticketSelector.DropDownStyle = ComboBoxStyle.DropDownList;
            _ticketSelector.Dock = DockStyle.Fill;
            navigation.Controls.Add(_previousTicket, 0, 0);
            navigation.Controls.Add(_ticketSelector, 1, 0);
            navigation.Controls.Add(_nextTicket, 2, 0);
            receiptPanel.Controls.Add(navigation, 0, 0);
            _preview.Dock = DockStyle.Fill;
            _preview.ReadOnly = true;
            _preview.Font = new Font("Consolas", 11);
            _preview.BackColor = Color.White;
            receiptPanel.Controls.Add(_preview, 0, 1);

            var activityGroup = new GroupBox { Text = "Receive activity", Dock = DockStyle.Fill };
            _activity.Dock = DockStyle.Fill;
            _activity.Multiline = true;
            _activity.ReadOnly = true;
            _activity.ScrollBars = ScrollBars.Vertical;
            _activity.Font = new Font(FontFamily.GenericMonospace, 9);
            activityGroup.Controls.Add(_activity);
            root.Controls.Add(activityGroup, 0, 2);

            _status.Dock = DockStyle.Fill;
            _status.Height = 28;
            _status.Padding = new Padding(10, 0, 0, 0);
            _status.TextAlign = ContentAlignment.MiddleLeft;
            root.Controls.Add(_status, 0, 3);
            _tabs.SelectedIndexChanged += (sender, args) =>
            {
                var setupVisible = _tabs.SelectedIndex == 1;
                activityGroup.Visible = !setupVisible;
                root.RowStyles[2].Height = setupVisible ? 0 : 140;
                if (setupVisible) _toastSetup.RefreshAddresses();
            };
        }

        private void WireEvents()
        {
            _start.Click += (sender, args) => StartListener();
            _stop.Click += (sender, args) => StopListener();
            _browse.Click += (sender, args) => BrowseOutput();
            _openJson.Click += (sender, args) => OpenSelectedJson();
            _replay.Click += async (sender, args) => await ReplayFile();
            _mode.SelectedIndexChanged += (sender, args) =>
            {
                if (_mode.SelectedIndex == 1)
                {
                    _bindAddress.Text = "0.0.0.0";
                    _port.Value = 9100;
                    _tabs.SelectedIndex = 1;
                }
                UpdateControls();
            };
            _toastSetup.ApplyToastRequested += (sender, args) => _mode.SelectedIndex = 1;
            _history.SelectedIndexChanged += (sender, args) => ShowSelectedJob();
            _ticketSelector.SelectedIndexChanged += (sender, args) =>
            {
                RenderJob(_selectedJob);
                UpdateControls();
            };
            _previousTicket.Click += (sender, args) =>
            {
                if (_ticketSelector.SelectedIndex > 1) _ticketSelector.SelectedIndex--;
            };
            _nextTicket.Click += (sender, args) =>
            {
                if (_ticketSelector.SelectedIndex + 1 < _ticketSelector.Items.Count) _ticketSelector.SelectedIndex++;
            };

            _server.StatusChanged += (sender, message) => PostToUi(() =>
            {
                _status.Text = message;
                AddActivity(message);
            });
            _server.ListenerError += (sender, error) => PostToUi(() =>
            {
                _status.Text = "Error: " + error.Message;
                AddActivity(_status.Text);
            });
            _server.JobReceived += (sender, job) => SaveReceivedJob(job);
        }

        private void PostToUi(Action action)
        {
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (!IsDisposed && !Disposing) action();
                }));
            }
            catch (InvalidOperationException) when (IsDisposed || Disposing || !IsHandleCreated) { }
        }

        private void AddActivity(string message)
        {
            if (_activity.Lines.Length >= 200)
                _activity.Lines = _activity.Lines.Skip(50).ToArray();
            _activity.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + message + Environment.NewLine);
        }

        private void StartListener()
        {
            try
            {
                var address = BindAddressParser.Parse(_bindAddress.Text);
                var outputDirectory = _outputDirectory.Text.Trim();
                _jobWriter = new JsonJobWriter(outputDirectory);
                Directory.CreateDirectory(outputDirectory);
                _server.CaptureDirectory = _captureWire.Checked ? Path.Combine(outputDirectory, "Captures") : null;
                SaveSettings();
                _server.Start(address, (int)_port.Value);
                _status.Text = "Listening on " + BindAddressParser.Display(_server.LocalEndpoint.Address) + ":" + _server.LocalEndpoint.Port;
                UpdateControls();
            }
            catch (FormatException ex)
            {
                MessageBox.Show(this, ex.Message, "Invalid Bind Address", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse && _mode.SelectedIndex == 1)
            {
                MessageBox.Show(this, "TCP port 9100 is already in use. Close the other printer listener or use another PC. Toast has no alternate port setting.",
                    "Toast Port In Use", MessageBoxButtons.OK, MessageBoxIcon.Error);
                _toastSetup.SetListenerState(true, false);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Unable To Start Listener", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void StopListener()
        {
            _server.Stop();
            UpdateControls();
        }

        private void SaveReceivedJob(ReceiptJob job)
        {
            string message;
            try
            {
                // Do not depend on a UI callback to persist a capture, especially during shutdown.
                message = "Saved " + _jobWriter.Save(job);
            }
            catch (Exception ex)
            {
                job.Status = "SaveFailed";
                job.Diagnostics.Add(new CommandDiagnostic { Severity = "Error", Command = "JSON", Message = ex.Message });
                message = "Received job but JSON save failed: " + ex.Message;
            }
            PostToUi(() =>
            {
                _history.Items.Insert(0, new JobListItem(job));
                _history.SelectedIndex = 0;
                _status.Text = message;
                AddActivity(message);
            });
        }

        private void ShowSelectedJob()
        {
            var item = _history.SelectedItem as JobListItem;
            _selectedJob = item?.Job;
            _ticketSelector.Items.Clear();
            if (_selectedJob != null)
            {
                var count = _selectedJob.Tickets.Count;
                _ticketSelector.Items.Add("Whole job (" + count + (count == 1 ? " ticket)" : " tickets)"));
                foreach (var ticket in _selectedJob.Tickets)
                    _ticketSelector.Items.Add("Ticket " + ticket.Number + " of " + count);
                _ticketSelector.SelectedIndex = count > 0 ? 1 : 0;
            }
            else RenderJob(null);
            UpdateControls();
        }

        private async Task ReplayFile()
        {
            using (var dialog = new OpenFileDialog
            {
                Title = "Replay a capture offline",
                Filter = "Captures and receipts|*.bin;*.capture.jsonl;*.json|Incoming binary|*.bin|Capture transcript|*.capture.jsonl|Receipt JSON|*.json"
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                await LoadReplay(dialog.FileName);
            }
        }

        private async Task LoadReplay(string path)
        {
            _replay.Enabled = false;
            try
            {
                var jobs = await Task.Run(() => CaptureReplay.ReadJobs(path));
                if (IsDisposed || Disposing) return;
                foreach (var job in jobs) _history.Items.Insert(0, new JobListItem(job));
                if (jobs.Count > 0) { _tabs.SelectedIndex = 0; _history.SelectedIndex = 0; }
                _status.Text = jobs.Count == 0 ? "Replay contains no print data." : "Replayed " + jobs.Count + " job(s) offline from " + path;
                AddActivity(_status.Text);
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing) MessageBox.Show(this, ex.Message, "Unable To Replay File", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { if (!IsDisposed && !Disposing) _replay.Enabled = true; }
        }

        private void RenderJob(ReceiptJob job)
        {
            _preview.Clear();
            _preview.SelectionFont = _preview.Font;
            if (job == null)
            {
                _details.Clear();
                return;
            }

            var ticketIndex = _ticketSelector.SelectedIndex - 1;
            var ticket = ticketIndex >= 0 && ticketIndex < job.Tickets.Count ? job.Tickets[ticketIndex] : null;
            _details.Text =
                "Job: " + job.JobId + Environment.NewLine +
                "When: " + job.ReceivedAt.LocalDateTime + Environment.NewLine +
                "Source: " + job.SourceAddress + ":" + job.SourcePort + Environment.NewLine +
                "Bytes: " + job.ByteCount + Environment.NewLine +
                "Tickets: " + job.Tickets.Count + Environment.NewLine +
                (string.IsNullOrEmpty(job.ReplaySourcePath) ? "" : "Replay: " + job.ReplaySourcePath + Environment.NewLine) +
                (string.IsNullOrEmpty(job.CapturePath) ? "" : "Capture: " + job.CapturePath + Environment.NewLine) +
                "Status: " + job.Status + Environment.NewLine +
                "JSON: " + job.SavedJsonPath;

            var firstElement = ticket?.ElementStartIndex ?? 0;
            var elementCount = ticket?.ElementCount ?? job.Elements.Count;
            for (var elementIndex = firstElement; elementIndex < firstElement + elementCount; elementIndex++)
            {
                if (ticket == null && job.Tickets.Count > 1)
                {
                    var startingTicket = job.Tickets.FirstOrDefault(t => t.ElementStartIndex == elementIndex);
                    if (startingTicket != null)
                    {
                        _preview.SelectionFont = _preview.Font;
                        _preview.AppendText((elementIndex > 0 ? Environment.NewLine : "") +
                            "--- Ticket " + startingTicket.Number + " of " + job.Tickets.Count + " ---" + Environment.NewLine);
                    }
                }
                var element = job.Elements[elementIndex];

                foreach (var span in element.Spans)
                {
                    var start = _preview.TextLength;
                    var spanText = span.Text;
                    if (element.Spans.Count == 1)
                    {
                        if (element.Alignment == "Center") spanText = Center(spanText, 42);
                        if (element.Alignment == "Right") spanText = spanText.PadLeft(Math.Max(42, spanText.Length));
                    }
                    _preview.AppendText(spanText);
                    _preview.Select(start, spanText.Length);
                    _preview.SelectionFont = new Font(_preview.Font, FontStyleFor(span.Style));
                    if (span.Style.WidthMultiplier > 1 || span.Style.HeightMultiplier > 1)
                    {
                        _preview.SelectionFont = new Font(_preview.Font.FontFamily, 14, FontStyleFor(span.Style));
                    }
                }
                _preview.AppendText(Environment.NewLine);
            }

            var events = job.Events.Where(e => ticket == null || (e.Offset >= ticket.StartOffset && e.Offset < ticket.StartOffset + ticket.ByteCount)).ToList();
            var diagnostics = job.Diagnostics.Where(d => ticket == null || d.Command == "JSON" || d.Command == "Replay" || d.Command == "Capture" || (d.Offset >= ticket.StartOffset && d.Offset < ticket.StartOffset + ticket.ByteCount)).ToList();
            _preview.SelectionFont = _preview.Font;
            if (events.Count > 0)
            {
                _preview.AppendText(Environment.NewLine + "Events" + Environment.NewLine);
                foreach (var printerEvent in events)
                {
                    _preview.AppendText("- " + printerEvent.Type + " " + printerEvent.Name + " " + printerEvent.Data + Environment.NewLine);
                }
            }

            if (diagnostics.Count > 0)
            {
                _preview.AppendText(Environment.NewLine + "Diagnostics" + Environment.NewLine);
                foreach (var diagnostic in diagnostics)
                {
                    _preview.AppendText("- @" + diagnostic.Offset + " " + diagnostic.Command + ": " + diagnostic.Message + " [" + diagnostic.BytesHex + "]" + Environment.NewLine);
                }
            }
        }

        private void BrowseOutput()
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "Choose where received ESC/POS jobs are saved as JSON.";
                dialog.SelectedPath = _outputDirectory.Text;
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    _outputDirectory.Text = dialog.SelectedPath;
                    SaveSettings();
                }
            }
        }

        private void OpenSelectedJson()
        {
            if (_selectedJob == null || string.IsNullOrWhiteSpace(_selectedJob.SavedJsonPath) || !File.Exists(_selectedJob.SavedJsonPath)) return;
            Process.Start(new ProcessStartInfo { FileName = _selectedJob.SavedJsonPath, UseShellExecute = true });
        }

        private void UpdateControls()
        {
            _start.Enabled = !_server.IsRunning;
            _stop.Enabled = _server.IsRunning;
            var toastMode = _mode.SelectedIndex == 1;
            _mode.Enabled = !_server.IsRunning;
            _bindAddress.Enabled = !_server.IsRunning && !toastMode;
            _port.Enabled = !_server.IsRunning && !toastMode;
            _outputDirectory.Enabled = !_server.IsRunning;
            _browse.Enabled = !_server.IsRunning;
            _captureWire.Enabled = !_server.IsRunning;
            _openJson.Enabled = _selectedJob != null && File.Exists(_selectedJob.SavedJsonPath ?? "");
            _ticketSelector.Enabled = _selectedJob != null;
            _previousTicket.Enabled = _ticketSelector.SelectedIndex > 1;
            _nextTicket.Enabled = _selectedJob != null && _ticketSelector.SelectedIndex + 1 < _ticketSelector.Items.Count;
            _toastSetup.SetListenerState(toastMode, _server.IsRunning);
            if (string.IsNullOrWhiteSpace(_status.Text)) _status.Text = "Stopped";
        }

        private void SaveSettings()
        {
            _settings.BindAddress = _bindAddress.Text.Trim();
            _settings.Port = (int)_port.Value;
            _settings.ToastMode = _mode.SelectedIndex == 1;
            _settings.CaptureWireTraffic = _captureWire.Checked;
            _settings.OutputDirectory = _outputDirectory.Text.Trim();
            _settings.Save();
        }

        private static string Center(string text, int width)
        {
            if (text.Length >= width) return text;
            var left = (width - text.Length) / 2;
            return new string(' ', left) + text;
        }

        private static FontStyle FontStyleFor(TextStyle style)
        {
            var fontStyle = FontStyle.Regular;
            if (style.Bold) fontStyle |= FontStyle.Bold;
            if (style.Underline) fontStyle |= FontStyle.Underline;
            return fontStyle;
        }

        private sealed class JobListItem
        {
            public JobListItem(ReceiptJob job)
            {
                Job = job;
            }

            public ReceiptJob Job { get; }

            public override string ToString()
            {
                return (string.IsNullOrEmpty(Job.ReplaySourcePath) ? "" : "[Replay] ") + Job.ReceivedAt.ToLocalTime().ToString("HH:mm:ss") + "  " + Job.Tickets.Count +
                    (Job.Tickets.Count == 1 ? " ticket  " : " tickets  ") + Job.ByteCount + " bytes  " + Job.Status;
            }
        }
    }
}
