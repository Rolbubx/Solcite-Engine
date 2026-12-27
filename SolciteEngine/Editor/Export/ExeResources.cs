using System.Buffers.Binary;
using System.Text;

namespace SolciteEngine.Editor.Export;

/// <summary>
/// Gives the player's Windows exe the game's icon and makes it a program without a terminal, on any system. The exe's resources (a tree of
/// types, names and languages) are written again in a section added at the end of the file.
/// </summary>
public static class ExeResources
{
    private const int IconType = 3, IconGroupType = 14, VersionType = 16;
    private const int SectionHeaderSize = 40;
    internal const int SubsystemOffset = 68;   // in the optional header
    internal const ushort WindowedProgram = 2;   // 3: a console program, which Windows opens a terminal for

    internal sealed record Resource(object Type, object Name, int Language, byte[] Data);   // Type and Name: int or string

    /// <summary>
    /// Puts <paramref name="ico"/> (an .ico file, or null for none) in <paramref name="exe"/>. The player's version
    /// information goes too: without it Windows shows the file's name, which is the game's.
    /// </summary>
    public static void Rewrite(string exe, byte[]? ico)
    {
        byte[] file = File.ReadAllBytes(exe);
        var resources = Read(file);
        int pe = Int32(file, 0x3C), optional = pe + 24;
        int sections = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(pe + 6));
        int table = optional + BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(pe + 20));
        int sectionAlignment = Int32(file, optional + 32), fileAlignment = Int32(file, optional + 36);
        int resourceEntry = optional + 112 + 2 * 8, certificateEntry = optional + 112 + 4 * 8;

        resources.RemoveAll(r => r.Type is VersionType || ico != null && r.Type is (IconType or IconGroupType));
        if (ico != null) AddIcon(resources, ico);

        int header = table + sections * SectionHeaderSize;
        if (header + SectionHeaderSize > Int32(file, optional + 60)) throw new InvalidDataException("The player's header has no room for the icon.");
        int last = header - SectionHeaderSize;
        int rva = Align(Int32(file, last + 12) + Int32(file, last + 8), sectionAlignment);
        int start = Align(file.Length, fileAlignment);

        byte[] data = Write(resources, rva);
        int rawSize = Align(data.Length, fileAlignment);
        Array.Resize(ref file, start + rawSize);
        data.CopyTo(file, start);

        Encoding.ASCII.GetBytes(".rsrc2").CopyTo(file, header);
        Put(file, header + 8, data.Length);
        Put(file, header + 12, rva);
        Put(file, header + 16, rawSize);
        Put(file, header + 20, start);
        Put(file, header + 36, 0x40000040);   // initialized data, readable
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(pe + 6), (ushort)(sections + 1));
        Put(file, optional + 56, Align(rva + data.Length, sectionAlignment));   // SizeOfImage
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(optional + SubsystemOffset), WindowedProgram);   // the player is a console program
        Put(file, optional + 64, 0);   // checksum: not checked for programs
        Put(file, resourceEntry, rva);
        Put(file, resourceEntry + 4, data.Length);
        Put(file, certificateEntry, 0);   // a signature would no longer be valid
        Put(file, certificateEntry + 4, 0);
        File.WriteAllBytes(exe, file);
    }

    /// <summary>An .ico file is a group resource (the list of sizes) and one icon resource per size.</summary>
    private static void AddIcon(List<Resource> resources, byte[] ico)
    {
        int count = BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(4));
        var group = new MemoryStream();
        group.Write(ico, 0, 6);
        for (int i = 0; i < count; i++)
        {
            var entry = ico.AsSpan(6 + 16 * i, 16);
            int size = BinaryPrimitives.ReadInt32LittleEndian(entry[8..]), offset = BinaryPrimitives.ReadInt32LittleEndian(entry[12..]);
            resources.Add(new Resource(IconType, i + 1, 0, ico.AsSpan(offset, size).ToArray()));
            group.Write(entry[..12]);
            group.WriteByte((byte)(i + 1));   // the icon resource's id instead of the offset in the file
            group.WriteByte((byte)((i + 1) >> 8));
        }
        resources.Add(new Resource(IconGroupType, 32512, 0, group.ToArray()));   // IDI_APPLICATION: also the console window's icon
    }

    /// <summary>The resources of a 64-bit Windows program.</summary>
    internal static List<Resource> Read(byte[] file)
    {
        var resources = new List<Resource>();
        int pe = Int32(file, 0x3C), optional = pe + 24;
        if (BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(optional)) != 0x20B) throw new InvalidDataException("The player is not a 64-bit Windows program.");
        int sections = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(pe + 6));
        int table = optional + BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(pe + 20));
        int rva = Int32(file, optional + 112 + 2 * 8);
        if (rva == 0) return resources;

        int Offset(int address)
        {
            for (int i = 0; i < sections; i++)
            {
                int section = table + i * SectionHeaderSize, start = Int32(file, section + 12);
                if (address >= start && address < start + Int32(file, section + 16)) return address - start + Int32(file, section + 20);
            }
            throw new InvalidDataException("The player's resources are damaged.");
        }

        int root = Offset(rva);
        List<(object Id, int Target)> Entries(int directory)
        {
            int count = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(directory + 12)) + BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(directory + 14));
            var entries = new List<(object, int)>();
            for (int i = 0; i < count; i++)
            {
                int id = Int32(file, directory + 16 + 8 * i), target = root + (Int32(file, directory + 20 + 8 * i) & 0x7FFFFFFF);
                if (id >= 0) { entries.Add((id, target)); continue; }
                int name = root + (id & 0x7FFFFFFF);
                entries.Add((Encoding.Unicode.GetString(file, name + 2, 2 * BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(name))), target));
            }
            return entries;
        }

        foreach (var (type, names) in Entries(root))
            foreach (var (name, languages) in Entries(names))
                foreach (var (language, data) in Entries(languages))
                    resources.Add(new Resource(type, name, (int)language, file.AsSpan(Offset(Int32(file, data)), Int32(file, data + 4)).ToArray()));
        return resources;
    }

    /// <summary>The section: the directories (types, names, languages), then the data descriptions, the names and the data.</summary>
    private static byte[] Write(List<Resource> resources, int rva)
    {
        // Windows searches the entries: names first, then numbers, both sorted
        static IEnumerable<IGrouping<object, Resource>> Sorted(IEnumerable<Resource> items, Func<Resource, object> key) =>
            items.GroupBy(key).OrderBy(g => g.Key is int).ThenBy(g => g.Key as string, StringComparer.Ordinal).ThenBy(g => g.Key as int? ?? 0);

        var types = Sorted(resources, r => r.Type).Select(t => (t.Key, Names: Sorted(t, r => r.Name).Select(n => (n.Key, Items: n.OrderBy(r => r.Language).ToList())).ToList())).ToList();
        var ordered = types.SelectMany(t => t.Names).SelectMany(n => n.Items).ToList();
        int names = 16 + 8 * types.Count;
        int languages = names + types.Sum(t => 16 + 8 * t.Names.Count);
        int descriptions = languages + types.Sum(t => t.Names.Sum(n => 16 + 8 * n.Items.Count));
        int strings = descriptions + 16 * ordered.Count;

        var text = new MemoryStream();
        var directories = new MemoryStream();
        void Int(int value) => directories.Write(BitConverter.GetBytes(value));
        void Directory(IReadOnlyCollection<object> ids)
        {
            Int(0); Int(0); Int(0);
            directories.Write(BitConverter.GetBytes((ushort)ids.Count(i => i is string)));
            directories.Write(BitConverter.GetBytes((ushort)ids.Count(i => i is int)));
        }
        int Id(object id)
        {
            if (id is int number) return number;
            int at = strings + (int)text.Length;
            text.Write(BitConverter.GetBytes((ushort)((string)id).Length));
            text.Write(Encoding.Unicode.GetBytes((string)id));
            return at | int.MinValue;
        }

        Directory(types.Select(t => t.Key).ToList());
        int next = names;
        foreach (var type in types) { Int(Id(type.Key)); Int(next | int.MinValue); next += 16 + 8 * type.Names.Count; }
        next = languages;
        foreach (var type in types)
        {
            Directory(type.Names.Select(n => n.Key).ToList());
            foreach (var name in type.Names) { Int(Id(name.Key)); Int(next | int.MinValue); next += 16 + 8 * name.Items.Count; }
        }
        next = descriptions;
        foreach (var name in types.SelectMany(t => t.Names))
        {
            Directory(name.Items.Select(r => (object)r.Language).ToList());
            foreach (var item in name.Items) { Int(item.Language); Int(next); next += 16; }
        }
        int data = Align(strings + (int)text.Length, 8);
        foreach (var item in ordered)
        {
            Int(rva + data); Int(item.Data.Length); Int(0); Int(0);
            data = Align(data + item.Data.Length, 8);
        }

        var section = new byte[data];
        directories.ToArray().CopyTo(section, 0);
        text.ToArray().CopyTo(section, strings);
        data = Align(strings + (int)text.Length, 8);
        foreach (var item in ordered)
        {
            item.Data.CopyTo(section, data);
            data = Align(data + item.Data.Length, 8);
        }
        return section;
    }

    private static int Align(int value, int to) => (value + to - 1) / to * to;
    private static int Int32(byte[] file, int at) => BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at));
    private static void Put(byte[] file, int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(at), value);
}
