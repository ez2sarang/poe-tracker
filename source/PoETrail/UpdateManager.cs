using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace YoloMouse.PoETrail
{
    internal sealed class UpdateManager : IDisposable
    {
        private const string SetupPrefix = "PoE-Cursor-Flask-Setup-";
        private const string StagedPrefix = "PoE-update-";
        private const int MaximumManifestBytes = 4096;
        private const int MaximumGitHubBytes = 256 * 1024;
        private const int MaximumSetupBytes = 256 * 1024 * 1024;
        private const string GitHubLatest = "https://api.github.com/repos/ez2sarang/poe-tracker/releases/latest";
        private const string GitHubDownloads = "https://github.com/ez2sarang/poe-tracker/releases/download/v";

        private readonly object gate = new object();
        private readonly Version currentVersion;
        private readonly string channel;
        private readonly TimeSpan interval;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly bool enableGitHub;
        private TimeSpan nextCheck;
        private TimeSpan nextGitHubCheck;
        private Release localRelease;
        private Release gitHubRelease;
        private Release installingRelease;
        private bool checking;
        private bool checkingGitHub;
        private bool disposed;
        private string error;

        internal UpdateManager(Version currentVersion)
            : this(currentVersion, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PoE-Helper-Updates"), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(45), true)
        {
        }

        internal UpdateManager(Version currentVersion, string channel, TimeSpan initialDelay, TimeSpan interval, bool enableGitHub = false)
        {
            this.currentVersion = new Version(currentVersion.Major, currentVersion.Minor, Math.Max(0, currentVersion.Build));
            this.channel = Path.GetFullPath(channel);
            this.interval = interval;
            this.enableGitHub = enableGitHub;
            nextCheck = nextGitHubCheck = initialDelay;
        }

        private Release Latest
        {
            get
            {
                if (localRelease == null) return gitHubRelease;
                if (gitHubRelease == null || localRelease.Version > gitHubRelease.Version) return localRelease;
                if (localRelease.Version == gitHubRelease.Version && localRelease.Size == gitHubRelease.Size &&
                    String.Equals(localRelease.Hash, gitHubRelease.Hash, StringComparison.OrdinalIgnoreCase))
                    return localRelease;
                return gitHubRelease;
            }
        }

        internal string MenuText
        {
            get
            {
                lock (gate)
                {
                    if (installingRelease != null) return "업데이트 설치 중…";
                    var available = Latest;
                    return available == null ? null : available.Version + " 업데이트";
                }
            }
        }

        internal bool CanInstall
        {
            get { lock (gate) return !disposed && Latest != null && installingRelease == null; }
        }

        internal string TakeError()
        {
            lock (gate)
            {
                string message = error;
                error = null;
                return message;
            }
        }

        internal void Poll()
        {
            bool checkLocal, checkOnline;
            lock (gate)
            {
                if (disposed || installingRelease != null) return;
                TimeSpan elapsed = clock.Elapsed;
                checkLocal = !checking && elapsed >= nextCheck;
                checkOnline = enableGitHub && !checkingGitHub && elapsed >= nextGitHubCheck;
                if (checkLocal)
                {
                    checking = true;
                    nextCheck = elapsed + interval;
                }
                if (checkOnline)
                {
                    checkingGitHub = true;
                    nextGitHubCheck = elapsed + TimeSpan.FromHours(6);
                }
            }
            if (checkLocal) ThreadPool.QueueUserWorkItem(_ => Check(false));
            if (checkOnline) ThreadPool.QueueUserWorkItem(_ => Check(true));
        }

        internal void BeginInstall(bool resumeFlasks)
        {
            Release target;
            lock (gate)
            {
                target = Latest;
                if (disposed || target == null || installingRelease != null) return;
                installingRelease = target;
                error = null;
            }
            ThreadPool.QueueUserWorkItem(_ => Install(target, resumeFlasks));
        }

        private void Check(bool online)
        {
            Release available = null;
            try { available = online ? ReadGitHubRelease() : ReadRelease(); }
            catch (InvalidDataException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (FormatException) { }
            catch (OverflowException) { }
            catch (WebException failure)
            {
                if (failure.Response != null) failure.Response.Dispose();
            }
            catch (InvalidOperationException) { }
            finally
            {
                lock (gate)
                {
                    if (online)
                    {
                        checkingGitHub = false;
                        if (!disposed) gitHubRelease = available;
                    }
                    else
                    {
                        checking = false;
                        if (!disposed) localRelease = available;
                    }
                }
            }
        }

        private Release ReadRelease()
        {
            if ((File.GetAttributes(channel) & FileAttributes.ReparsePoint) != 0)
                return null;
            string manifest = Path.Combine(channel, "latest.json");
            if ((File.GetAttributes(manifest) & FileAttributes.ReparsePoint) != 0)
                return null;
            string json;
            using (var stream = new FileStream(manifest, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                if (stream.Length == 0 || stream.Length > MaximumManifestBytes) return null;
                using (var reader = new StreamReader(stream, new UTF8Encoding(false, true)))
                    json = reader.ReadToEnd();
            }
            var values = ReadObject(json, MaximumManifestBytes);
            if (values == null || values.Count != 4) return null;

            object versionValue, fileValue, sizeValue, hashValue;
            if (!values.TryGetValue("version", out versionValue) || !values.TryGetValue("file", out fileValue) ||
                !values.TryGetValue("size", out sizeValue) || !values.TryGetValue("sha256", out hashValue))
                return null;

            Version version;
            var name = fileValue as string;
            var hash = hashValue as string;
            if (!TryGetNewerVersion(versionValue as string, out version) ||
                !IsInstaller(name, sizeValue, hash, version))
                return null;

            string installer = Path.Combine(channel, name);
            var artifact = new FileInfo(installer);
            if (!artifact.Exists || (artifact.Attributes & FileAttributes.ReparsePoint) != 0 || artifact.Length != (int)sizeValue)
                return null;
            return new Release(version, installer, null, (int)sizeValue, hash);
        }

        private Release ReadGitHubRelease()
        {
            using (var response = Request(new Uri(GitHubLatest), true))
            using (var source = response.GetResponseStream())
            using (var json = new MemoryStream())
            {
                if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > MaximumGitHubBytes) return null;
                CopyBounded(source, json, MaximumGitHubBytes);
                return ParseGitHubRelease(new UTF8Encoding(false, true).GetString(json.ToArray()));
            }
        }

        private Release ParseGitHubRelease(string json)
        {
            var data = ReadObject(json, MaximumGitHubBytes);
            if (data == null || !Object.Equals(Field(data, "draft"), false) || !Object.Equals(Field(data, "prerelease"), false))
                return null;

            var tag = Field(data, "tag_name") as string;
            Version version;
            if (tag == null || !tag.StartsWith("v", StringComparison.Ordinal) || !TryGetNewerVersion(tag.Substring(1), out version))
                return null;

            var assets = Field(data, "assets") as object[];
            if (assets == null) return null;
            foreach (var entry in assets)
            {
                var asset = entry as Dictionary<string, object>;
                if (asset == null || !Object.Equals(Field(asset, "state"), "uploaded")) continue;
                var name = Field(asset, "name") as string;
                var size = Field(asset, "size");
                var digest = Field(asset, "digest") as string;
                var url = Field(asset, "browser_download_url") as string;
                if (digest == null || !digest.StartsWith("sha256:", StringComparison.Ordinal)) continue;
                string hash = digest.Substring(7);
                if (IsInstaller(name, size, hash, version) && url == GitHubDownloads + version.ToString(3) + "/" + name)
                    return new Release(version, null, new Uri(url), (int)size, hash);
            }
            return null;
        }

        private static Dictionary<string, object> ReadObject(string json, int maxLength)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = maxLength, RecursionLimit = 12 };
            return serializer.DeserializeObject(json) as Dictionary<string, object>;
        }

        private static object Field(Dictionary<string, object> values, string key)
        {
            object value;
            return values.TryGetValue(key, out value) ? value : null;
        }

        private bool TryGetNewerVersion(string value, out Version version)
        {
            return Version.TryParse(value, out version) && version.Build >= 0 && version.Revision == -1 &&
                version.Major <= 65535 && version.Minor <= 65535 && version.Build <= 65535 &&
                version.ToString(3) == value && version > currentVersion;
        }

        private static bool IsInstaller(string name, object size, string hash, Version version)
        {
            return name == SetupPrefix + version.ToString(3) + ".exe" &&
                size is int && (int)size >= 1 && (int)size <= MaximumSetupBytes && IsSha256(hash);
        }

        private static bool IsSha256(string hash)
        {
            if (hash == null || hash.Length != 64) return false;
            foreach (char c in hash)
                if ((c < '0' || c > '9') && (c < 'a' || c > 'f') && (c < 'A' || c > 'F')) return false;
            return true;
        }

        private void Install(Release target, bool resumeFlasks)
        {
            string staged = null;
            string failure = "업데이트 설치 파일을 준비하지 못했습니다. 잠시 후 다시 시도해 주세요.";
            try
            {
                Directory.CreateDirectory(channel);
                RejectReparsePoint(channel);
                string staging = Path.Combine(channel, "staging");
                Directory.CreateDirectory(staging);
                RejectReparsePoint(staging);
                CleanPreviousStages(staging);

                staged = Path.Combine(staging, StagedPrefix + Guid.NewGuid().ToString("N") + ".exe");
                using (var destination = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if (target.Download != null) Download(target, destination);
                    else CopyLocal(target, destination);
                }

                Process installer;
                using (var payload = new FileStream(staged, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var sha256 = SHA256.Create())
                {
                    string checksum = BitConverter.ToString(sha256.ComputeHash(payload)).Replace("-", "");
                    if (payload.Length != target.Size || !String.Equals(checksum, target.Hash, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException();
                    lock (gate)
                    {
                        if (disposed) return;
                        installer = Process.Start(new ProcessStartInfo(staged, "/S /POEUPDATE" + (resumeFlasks ? " /RESUMEFLASKS" : ""))
                        {
                            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                            WorkingDirectory = staging
                        });
                    }
                }

                using (installer)
                {
                    if (installer == null) throw new InvalidOperationException();
                    installer.WaitForExit();
                    failure = installer.ExitCode == 0 ? null : "업데이트 설치를 완료하지 못했습니다. 잠시 후 다시 시도해 주세요.";
                }
            }
            catch (InvalidDataException) { failure = "업데이트 파일 검증에 실패했습니다. 새 설치 파일이 준비되면 다시 시도해 주세요."; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (Win32Exception) { }
            catch (CryptographicException) { }
            catch (WebException failureReason)
            {
                if (failureReason.Response != null) failureReason.Response.Dispose();
                failure = "GitHub에서 업데이트를 받지 못했습니다. 잠시 후 다시 시도해 주세요.";
            }
            catch (InvalidOperationException) { }
            finally
            {
                if (staged != null) TryDelete(staged);
                lock (gate)
                {
                    installingRelease = null;
                    if (!disposed)
                    {
                        error = failure;
                        if (failure == null)
                        {
                            if (localRelease == target) localRelease = null;
                            if (gitHubRelease == target) gitHubRelease = null;
                        }
                    }
                }
            }
        }

        private static HttpWebResponse Request(Uri uri, bool json)
        {
            var protocols = ServicePointManager.SecurityProtocol;
            if (protocols != 0 && (protocols & SecurityProtocolType.Tls12) == 0)
                ServicePointManager.SecurityProtocol = protocols | SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.AllowAutoRedirect = false;
            request.Timeout = 8000;
            request.ReadWriteTimeout = 8000;
            request.UserAgent = "PoE-Cursor-Flask-Helper";
            request.Accept = json ? "application/vnd.github+json" : "application/octet-stream";
            if (json) request.Headers["X-GitHub-Api-Version"] = "2022-11-28";
            return (HttpWebResponse)request.GetResponse();
        }

        private static void Download(Release target, Stream destination)
        {
            Uri uri = target.Download;
            for (int hop = 0; hop < 3; hop++)
            {
                using (var response = Request(uri, false))
                {
                    if (response.StatusCode == HttpStatusCode.OK)
                    {
                        if (response.ContentLength >= 0 && response.ContentLength != target.Size) throw new InvalidDataException();
                        using (var source = response.GetResponseStream())
                            CopyBounded(source, destination, target.Size);
                        return;
                    }
                    if ((int)response.StatusCode < 300 || (int)response.StatusCode > 399 ||
                        !Uri.TryCreate(response.Headers[HttpResponseHeader.Location], UriKind.Absolute, out uri) ||
                        !IsGitHubAssetHost(uri))
                        throw new IOException();
                }
            }
            throw new IOException();
        }

        private static bool IsGitHubAssetHost(Uri uri)
        {
            return uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
                (uri.Host == "release-assets.githubusercontent.com" || uri.Host == "objects.githubusercontent.com");
        }

        private static void CopyLocal(Release target, Stream destination)
        {
            RejectReparsePoint(target.Installer);
            using (var source = new FileStream(target.Installer, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (source.Length != target.Size) throw new InvalidDataException();
                CopyBounded(source, destination, target.Size);
            }
        }

        private static void CopyBounded(Stream source, Stream destination, int limit)
        {
            var buffer = new byte[64 * 1024];
            int remaining = limit;
            int count;
            var elapsed = Stopwatch.StartNew();
            while ((count = source.Read(buffer, 0, Math.Min(buffer.Length, remaining + 1))) > 0)
            {
                if (elapsed.Elapsed > TimeSpan.FromMinutes(2)) throw new IOException();
                if (count > remaining) throw new InvalidDataException();
                destination.Write(buffer, 0, count);
                remaining -= count;
            }
        }

        private static void RejectReparsePoint(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException();
        }

        private static void CleanPreviousStages(string staging)
        {
            foreach (string path in Directory.EnumerateFiles(staging, StagedPrefix + "*.exe"))
            {
                string filename = Path.GetFileNameWithoutExtension(path);
                Guid id;
                if (filename.StartsWith(StagedPrefix, StringComparison.Ordinal) &&
                    Guid.TryParseExact(filename.Substring(StagedPrefix.Length), "N", out id) &&
                    File.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddDays(-1))
                    TryDelete(path);
            }
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public void Dispose()
        {
            lock (gate) disposed = true;
        }

        private sealed class Release
        {
            internal readonly Version Version;
            internal readonly string Installer;
            internal readonly Uri Download;
            internal readonly int Size;
            internal readonly string Hash;

            internal Release(Version version, string installer, Uri download, int size, string hash)
            {
                Version = version;
                Installer = installer;
                Download = download;
                Size = size;
                Hash = hash;
            }
        }
    }
}
