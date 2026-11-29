using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Collections.Generic;
using System.Management;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Timer = System.Windows.Forms.Timer;

[assembly: AssemblyTitle("Phone Link Audio Switcher")]
[assembly: AssemblyProduct("Phone Link Audio Switcher")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace PhoneLinkAudio
{
    internal static class Program
    {
        internal const string Title = "Phone Link Audio Switcher";
        internal const string SettingsKey = @"Software\PhoneLinkAudioSwitcher";
        internal const string InstanceMutex = @"Local\PhoneLinkAudioSwitcher";

        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                if (args.Length == 2 && args[0] == "--diagnostics")
                {
                    using (var audio = new Audio())
                    using (var output = new StreamWriter(args[1]))
                    {
                        output.WriteLine("Incoming: " + IncomingCall.CreateReader()());
                        audio.CheckRoutingAvailable();
                        output.WriteLine("Audio policy interface available.");
                        foreach (var endpoint in audio.Outputs())
                            output.WriteLine(endpoint.Name + " | " + endpoint.Id + " | Active session: " +
                                audio.HasActiveSession(endpoint.Id, (name, identity, pid) => true));
                        output.WriteLine("Communications capture active session: " +
                            audio.HasActiveSession(audio.DefaultId(1, 2), (name, identity, pid) => true));
                    }
                    return 0;
                }
                if (args.Length == 1 && args[0] == "--uninstall")
                {
                    Setup.Uninstall();
                    return 0;
                }
                if (!Setup.IsInstalledCopy)
                {
                    Setup.Install();
                    return 0;
                }

                bool created;
                using (var mutex = new Mutex(true, InstanceMutex, out created))
                {
                    if (!created)
                        return 0;
                    try
                    {
                        using (var context = new Tray())
                            Application.Run(context);
                    }
                    finally { mutex.ReleaseMutex(); }
                }
                return 0;
            }
            catch (Exception error)
            {
                if (args.Length == 2 && args[0] == "--diagnostics")
                    File.AppendAllText(args[1], error.ToString());
                else
                    MessageBox.Show(error.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

    }

    internal static class IncomingCall
    {
        public static Func<bool> CreateReader()
        {
            var type = Type.GetType("Windows.ApplicationModel.Calls.PhoneCallManager, Windows.ApplicationModel.Calls, ContentType=WindowsRuntime", true);
            var getter = type.GetProperty("IsCallIncoming", BindingFlags.Public | BindingFlags.Static).GetGetMethod();
            return (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), getter);
        }
    }

    internal sealed class Tray : ApplicationContext
    {
        private readonly Audio audio = new Audio();
        private readonly Timer timer = new Timer { Interval = 50 };
        private readonly Stopwatch sessionCheck = Stopwatch.StartNew();
        private readonly Stopwatch audioServiceCheck = Stopwatch.StartNew();
        private readonly Stopwatch lastCallSignal = Stopwatch.StartNew();
        private readonly EventWaitHandle closeRequest = new EventWaitHandle(false, EventResetMode.AutoReset, Setup.CloseEvent);
        private readonly NotifyIcon icon;
        private readonly ToolStripMenuItem status;
        private readonly ToolStripMenuItem pause;
        private readonly ToolStripMenuItem startup;
        private readonly string[] previous = new string[2];
        private readonly Func<bool> incoming;
        private string headset;
        private bool paused, audioCall, routed;
        private uint audioServicePid;
        private SettingsForm settings;

        public Tray()
        {
            status = new ToolStripMenuItem { Enabled = false };
            pause = new ToolStripMenuItem("Pause switching", null, delegate
            {
                paused = !paused;
                Tick(this, EventArgs.Empty);
            });
            startup = new ToolStripMenuItem("Start at sign-in", null, delegate
            {
                try { Setup.SetStartup(!Setup.StartsAtLogin()); }
                catch (Exception error) { SetStatus(error.Message); }
            });
            var menu = new ContextMenuStrip();
            menu.Items.AddRange(new ToolStripItem[] {
                status, new ToolStripSeparator(),
                new ToolStripMenuItem("Audio settings", null, delegate { ShowSettings(); }),
                pause, startup, new ToolStripSeparator(),
                new ToolStripMenuItem("Exit", null, delegate { ExitThread(); })
            });
            menu.Opening += delegate { startup.Checked = Setup.StartsAtLogin(); };
            icon = new NotifyIcon { Text = Program.Title, Icon = SystemIcons.Information, ContextMenuStrip = menu, Visible = true };
            icon.DoubleClick += delegate { ShowSettings(); };
            incoming = IncomingCall.CreateReader();
            using (var key = Registry.CurrentUser.OpenSubKey(Program.SettingsKey))
                headset = key == null ? null : key.GetValue("Headset") as string;
            timer.Tick += Tick;
            timer.Start();
            Tick(this, EventArgs.Empty);
            if (headset == null)
                ShowSettings();
        }

        private void Tick(object sender, EventArgs args)
        {
            if (closeRequest.WaitOne(0))
            {
                ExitThread();
                return;
            }
            try
            {
                if (audioServiceCheck.ElapsedMilliseconds >= 5000)
                {
                    audioServicePid = 0;
                    audioServiceCheck.Restart();
                }
                pause.Checked = paused;
                if (paused || headset == null)
                {
                    Restore();
                    audioCall = false;
                    SetStatus(paused ? "Paused" : "Choose a headset in Audio settings");
                    return;
                }
                bool ringing = incoming();
                if (ringing)
                {
                    lastCallSignal.Restart();
                    Route();
                }
                if (sessionCheck.ElapsedMilliseconds >= 250)
                {
                    audioCall = ReadAudioCall();
                    sessionCheck.Restart();
                }
                if (ringing || audioCall)
                {
                    lastCallSignal.Restart();
                    Route();
                }
                else if (routed && lastCallSignal.ElapsedMilliseconds >= 1000)
                {
                    Restore();
                }
                SetStatus(routed ? "Call audio routed to headset" : "Watching for Phone Link calls");
            }
            catch (Exception error)
            {
                SetStatus("Audio unavailable: " + error.Message);
            }
        }

        private bool ReadAudioCall()
        {
            if (audioServicePid == 0)
            {
                using (var service = new ManagementObject("Win32_Service.Name='Audiosrv'"))
                    audioServicePid = Convert.ToUInt32(service["ProcessId"]);
            }
            string console = audio.DefaultId(0, 0);
            string multimedia = audio.DefaultId(0, 1);
            var outputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { console, multimedia, headset };
            if (routed)
                outputs.UnionWith(previous);
            Func<string, string, uint, bool> hfp = (name, identity, pid) =>
                name.IndexOf("Hands-Free HF Audio", StringComparison.OrdinalIgnoreCase) >= 0 ||
                identity.IndexOf("Hands-Free HF Audio", StringComparison.OrdinalIgnoreCase) >= 0;
            foreach (string output in outputs)
                if (audio.IsEndpointActive(output) && audio.HasActiveSession(output, hfp))
                    return true;

            if (audioServicePid == 0)
                return false;
            Func<string, string, uint, bool> system = (name, identity, pid) => pid == audioServicePid;
            string capture = audio.DefaultId(1, 2);
            if (!audio.HasActiveSession(capture, system))
            {
                string regularCapture = audio.DefaultId(1, 0);
                if (Same(capture, regularCapture) || !audio.HasActiveSession(regularCapture, system))
                    return false;
            }
            foreach (string output in outputs)
                if (audio.IsEndpointActive(output) && audio.HasActiveSession(output, system))
                    return true;
            return false;
        }

        private void Route()
        {
            if (routed || !audio.IsEndpointActive(headset))
                return;
            for (int role = 0; role < previous.Length; role++)
                previous[role] = audio.DefaultId(0, role);
            routed = true;
            try
            {
                for (int role = 0; role < previous.Length; role++)
                    if (!Same(headset, previous[role]))
                        audio.SetDefault(headset, role);
            }
            catch
            {
                Restore();
                throw;
            }
        }

        private void Restore()
        {
            if (!routed)
                return;
            for (int role = 0; role < previous.Length; role++)
            {
                if (!Same(previous[role], headset) && Same(audio.DefaultId(0, role), headset) &&
                    audio.IsEndpointActive(previous[role]))
                    audio.SetDefault(previous[role], role);
            }
            routed = false;
        }

        private static bool Same(string left, string right)
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }

        private void SetStatus(string text)
        {
            if (status.Text != text)
                status.Text = text;
        }

        private void ShowSettings()
        {
            if (settings != null)
            {
                settings.Activate();
                return;
            }
            try
            {
                settings = new SettingsForm(audio.Outputs(), headset);
                settings.FormClosed += delegate
                {
                    var closed = settings;
                    settings = null;
                    if (closed.DialogResult == DialogResult.OK)
                    {
                        try
                        {
                            Restore();
                            headset = closed.SelectedOutput.Id;
                            using (var key = Registry.CurrentUser.CreateSubKey(Program.SettingsKey))
                                key.SetValue("Headset", headset);
                        }
                        catch (Exception error) { SetStatus(error.Message); }
                    }
                };
                settings.Show();
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, Program.Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        protected override void ExitThreadCore()
        {
            timer.Stop();
            try { Restore(); }
            catch (Exception error) { Trace.TraceError(error.ToString()); }
            icon.Visible = false;
            icon.ContextMenuStrip.Dispose();
            icon.Dispose();
            timer.Dispose();
            closeRequest.Dispose();
            audio.Dispose();
            base.ExitThreadCore();
        }
    }

    internal sealed class SettingsForm : Form
    {
        private readonly ComboBox outputs = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
        public Endpoint SelectedOutput { get { return (Endpoint)outputs.SelectedItem; } }

        public SettingsForm(List<Endpoint> endpoints, string selected)
        {
            Text = Program.Title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            var layout = new FlowLayoutPanel {
                AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16)
            };
            layout.Controls.Add(new Label { Text = "Call output", AutoSize = true });
            layout.Controls.Add(outputs);
            foreach (var endpoint in endpoints)
            {
                outputs.Items.Add(endpoint);
                if (string.Equals(endpoint.Id, selected, StringComparison.OrdinalIgnoreCase))
                    outputs.SelectedItem = endpoint;
            }
            var save = new Button { Text = "Save", DialogResult = DialogResult.OK, Enabled = SelectedOutput != null };
            save.Click += delegate { DialogResult = DialogResult.OK; Close(); };
            outputs.SelectedIndexChanged += delegate { save.Enabled = SelectedOutput != null; };
            layout.Controls.Add(save);
            Controls.Add(layout);
            AcceptButton = save;
        }
    }
}
