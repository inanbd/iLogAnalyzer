using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace SqlLogAnalyzer.Core.Primitives
{
    /// <summary>
    /// A forward-only, little-endian reader over a <see cref="ReadOnlySpan{T}"/> of bytes.
    /// SQL Server stores on-disk structures little-endian, so every multi-byte integer
    /// read here assumes least-significant-byte-first ordering.
    /// </summary>
    public ref struct SpanReader
    {
        private readonly ReadOnlySpan<byte> _buffer;

        public SpanReader(ReadOnlySpan<byte> buffer)
        {
            _buffer = buffer;
            Position = 0;
        }

        /// <summary>Current read offset from the start of the buffer.</summary>
        public int Position { get; set; }

        /// <summary>Total number of bytes in the underlying buffer.</summary>
        public int Length => _buffer.Length;

        /// <summary>Number of bytes remaining after <see cref="Position"/>.</summary>
        public int Remaining => _buffer.Length - Position;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public byte ReadByte()
        {
            EnsureAvailable(1);
            return _buffer[Position++];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public sbyte ReadSByte() => unchecked((sbyte)ReadByte());

        public ushort ReadUInt16()
        {
            EnsureAvailable(2);
            ushort value = (ushort)(_buffer[Position] | (_buffer[Position + 1] << 8));
            Position += 2;
            return value;
        }

        public short ReadInt16() => unchecked((short)ReadUInt16());

        public uint ReadUInt24()
        {
            EnsureAvailable(3);
            uint value = (uint)(_buffer[Position]
                                | (_buffer[Position + 1] << 8)
                                | (_buffer[Position + 2] << 16));
            Position += 3;
            return value;
        }

        public uint ReadUInt32()
        {
            EnsureAvailable(4);
            uint value = (uint)(_buffer[Position]
                                | (_buffer[Position + 1] << 8)
                                | (_buffer[Position + 2] << 16)
                                | (_buffer[Position + 3] << 24));
            Position += 4;
            return value;
        }

        public int ReadInt32() => unchecked((int)ReadUInt32());

        public ulong ReadUInt64()
        {
            EnsureAvailable(8);
            ulong lo = ReadUInt32();
            ulong hi = ReadUInt32();
            return lo | (hi << 32);
        }

        public long ReadInt64() => unchecked((long)ReadUInt64());

        public ReadOnlySpan<byte> ReadBytes(int count)
        {
            EnsureAvailable(count);
            ReadOnlySpan<byte> slice = _buffer.Slice(Position, count);
            Position += count;
            return slice;
        }

        /// <summary>Reads a little-endian ushort at an absolute offset without moving <see cref="Position"/>.</summary>
        public ushort PeekAndReadUInt16(int offset)
        {
            if (offset < 0 || offset + 2 > _buffer.Length)
            {
                throw new IndexOutOfRangeException(
                    $"Attempted to read ushort at offset {offset} in a {_buffer.Length}-byte buffer.");
            }

            return (ushort)(_buffer[offset] | (_buffer[offset + 1] << 8));
        }

        public ReadOnlySpan<byte> PeekBytes(int offset, int count)
        {
            if (offset < 0 || count < 0 || offset + count > _buffer.Length)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(offset),
                    $"Requested slice [{offset}, {offset + count}) exceeds buffer length {_buffer.Length}.");
            }

            return _buffer.Slice(offset, count);
        }

        public void Skip(int count)
        {
            EnsureAvailable(count);
            Position += count;
        }

        /// <summary>Reads a little-endian unsigned integer of arbitrary byte length into a <see cref="BigInteger"/>.</summary>
        public static BigInteger ReadLittleEndianUnsigned(ReadOnlySpan<byte> bytes)
        {
            // BigInteger's little-endian constructor treats the top bit of the last
            // byte as a sign bit, so append a zero byte to force an unsigned value.
            Span<byte> padded = stackalloc byte[bytes.Length + 1];
            bytes.CopyTo(padded);
            padded[bytes.Length] = 0;
#if NETSTANDARD2_0
            return new BigInteger(padded.ToArray());
#else
            return new BigInteger(padded);
#endif
        }

        private void EnsureAvailable(int count)
        {
            if (count < 0 || Position + count > _buffer.Length)
            {
                throw new IndexOutOfRangeException(
                    $"Attempted to read {count} byte(s) at offset {Position}, but only {Remaining} remain in a {_buffer.Length}-byte buffer.");
            }
        }
    }
}
