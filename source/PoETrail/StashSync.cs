using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace YoloMouse.PoETrail
{
    internal static class StashSync
    {
        private const string ImportScript = @"report\import-stash.mjs";
        private static readonly string SettingsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PoEPlasmaTrail");
        private static readonly string ReportSetting = Path.Combine(SettingsDirectory, "stash-report-path.txt");
        private static readonly string HostedBinding = Path.Combine(SettingsDirectory, "stash-hosted-binding.json");
        private static readonly string[] BrowserModules = {
            "stash-atlas.mjs", "stash-atlas-browser.mjs", "stash-atlas-data.mjs", "stash-official.mjs", "stash-official-page.mjs",
            "stash-hosted.mjs", "stash-ego.mjs"
        };

        internal static string SelectReportDirectory()
        {
            if (File.Exists(ReportSetting))
            {
                string saved = File.ReadAllText(ReportSetting, Encoding.UTF8).Trim();
                if (HasImporter(saved)) return saved;
            }
            using (var select = new FolderBrowserDialog
            {
                Description = "PoE 웹 보고서 폴더를 선택하세요. report 폴더가 들어 있는 경로입니다.",
                ShowNewFolderButton = false
            })
            {
                if (select.ShowDialog() != DialogResult.OK) return null;
                if (!HasImporter(select.SelectedPath))
                    throw new InvalidOperationException("선택한 폴더에 PoE 보관함 가져오기 프로그램이 없습니다.");
                Directory.CreateDirectory(Path.GetDirectoryName(ReportSetting));
                File.WriteAllText(ReportSetting, select.SelectedPath, new UTF8Encoding(false));
                return select.SelectedPath;
            }
        }

        internal static bool HasImporter(string root)
        {
            return !String.IsNullOrWhiteSpace(root) && Path.IsPathRooted(root) &&
                File.Exists(Path.Combine(root, ImportScript));
        }

        internal static string Synchronize(string reportDir, CancellationToken cancellation, IProgress<string> progress, Func<string, string, bool> reqConfirmation)
        {
            cancellation.ThrowIfCancellationRequested();
            string work = Path.Combine(Path.GetTempPath(), "PoETracker-Stash-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                foreach (string name in BrowserModules)
                {
                    using (Stream source = typeof(StashSync).Assembly.GetManifestResourceStream(name))
                    {
                        if (source == null) throw new IOException("보관함 동기화 구성 파일이 없습니다.");
                        using (var bulk = File.Create(Path.Combine(work, name))) source.CopyTo(bulk);
                    }
                }
                return RunBrowser(Path.Combine(work, BrowserModules[0]), reportDir, cancellation, progress, reqConfirmation);
            }
            finally
            {
                try
                {
                    foreach (string name in BrowserModules) File.Delete(Path.Combine(work, name));
                    File.Delete(Path.Combine(work, "ego-events.jsonl"));
                    File.Delete(Path.Combine(work, "ego-confirmation.txt"));
                    File.Delete(Path.Combine(work, "ego-cancel"));
                    Directory.Delete(work);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        internal static string DefaultBrowserExecutable()
        {
            const string httpsChoice = @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice";
            try
            {
                using (RegistryKey choice = Registry.CurrentUser.OpenSubKey(httpsChoice))
                {
                    string progId = choice == null ? null : choice.GetValue("ProgId") as string;
                    if (String.IsNullOrEmpty(progId) || !Regex.IsMatch(progId, @"^[A-Za-z0-9_.-]+$")) return null;
                    using (RegistryKey entry = Registry.ClassesRoot.OpenSubKey(progId + @"\shell\open\command"))
                    {
                        string command = entry == null ? null : entry.GetValue(null) as string;
                        if (String.IsNullOrWhiteSpace(command)) return null;
                        Match executable = Regex.Match(command.Trim(),
                            @"^(?:""(?<path>[^""]+\.exe)""|(?<path>[^""]+?\.exe))(?=\s|$)", RegexOptions.IgnoreCase);
                        if (!executable.Success) return null;
                        string path = Environment.ExpandEnvironmentVariables(executable.Groups["path"].Value);
                        string name = Path.GetFileName(path);
                        return (String.Equals(name, "chrome.exe", StringComparison.OrdinalIgnoreCase)
                            || String.Equals(name, "msedge.exe", StringComparison.OrdinalIgnoreCase)
                            || String.Equals(name, "brave.exe", StringComparison.OrdinalIgnoreCase))
                            && Path.IsPathRooted(path) && File.Exists(path) ? path : null;
                    }
                }
            }
            catch (System.Security.SecurityException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (IOException) { return null; }
            catch (ArgumentException) { return null; }
        }

        private static string RunBrowser(string script, string reportDir, CancellationToken cancellation, IProgress<string> progress, Func<string, string, bool> reqConfirmation)
        {
            cancellation.ThrowIfCancellationRequested();
            string node = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "nodejs", "node.exe");
            string ego = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Citro Labs", "ego lite", "Application", "Current", "ego-browser.exe");
            string preferred = File.Exists(ego) ? null : DefaultBrowserExecutable();
            string arguments = Quote(script) + " " + Quote(reportDir) + " " +
                Quote(Path.Combine(SettingsDirectory, "stash-atlas-browser")) + " --official";
            if (File.Exists(ego)) arguments += " --ego " + Quote(ego);
            else if (preferred != null) arguments += " --browser " + Quote(preferred);
            if (File.Exists(HostedBinding)) arguments += " --hosted-binding " + Quote(HostedBinding);
            var info = new ProcessStartInfo(File.Exists(node) ? node : "node.exe")
            {
                Arguments = arguments,
                WorkingDirectory = reportDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using (Process job = Process.Start(info))
            using (cancellation.Register(() =>
            {
                try { job.StandardInput.Close(); }
                catch (IOException) { }
                catch (InvalidOperationException) { }
            }))
            {
                Task<string> errors = job.StandardError.ReadToEndAsync();
                var serializer = new JavaScriptSerializer();
                string result = null, error = null, line;
                while ((line = job.StandardOutput.ReadLine()) != null)
                {
                    if (line.Length > 2048) continue;
                    Dictionary<string, string> message;
                    try { message = serializer.Deserialize<Dictionary<string, string>>(line); }
                    catch (ArgumentException) { continue; }
                    catch (InvalidOperationException) { continue; }
                    string kind, value;
                    if (message == null || !message.TryGetValue("kind", out kind) || !message.TryGetValue("message", out value)
                        || String.IsNullOrWhiteSpace(value)) continue;
                    if (value.Length > 200) value = value.Substring(0, 200);
                    if (kind == "login" || kind == "confirm")
                    {
                        bool accepted = !cancellation.IsCancellationRequested && reqConfirmation(kind, value);
                        if (cancellation.IsCancellationRequested) continue;
                        try
                        {
                            job.StandardInput.WriteLine(accepted ? "yes" : "no");
                            job.StandardInput.Flush();
                        }
                        catch (IOException) { cancellation.ThrowIfCancellationRequested(); throw; }
                        catch (InvalidOperationException) { cancellation.ThrowIfCancellationRequested(); throw; }
                    }
                    if (kind == "status") progress.Report(value);
                    if (kind == "result") result = value;
                    if (kind == "error") error = value;
                }
                job.WaitForExit();
                errors.GetAwaiter().GetResult();
                if (job.ExitCode == 0 && result != null) return result;
                cancellation.ThrowIfCancellationRequested();
                throw new IOException(error ?? "보관함을 읽지 못했습니다. Node.js 22 이상과 Brave, Edge 또는 Chrome을 확인해 주세요.");
            }
        }

        private static string Quote(string path)
        {
            string trimmed = path.TrimEnd('\\');
            return "\"" + trimmed + new string('\\', (path.Length - trimmed.Length) * 2) + "\"";
        }
    }
}
