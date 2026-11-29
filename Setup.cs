using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PhoneLinkAudio
{
    internal static class Setup
    {
        internal const string CloseEvent = @"Local\PhoneLinkAudioSwitcher.Close";
        private const string Name = "PhoneLinkAudioSwitcher";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + Name;
        private static readonly string DirectoryPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Name);
        private static readonly string InstalledExe = Path.Combine(DirectoryPath, Name + ".exe");
        private static readonly string ShortcutPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs), Program.Title + ".lnk");

        internal static bool IsInstalledCopy
        {
            get { return string.Equals(Application.ExecutablePath, InstalledExe, StringComparison.OrdinalIgnoreCase); }
        }

        internal static void Install()
        {
            if (MessageBox.Show("Install for your Windows account and start at sign-in?", Program.Title,
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;

            Directory.CreateDirectory(DirectoryPath);
            if (!File.Exists(InstalledExe))
                File.Copy(Application.ExecutablePath, InstalledExe);
            else if (!File.ReadAllBytes(InstalledExe).SequenceEqual(File.ReadAllBytes(Application.ExecutablePath)))
            {
                StopTray();
                ReplaceInstalledExe();
            }
            CreateShortcut();
            using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                key.SetValue("DisplayName", Program.Title);
                key.SetValue("DisplayVersion", Application.ProductVersion);
                key.SetValue("DisplayIcon", InstalledExe);
                key.SetValue("InstallLocation", DirectoryPath);
                key.SetValue("UninstallString", Quote(InstalledExe) + " --uninstall");
                key.SetValue("NoModify", 1);
                key.SetValue("NoRepair", 1);
            }
            SetStartup(true);
            Process.Start(InstalledExe);
        }

        internal static bool StartsAtLogin()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                return key != null && key.GetValue(Name) != null;
        }

        internal static void SetStartup(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) key.SetValue(Name, Quote(InstalledExe));
                else key.DeleteValue(Name, false);
            }
        }

        internal static void Uninstall()
        {
            if (!IsInstalledCopy)
                throw new InvalidOperationException("Run uninstall from Windows Installed apps.");
            if (MessageBox.Show("Uninstall the tray app from your Windows account?", Program.Title,
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;
            StopTray();
            SetStartup(false);
            File.Delete(ShortcutPath);
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
            Registry.CurrentUser.DeleteSubKeyTree(Program.SettingsKey, false);

            // Windows releases the executable after this uninstaller process exits.
            int pid = Process.GetCurrentProcess().Id;
            string cleanup = "Wait-Process -Id " + pid + " -ErrorAction SilentlyContinue\n" +
                "Remove-Item -LiteralPath " + PowerShellLiteral(InstalledExe) + "\n" +
                "if (-not (Get-ChildItem -LiteralPath " + PowerShellLiteral(DirectoryPath) + " -Force)) { " +
                "Remove-Item -LiteralPath " + PowerShellLiteral(DirectoryPath) + " }";
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(cleanup));
            Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoProfile -NonInteractive -EncodedCommand " + encoded) {
                UseShellExecute = false, CreateNoWindow = true
            });
        }

        private static void StopTray()
        {
            EventWaitHandle close;
            if (!EventWaitHandle.TryOpenExisting(CloseEvent, out close))
                return;
            using (close)
            {
                close.Set();
                using (var instance = Mutex.OpenExisting(Program.InstanceMutex))
                {
                    try
                    {
                        if (!instance.WaitOne(5000))
                            throw new InvalidOperationException("Close the tray app before continuing.");
                        instance.ReleaseMutex();
                    }
                    catch (AbandonedMutexException) { instance.ReleaseMutex(); }
                }
            }
        }

        private static void ReplaceInstalledExe()
        {
            // The tray releases its mutex just before Windows unloads the executable.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Copy(Application.ExecutablePath, InstalledExe, true);
                    return;
                }
                catch (IOException)
                {
                    if (attempt == 19)
                        throw;
                    Thread.Sleep(100);
                }
            }
        }

        private static void CreateShortcut()
        {
            object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            object shortcut = null;
            try
            {
                shortcut = ((dynamic)shell).CreateShortcut(ShortcutPath);
                ((dynamic)shortcut).TargetPath = InstalledExe;
                ((dynamic)shortcut).WorkingDirectory = DirectoryPath;
                ((dynamic)shortcut).Save();
            }
            finally
            {
                if (shortcut != null) Marshal.ReleaseComObject(shortcut);
                Marshal.ReleaseComObject(shell);
            }
        }

        private static string Quote(string path) { return "\"" + path + "\""; }
        private static string PowerShellLiteral(string path) { return "'" + path.Replace("'", "''") + "'"; }
    }
}
