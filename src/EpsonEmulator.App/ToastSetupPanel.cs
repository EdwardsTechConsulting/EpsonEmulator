using EpsonEmulator.Core;
using System;
using System.Drawing;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Windows.Forms;

namespace EpsonEmulator.App
{
    public sealed class ToastSetupPanel : UserControl
    {
        internal const string FirewallCommand = "netsh advfirewall firewall add rule name=\"Toast emulator TCP 9100\" dir=in action=allow protocol=TCP localport=9100 profile=any remoteip=localsubnet";
        private readonly ComboBox _addresses = new ComboBox();
        private readonly Button _apply = new Button();
        private readonly Button _copyAddress = new Button();
        private readonly Button _refresh = new Button();
        private readonly Button _check = new Button();
        private readonly Button _copyTest = new Button();
        private readonly Label _state = new Label();
        private readonly Label _result = new Label();
        private readonly TextBox _remoteTest = new TextBox();
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private bool _running;
        private bool _toastMode;
        private bool _checking;
        private bool _lifetimeDisposed;
        public event EventHandler ApplyToastRequested;

        public ToastSetupPanel()
        {
            Dock = DockStyle.Fill;
            AutoScroll = true;
            var content = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(10) };
            Controls.Add(content);
            AddRow(content, new Label { Text = "Connect Toast to this PC", Font = new Font(SystemFonts.DefaultFont, FontStyle.Bold) }, 28);
            _apply.Text = "Use Toast settings";
            _apply.Width = 150;
            var modeRow = new FlowLayoutPanel { Dock = DockStyle.Fill };
            modeRow.Controls.Add(_apply);
            modeRow.Controls.Add(new Label { Text = "All IPv4 interfaces on TCP 9100", AutoSize = true, Margin = new Padding(10, 7, 0, 0) });
            AddRow(content, modeRow, 34);

            var addressRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3 };
            addressRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            addressRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 95));
            addressRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 95));
            _addresses.DropDownStyle = ComboBoxStyle.DropDownList;
            _addresses.Dock = DockStyle.Fill;
            _copyAddress.Text = "Copy IP";
            _refresh.Text = "Refresh";
            addressRow.Controls.Add(_addresses, 0, 0);
            addressRow.Controls.Add(_copyAddress, 1, 0);
            addressRow.Controls.Add(_refresh, 2, 0);
            AddRow(content, addressRow, 34);
            AddRow(content, new Label { Text = "Choose the address on the restaurant LAN. VPN and virtual adapters may also appear. Reserve this address in DHCP or use a static IP; Toastweb stores the IP." }, 44);
            AddRow(content, _state, 46);

            var checkRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
            checkRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            checkRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _check.Text = "Check local listener";
            _check.Width = 140;
            checkRow.Controls.Add(_check, 0, 0);
            checkRow.Controls.Add(_result, 1, 0);
            _result.Dock = DockStyle.Fill;
            AddRow(content, checkRow, 54);

            AddRow(content, CommandGroup("Reachability from a SECOND computer on the LAN", _remoteTest, _copyTest,
                "A local check cannot verify inbound firewall rules or Wi-Fi isolation."), 88);
            var firewall = new TextBox { Text = FirewallCommand };
            var copyFirewall = new Button { Text = "Copy command" };
            copyFirewall.Click += (sender, args) => CopyText(FirewallCommand);
            AddRow(content, CommandGroup("Windows Firewall - run manually in Administrator PowerShell", firewall, copyFirewall,
                "Allows inbound TCP 9100 on all profiles from the local subnet. The app does not change firewall rules."), 100);

            var checklist = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
                Text = "Toastweb and first-ticket checklist" + Environment.NewLine + Environment.NewLine +
                    "1. Keep this PC on the terminals' LAN. Wired or non-isolated Wi-Fi works; guest/client-isolated Wi-Fi does not." + Environment.NewLine + Environment.NewLine +
                    "2. Start the listener. In Toastweb, select the restaurant, then Printers and Cash Drawers. Add/edit Epson TM-L90, enter the selected PC IP, and choose Kitchen ticket. Toast uses port 9100; there is no port field." + Environment.NewLine + Environment.NewLine +
                    "3. Under Kitchen > Prep Stations, assign this printer to the intended station. Route each relevant menu item to that station." + Environment.NewLine + Environment.NewLine +
                    "4. Let the terminal sync. Publish menu changes if item routing or names changed. Saving a printer entry alone does not prove connectivity." + Environment.NewLine + Environment.NewLine +
                    "5. From a SECOND machine, run the reachability command above. Then send one routed item from Toast and open the Receipts tab. Four status replies alone are a normal online check; an order should also produce print bytes and a saved JSON job." + Environment.NewLine + Environment.NewLine +
                    "6. Missing items: check prep-station routing. POS names or missing default modifiers: confirm restaurant kitchen-name and default-modifier settings. Old tickets arriving together can be queued orders delivered after reconnection."
            };
            AddRow(content, checklist, 265);

            _apply.Click += (sender, args) => ApplyToastRequested?.Invoke(this, EventArgs.Empty);
            _refresh.Click += (sender, args) => RefreshAddresses();
            _addresses.SelectedIndexChanged += (sender, args) =>
            {
                _result.Text = "";
                UpdateAddressControls();
            };
            _copyAddress.Click += (sender, args) => CopyText(SelectedAddress?.Address.ToString());
            _copyTest.Click += (sender, args) => CopyText(_remoteTest.Text);
            _check.Click += async (sender, args) =>
            {
                var address = SelectedAddress;
                if (address == null || !_running || !_toastMode || _checking) return;
                _checking = true;
                _result.Text = "Checking four status replies...";
                UpdateAddressControls();
                try
                {
                    await PrinterConnectionCheck.CheckAsync(address.Address, 9100, _lifetime.Token);
                    if (!IsDisposed && _running && _toastMode) _result.Text = "Local status handshake passed. Next, test from a second computer and send a Toast item.";
                }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
                catch (Exception ex) { if (!IsDisposed && _running && _toastMode) _result.Text = "Local check failed: " + ex.Message; }
                finally
                {
                    _checking = false;
                    if (!IsDisposed) UpdateAddressControls();
                }
            };
            RefreshAddresses();
        }

        private LanAddress SelectedAddress => _addresses.SelectedItem as LanAddress;

        public void SetListenerState(bool toastMode, bool running)
        {
            if (_running != running || _toastMode != toastMode) _result.Text = "";
            _running = running;
            _toastMode = toastMode;
            _apply.Enabled = !running && !toastMode;
            if (running)
                _state.Text = toastMode ? "Listening on all IPv4 interfaces, TCP 9100. Use the selected PC address in Toastweb." :
                    "The general TCP listener is running. Stop it, then choose Use Toast settings.";
            else
            {
                _state.Text = toastMode ? "Toast settings selected. Click Start above before configuring Toastweb." :
                    "Choose Use Toast settings to select all IPv4 interfaces and port 9100.";
                try
                {
                    if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(endpoint => endpoint.Port == 9100 && endpoint.AddressFamily == AddressFamily.InterNetwork))
                        _state.Text += " TCP 9100 already has a local listener; if Start conflicts, close the other listener. Toast cannot use an alternate port.";
                }
                catch (NetworkInformationException) { _state.Text += " Port availability could not be inspected; Start will check binding."; }
            }
            if (SelectedAddress == null && !_checking && string.IsNullOrEmpty(_result.Text))
                _result.Text = "No usable LAN IPv4 address found. Connect to the restaurant network and refresh.";
            UpdateAddressControls();
        }

        public void RefreshAddresses()
        {
            var previous = SelectedAddress?.Address.ToString();
            _addresses.Items.Clear();
            try
            {
                foreach (var address in LanAddressDiscovery.GetAddresses()) _addresses.Items.Add(address);
                if (_addresses.Items.Count > 0)
                {
                    var match = _addresses.Items.Cast<LanAddress>().FirstOrDefault(address => address.Address.ToString() == previous);
                    _addresses.SelectedItem = match ?? _addresses.Items[0];
                }
                _result.Text = _addresses.Items.Count == 0 ? "No usable LAN IPv4 address found. Connect to the restaurant network and refresh." :
                    previous != null && SelectedAddress.Address.ToString() != previous ? "The selected IP changed. Compare it with Toastweb and update the printer IP if needed." : "";
            }
            catch (NetworkInformationException ex) { _result.Text = "Unable to list network addresses: " + ex.Message; }
            SetListenerState(_toastMode, _running);
        }

        private void UpdateAddressControls()
        {
            var selected = SelectedAddress;
            _copyAddress.Enabled = selected != null;
            _copyTest.Enabled = selected != null;
            _remoteTest.Text = selected == null ? "Choose a LAN address above." : "Test-NetConnection -ComputerName " + selected.Address + " -Port 9100";
            _check.Enabled = selected != null && _toastMode && _running && !_checking;
            _addresses.Enabled = !_checking;
            _refresh.Enabled = !_checking;
        }

        private void CopyText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try { Clipboard.SetText(text); }
            catch (System.Runtime.InteropServices.ExternalException) { _result.Text = "Clipboard is busy. Select and copy the command manually, or try again."; }
        }

        private static void AddRow(TableLayoutPanel panel, Control control, int height)
        {
            var row = panel.RowCount++;
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            control.Dock = DockStyle.Fill;
            panel.Controls.Add(control, 0, row);
        }

        private static GroupBox CommandGroup(string title, TextBox command, Button copy, string hint)
        {
            var group = new GroupBox { Text = title, Dock = DockStyle.Fill };
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            command.ReadOnly = true;
            command.Dock = DockStyle.Fill;
            copy.Text = "Copy command";
            copy.Dock = DockStyle.Fill;
            layout.Controls.Add(command, 0, 0);
            layout.Controls.Add(copy, 1, 0);
            var description = new Label { Text = hint, Dock = DockStyle.Fill };
            layout.Controls.Add(description, 0, 1);
            layout.SetColumnSpan(description, 2);
            group.Controls.Add(layout);
            return group;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_lifetimeDisposed)
            {
                _lifetimeDisposed = true;
                _lifetime.Cancel();
                _lifetime.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
