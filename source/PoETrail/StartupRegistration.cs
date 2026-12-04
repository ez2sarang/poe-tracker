using System;
using System.IO;
using System.Security;
using System.Windows.Forms;
using Microsoft.Win32;

namespace YoloMouse.PoETrail
{
    internal static class StartupRegistration
    {
        private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppName = "PoEPlasmaTrail";
        private const int MaxCommandLength = 260;

        internal static string CommandFor(string executable)
        {
            return "\"" + Path.GetFullPath(executable) + "\"";
        }

        internal static bool TryGetEnabled(out bool enabled)
        {
            enabled = false;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(KeyPath))
                {
                    enabled = key != null && Matches(key, CommandFor(Application.ExecutablePath));
                    return true;
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (SecurityException) { return false; }
        }

        internal static void Apply(bool enabled)
        {
            string command = CommandFor(Application.ExecutablePath);
            try
            {
                if (enabled)
                {
                    if (command.Length > MaxCommandLength)
                        throw new IOException("Windows 시작 등록에 사용할 실행 경로가 너무 깁니다.");

                    using (var key = Registry.CurrentUser.CreateSubKey(KeyPath))
                    {
                        if (key == null) throw new IOException("Windows 시작 설정을 열 수 없습니다.");
                        if (!Matches(key, command))
                            key.SetValue(AppName, command, RegistryValueKind.String);
                    }
                }
                else
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(KeyPath, true))
                        if (key != null && Matches(key, command))
                            key.DeleteValue(AppName, false);
                }
            }
            catch (SecurityException ex)
            {
                throw new UnauthorizedAccessException("Windows 시작 설정에 대한 권한이 없습니다.", ex);
            }

            bool persisted;
            if (!TryGetEnabled(out persisted) || persisted != enabled)
                throw new IOException("Windows 시작 설정을 확인할 수 없습니다.");
        }

        private static bool Matches(RegistryKey key, string command)
        {
            var registered = key.GetValue(AppName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            return String.Equals(registered, command, StringComparison.OrdinalIgnoreCase);
        }
    }
}
