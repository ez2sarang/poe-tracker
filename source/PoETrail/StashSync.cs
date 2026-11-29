using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace YoloMouse.PoETrail
{
    internal static class StashSync
    {
        private const string ImportScript = @"report\import-stash.mjs";
        private static readonly string SettingsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PoEPlasmaTrail");
        private static readonly string ReportSetting = Path.Combine(SettingsDirectory, "stash-report-path.txt");
        private static readonly string[] AtlasModules = { "stash-atlas.mjs", "stash-atlas-browser.mjs", "stash-atlas-data.mjs" };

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

        internal static string Synchronize(string reportDir, CancellationToken cancellation, IProgress<string> progress)
        {
            cancellation.ThrowIfCancellationRequested();
            string work = Path.Combine(Path.GetTempPath(), "PoETracker-Stash-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                foreach (string name in AtlasModules)
                {
                    using (Stream source = typeof(StashSync).Assembly.GetManifestResourceStream(name))
                    {
                        if (source == null) throw new IOException("보관함 동기화 구성 파일이 없습니다.");
                        using (var bulk = File.Create(Path.Combine(work, name))) source.CopyTo(bulk);
                    }
                }
                return RunAtlas(Path.Combine(work, AtlasModules[0]), reportDir, cancellation, progress);
            }
            finally
            {
                try
                {
                    foreach (string name in AtlasModules) File.Delete(Path.Combine(work, name));
                    Directory.Delete(work);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static string RunAtlas(string script, string reportDir, CancellationToken cancellation, IProgress<string> progress)
        {
            cancellation.ThrowIfCancellationRequested();
            string node = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "nodejs", "node.exe");
            var info = new ProcessStartInfo(File.Exists(node) ? node : "node.exe")
            {
                Arguments = Quote(script) + " " + Quote(reportDir) + " " + Quote(Path.Combine(SettingsDirectory, "stash-atlas-browser")),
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
                    if (kind == "status") progress.Report(value);
                    if (kind == "result") result = value;
                    if (kind == "error") error = value;
                }
                job.WaitForExit();
                errors.GetAwaiter().GetResult();
                if (job.ExitCode == 0 && result != null) return result;
                cancellation.ThrowIfCancellationRequested();
                throw new IOException(error ?? "보관함을 읽지 못했습니다. Node.js 22 이상과 Edge 또는 Chrome을 확인해 주세요.");
            }
        }

        private static string Quote(string path)
        {
            string trimmed = path.TrimEnd('\\');
            return "\"" + trimmed + new string('\\', (path.Length - trimmed.Length) * 2) + "\"";
        }
    }
}
