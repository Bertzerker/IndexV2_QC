using System.Numerics;
using System.Text;
using Assimp;
using Index.Textures;
using Matrix = System.Numerics.Matrix4x4;
using Quat = System.Numerics.Quaternion;

namespace Index.Domain.Assets.Meshes;

public sealed record IqmExportResult( int Meshes, int Vertices, int Triangles, int Joints, int Animations );

public static partial class IqmModelWriter
{
  // QC characters face +Z with +X to their left and +Y up. Quake uses +X, +Y and +Z respectively.
  private static readonly Matrix ToQuake = new( 0,32,0,0, 0,0,32,0, 32,0,0,0, 0,0,0,1 );
  private readonly record struct Instance( Mesh Mesh, Node? RigidJoint, Matrix World );
  private readonly record struct Vertex( Vector3 Position, Vector2 Uv, Vector3 Normal, uint Joints, uint Weights );
  private readonly record struct Surface( string Name, string Material, int FirstVertex, int Vertices, int FirstTriangle, int Triangles );
  private readonly record struct Joint( Node Node, int Parent, Vector3 Offset, Quat Rotation, Vector3 Scale, Matrix InverseBind )
  {
    public string Name => Node.Name;
  }

  public static IqmExportResult Write( string path, IMeshAsset asset, bool overwrite = false,
    CancellationToken cancellation = default, IReadOnlySet<int>? visibleMeshes = null, IReadOnlyList<Animation>? animationClips = null )
    => WriteModel( path, asset, overwrite, cancellation, visibleMeshes, null, animationClips );

  public static IqmExportResult WriteWithTextures( string path, IMeshAsset asset, IDxgiTextureService images,
    bool overwrite = false, CancellationToken cancellation = default, IReadOnlySet<int>? visibleMeshes = null, IReadOnlyList<Animation>? animationClips = null )
  {
    var file = Path.GetFullPath( path );
    return QuakeMapPackage.PublishWithTextures( Path.GetDirectoryName( file )!, Path.GetFileName( file ),
      asset, overwrite, false, images, cancellation,
      (staged, shaders) => WriteModel( staged, asset, false, cancellation, visibleMeshes, shaders, animationClips ) );
  }

  private static IqmExportResult WriteModel( string path, IMeshAsset asset, bool overwrite,
    CancellationToken cancellation, IReadOnlySet<int>? visibleMeshes, ISet<string>? shaders, IReadOnlyList<Animation>? animationClips )
  {
    if ( asset.IsLevel ) throw new InvalidDataException( "Choose a model template for IQM export." );
    var scene = asset.AssimpScene;
    if ( scene?.RootNode == null ) throw new InvalidDataException( "The model has no scene." );
    var clips = animationClips ?? scene.Animations;
    var targetNames = clips.SelectMany(c => c.NodeAnimationChannels).Select(c => c.NodeName).ToHashSet();
    if ( !overwrite && File.Exists( path ) ) throw new IOException( $"Model already exists: {path}" );
    var instances = new List<Instance>();
    var hierarchy = new List<(Node Node, Matrix World)>();
    var pending = new Stack<(Node Node, Matrix Parent)>();
    pending.Push( (scene.RootNode, Matrix.Identity) );
    while ( pending.TryPop( out var item ) )
    {
      cancellation.ThrowIfCancellationRequested();
      var world = ToNumerics( item.Node.Transform ) * item.Parent;
      hierarchy.Add( (item.Node, world) );
      for ( int i = item.Node.ChildCount - 1; i >= 0; i-- )
        pending.Push( (item.Node.Children[i], world) );
      foreach ( var index in item.Node.MeshIndices )
      {
        var mesh = scene.Meshes[index];
        var visible = visibleMeshes?.Contains( index ) ?? ( !item.Node.Metadata.ContainsKey( IMeshAsset.HiddenInPreview )
          && !asset.LodMeshNames.Contains( mesh.Name ) && !asset.VolumeMeshNames.Contains( mesh.Name ) );
        if (!visible || !mesh.HasFaces) continue;
        var rigidJoint = !mesh.HasBones && item.Node.Metadata.ContainsKey(IMeshAsset.RigidAttachment)
          ? item.Node.Parent : null;
        // A static shear is already baked into these vertices. Rigidly attach them to
        // the parent instead of trying to encode the shear as an IQM joint pose.
        while (rigidJoint?.Parent != null && !targetNames.Contains(rigidJoint.Name) &&
          !Matrix.Decompose(ToNumerics(rigidJoint.Transform),out _,out _,out _))
          rigidJoint = rigidJoint.Parent;
        instances.Add( new( mesh, rigidJoint, world ) );
      }
    }

    // Effects can animate unweighted locators even when the template also carries geometry.
    bool locatorClip = !scene.HasMeshes && clips.Count > 0;
    var locators = hierarchy.Select(h => h.Node).Where(n => targetNames.Contains(n.Name) &&
      (locatorClip || n.Metadata.ContainsKey(IMeshAsset.AnimationLocator)));
    var joints = BindSkeleton( instances, hierarchy, clips.Count > 0, locators );
    var ids = joints.Select( (joint, i) => (joint.Name, i) ).ToDictionary( x => x.Name, x => x.i );
    var vertices = new List<Vertex>();
    var triangles = new List<int>();
    var surfaces = new List<Surface>();
    foreach ( var instance in instances )
    {
      cancellation.ThrowIfCancellationRequested();
      var mesh = instance.Mesh;
      var material = (uint)mesh.MaterialIndex < scene.MaterialCount ? scene.Materials[mesh.MaterialIndex] : null;
      var diffuse = material?.TextureDiffuse.FilePath;
      var shader = QuakeMapWriter.ShaderName( string.IsNullOrWhiteSpace( diffuse ) ? material?.Name : diffuse );
      shaders?.Add( shader );
      AddSurface( instance, ids, "textures/qc/" + shader, vertices, triangles, surfaces, cancellation );
    }
    if ( surfaces.Count == 0 && !(locatorClip && joints.Count > 0) )
      throw new InvalidDataException( "The model has no visible triangle surfaces or selected locator animation." );
    var directory = Path.GetDirectoryName( Path.GetFullPath( path ) )!;
    Directory.CreateDirectory( directory );
    var temporary = Path.Combine( directory, Guid.NewGuid().ToString( "N" ) + ".tmp" );
    try
    {
      using ( var stream = new FileStream( temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None ) )
      using ( var writer = new BinaryWriter( stream, Encoding.UTF8, true ) )
        WriteBinary( writer, vertices, triangles, surfaces, joints, clips, cancellation );
      cancellation.ThrowIfCancellationRequested();
      File.Move( temporary, path, overwrite );
    }
    finally { File.Delete( temporary ); }
    return new( surfaces.Count, vertices.Count, triangles.Count / 3, joints.Count, clips.Count );
  }

  private static Matrix ToNumerics( Assimp.Matrix4x4 a ) =>
    new( a.A1,a.B1,a.C1,a.D1, a.A2,a.B2,a.C2,a.D2, a.A3,a.B3,a.C3,a.D3, a.A4,a.B4,a.C4,a.D4 );

  private static List<Joint> BindSkeleton( List<Instance> instances, List<(Node Node, Matrix World)> hierarchy,
    bool animated, IEnumerable<Node> locators )
  {
    var result = new List<Joint>();
    if ( !animated && !instances.Any( i => i.RigidJoint != null || i.Mesh.Bones.Any( b => b.HasVertexWeights ) ) ) return result;
    var needed = instances.SelectMany( i => i.Mesh.Bones ).Where( b => b.HasVertexWeights ).Select( b => b.Name ).ToHashSet();
    needed.UnionWith(instances.Where(i => i.RigidJoint != null).Select(i => i.RigidJoint.Name));
    var weighted = new HashSet<string>(needed);
    foreach (var node in locators)
      for (var parent = node; parent?.Parent != null; parent = parent.Parent)
        needed.Add(parent.Name);
    var byName = new Dictionary<string, Node>();
    foreach ( var (node, _) in hierarchy )
      if ( needed.Contains( node.Name ) && (!byName.ContainsKey( node.Name ) || byName[node.Name].HasMeshes && !node.HasMeshes) )
        byName[node.Name] = node;
    if ( byName.Count != needed.Count )
      throw new InvalidDataException( "Skin references missing bind nodes: " + string.Join( ", ", needed.Except( byName.Keys ) ) );
    Matrix.Invert( ToQuake, out var fromQuake );
    var included = new Dictionary<Node, (int Id, Matrix World)>();
    foreach ( var (node, _) in hierarchy )
    {
      if ( !byName.TryGetValue( node.Name, out var jointNode ) || jointNode != node ) continue;
      if (weighted.Contains(node.Name) && result.Count > byte.MaxValue)
        throw new InvalidDataException($"Weighted joint {node.Name} exceeds the 8-bit IQM blend index range.");
      var source = ToNumerics(node.Transform);
      var parent = node.Parent;
      while (parent != null && !included.ContainsKey(parent))
      {
        source *= ToNumerics(parent.Transform);
        parent = parent.Parent;
      }
      var local = fromQuake * source * ToQuake;
      if (!Matrix.Decompose(local,out var scale,out var rotation,out var translation))
        throw new InvalidDataException( $"Invalid joint bind transform: {node.Name}" );
      if (!weighted.Contains(node.Name) && !Matrix.Invert(local,out _))
      {
        // A locator can start collapsed. IQM consumers invert the reference pose;
        // the animation frames retain the original scale, including exact zeros.
        if (scale.X == 0) scale.X = 1;
        if (scale.Y == 0) scale.Y = 1;
        if (scale.Z == 0) scale.Z = 1;
        local = Matrix.CreateScale(scale) * Matrix.CreateFromQuaternion(rotation) * Matrix.CreateTranslation(translation);
      }
      var bind = parent == null ? local : local * included[parent].World;
      if (!Matrix.Invert(bind,out var inverse))
        throw new InvalidDataException($"Singular joint bind transform: {node.Name}");
      included.Add( node, (result.Count, bind) );
      result.Add( new( node, parent == null ? -1 : included[parent].Id, translation, Quat.Normalize( rotation ), scale, inverse ) );
    }
    return result;
  }

  private static (uint Joints, uint Weights)[] Skin( Mesh mesh, Dictionary<string,int> ids )
  {
    var skin = new (uint,uint)[mesh.VertexCount];
    if ( ids.Count == 0 ) return skin;
    var influences = new List<(int Id, float Weight)>?[mesh.VertexCount];
    foreach ( var bone in mesh.Bones )
    {
      if ( !bone.HasVertexWeights ) continue;
      var id = ids[bone.Name];
      foreach ( var value in bone.VertexWeights )
      {
        if ( (uint)value.VertexID >= mesh.VertexCount || !float.IsFinite( value.Weight ) || value.Weight < 0 )
          throw new InvalidDataException( $"Invalid skin weight in {mesh.Name}." );
        if ( value.Weight == 0 ) continue;
        (influences[value.VertexID] ??= new()).Add( (id, value.Weight) );
      }
    }
    for ( var i = 0; i < skin.Length; i++ )
    {
      var list = influences[i];
      if ( list == null ) continue; // Unreferenced vertices never enter the output.
      var top = list.GroupBy( x => x.Id ).Select( g => (Id:g.Key, Weight:g.Sum( x => x.Weight )) )
        .OrderByDescending( x => x.Weight ).ThenBy( x => x.Id ).Take( 4 ).ToArray();
      var total = top.Sum( x => (double)x.Weight );
      uint indices = 0, weights = 0;
      double cumulative = 0;
      int used = 0;
      for ( var j = 0; j < top.Length; j++ )
      {
        cumulative += top[j].Weight;
        var end = (int)Math.Round( 255 * cumulative / total );
        indices |= (uint)top[j].Id << (8*j);
        weights |= (uint)(end-used) << (8*j);
        used = end;
      }
      skin[i] = (indices, weights);
    }
    return skin;
  }

  private static void AddSurface( Instance instance, Dictionary<string,int> ids, string material,
    List<Vertex> output, List<int> triangles, List<Surface> surfaces, CancellationToken cancellation )
  {
    var mesh = instance.Mesh;
    var transform = instance.World * ToQuake;
    if ( !Matrix.Invert( transform, out var inverse ) ) throw new InvalidDataException( $"Singular mesh transform: {mesh.Name}" );
    var normalMatrix = Matrix.Transpose( inverse );
    var reflected = transform.GetDeterminant() < 0;
    var positions = mesh.Vertices.Select( v => Vector3.Transform( new Vector3( v.X,v.Y,v.Z ), transform ) ).ToArray();
    var normals = new Vector3[mesh.VertexCount];
    var skin = Skin( mesh, ids );
    if ( instance.RigidJoint != null )
      System.Array.Fill( skin, ((uint)ids[instance.RigidJoint.Name], 255u) );
    var uv = mesh.TextureCoordinateChannels[0];
    var local = new List<(int A, int B, int C)>();
    foreach ( var face in mesh.Faces )
    {
      cancellation.ThrowIfCancellationRequested();
      for ( int i = 2; i < face.IndexCount; i++ )
      {
        var a = face.Indices[0]; var b = face.Indices[i-1]; var c = face.Indices[i];
        if ( (uint)a >= positions.Length || (uint)b >= positions.Length || (uint)c >= positions.Length )
          throw new InvalidDataException( $"Invalid triangle index in {mesh.Name}." );
        var n = Vector3.Cross( positions[b]-positions[a], positions[c]-positions[a] );
        if ( !float.IsFinite( n.LengthSquared() ) ) throw new InvalidDataException( $"Invalid geometry in {mesh.Name}." );
        if ( n.LengthSquared() == 0 ) continue;
        if ( reflected ) n = -n;
        normals[a] += n; normals[b] += n; normals[c] += n;
        local.Add( reflected ? (a,b,c) : (a,c,b) ); // IQM front faces are clockwise.
      }
    }
    var lookup = new Dictionary<int, int>();
    var startVertex = output.Count;
    var startTriangle = triangles.Count / 3;
    foreach ( var (a,b,c) in local )
    {
      // FnQL's renderer uses shared tessellation buffers (2,000 vertices / 12,000 indices).
      var needed = (lookup.ContainsKey(a) ? 0 : 1) + (lookup.ContainsKey(b) ? 0 : 1) + (lookup.ContainsKey(c) ? 0 : 1);
      if ( lookup.Count + needed >= 2000 || triangles.Count / 3 - startTriangle >= 3999 ) Flush();
      Add( a ); Add( b ); Add( c );
    }
    Flush();

    void Add( int i )
    {
      if ( !lookup.TryGetValue( i, out var index ) )
      {
        var normal = normals[i];
        if ( i < mesh.Normals.Count )
        {
          var n = mesh.Normals[i];
          var source = Vector3.TransformNormal( new Vector3( n.X,n.Y,n.Z ), normalMatrix );
          if ( float.IsFinite( source.LengthSquared() ) && source.LengthSquared() > 0 ) normal = source;
        }
        if ( normal.LengthSquared() == 0 ) normal = Vector3.UnitZ;
        var uv0 = i < uv.Count ? new Vector2( uv[i].X,uv[i].Y ) : Vector2.Zero;
        if ( !float.IsFinite( uv0.X ) || !float.IsFinite( uv0.Y ) ) throw new InvalidDataException( $"Invalid UV in {mesh.Name}." );
        if ( ids.Count > 0 && skin[i].Weights == 0 ) throw new InvalidDataException( $"Unbound vertex {i} on {mesh.Name}." );
        index = output.Count;
        output.Add( new( positions[i], uv0, Vector3.Normalize( normal ), skin[i].Joints, skin[i].Weights ) );
        lookup.Add( i, index );
      }
      triangles.Add( index );
    }
    void Flush()
    {
      if ( lookup.Count == 0 ) return;
      surfaces.Add( new( mesh.Name, material, startVertex, lookup.Count, startTriangle, triangles.Count/3-startTriangle ) );
      lookup.Clear();
      startVertex = output.Count;
      startTriangle = triangles.Count/3;
    }
  }

  private static void WriteBinary( BinaryWriter w, List<Vertex> vertices, List<int> triangles,
    List<Surface> surfaces, List<Joint> joints, IReadOnlyList<Animation> clips, CancellationToken cancellation )
  {
    w.Write( new byte[124] );
    int Offset() => checked( (int)w.BaseStream.Position );
    var names = new Dictionary<string,int>();
    var text = Offset();
    w.Write( (byte)0 );
    foreach ( var name in surfaces.SelectMany( s => new[]{ s.Name,s.Material } ).Concat( joints.Select( j=>j.Name ) )
      .Concat( clips.Select( c => c.Name ) ).Distinct() )
    {
      names.Add( name, Offset()-text );
      w.Write( Encoding.UTF8.GetBytes( name.Replace( "\0", "" ) ) );
      w.Write( (byte)0 );
    }
    var textSize = Offset()-text;
    while ( Offset()%4 != 0 ) w.Write( (byte)0 );
    var meshes = surfaces.Count > 0 ? Offset() : 0;
    foreach ( var s in surfaces )
    {
      w.Write( names[s.Name] ); w.Write( names[s.Material] ); w.Write( s.FirstVertex ); w.Write( s.Vertices );
      w.Write( s.FirstTriangle ); w.Write( s.Triangles );
    }
    var faces = triangles.Count > 0 ? Offset() : 0;
    foreach ( var index in triangles ) w.Write( index );
    var bones = joints.Count == 0 ? 0 : Offset();
    foreach ( var j in joints )
    {
      w.Write( names[j.Name] ); w.Write( j.Parent ); Vec( j.Offset );
      w.Write( j.Rotation.X ); w.Write( j.Rotation.Y ); w.Write( j.Rotation.Z ); w.Write( j.Rotation.W ); Vec( j.Scale );
    }
    var arrays = new List<(int Type, int Format, int Size, int Offset)>();
    Array( 0,7,3,v => Vec( v.Position ) );
    Array( 1,7,2,v => { w.Write( v.Uv.X ); w.Write( v.Uv.Y ); } );
    Array( 2,7,3,v => Vec( v.Normal ) );
    if ( joints.Count > 0 ) { Array( 4,1,4,v=>w.Write(v.Joints) ); Array( 5,1,4,v=>w.Write(v.Weights) ); }
    var descriptors = arrays.Count > 0 ? Offset() : 0;
    foreach ( var a in arrays ) { w.Write(a.Type); w.Write(0); w.Write(a.Format); w.Write(a.Size); w.Write(a.Offset); }
    var anim = WriteAnimations( w, names, vertices, joints, clips, cancellation );
    var size = Offset();
    w.BaseStream.Position = 0;
    w.Write( Encoding.ASCII.GetBytes( "INTERQUAKEMODEL\0" ) );
    foreach ( var field in new[]{2,size,0,textSize,text,surfaces.Count,meshes,arrays.Count,vertices.Count,descriptors,
      triangles.Count/3,faces,0,joints.Count,bones,clips.Count == 0 ? 0 : joints.Count,anim.Poses,clips.Count,anim.Anims,
      anim.Count,anim.Channels,anim.Frames,anim.Bounds,0,0,0,0} ) w.Write( field );

    void Vec( Vector3 v ) { w.Write( v.X ); w.Write( v.Y ); w.Write( v.Z ); }
    void Array( int type, int format, int n, Action<Vertex> write )
    {
      if (vertices.Count == 0) return;
      cancellation.ThrowIfCancellationRequested();
      arrays.Add( (type,format,n,Offset()) );
      foreach ( var v in vertices ) write( v );
    }
  }
}
