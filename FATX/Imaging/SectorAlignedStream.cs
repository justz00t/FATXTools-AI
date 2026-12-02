using System;
using System.IO;

namespace FATX.Imaging
{
    /// <summary>
    /// Read-only stream over a raw drive that only issues sector aligned
    /// reads to the device (Windows raw handles reject anything else) and
    /// caches one block, so the many small reads of the analyzers (directory
    /// entries, file headers) do not each become a device request.
    /// </summary>
    public sealed class SectorAlignedStream : Stream
    {
        private const int BlockSize = 1024 * 1024;

        private readonly Stream inner;
        private readonly long length;
        private readonly int sectorSize;
        private readonly byte[] block = new byte[BlockSize];
        private long blockStart = -1;
        private int blockLength;
        private long position;

        public SectorAlignedStream(Stream inner, long length, int sectorSize)
        {
            if (sectorSize <= 0 || (sectorSize & (sectorSize - 1)) != 0 || sectorSize > BlockSize)
                throw new ArgumentException($"Invalid sector size {sectorSize}.", nameof(sectorSize));
            this.inner = inner;
            this.length = length;
            this.sectorSize = sectorSize;
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;

        public override long Position
        {
            get => position;
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
                position = value;
            }
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            switch (origin)
            {
                case SeekOrigin.Begin: Position = offset; break;
                case SeekOrigin.Current: Position = position + offset; break;
                case SeekOrigin.End: Position = length + offset; break;
            }
            return position;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (position >= length || count <= 0)
                return 0;
            count = (int)Math.Min(count, length - position);

            if (count >= BlockSize)
            {
                // Large reads bypass the cache: read the covering sectors directly.
                long start = position & ~((long)sectorSize - 1);
                long end = Math.Min(length, (position + count + sectorSize - 1) & ~((long)sectorSize - 1));
                var temp = new byte[end - start];
                int got = ReadAligned(start, temp, temp.Length);
                int n = (int)Math.Max(0, Math.Min(count, got - (position - start)));
                Buffer.BlockCopy(temp, (int)(position - start), buffer, offset, n);
                position += n;
                return n;
            }

            int done = 0;
            while (done < count)
            {
                long wantStart = position & ~((long)BlockSize - 1);
                if (wantStart != blockStart)
                {
                    int size = (int)Math.Min(BlockSize, length - wantStart);
                    // Round up to whole sectors (a drive's length always is).
                    size = (size + sectorSize - 1) & ~(sectorSize - 1);
                    blockLength = ReadAligned(wantStart, block, size);
                    blockStart = wantStart;
                }

                int within = (int)(position - blockStart);
                int n = Math.Min(count - done, blockLength - within);
                if (n <= 0)
                    break;
                Buffer.BlockCopy(block, within, buffer, offset + done, n);
                done += n;
                position += n;
            }

            return done;
        }

        private int ReadAligned(long start, byte[] target, int count)
        {
            inner.Seek(start, SeekOrigin.Begin);
            int total = 0;
            while (total < count)
            {
                int n = inner.Read(target, total, count - total);
                if (n <= 0)
                    break;
                total += n;
            }
            return total;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
