using System.Security;
using Microsoft.Win32;

namespace GlideDesk;

public static class SignIn
{
    public static void Configure(bool enabled)
    {
        string exe = Environment.ProcessPath ?? throw new IOException("Cannot find GlideDesk.");
        if (Path.GetFileNameWithoutExtension(exe) != "GlideDesk")
            throw new IOException("Use the packaged GlideDesk app to start at sign-in.");
        if (OperatingSystem.IsWindows())
        {
            using var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (enabled) run.SetValue("GlideDesk", $"\"{exe}\" --login");
            else run.DeleteValue("GlideDesk", false);
            return;
        }
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string dir, name, contents;
        if (OperatingSystem.IsMacOS())
        {
            dir = Path.Combine(home, "Library", "LaunchAgents");
            name = "com.gptmadeit.glidedesk.plist";
            contents = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <plist version="1.0"><dict>
              <key>Label</key><string>com.gptmadeit.glidedesk</string>
              <key>ProgramArguments</key><array><string>{SecurityElement.Escape(exe)}</string><string>--login</string></array>
              <key>RunAtLoad</key><true/>
            </dict></plist>
            """;
        }
        else
        {
            dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "autostart");
            name = "glidedesk.desktop";
            if (exe.IndexOfAny(['\n', '\r']) >= 0) throw new IOException("Move the app to a directory without line breaks.");
            var escaped = exe.Replace("%", "%%").Replace("\\", "\\\\").Replace("\"", "\\\"")
                .Replace("$", "\\$").Replace("`", "\\`").Replace("\\", "\\\\");
            contents = $"""
            [Desktop Entry]
            Type=Application
            Name=GlideDesk
            Exec="{escaped}" --login
            Terminal=false
            """;
        }
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        if (enabled) File.WriteAllText(path, contents); else File.Delete(path);
    }
}
