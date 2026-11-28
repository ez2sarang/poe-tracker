using System;
using System.Drawing;
using System.IO;
using System.Reflection;

namespace YoloMouse.PoETrail
{
    internal static class PurplePointer
    {
        internal const int Size = 64;

        internal static Bitmap Load()
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("LegacyCursor"))
            using (var reader = new BinaryReader(stream))
            {
                if (reader.ReadUInt16() != 0 || reader.ReadUInt16() != 2)
                    throw new InvalidDataException("Expected a Windows cursor resource.");

                int count = reader.ReadUInt16();
                for (int i = 0; i < count; i++)
                {
                    int width = reader.ReadByte();
                    int height = reader.ReadByte();
                    byte colors = reader.ReadByte();
                    reader.ReadByte();
                    int hotspotX = reader.ReadUInt16();
                    int hotspotY = reader.ReadUInt16();
                    int length = reader.ReadInt32();
                    int offset = reader.ReadInt32();
                    if (width != Size || height != Size) continue;

                    if (hotspotX != 0 || hotspotY != 0 || length <= 0 || offset < 0 ||
                        offset > stream.Length - length)
                        throw new InvalidDataException("Unexpected legacy pointer data.");

                    stream.Position = offset;
                    return ReadBitmap(reader.ReadBytes(length), colors);
                }
            }
            throw new InvalidDataException("The 64px cursor is missing.");
        }

        private static Bitmap ReadBitmap(byte[] pixels, byte colors)
        {
            // A cursor DIB can be wrapped as an icon to preserve the original alpha.
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write((ushort)0);
                writer.Write((ushort)1);
                writer.Write((ushort)1);
                writer.Write((byte)Size);
                writer.Write((byte)Size);
                writer.Write(colors);
                writer.Write((byte)0);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write(pixels.Length);
                writer.Write(22);
                writer.Write(pixels);
                writer.Flush();
                stream.Position = 0;
                using (var icon = new Icon(stream, Size, Size)) return icon.ToBitmap();
            }
        }

        internal static Icon MakeTrayIcon(Bitmap pointer)
        {
            using (var image = new Bitmap(pointer, 32, 32))
            {
                IntPtr handle = image.GetHicon();
                try { return (Icon)Icon.FromHandle(handle).Clone(); }
                finally { Win32.DestroyIcon(handle); }
            }
        }
    }
}
