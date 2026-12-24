using System;
using System.IO;
using System.Text;

namespace CrawlOnline.Net
{
    /// <summary>
    /// Lightweight, bounds-checked little-endian binary writer compatible with .NET 3.5 (Unity 5.4 Mono).
    /// </summary>
    public sealed class NetWriter
    {
        private byte[] _buffer;
        private int _pos;

        public NetWriter(int initialCapacity = 256)
        {
            if (initialCapacity < 16) initialCapacity = 16;
            _buffer = new byte[initialCapacity];
            _pos = 0;
        }

        public int Length
        {
            get { return _pos; }
        }

        public void Reset()
        {
            _pos = 0;
        }

        private void EnsureCapacity(int additional)
        {
            int required = _pos + additional;
            if (required <= _buffer.Length) return;
            int newSize = _buffer.Length * 2;
            while (newSize < required) newSize *= 2;
            byte[] next = new byte[newSize];
            Buffer.BlockCopy(_buffer, 0, next, 0, _pos);
            _buffer = next;
        }

        public void WriteByte(byte value)
        {
            EnsureCapacity(1);
            _buffer[_pos++] = value;
        }

        public void WriteBool(bool value)
        {
            WriteByte(value ? (byte)1 : (byte)0);
        }

        public void WriteShort(short value)
        {
            EnsureCapacity(2);
            _buffer[_pos++] = (byte)(value & 0xFF);
            _buffer[_pos++] = (byte)((value >> 8) & 0xFF);
        }

        public void WriteUShort(ushort value)
        {
            EnsureCapacity(2);
            _buffer[_pos++] = (byte)(value & 0xFF);
            _buffer[_pos++] = (byte)((value >> 8) & 0xFF);
        }

        public void WriteInt(int value)
        {
            EnsureCapacity(4);
            _buffer[_pos++] = (byte)(value & 0xFF);
            _buffer[_pos++] = (byte)((value >> 8) & 0xFF);
            _buffer[_pos++] = (byte)((value >> 16) & 0xFF);
            _buffer[_pos++] = (byte)((value >> 24) & 0xFF);
        }

        public void WriteUInt(uint value)
        {
            WriteInt((int)value);
        }

        public void WriteULong(ulong value)
        {
            EnsureCapacity(8);
            for (int i = 0; i < 8; i++)
            {
                _buffer[_pos++] = (byte)((value >> (i * 8)) & 0xFFUL);
            }
        }

        public void WriteFloat(float value)
        {
            byte[] bytes = BitConverter.GetBytes(value);
            EnsureCapacity(4);
            if (!BitConverter.IsLittleEndian)
            {
                Array.Reverse(bytes);
            }
            Buffer.BlockCopy(bytes, 0, _buffer, _pos, 4);
            _pos += 4;
        }

        public void WriteString(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                WriteUShort(0);
                return;
            }
            byte[] utf8 = Encoding.UTF8.GetBytes(value);
            int len = utf8.Length;
            if (len > ushort.MaxValue) len = ushort.MaxValue;
            WriteUShort((ushort)len);
            EnsureCapacity(len);
            Buffer.BlockCopy(utf8, 0, _buffer, _pos, len);
            _pos += len;
        }

        public void WriteBytes(byte[] data, int offset, int count)
        {
            if (count <= 0) return;
            EnsureCapacity(count);
            Buffer.BlockCopy(data, offset, _buffer, _pos, count);
            _pos += count;
        }

        public byte[] ToArray()
        {
            byte[] result = new byte[_pos];
            if (_pos > 0)
            {
                Buffer.BlockCopy(_buffer, 0, result, 0, _pos);
            }
            return result;
        }
    }

    /// <summary>
    /// Bounds-checked little-endian binary reader compatible with .NET 3.5 (Unity 5.4 Mono).
    /// </summary>
    public sealed class NetReader
    {
        private readonly byte[] _buffer;
        private readonly int _end;
        private int _pos;

        public NetReader(byte[] data, int offset, int length)
        {
            if (data == null) throw new ArgumentNullException("data");
            if (offset < 0 || length < 0 || offset + length > data.Length)
                throw new ArgumentOutOfRangeException("length");
            _buffer = data;
            _pos = offset;
            _end = offset + length;
        }

        public NetReader(byte[] data) : this(data, 0, data != null ? data.Length : 0) { }

        public int Position { get { return _pos; } }
        public int Remaining { get { return _end - _pos; } }

        private void CheckAvailable(int count)
        {
            if (_pos + count > _end)
                throw new EndOfStreamException("Packet truncated: need " + count + " bytes, have " + Remaining);
        }

        public byte ReadByte()
        {
            CheckAvailable(1);
            return _buffer[_pos++];
        }

        public bool ReadBool()
        {
            return ReadByte() != 0;
        }

        public short ReadShort()
        {
            CheckAvailable(2);
            int val = _buffer[_pos] | (_buffer[_pos + 1] << 8);
            _pos += 2;
            return (short)val;
        }

        public ushort ReadUShort()
        {
            CheckAvailable(2);
            int val = _buffer[_pos] | (_buffer[_pos + 1] << 8);
            _pos += 2;
            return (ushort)val;
        }

        public int ReadInt()
        {
            CheckAvailable(4);
            int val = _buffer[_pos]
                | (_buffer[_pos + 1] << 8)
                | (_buffer[_pos + 2] << 16)
                | (_buffer[_pos + 3] << 24);
            _pos += 4;
            return val;
        }

        public uint ReadUInt()
        {
            return (uint)ReadInt();
        }

        public ulong ReadULong()
        {
            CheckAvailable(8);
            ulong val = 0;
            for (int i = 0; i < 8; i++)
            {
                val |= ((ulong)_buffer[_pos + i]) << (i * 8);
            }
            _pos += 8;
            return val;
        }

        public float ReadFloat()
        {
            CheckAvailable(4);
            if (BitConverter.IsLittleEndian)
            {
                float val = BitConverter.ToSingle(_buffer, _pos);
                _pos += 4;
                return val;
            }
            byte[] tmp = new byte[4];
            for (int i = 0; i < 4; i++) tmp[3 - i] = _buffer[_pos + i];
            _pos += 4;
            return BitConverter.ToSingle(tmp, 0);
        }

        public string ReadString()
        {
            ushort len = ReadUShort();
            if (len == 0) return string.Empty;
            CheckAvailable(len);
            string s = Encoding.UTF8.GetString(_buffer, _pos, len);
            _pos += len;
            return s;
        }

        public byte[] ReadBytes(int count)
        {
            if (count <= 0) return new byte[0];
            CheckAvailable(count);
            byte[] result = new byte[count];
            Buffer.BlockCopy(_buffer, _pos, result, 0, count);
            _pos += count;
            return result;
        }
    }
}
