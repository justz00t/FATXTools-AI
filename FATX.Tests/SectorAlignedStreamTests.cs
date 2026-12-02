using FATX.Imaging;
using System;
using System.IO;
using Xunit;

namespace FATX.Tests
{
    public class SectorAlignedStreamTests
    {
        /// <summary>
        /// Behaves like a Windows raw drive handle: rejects unaligned reads.
        /// </summary>
        private class StrictDevice : MemoryStream
        {
            public int Reads;
            public StrictDevice(byte[] data) : base(data) { }
            public override int Read(byte[] buffer, int offset, int count)
            {
                if (Position % 512 != 0 || count % 512 != 0)
                    throw new IOException($"Unaligned read at 0x{Position:X} count 0x{count:X}");
                Reads++;
                return base.Read(buffer, offset, count);
            }
        }

        [Fact]
        public void ServesUnalignedReadsWithAlignedDeviceReads()
        {
            var data = new byte[5 * 1024 * 1024];
            new Random(7).NextBytes(data);
            var device = new StrictDevice(data);
            var s = new SectorAlignedStream(device, data.Length, 512);

            var rng = new Random(1);
            for (int i = 0; i < 500; i++)
            {
                long pos = rng.Next(data.Length - 1);
                int count = rng.Next(1, i % 50 == 0 ? 3 * 1024 * 1024 : 5000);
                s.Position = pos;
                var buf = new byte[count];
                int total = 0;
                while (total < count)
                {
                    int n = s.Read(buf, total, count - total);
                    if (n == 0) break;
                    total += n;
                }
                Assert.Equal((int)Math.Min(count, data.Length - pos), total);
                for (int j = 0; j < total; j++)
                    if (buf[j] != data[pos + j]) Assert.Fail($"Mismatch at {pos + j}");
            }
        }

        [Fact]
        public void SmallSequentialReadsAreCached()
        {
            var data = new byte[2 * 1024 * 1024];
            var device = new StrictDevice(data);
            var s = new SectorAlignedStream(device, data.Length, 512);
            var buf = new byte[0x40];
            for (int i = 0; i < 1024 * 1024 / 0x40; i++)
                s.Read(buf, 0, buf.Length);
            Assert.Equal(1, device.Reads);
        }
    }
}
