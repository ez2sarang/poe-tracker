using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Serialization;

namespace YoloMouse.PoETrail
{
    [Serializable]
    public sealed class Settings
    {
        internal static readonly string[] Themes = { "Rainbow", "Cyberpunk", "Arcane", "Bloom" };
        private static readonly XmlSerializer Serializer = new XmlSerializer(typeof(Settings));

        public int CursorAsset = 7;
        public int CursorSize = 64;
        public bool UseInGame = true;
        public bool UseInWindows;
        public bool PointerEnabled = true;
        public bool SuppressNativeCursor = true;
        public bool TrailEnabled = true;
        public bool? WindowsPointerEnabled;
        public bool? WindowsTrailEnabled;
        public string Theme = "Rainbow";
        public int TrailSize = 32;
        public int LifeMillis = 350;
        public double Cycle = 3.0;
        public int Offset = 51;

        internal bool AnyPointer { get { return ShowsPointer(CursorScope.Game) || ShowsPointer(CursorScope.Windows); } }
        internal bool AnyTrail { get { return ShowsTrail(CursorScope.Game) || ShowsTrail(CursorScope.Windows); } }

        internal bool ShowsPointer(CursorScope scope)
        {
            return scope == CursorScope.Game ? UseInGame && PointerEnabled :
                scope == CursorScope.Windows && UseInWindows && (WindowsPointerEnabled ?? PointerEnabled);
        }

        internal bool ShowsTrail(CursorScope scope)
        {
            return scope == CursorScope.Game ? UseInGame && TrailEnabled :
                scope == CursorScope.Windows && UseInWindows && (WindowsTrailEnabled ?? TrailEnabled);
        }

        private static string SettingsPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PoEPlasmaTrail", "settings.xml");
            }
        }

        internal static Settings Load()
        {
            try
            {
                string path = SettingsPath;
                if (!File.Exists(path)) return new Settings();
                var readerOptions = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = 65536
                };
                using (var reader = XmlReader.Create(path, readerOptions))
                {
                    var options = Serializer.Deserialize(reader) as Settings ?? new Settings();
                    options.Normalize();
                    return options;
                }
            }
            catch (IOException) { return new Settings(); }
            catch (UnauthorizedAccessException) { return new Settings(); }
            catch (InvalidOperationException) { return new Settings(); }
            catch (XmlException) { return new Settings(); }
        }

        internal void Save()
        {
            Settings options = Copy();
            options.Normalize();
            string path = SettingsPath;
            string directory = Path.GetDirectoryName(path);
            Directory.CreateDirectory(directory);
            string temporaryPath = Path.Combine(directory, "settings-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                var writerOptions = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true };
                using (var destination = new FileStream(temporaryPath, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None))
                {
                    using (var writer = XmlWriter.Create(destination, writerOptions))
                    {
                        Serializer.Serialize(writer, options);
                    }
                    destination.Flush(true);
                }

                if (File.Exists(path)) File.Replace(temporaryPath, path, null);
                else File.Move(temporaryPath, path);
            }
            finally
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            }
        }

        internal Settings Copy()
        {
            return (Settings)MemberwiseClone();
        }

        internal void Normalize()
        {
            CursorAsset = Clamp(CursorAsset, 0, 39);
            CursorSize = (Clamp(CursorSize, 16, 128) + 4) / 8 * 8;
            Theme = Array.Find(Themes, name => String.Equals(name, Theme, StringComparison.OrdinalIgnoreCase))
                ?? Themes[0];
            TrailSize = Clamp(TrailSize, 16, 128);
            LifeMillis = Clamp(LifeMillis, 100, 1000);
            Cycle = Double.IsNaN(Cycle) ? 3.0 : Math.Max(0.1, Math.Min(20.0, Cycle));
            Offset = Clamp(Offset, 0, 500);
        }

        private static int Clamp(int value, int minimum, int maximum)
        {
            return Math.Max(minimum, Math.Min(maximum, value));
        }
    }
}
