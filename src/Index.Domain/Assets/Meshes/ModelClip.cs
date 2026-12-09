namespace Index.Domain.Assets.Meshes;

/// <summary>Catalog entry for a model-bound clip. External samples are decoded on selection.</summary>
public sealed record ModelClip(string Id, string Name, double Duration, Func<Assimp.Animation> Read)
{
  public Assimp.Animation Load() => Read();
  public static ModelClip FromAnimation(Assimp.Animation clip) =>
    new("tpl:" + clip.Name, clip.Name, clip.DurationInTicks / clip.TicksPerSecond, () => clip);
}
