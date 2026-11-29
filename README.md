# Phone Link Audio Switcher

Download `PhoneLinkAudioSwitcher-Setup.exe` from [GitHub Releases](https://github.com/itworks-sk/PhoneLinkAudioSwitcher/releases/latest). Run it on Windows 11 and choose your headset in **Audio settings**. Setup installs for the current account, adds a Start menu shortcut, and enables **Start at sign-in**. The tray menu also has controls to pause switching or exit. Uninstall from **Settings → Apps → Installed apps**.

The installer is unsigned, so Windows may show a SmartScreen warning or block it under an organization’s device policy. The release includes a SHA-256 checksum for the installer.

The tray app watches Windows call state and audio sessions directly. It temporarily changes the regular playback defaults and restores the previous devices after the call goes idle. It preserves the separate communications default and honors a manual output change during a call. Apps assigned to a specific playback device through Windows or SoundSwitch can retain that assignment.

## Build and compatibility

From the project directory, run this in Windows Command Prompt:

```bat
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:anycpu /optimize+ /out:PhoneLinkAudioSwitcher-Setup.exe /reference:System.Windows.Forms.dll,System.Drawing.dll,System.Management.dll,Microsoft.CSharp.dll Program.cs Audio.cs Setup.cs
```

The build produces an unsigned installer. The installed app uses Windows 11 APIs and the inbox .NET Framework. SoundVolumeView is unnecessary.

The app uses an undocumented Windows audio policy interface to change the default output. It detects incoming calls through Windows call state. Its audio-session fallback looks for a hands-free session name or concurrent Windows Audio service activity on playback and a default microphone. That fallback can miss calls or trigger on unrelated audio on other setups. Test an incoming and an outgoing call before relying on automatic routing.

## License

[MIT](LICENSE)
