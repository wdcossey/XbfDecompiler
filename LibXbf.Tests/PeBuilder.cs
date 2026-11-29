using System.Buffers.Binary;
using System.Text;

namespace LibXbf.Tests;

/// <summary>Builds a minimal PE32 DLL whose only section, .rsrc, holds the given resources.</summary>
internal static class PeBuilder
{
    private const int FileAlignment = 0x200;
    private const int SectionAlignment = 0x1000;
    private const int SectionRva = 0x1000;

    public static byte[] Build(params (uint Type, string Name, ushort Language, byte[] Data)[] resources)
    {
        byte[] section = ResourceSection(resources);
        int rawSize = Align(section.Length, FileAlignment);
        var image = new byte[FileAlignment + rawSize];
        Span<byte> s = image;

        // DOS header: the magic and the offset of the PE signature.
        "MZ"u8.CopyTo(s);
        BinaryPrimitives.WriteInt32LittleEndian(s[0x3C..], 0x40);

        // PE signature and COFF header: i386, one section, a 224-byte optional header, an executable 32-bit DLL.
        "PE\0\0"u8.CopyTo(s[0x40..]);
        Span<byte> coff = s[0x44..];
        BinaryPrimitives.WriteUInt16LittleEndian(coff, 0x14C);
        BinaryPrimitives.WriteUInt16LittleEndian(coff[2..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(coff[16..], 224);
        BinaryPrimitives.WriteUInt16LittleEndian(coff[18..], 0x2102);

        // PE32 optional header, with the resource table as data directory 2.
        Span<byte> opt = s[0x58..];
        BinaryPrimitives.WriteUInt16LittleEndian(opt, 0x10B);
        BinaryPrimitives.WriteInt32LittleEndian(opt[8..], rawSize);              // SizeOfInitializedData
        BinaryPrimitives.WriteUInt32LittleEndian(opt[28..], 0x1000_0000);        // ImageBase
        BinaryPrimitives.WriteInt32LittleEndian(opt[32..], SectionAlignment);
        BinaryPrimitives.WriteInt32LittleEndian(opt[36..], FileAlignment);
        BinaryPrimitives.WriteUInt16LittleEndian(opt[40..], 6);                  // OS version 6.0
        BinaryPrimitives.WriteUInt16LittleEndian(opt[48..], 6);                  // Subsystem version 6.0
        BinaryPrimitives.WriteInt32LittleEndian(opt[56..], SectionRva + Align(section.Length, SectionAlignment));
        BinaryPrimitives.WriteInt32LittleEndian(opt[60..], FileAlignment);       // SizeOfHeaders
        BinaryPrimitives.WriteUInt16LittleEndian(opt[68..], 3);                  // Console subsystem
        BinaryPrimitives.WriteInt32LittleEndian(opt[92..], 16);                  // NumberOfRvaAndSizes
        BinaryPrimitives.WriteInt32LittleEndian(opt[(96 + 16)..], SectionRva);
        BinaryPrimitives.WriteInt32LittleEndian(opt[(96 + 20)..], section.Length);

        // The section header.
        Span<byte> header = s[(0x58 + 224)..];
        ".rsrc"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], section.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header[12..], SectionRva);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], rawSize);
        BinaryPrimitives.WriteInt32LittleEndian(header[20..], FileAlignment);
        BinaryPrimitives.WriteUInt32LittleEndian(header[36..], 0x4000_0040);     // Initialized data, readable

        section.CopyTo(s[FileAlignment..]);
        return image;
    }

    /// <summary>The resource directory tree (type, then name, then language), its data entries, names and data.</summary>
    private static byte[] ResourceSection((uint Type, string Name, ushort Language, byte[] Data)[] resources)
    {
        var types = resources.GroupBy(r => r.Type).OrderBy(g => g.Key)
            .Select(t => (Id: t.Key, Names: t.GroupBy(r => r.Name, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(n => (Name: n.Key, Languages: n.OrderBy(r => r.Language).ToArray())).ToArray()))
            .ToArray();

        int directories = 16 + (8 * types.Length)
            + types.Sum(t => 16 + (8 * t.Names.Length))
            + types.Sum(t => t.Names.Sum(n => 16 + (8 * n.Languages.Length)));
        int dataEntries = directories;
        int strings = dataEntries + (16 * resources.Length);
        int data = Align(strings + types.Sum(t => t.Names.Sum(n => 2 + (2 * n.Name.Length))), 8);
        int size = data + resources.Sum(r => Align(r.Data.Length, 8));

        var section = new byte[size];
        int nextDirectory = 0, nextDataEntry = dataEntries, nextString = strings, nextData = data;

        int Directory(int namedCount, int idCount)
        {
            int at = nextDirectory;
            BinaryPrimitives.WriteUInt16LittleEndian(section.AsSpan(at + 12), (ushort)namedCount);
            BinaryPrimitives.WriteUInt16LittleEndian(section.AsSpan(at + 14), (ushort)idCount);
            nextDirectory += 16 + (8 * (namedCount + idCount));
            return at;
        }

        void Entry(int directory, int index, uint name, uint offset)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(section.AsSpan(directory + 16 + (8 * index)), name);
            BinaryPrimitives.WriteUInt32LittleEndian(section.AsSpan(directory + 20 + (8 * index)), offset);
        }

        int root = Directory(0, types.Length);
        for (int t = 0; t < types.Length; t++)
        {
            int typeDirectory = Directory(types[t].Names.Length, 0);
            Entry(root, t, types[t].Id, 0x8000_0000u | (uint)typeDirectory);

            for (int n = 0; n < types[t].Names.Length; n++)
            {
                (string name, var languages) = types[t].Names[n];
                int nameAt = nextString;
                BinaryPrimitives.WriteUInt16LittleEndian(section.AsSpan(nameAt), (ushort)name.Length);
                Encoding.Unicode.GetBytes(name, section.AsSpan(nameAt + 2));
                nextString += 2 + (2 * name.Length);

                int nameDirectory = Directory(0, languages.Length);
                Entry(typeDirectory, n, 0x8000_0000u | (uint)nameAt, 0x8000_0000u | (uint)nameDirectory);

                for (int l = 0; l < languages.Length; l++)
                {
                    byte[] bytes = languages[l].Data;
                    bytes.CopyTo(section.AsSpan(nextData));
                    BinaryPrimitives.WriteInt32LittleEndian(section.AsSpan(nextDataEntry), SectionRva + nextData);
                    BinaryPrimitives.WriteInt32LittleEndian(section.AsSpan(nextDataEntry + 4), bytes.Length);
                    Entry(nameDirectory, l, languages[l].Language, (uint)nextDataEntry);
                    nextDataEntry += 16;
                    nextData += Align(bytes.Length, 8);
                }
            }
        }

        return section;
    }

    private static int Align(int value, int alignment) => (value + alignment - 1) / alignment * alignment;
}
