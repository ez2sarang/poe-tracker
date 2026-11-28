using System;
using System.Drawing;
using System.IO;
using System.Reflection;

namespace YoloMouse.PoETrail
{
    internal static class LegacyPointer
    {
        internal static Bitmap Load(int asset, int size, out Point hotspot)
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("LegacyCursor" + asset))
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
                    if (width != size || height != size) continue;

                    if (hotspotX >= width || hotspotY >= height || length <= 0 || offset < 0 ||
                        offset > stream.Length - length)
                        throw new InvalidDataException("Unexpected legacy pointer data.");

                    hotspot = new Point(hotspotX, hotspotY);
                    stream.Position = offset;
                    return ReadBitmap(reader.ReadBytes(length), colors, size);
                }
            }
            throw new InvalidDataException("The selected cursor frame is missing.");
        }

        private static Bitmap ReadBitmap(byte[] pixels, byte colors, int size)
        {
            // A cursor DIB can be wrapped as an icon to preserve the original alpha.
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write((ushort)0);
                writer.Write((ushort)1);
                writer.Write((ushort)1);
                writer.Write((byte)size);
                writer.Write((byte)size);
                writer.Write(colors);
                writer.Write((byte)0);
                writer.Write((ushort)1);
                writer.Write(BitConverter.ToUInt16(pixels, 14)); // DIB bit depth
                writer.Write(pixels.Length);
                writer.Write(22);
                writer.Write(pixels);
                writer.Flush();
                stream.Position = 0;
                using (var icon = new Icon(stream, size, size)) return icon.ToBitmap();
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
