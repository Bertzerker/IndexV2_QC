using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Assimp;
using Matrix = Assimp.Matrix4x4;

namespace Index.Domain.Assets.Meshes;

internal static class QuakeMapWriter
{
  internal readonly record struct ControlPoint( Vector3 Position, Vector2 UV )
  {
    public static ControlPoint Midpoint( ControlPoint a, ControlPoint b ) =>
      new( a.Position * 0.5f + b.Position * 0.5f, a.UV * 0.5f + b.UV * 0.5f );

    public bool IsFinite => float.IsFinite( Position.X ) && float.IsFinite( Position.Y ) && float.IsFinite( Position.Z );

    public override string ToString() => string.Create( CultureInfo.InvariantCulture,
      $"( {Position.X:0.######} {Position.Y:0.######} {Position.Z:0.######} {UV.X:0.######} {UV.Y:0.######} )" );
  }

  internal readonly record struct MapTriangle( string Shader, ControlPoint A, ControlPoint B, ControlPoint C );

  public static (long Written, long Skipped, long Reduced) Write( string path, Scene scene, MeshExportFormat format,
    float units, ISet<string> excluded, bool overwrite, CancellationToken cancellation, int patchBudget = 0,
    ISet<string>? usedShaders = null )
  {
    if ( !format.IsQuakeMap() || !float.IsFinite( units ) || units <= 0 )
      throw new ArgumentException( "Choose a Quake map format and a positive, finite unit scale." );
    if ( scene?.RootNode == null )
      throw new InvalidDataException( "The scene has no root node." );
    if ( !overwrite && File.Exists( path ) )
      throw new IOException( $"Map already exists: {path}. Select Overwrite Existing to update it." );

    if ( patchBudget < 0 ) throw new ArgumentOutOfRangeException( nameof( patchBudget ) );
    var directory = Path.GetDirectoryName( Path.GetFullPath( path ) )!;
    Directory.CreateDirectory( directory );
    var temp = Path.Combine( directory, Path.GetRandomFileName() );
    long written = 0, skipped = 0, valid = 0;
    try
    {
      using ( var file = new FileStream( temp, FileMode.CreateNew, FileAccess.Write, FileShare.None ) )
      using ( var writer = new StreamWriter( file, new UTF8Encoding( false ), 65536 ) )
      {
        writer.NewLine = "\n";
        if ( format == MeshExportFormat.Quake4Map )
          writer.WriteLine( "Version 3" );
        writer.WriteLine( "{\n\"classname\" \"worldspawn\"" );
        var room = new QuakeMapRoom();
        void Output( MapTriangle triangle )
        {
          usedShaders?.Add( triangle.Shader );
          WriteTriangle( writer, format, triangle.Shader, triangle.A, triangle.B, triangle.C );
          room.Include( triangle.A.Position, triangle.B.Position, triangle.C.Position );
          written++;
        }
        if ( patchBudget == 0 )
          Visit( triangle => { Output( triangle ); return true; } );
        else
          QuakeMapReducer.Write( Visit, Output, patchBudget, cancellation );
        if ( written == 0 )
          throw new InvalidDataException( "No valid triangle surfaces remain in this scene." );
        room.Finish( writer, format );
      }
      cancellation.ThrowIfCancellationRequested();
      File.Move( temp, path, overwrite );
      return (written, skipped, valid - written);
    }
    finally
    {
      File.Delete( temp );
    }

    void Visit( Func<MapTriangle, bool> visit )
    {
      long seen = 0, invalid = 0;
      var pending = new Stack<(Node Node, Matrix Parent)>();
      pending.Push( (scene.RootNode, Matrix.Identity) );
      while ( pending.TryPop( out var item ) )
      {
        cancellation.ThrowIfCancellationRequested();
        // Assimp.Net concatenates transforms left to right (its operator computes B x A).
        var world = item.Node.Transform * item.Parent;
        for ( var i = item.Node.ChildCount - 1; i >= 0; i-- )
          pending.Push( (item.Node.Children[i], world) );
        if ( excluded.Contains( item.Node.Name ) )
          continue;
        foreach ( var index in item.Node.MeshIndices )
        {
          if ( (uint)index >= scene.MeshCount )
            throw new InvalidDataException( $"Invalid mesh reference {index} on {item.Node.Name}." );
          var mesh = scene.Meshes[index];
          if ( excluded.Contains( mesh.Name ) )
            continue;
          var material = (uint)mesh.MaterialIndex < scene.MaterialCount ? scene.Materials[mesh.MaterialIndex] : null;
          var diffuse = material?.TextureDiffuse.FilePath;
          var shader = ShaderName( string.IsNullOrWhiteSpace( diffuse ) ? material?.Name : diffuse );
          var points = TransformVertices( mesh, world, units );
          var reflected = world.Determinant() < 0;
          foreach ( var face in mesh.Faces )
          {
            cancellation.ThrowIfCancellationRequested();
            for ( var i = 2; i < face.IndexCount; i++ )
            {
              var ai = face.Indices[0];
              var bi = face.Indices[i - 1];
              var ci = face.Indices[i];
              if ( (uint)ai >= points.Length || (uint)bi >= points.Length || (uint)ci >= points.Length
                || !IsTriangle( points[ai], points[bi], points[ci] ) )
              {
                invalid++;
                continue;
              }
              if ( reflected )
                (bi, ci) = (ci, bi);
              seen++;
              if ( !visit( new( shader, points[ai], points[bi], points[ci] ) ) )
                return;
            }
          }
        }
      }
      valid = seen;
      skipped = invalid;
    }
  }

  private static ControlPoint[] TransformVertices( Mesh mesh, Matrix world, float units )
  {
    var points = new ControlPoint[mesh.VertexCount];
    var uvChannel = mesh.TextureCoordinateChannels[0];
    for ( var i = 0; i < points.Length; i++ )
    {
      var source = world * mesh.Vertices[i];
      // The mesh viewer is Y-up; Quake's editable maps are Z-up.
      var position = new Vector3( source.X, -source.Z, source.Y ) * units;
      var uv = i < uvChannel.Count ? uvChannel[i] : default;
      var texture = float.IsFinite( uv.X ) && float.IsFinite( uv.Y ) ? new Vector2( uv.X, uv.Y ) : Vector2.Zero;
      points[i] = new ControlPoint( position, texture );
    }
    return points;
  }

  private static bool IsTriangle( ControlPoint a, ControlPoint b, ControlPoint c )
  {
    var area = Vector3.Cross( b.Position - a.Position, c.Position - a.Position ).LengthSquared();
    return a.IsFinite && b.IsFinite && c.IsFinite && float.IsFinite( area ) && area > 0;
  }

  internal static string ShaderName( string? name )
  {
    name = Path.GetFileNameWithoutExtension( name?.Replace( '\\', '/' ) )?.ToLowerInvariant();
    if ( string.IsNullOrWhiteSpace( name ) )
      name = "unassigned";
    var safe = new string( name.Select( c => char.IsAsciiLetterOrDigit( c ) || c is '_' or '-' ? c : '_' ).ToArray() );
    // Q3 MAX_QPATH is 64 bytes, including "textures/qc/" and the terminator.
    if ( safe.Length > 51 || safe != name )
    {
      var hash = Convert.ToHexString( SHA256.HashData( Encoding.UTF8.GetBytes( name ) ) ).Substring( 0, 8 ).ToLowerInvariant();
      safe = safe.Substring( 0, Math.Min( 42, safe.Length ) ) + "_" + hash;
    }
    return safe;
  }

  private static void WriteTriangle( TextWriter writer, MeshExportFormat format, string shader, ControlPoint a, ControlPoint b, ControlPoint c )
  {
    // A flat 3 x 3 Bezier patch covers a triangle exactly when its fourth corner is on an edge.
    // Interpolate UVs with the same weights so the original face's affine texture mapping survives.
    var fourth = ControlPoint.Midpoint( b, c );
    writer.WriteLine( "{\npatchDef2\n{" );
    writer.WriteLine( format == MeshExportFormat.Quake3Map ? $"qc/{shader}" : $"\"textures/qc/{shader}\"" );
    writer.WriteLine( "( 3 3 0 0 0 )\n(" );
    // Radiant's control grid winds clockwise when seen from the visible side.
    WriteColumn( writer, c, fourth );
    WriteColumn( writer, ControlPoint.Midpoint( a, c ), ControlPoint.Midpoint( b, fourth ) );
    WriteColumn( writer, a, b );
    writer.WriteLine( ")\n}\n}" );
  }

  private static void WriteColumn( TextWriter writer, ControlPoint first, ControlPoint last )
  {
    writer.WriteLine( $"( {first} {ControlPoint.Midpoint( first, last )} {last} )" );
  }
}
