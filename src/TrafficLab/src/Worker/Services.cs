using System;
using System.Text;

namespace TrafficLab
{
    internal static class TimeServer
    {
        private static readonly DateTime Epoch = new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static void Stamp(byte[] data, int pos, DateTime time)
        {
            long ticks = (time - Epoch).Ticks;
            uint seconds = unchecked((uint)(ticks / TimeSpan.TicksPerSecond)); // NTP era wraps on the wire.
            uint fraction = (uint)((ticks % TimeSpan.TicksPerSecond) * 4294967296L / TimeSpan.TicksPerSecond);
            for (int i = 0; i < 4; i++)
            {
                data[pos + i] = (byte)(seconds >> (24 - 8 * i));
                data[pos + 4 + i] = (byte)(fraction >> (24 - 8 * i));
            }
        }
        public static byte[] Request()
        {
            var p = new byte[48]; p[0] = 0x23;
            Stamp(p, 40, DateTime.UtcNow);
            return p;
        }
        public static byte[] Respond(byte[] p, DateTime received, int offset)
        {
            if (p.Length != 48 || (p[0] & 7) != 3) return null;
            int version = (p[0] >> 3) & 7;
            if (version != 3 && version != 4) return null;
            var r = new byte[48];
            r[0] = (byte)((version << 3) | 4);
            r[1] = 1; r[2] = (byte)Math.Max(4, Math.Min(10, (int)(sbyte)p[2])); r[3] = 246; r[11] = 1;
            Buffer.BlockCopy(Encoding.ASCII.GetBytes("LOCL"), 0, r, 12, 4);
            Stamp(r, 16, received.AddSeconds(offset - 1)); // Synthetic local reference; never sets OS time.
            Buffer.BlockCopy(p, 40, r, 24, 8);
            Stamp(r, 32, received.AddSeconds(offset));
            Stamp(r, 40, DateTime.UtcNow.AddSeconds(offset));
            return r;
        }
    }
}
