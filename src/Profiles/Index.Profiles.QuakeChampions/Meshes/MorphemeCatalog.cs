using System.Runtime.CompilerServices;
using Assimp;
using Index.Domain.Assets.Meshes;
using Index.Domain.FileSystem;
using Serilog;

namespace Index.Profiles.QuakeChampions.Meshes;

internal sealed class MorphemeCatalog
{
  private static readonly ConditionalWeakTable<IFileSystem,MorphemeCatalog> Catalogs = new();
  private readonly Dictionary<string,Lazy<MorphemeBundle>> bundles;

  private MorphemeCatalog(IFileSystem fs)
  {
    bundles = fs.EnumerateFiles().Where(n => n.Name.StartsWith(@"[morpheme]\",StringComparison.OrdinalIgnoreCase) &&
      n.Name.EndsWith(".mrbundle",StringComparison.OrdinalIgnoreCase))
      .GroupBy(n => Path.GetFileNameWithoutExtension(n.Name),StringComparer.OrdinalIgnoreCase)
      .ToDictionary(g => g.Key, g =>
      {
        var node = g.OrderByDescending(n => n.Priority).First();
        return new Lazy<MorphemeBundle>(() => new MorphemeBundle(node));
      },StringComparer.OrdinalIgnoreCase);
  }

  internal static IReadOnlyList<ModelClip> ForModel(IFileSystem fs, string assetName, Scene scene)
  {
    string model = Path.GetFileNameWithoutExtension(assetName).ToLowerInvariant();
    if (!model.StartsWith("cc_") && !model.StartsWith("mm_")) return [];
    string champion = model.Substring(3);
    string bundleName = model.StartsWith("mm_") ? "main_menu" : "ranger";
    if (champion.StartsWith("hands_")) { bundleName = "fp_mans_hands"; champion = champion.Substring(6); }
    if (champion.StartsWith("drone")) bundleName = "drone";
    if (champion == "engineer_turret") bundleName = "turret";
    champion = champion switch
    {
      "visor" => "vizor", "strogg_infiltrator" => "strogg", "unholy_paladin" => "paladin",
      "wrack" => "raine", _ => champion
    };
    if (champion == "random") return [];
    var catalog = Catalogs.GetValue(fs, f => new MorphemeCatalog(f));
    if (!catalog.bundles.TryGetValue(bundleName,out var lazy)) return [];
    try { return Bind(lazy.Value,bundleName,champion,scene); }
    catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or OverflowException or KeyNotFoundException)
    {
      Log.Warning(ex,"Could not bind QC animation bundle {Bundle} to {Model}",bundleName,model);
      return [];
    }
  }

  private static IReadOnlyList<ModelClip> Bind(MorphemeBundle bundle,string bundleName,string champion,Scene scene)
  {
    var model = MorphemeRetarget.ReadTarget(scene.RootNode);
    // Each network animation set specifies its own rig and per-clip channel map.
    // Character source directories distinguish rigs with identical skeleton names.
    var target = bundle.Bindings.GroupBy(b => b.Rig).Select(group =>
    {
      var rig = bundle.Rigs[group.Key];
      var retarget = new MorphemeRetarget(rig,model);
      int sources = group.Count(b => b.Source.Split('\\').Contains(champion,StringComparer.OrdinalIgnoreCase));
      return new { Group = group, Retarget = retarget, Coverage = retarget.Matches / (double)rig.Bones.Length, Sources = sources };
    }).Where(x => x.Retarget.Matches >= 3).OrderByDescending(x => x.Retarget.ExactBindMatches)
      .ThenByDescending(x => x.Sources).ThenByDescending(x => x.Coverage).ThenByDescending(x => x.Retarget.Matches)
      .ThenBy(x => x.Group.Key).FirstOrDefault();
    if (target == null) return [];
    var boundNames = target.Retarget.ChannelNames;
    var clips = new List<ModelClip>();
    foreach (var binding in target.Group.DistinctBy(b => b.File))
    {
      var channels = binding.Channels.Select(c => c != 0 && c < boundNames.Length ? boundNames[c] : "").ToArray();
      if (!channels.Any(s => s.Length > 0)) continue;
      string label = binding.Source.Replace(@"$(RootDir)\animation\","",StringComparison.OrdinalIgnoreCase)
        .Replace('\\','/').Replace(".xmd","",StringComparison.OrdinalIgnoreCase);
      string file = binding.File;
      clips.Add(new ModelClip($"{bundleName}/{file}",label,binding.Seconds,
        () => target.Retarget.Apply(MorphemeDecoder.Decode(bundle.Files[file],file,channels,scene))));
    }
    return clips.OrderBy(c => c.Name,StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Id,StringComparer.Ordinal).ToArray();
  }
}
