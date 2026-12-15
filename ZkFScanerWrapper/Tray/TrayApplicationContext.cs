using System.Diagnostics;
using ZkFScanerWrapper.Abstractions;
using ZkFScanerWrapper.Application;
using ZkFScanerWrapper.Configuration;

namespace ZkFScanerWrapper.Tray
{
    internal sealed class TrayApplicationContext : ApplicationContext
    {
        private readonly CaptureSessionManager _manager;
        private readonly IDeviceProbe _probe;
        private readonly NotifyIcon _icon;
        private readonly ToolStripMenuItem _status;

        public TrayApplicationContext(CaptureSessionManager manager, IDeviceProbe probe, int port)
        {
            _manager = manager;
            _probe = probe;

            _status = new ToolStripMenuItem("Status") { Enabled = false };

            var menu = new ContextMenuStrip();
            menu.Items.Add(new ToolStripMenuItem($"ZK Agent {AgentInfo.Version} (port {port})") { Enabled = false });
            menu.Items.Add(_status);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Open logs folder", null, (_, _) => OpenLogs());
            menu.Items.Add("Exit", null, (_, _) => Exit());
            menu.Opening += (_, _) => RefreshStatus();

            _icon = new NotifyIcon
            {
                Icon = SystemIcons.Application,   // replace with your own .ico 
                Text = $"ZK Agent (port {port})",
                ContextMenuStrip = menu,
                Visible = true
            };
        }

        private void RefreshStatus()
        {
            var busy = _manager.ActiveSessionId is not null;
            var device = busy || _probe.IsDeviceConnected() ? "scanner connected" : "scanner NOT connected";
            _status.Text = $"{(busy ? "Capturing" : "Idle")} - {device}";
        }

        private static void OpenLogs()
        {
            // Fixed path from our own code, never from user or web input.
            Directory.CreateDirectory(AgentPaths.LogDirectory);
            Process.Start(new ProcessStartInfo(AgentPaths.LogDirectory) { UseShellExecute = true });
        }

        private void Exit()
        {
            if (_manager.ActiveSessionId is not null &&
                MessageBox.Show("A fingerprint capture is in progress. Exit anyway?", "ZK Agent",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            ExitThread();   // Application.Run returns, and Main shuts the host down
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _icon.Visible = false;   
                _icon.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
