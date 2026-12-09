using System.Buffers.Binary;
using System.Text;
using Index.Domain.FileSystem;

namespace Index.Profiles.QuakeChampions.Meshes;

/// <summary>QC S3DB member directory and the x64 Morpheme network definition used by its clips.</summary>
internal sealed class MorphemeBundle
{
  internal sealed record Binding(string File, string Source, uint Rig, ushort[] Channels, double Seconds);
  internal readonly Dictionary<uint,MorphemeRig> Rigs = new();
  internal readonly List<Binding> Bindings = new();
  internal readonly Dictionary<string,ReadOnlyMemory<byte>> Files = new(StringComparer.OrdinalIgnoreCase);

  private static uint U(ReadOnlySpan<byte> b, int p) => BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(p,4));
  private static ushort H(ReadOnlySpan<byte> b, int p) => BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(p,2));
  private static int Offset(ReadOnlySpan<byte> b, int p) =>
    checked((int)BinaryPrimitives.ReadUInt64LittleEndian(b.Slice(p,8)));
  private static int Size(ReadOnlySpan<byte> b, int p) => checked((int)U(b,p));
  private static int Align(int p, int a) => checked((p+a-1) & -a);
  private static int Count(int n, int max)
    => n >= 0 && n <= max ? n : throw new InvalidDataException("Invalid Morpheme table size.");

  internal MorphemeBundle(IFileSystemNode node)
  {
    using var input = node.Open();
    int size = Count(checked((int)input.Length), 256 * 1024 * 1024);
    byte[] bytes = new byte[size];
    input.ReadExactly(bytes);
    if (!bytes.AsSpan(0,4).SequenceEqual("S3DB"u8)) throw new InvalidDataException("Invalid QC animation bundle.");
    var names = new string[Count(Size(bytes,11), 65536)];
    int p = 20;
    for (int i = 0; i < names.Length; ++i)
    {
      int length = Count(Size(bytes,p), 4096);
      names[i] = Encoding.UTF8.GetString(bytes,p+4,length);
      p = checked(p + 4 + length);
    }
    if (bytes[p++] != 1) throw new InvalidDataException("Unknown QC animation directory version.");
    int start = checked(p + 4 * names.Length);
    foreach (var name in names)
    {
      int length = Size(bytes,p);
      Files.Add(name, bytes.AsMemory(start,length));
      p += 4;
      start = checked(start+length);
    }
    if (start != bytes.Length) throw new InvalidDataException("Incomplete QC animation directory.");
    ReadNetwork(Files[Path.GetFileNameWithoutExtension(node.Name) + ".nmb"]);
  }

  private static string[] Strings(ReadOnlySpan<byte> table)
  {
    int count = Count(Size(table,0), 100000);
    var result = new string[count];
    int offsets = Offset(table,8);
    var pool = table.Slice(Offset(table,16), Size(table,4));
    for (int i = 0; i < count; ++i)
    {
      var value = pool.Slice(Size(table,offsets+i*4));
      int end = value.IndexOf((byte)0);
      if (end < 0) throw new InvalidDataException("Unterminated Morpheme string.");
      result[i] = Encoding.UTF8.GetString(value[..end]);
    }
    return result;
  }

  private void ReadNetwork(ReadOnlyMemory<byte> data)
  {
    var bytes = data.Span;
    var maps = new Dictionary<uint,(int Bones, ushort[] Channels)>();
    ReadOnlyMemory<byte> network = default;
    string[] files = [], paths = [];
    for (int p = 0; p < bytes.Length;)
    {
      if (U(bytes,p) != 25 || U(bytes,p+4) != 10) throw new InvalidDataException("Unknown QC network packet.");
      uint type = U(bytes,p+8), id = U(bytes,p+12);
      int length = Size(bytes,p+32), align = Count(Size(bytes,p+36),256);
      if (align == 0 || (align & (align-1)) != 0) throw new InvalidDataException("Invalid Morpheme packet alignment.");
      int start = Align(checked(p+40),align);
      var payload = bytes.Slice(start,length);
      p = Align(checked(start+length),4);
      switch (type)
      {
        case 1:
          Rigs.Add(id, new MorphemeRig(payload,Strings(payload[Offset(payload,64)..])));
          break;
        case 2 when U(payload,0) is 0 or 1:
          int bones = Size(payload,Offset(payload,8));
          var map = payload[Offset(payload,32)..];
          int count = Count(Size(map,0),8192);
          var channels = new ushort[count];
          int indices = Offset(map,8);
          if (U(payload,0) == 0)
          {
            // Sparse entries store (rig index, animation channel), including gaps in animation indices.
            int slots = 0;
            for (int j = 0; j < count; ++j) slots = Math.Max(slots,H(map,indices+4*j+2)+1);
            channels = new ushort[Count(slots,8192)];
            for (int j = 0; j < count; ++j) channels[H(map,indices+4*j+2)] = H(map,indices+4*j);
          }
          else
            for (int j = 0; j < channels.Length; ++j) channels[j] = H(map,indices+2*j);
          maps.Add(id,(bones,channels));
          break;
        case 10: network = data.Slice(start,length); break;
        case 13:
          files = Strings(payload[Offset(payload,0)..]);
          paths = Strings(payload[Offset(payload,16)..]);
          break;
      }
    }
    var net = network.Span;
    int sets = Count(H(net,184),1024);
    if (sets == 0 || paths.Length != files.Length) throw new InvalidDataException("Incomplete QC animation network.");
    var rigs = new uint[sets];
    var seen = new HashSet<(int,uint,uint)>();
    int nodeCount = Count(Size(net,168),100000), table = Offset(net,176);
    for (int index = 0; index < nodeCount; ++index)
    {
      int node = Offset(net,table+8*index);
      uint type = U(net,node);
      if (type != 9 && type != 104) continue;
      int handles = H(net,node+26), first = checked(node+Offset(net,node+72));
      if (handles == 0 || handles % sets != 0) continue;
      int perSet = handles / sets;
      for (int j = 0; j < handles; ++j)
      {
        int handle = checked(first+16*j);
        int length = Size(net,handle+8);
        if (length < 20) continue;
        var attr = net.Slice(checked(handle+Offset(net,handle)),length);
        int set = j / perSet;
        switch (U(attr,8))
        {
          case 0x16ffff when type == 9: rigs[set] = U(attr,16); break;
          case 0x17ffff when length >= 140:
            int file = Size(attr,116);
            uint mapId = U(attr,120), rigId = rigs[set];
            if ((uint)file >= files.Length || !maps.TryGetValue(mapId,out var map) ||
                !Rigs.TryGetValue(rigId,out var rig) || rig.Bones.Length != map.Bones ||
                !Files.TryGetValue(files[file],out var samples) || !seen.Add((file,rigId,mapId))) continue;
            double seconds = BitConverter.Int32BitsToSingle(unchecked((int)U(samples.Span,24)));
            if (double.IsFinite(seconds) && seconds >= 0)
              Bindings.Add(new(files[file],paths[file],rigId,map.Channels,seconds));
            break;
        }
      }
    }
  }
}
