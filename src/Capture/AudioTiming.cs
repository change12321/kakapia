using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Kakapia;

// MP4 edit lists use movie ticks for durations and audio ticks for media positions.
internal static class AudioTiming
{
    private readonly record struct Box(int Start, int Size, string Type)
    {
        internal int End => Start + Size;
    }
    private static InvalidDataException Unsupported() => new("仅支持普通 MP4 的单一、连续音轨。请先将分段视频导出为普通 MP4。");
    private static uint U32(byte[] b, int pos) => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(pos, 4));
    private static void Put(byte[] b, int pos, uint value) => BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(pos, 4), value);
    private static IEnumerable<Box> Children(byte[] b, Box parent)
    {
        for (int p = parent.Start + 8; p < parent.End;)
        {
            if (parent.End - p < 8) throw Unsupported();
            int size = checked((int)U32(b, p));
            if (size < 8 || size > parent.End - p) throw Unsupported();
            yield return new Box(p, size, Encoding.ASCII.GetString(b, p + 4, 4));
            p += size;
        }
    }
    private static Box Child(byte[] b, Box box, string name, int minimum)
    {
        var child = Children(b, box).FirstOrDefault(x => x.Type == name);
        return child.Size >= minimum ? child : throw Unsupported();
    }
    private static uint Timescale(byte[] b, Box header)
    {
        int offset = b[header.Start + 8] switch { 0 => 20, 1 => 28, _ => throw Unsupported() };
        if (header.Size < offset + 4) throw Unsupported();
        uint scale = U32(b, header.Start + offset);
        return scale > 0 ? scale : throw Unsupported();
    }

    private static byte[] Adjust(byte[] b, int ms)
    {
        var movie = new Box(0, b.Length, "moov");
        if (Children(b, movie).Any(x => x.Type == "mvex")) throw Unsupported();
        uint scale = Timescale(b, Child(b, movie, "mvhd", 24));
        var audio = Children(b, movie).Where(t => t.Type == "trak" &&
            U32(b, Child(b, Child(b, t, "mdia", 8), "hdlr", 20).Start + 16) == 0x736f756e).ToArray();
        if (audio.Length != 1) throw Unsupported();
        var track = audio[0];
        uint hz = Timescale(b, Child(b, Child(b, track, "mdia", 8), "mdhd", 24));
        var tk = Child(b, track, "tkhd", 32);
        if (b[tk.Start + 8] != 0) throw Unsupported();
        long duration = U32(b, tk.Start + 28);
        long delay = 0, start = 0;
        var edit = Children(b, track).FirstOrDefault(x => x.Type == "edts");
        if (edit.Size != 0)
        {
            var list = Child(b, edit, "elst", 28);
            int pos = list.Start + 16;
            uint count = U32(b, list.Start + 12);
            if (b[list.Start + 8] != 0 || count is not (1 or 2) || list.Size != 16 + 12 * count || edit.Size != list.Size + 8)
                throw Unsupported();
            if (count == 2)
            {
                if (U32(b, pos + 4) != uint.MaxValue) throw Unsupported();
                delay = U32(b, pos);
                pos += 12;
            }
            start = U32(b, pos + 4);
            if (start > int.MaxValue || U32(b, pos + 8) != 65536) throw Unsupported();
            duration = Math.Min(duration, delay + U32(b, pos));
        }
        long delta = (long)Math.Round(ms * (double)scale / 1000);
        if (delta == 0 || Math.Abs(delta) >= duration) throw Unsupported();
        delay += delta;
        if (delay < 0)
        {
            start += (long)Math.Round(-delay * (double)hz / scale);
            delay = 0;
        }
        if (delta < 0) duration += delta;
        if (duration <= delay || start > int.MaxValue) throw Unsupported();
        Put(b, tk.Start + 28, checked((uint)duration));
        int length = delay > 0 ? 48 : 36;
        var value = new byte[length];
        Put(value, 0, (uint)length); Put(value, 4, 0x65647473);
        Put(value, 8, (uint)length - 8); Put(value, 12, 0x656c7374);
        Put(value, 20, delay > 0 ? 2u : 1u);
        if (delay > 0)
        {
            Put(value, 24, (uint)delay); Put(value, 28, uint.MaxValue); Put(value, 32, 65536);
        }
        Put(value, length - 12, (uint)(duration - delay));
        Put(value, length - 8, (uint)start); Put(value, length - 4, 65536);
        int at = edit.Size == 0 ? tk.End : edit.Start;
        int add = length - edit.Size;
        Put(b, track.Start, checked((uint)(track.Size + add)));
        Put(b, 0, checked((uint)(b.Length + add)));
        var result = new byte[b.Length + add];
        Buffer.BlockCopy(b, 0, result, 0, at);
        value.CopyTo(result, at);
        Buffer.BlockCopy(b, at + edit.Size, result, at + length, b.Length - at - edit.Size);
        return result;
    }

    internal static void CreateCopy(string source, string output, int ms)
    {
        string temp = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(source, temp);
            ShiftCopy(temp, ms);
            File.Move(temp, output);
        }
        finally { File.Delete(temp); }
    }

    // Only modify a private export copy. Keeping mdat in place preserves every sample offset.
    internal static void ShiftCopy(string path, int ms)
    {
        if (ms == 0) return;
        if (ms is < -500 or > 500) throw new ArgumentOutOfRangeException(nameof(ms));
        using var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Span<byte> header = stackalloc byte[8];
        long at = -1;
        int size = 0;
        while (file.Position < file.Length)
        {
            long p = file.Position;
            file.ReadExactly(header);
            long n = BinaryPrimitives.ReadUInt32BigEndian(header);
            bool movie = header[4..].SequenceEqual("moov"u8);
            if (header[4..].SequenceEqual("moof"u8)) throw Unsupported();
            if (n == 1 && !movie)
            {
                file.ReadExactly(header);
                n = BinaryPrimitives.ReadInt64BigEndian(header);
            }
            if (n < file.Position - p || n > file.Length - p) throw Unsupported();
            if (movie)
            {
                if (at >= 0 || n > 64 * 1024 * 1024) throw Unsupported();
                at = p;
                size = (int)n;
            }
            file.Position = p + n;
        }
        if (at < 0) throw Unsupported();
        file.Position = at;
        byte[] data = new byte[size];
        file.ReadExactly(data);
        var result = Adjust(data, ms);
        if (file.Position != file.Length && result.Length != size)
        {
            file.Position = at + 4;
            file.Write("free"u8);
            file.Position = file.Length;
        }
        else
        {
            if (file.Position == file.Length) file.SetLength(at + result.Length);
            file.Position = at;
        }
        file.Write(result);
    }
}
