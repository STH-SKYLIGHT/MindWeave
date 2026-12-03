using System.IO;
using System.Text;

namespace MindWeave;

// MS-CFB sector chains and MS-DOC FibRgFcLcb97/PlcPcd: extract main text, never run Office or macros.
internal static class LegacyWordReader
{
    public static string Read(byte[] file)
    {
        var compound = new CompoundFile(file);
        var word = compound.Stream("WordDocument");
        if (word.Length < 154 || U16(word, 0) != 0xA5EC || U16(word, 2) < 0xC1) throw new InvalidDataException("仅支持 Word 97–2003 二进制 DOC。");
        var flags = U16(word, 10);
        if ((flags & 0x8100) != 0) throw new InvalidDataException("请先解除 DOC 密码保护再导入。");
        var table = compound.Stream((flags & 0x200) != 0 ? "1Table" : "0Table");
        var cursor = 34 + U16(word, 32) * 2;
        var longCount = U16(word, cursor); var longStart = cursor + 2;
        var mainLength = checked((int)U32(word, longStart + 12));
        cursor = longStart + longCount * 4;
        if (U16(word, cursor) <= 33 || mainLength > DocumentReader.MaxCharacters) throw new InvalidDataException("DOC 正文信息无效或过长。");
        var clxOffset = checked((int)U32(word, cursor + 2 + 33 * 8));
        var clxLength = checked((int)U32(word, cursor + 2 + 33 * 8 + 4));
        Require(table, clxOffset, clxLength);
        cursor = clxOffset; var limit = clxOffset + clxLength;
        while (cursor < limit && table[cursor] == 1) cursor += 3 + U16(table, cursor + 1);
        if (cursor + 5 > limit || table[cursor] != 2) throw new InvalidDataException("DOC 缺少文本片段表。");
        var length = checked((int)U32(table, cursor + 1)); cursor += 5;
        if (length < 4 || (length - 4) % 12 != 0 || cursor + (long)length > limit) throw new InvalidDataException("DOC 文本片段表无效。");
        var pieces = (length - 4) / 12; var descriptors = cursor + (pieces + 1) * 4;
        var result = new StringBuilder(); Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        for (var i = 0; i < pieces; i++)
        {
            var start = checked((int)U32(table, cursor + i * 4));
            var end = checked((int)U32(table, cursor + (i + 1) * 4));
            if (end < start) throw new InvalidDataException("DOC 文本片段顺序无效。");
            if (start >= mainLength) break;
            var count = Math.Min(end, mainLength) - start;
            var packed = U32(table, descriptors + i * 8 + 2);
            var compressed = (packed & 0x40000000) != 0;
            var offset = checked((int)(packed & 0x3fffffff)) / (compressed ? 2 : 1);
            var byteCount = checked(count * (compressed ? 1 : 2)); Require(word, offset, byteCount);
            result.Append((compressed ? Encoding.GetEncoding(1252) : Encoding.Unicode).GetString(word, offset, byteCount));
        }
        return new string(result.ToString().Select(c => c is '\r' or '\v' or '\f' or '\a' ? '\n' : c).Where(c => !char.IsControl(c) || c is '\n' or '\t').ToArray());
    }
    private static ushort U16(byte[] data, int offset) { Require(data, offset, 2); return BitConverter.ToUInt16(data, offset); }
    private static uint U32(byte[] data, int offset) { Require(data, offset, 4); return BitConverter.ToUInt32(data, offset); }
    private static void Require(byte[] data, int offset, int count) { if (offset < 0 || count < 0 || offset + (long)count > data.Length) throw new InvalidDataException("DOC 数据损坏或不完整。"); }

    private sealed class CompoundFile
    {
        private readonly byte[] file;
        private readonly int sectorSize;
        private readonly uint[] fat, miniFat;
        private readonly byte[] miniStream;
        private readonly Dictionary<string, (uint Start, int Size)> entries = new(StringComparer.OrdinalIgnoreCase);
        private readonly int sectorCount;
        public CompoundFile(byte[] file)
        {
            this.file = file;
            if (file.Length < 512 || !file.AsSpan(0, 8).SequenceEqual(new byte[] { 0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1 })) throw new InvalidDataException("不是有效的 OLE 文档。");
            var shift = U16(file, 30); if (shift is not (9 or 12) || U16(file, 32) != 6) throw new InvalidDataException("不支持此 DOC 扇区格式。");
            sectorSize = 1 << shift; sectorCount = file.Length / sectorSize - 1;
            var fatIds = new List<uint>();
            for (var i = 0; i < 109; i++) { var id = U32(file, 76 + i * 4); if (id < 0xfffffffa) fatIds.Add(id); }
            var difat = U32(file, 68); var visited = new HashSet<uint>();
            while (difat < 0xfffffffa)
            {
                if (!visited.Add(difat)) throw new InvalidDataException("DOC 扇区链包含循环。");
                var part = Sector(difat);
                for (var i = 0; i < sectorSize / 4 - 1; i++) { var id = U32(part, i * 4); if (id < 0xfffffffa) fatIds.Add(id); }
                difat = U32(part, sectorSize - 4);
            }
            if (fatIds.Count != U32(file, 44) || fatIds.Count > sectorCount) throw new InvalidDataException("DOC FAT 数量不一致。");
            fat = fatIds.SelectMany(id => Words(Sector(id))).ToArray();
            var directory = Chain(U32(file, 48), fat, false);
            uint rootStart = 0xfffffffe; var rootSize = 0;
            for (var p = 0; p + 128 <= directory.Length; p += 128)
            {
                var nameLength = U16(directory, p + 64); var type = directory[p + 66];
                if (nameLength is < 2 or > 64 || type is not (2 or 5)) continue;
                var name = Encoding.Unicode.GetString(directory, p, nameLength - 2);
                var size64 = BitConverter.ToUInt64(directory, p + 120);
                if (size64 > DocumentReader.MaxBytes) throw new InvalidDataException("DOC 内部流过大。");
                var start = U32(directory, p + 116); var size = (int)size64;
                if (type == 5) { rootStart = start; rootSize = size; } else entries[name] = (start, size);
            }
            miniStream = Sized(Chain(rootStart, fat, false), rootSize);
            miniFat = Words(Chain(U32(file, 60), fat, false)).ToArray();
        }
        private static IEnumerable<uint> Words(byte[] bytes) { for (var i = 0; i + 4 <= bytes.Length; i += 4) yield return U32(bytes, i); }
        private byte[] Sector(uint id)
        {
            if (id >= sectorCount) throw new InvalidDataException("DOC 扇区超出文件范围。");
            return file.AsSpan(checked(((int)id + 1) * sectorSize), sectorSize).ToArray();
        }
        private byte[] Chain(uint id, uint[] allocation, bool mini)
        {
            using var result = new MemoryStream(); var visited = new HashSet<uint>();
            while (id < 0xfffffffa)
            {
                if (id >= allocation.Length || !visited.Add(id)) throw new InvalidDataException("DOC 分配链无效。");
                if (mini) { var offset = checked((int)id * 64); Require(miniStream, offset, 64); result.Write(miniStream, offset, 64); }
                else result.Write(Sector(id));
                if (result.Length > DocumentReader.MaxBytes) throw new InvalidDataException("DOC 数据过大。");
                id = allocation[id];
            }
            return result.ToArray();
        }
        private static byte[] Sized(byte[] data, int size) { Require(data, 0, size); return data.AsSpan(0, size).ToArray(); }
        public byte[] Stream(string name)
        {
            if (!entries.TryGetValue(name, out var entry)) throw new InvalidDataException("DOC 缺少 " + name + " 流。");
            return Sized(Chain(entry.Start, entry.Size < 4096 ? miniFat : fat, entry.Size < 4096), entry.Size);
        }
    }
}
