using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MusicSync
{
    // Only edits our unpublished FFmpeg output: its moov must follow all media.
    // Appending to the existing iTunes ilst preserves standard tags and artwork.
    public static class Mp4MetadataV2
    {
        private const int MaxMetadataBytes = 64 * 1024 * 1024;

        private struct Atom
        {
            public int Offset, Size;
            public Atom(int offset, int size) { Offset = offset; Size = size; }
            public int End { get { return checked(Offset + Size); } }
        }

        private static uint Read32(byte[] bytes, int offset)
        {
            return ((uint)bytes[offset] << 24) | ((uint)bytes[offset + 1] << 16)
                | ((uint)bytes[offset + 2] << 8) | bytes[offset + 3];
        }

        private static void Write32(byte[] bytes, int offset, uint value)
        {
            bytes[offset] = (byte)(value >> 24); bytes[offset + 1] = (byte)(value >> 16);
            bytes[offset + 2] = (byte)(value >> 8); bytes[offset + 3] = (byte)value;
        }

        private static void ReadAll(Stream stream, byte[] bytes)
        {
            int offset = 0;
            while (offset < bytes.Length)
            {
                int count = stream.Read(bytes, offset, bytes.Length - offset);
                if (count == 0) throw new InvalidDataException("Truncated MP4 metadata.");
                offset += count;
            }
        }

        private static Atom FindChild(byte[] bytes, int start, int end, string type)
        {
            Atom? found = null;
            for (int offset = start; offset < end;)
            {
                if (end - offset < 8) throw new InvalidDataException("Invalid MP4 child header.");
                uint size = Read32(bytes, offset);
                if (size < 8 || size > end - offset) throw new InvalidDataException("Invalid MP4 child size.");
                if (Encoding.ASCII.GetString(bytes, offset + 4, 4) == type)
                {
                    if (found.HasValue) throw new InvalidDataException("Duplicate MP4 metadata container.");
                    found = new Atom(offset, (int)size);
                }
                offset += (int)size;
            }
            if (!found.HasValue) throw new InvalidDataException("Missing MP4 metadata container: " + type);
            return found.Value;
        }

        private static byte[] Box(string type, byte[] payload)
        {
            byte[] result = new byte[checked(payload.Length + 8)];
            Write32(result, 0, (uint)result.Length);
            Encoding.ASCII.GetBytes(type, 0, 4, result, 4);
            Buffer.BlockCopy(payload, 0, result, 8, payload.Length);
            return result;
        }

        private static byte[] TextBox(string type, string value, bool data)
        {
            byte[] text = new UTF8Encoding(false, true).GetBytes(value);
            byte[] payload = new byte[checked(text.Length + (data ? 8 : 4))];
            if (data) Write32(payload, 0, 1); // UTF-8 data type; locale is zero.
            Buffer.BlockCopy(text, 0, payload, data ? 8 : 4, text.Length);
            return Box(type, payload);
        }

        private static byte[] ReadMetadata(string path, out Atom ilst)
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var header = new byte[8];
                while (file.Position < file.Length)
                {
                    long offset = file.Position;
                    ReadAll(file, header);
                    ulong size = Read32(header, 0);
                    string type = Encoding.ASCII.GetString(header, 4, 4);
                    int headerSize = 8;
                    if (size == 1) { ReadAll(file, header); headerSize = 16; size = ((ulong)Read32(header, 0) << 32) | Read32(header, 4); }
                    else if (size == 0) size = (ulong)(file.Length - offset);
                    if (size < (ulong)headerSize || size > (ulong)(file.Length - offset)) throw new InvalidDataException("Invalid MP4 top-level size.");
                    if (type == "moov")
                    {
                        if (headerSize != 8 || size > MaxMetadataBytes) throw new InvalidDataException("Unsupported MP4 moov atom.");
                        var moov = new byte[(int)size]; file.Position = offset; ReadAll(file, moov);
                        var udta = FindChild(moov, 8, moov.Length, "udta");
                        var meta = FindChild(moov, udta.Offset + 8, udta.End, "meta");
                        ilst = FindChild(moov, meta.Offset + 12, meta.End, "ilst");
                        return moov;
                    }
                    file.Position = offset + (long)size;
                }
                throw new InvalidDataException("Missing MP4 moov atom.");
            }
        }

        public static byte[] ReadCover(string path)
        {
            Atom ilst;
            var moov = ReadMetadata(path, out ilst);
            var cover = FindChild(moov, ilst.Offset + 8, ilst.End, "covr");
            var data = FindChild(moov, cover.Offset + 8, cover.End, "data");
            if (data.Size <= 16 || data.Size > 16 * 1024 * 1024) throw new InvalidDataException("Invalid cover size.");
            var bytes = new byte[data.Size - 16];
            Buffer.BlockCopy(moov, data.Offset + 16, bytes, 0, bytes.Length);
            return bytes;
        }

        // Read the exact iTunes freeform value when a probe does not expose it.
#nullable enable
        public static string? ReadFreeform(string path, string key)
        {
            Atom ilst;
            var moov = ReadMetadata(path, out ilst);
            string? result = null;
            for (int pos = ilst.Offset + 8; pos < ilst.End;)
            {
                if (ilst.End - pos < 8) throw new InvalidDataException("Invalid MP4 metadata entry.");
                uint entrySize = Read32(moov, pos);
                if (entrySize < 8 || entrySize > ilst.End - pos) throw new InvalidDataException("Invalid MP4 metadata entry size.");
                int end = pos + (int)entrySize;
                if (Encoding.ASCII.GetString(moov, pos + 4, 4) == "----")
                {
                    var mean = FindChild(moov, pos + 8, end, "mean");
                    var name = FindChild(moov, pos + 8, end, "name");
                    var data = FindChild(moov, pos + 8, end, "data");
                    if (mean.Size < 12 || name.Size < 12 || data.Size < 16) throw new InvalidDataException("Invalid freeform metadata.");
                    var utf8 = new UTF8Encoding(false, true);
                    if (utf8.GetString(moov, mean.Offset + 12, mean.Size - 12) == "com.apple.iTunes" &&
                        utf8.GetString(moov, name.Offset + 12, name.Size - 12) == key)
                    {
                        if (result != null || Read32(moov, data.Offset + 8) != 1) throw new InvalidDataException("Ambiguous or non-text freeform metadata.");
                        result = utf8.GetString(moov, data.Offset + 16, data.Size - 16);
                    }
                }
                pos = end;
            }
            return result;
        }

#nullable restore
        public static void Append(string path, IDictionary<string, string> tags)
        {
            if (tags.Count == 0) return;
            byte[] additions;
            using (var list = new MemoryStream())
            {
                foreach (var tag in tags)
                {
                    if (String.IsNullOrEmpty(tag.Key) || String.IsNullOrEmpty(tag.Value)
                        || tag.Key.IndexOf('\0') >= 0 || tag.Value.IndexOf('\0') >= 0)
                        throw new InvalidDataException("A source tag cannot be represented as MP4 UTF-8 text.");
                    using (var entry = new MemoryStream())
                    {
                        foreach (byte[] field in new[] { TextBox("mean", "com.apple.iTunes", false),
                            TextBox("name", tag.Key, false), TextBox("data", tag.Value, true) })
                            entry.Write(field, 0, field.Length);
                        byte[] box = Box("----", entry.ToArray());
                        list.Write(box, 0, box.Length);
                    }
                    if (list.Length > MaxMetadataBytes) throw new InvalidDataException("MP4 metadata is too large.");
                }
                additions = list.ToArray();
            }

            using (var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                long moovOffset = -1; int moovSize = 0;
                var header = new byte[8];
                while (file.Position < file.Length)
                {
                    long offset = file.Position;
                    ReadAll(file, header);
                    ulong size = Read32(header, 0);
                    string type = Encoding.ASCII.GetString(header, 4, 4);
                    int headerSize = 8;
                    if (size == 1)
                    {
                        ReadAll(file, header); headerSize = 16;
                        size = ((ulong)Read32(header, 0) << 32) | Read32(header, 4);
                    }
                    else if (size == 0) size = (ulong)(file.Length - offset);
                    if (size < (ulong)headerSize || size > (ulong)(file.Length - offset))
                        throw new InvalidDataException("Invalid MP4 top-level size.");
                    if (type == "moov")
                    {
                        if (moovOffset >= 0 || headerSize != 8 || size > MaxMetadataBytes
                            || offset + (long)size != file.Length)
                            throw new InvalidDataException("Expected one trailing FFmpeg moov atom.");
                        moovOffset = offset; moovSize = (int)size;
                    }
                    file.Position = offset + (long)size;
                }
                if (moovOffset < 0) throw new InvalidDataException("Missing MP4 moov atom.");
                var moov = new byte[moovSize];
                file.Position = moovOffset; ReadAll(file, moov);
                var udta = FindChild(moov, 8, moov.Length, "udta");
                var meta = FindChild(moov, udta.Offset + 8, udta.End, "meta");
                var ilst = FindChild(moov, meta.Offset + 12, meta.End, "ilst");
                int length = checked(moov.Length + additions.Length);
                if (length > MaxMetadataBytes) throw new InvalidDataException("MP4 metadata is too large.");
                var updated = new byte[length];
                Buffer.BlockCopy(moov, 0, updated, 0, ilst.End);
                Buffer.BlockCopy(additions, 0, updated, ilst.End, additions.Length);
                Buffer.BlockCopy(moov, ilst.End, updated, ilst.End + additions.Length, moov.Length - ilst.End);
                foreach (var atom in new[] { new Atom(0, moovSize), udta, meta, ilst })
                    Write32(updated, atom.Offset, checked((uint)(atom.Size + additions.Length)));
                file.Position = moovOffset; file.Write(updated, 0, updated.Length);
                file.Flush(true);
            }
        }
    }
}
