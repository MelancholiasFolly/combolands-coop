using System;
using System.IO;

namespace CombolandsCoop.Net
{
    public enum MessageKind : byte
    {
        // Guest -> host: "I'm here, send me the city".
        Hello = 1,
        // Host -> guest: the city plus score, weeks and choices, compressed, in Text.
        State = 2,
        // Guest -> host: "I would like to place this".
        PlaceRequest = 3,
        // Host -> guest: "this was placed".
        PlaceResult = 4,
        // Host -> guest: the request was refused, reason in Text.
        Refused = 5,
        // Host -> guest: what the shop and any opened pack hold, compressed, in Text.
        Shop = 6,
        // Guest -> host: a click in the shop. What it was in Text, which thing in X.
        ShopRequest = 7,
        // Host -> guest: the run is over. The final score, compressed, in Text.
        RunEnded = 8,
        // Guest -> host: the run with the id in Text is in my own progress file.
        RunSaved = 9,
        // Host -> guest: a number popped up while a turn is added up. JSON in Text.
        Points = 10,
        // Host -> guest: the council requests on the host's screen, compressed, in Text.
        Council = 11,
        // Guest -> host: "I would like new choices", paid with one of the shared rerolls.
        RerollRequest = 12,
        // Guest -> host: use or sell something from the shared supplies. JSON in Text.
        ItemRequest = 13
    }

    // Buildings travel by name, not number, so that a game update that renumbers
    // them cannot silently change what is placed.
    public sealed class Message
    {
        public MessageKind Kind;
        public int Sequence;
        public string Text = "";
        public int X;
        public int Y;
    }

    public static class Protocol
    {
        public const byte Version = 9;
        // Steam's own limit for one reliable message is 512 KB.
        public const int MaxMessageBytes = 500 * 1024;

        public static byte[] Write(Message m)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(Version);
                w.Write((byte)m.Kind);
                w.Write(m.Sequence);
                w.Write(m.Text ?? "");
                w.Write(m.X);
                w.Write(m.Y);
                w.Flush();
                return ms.ToArray();
            }
        }

        // Returns false on anything malformed. Never throws on bad network data.
        public static bool TryRead(byte[] data, out Message m)
        {
            m = null;
            if (data == null || data.Length < 2 || data.Length > MaxMessageBytes) return false;
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new BinaryReader(ms))
                {
                    if (r.ReadByte() != Version) return false;
                    var kind = (MessageKind)r.ReadByte();
                    if (!Enum.IsDefined(typeof(MessageKind), kind)) return false;
                    var result = new Message
                    {
                        Kind = kind,
                        Sequence = r.ReadInt32(),
                        Text = r.ReadString(),
                        X = r.ReadInt32(),
                        Y = r.ReadInt32()
                    };
                    if (ms.Position != ms.Length) return false;
                    m = result;
                    return true;
                }
            }
            catch (IOException) { return false; }
            catch (FormatException) { return false; }
            catch (ArgumentException) { return false; }
        }
    }
}