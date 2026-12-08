using System.Numerics;
using static Index.Domain.Assets.Meshes.QuakeMapWriter;

namespace Index.Domain.Assets.Meshes;

// Cluster in map space so instances, material boundaries and adjoining meshes share positions.
// Keep UVs on each triangle corner and only merge coincident triangles with the same winding and shader.
internal static class QuakeMapReducer
{
  internal static void Write( Action<Func<MapTriangle, bool>> visit, Action<MapTriangle> output,
    int budget, CancellationToken cancellation )
  {
    var originals = new List<MapTriangle>();
    var min = new Vector3( float.PositiveInfinity );
    double area = 0, largest = 0;
    MapTriangle fallback = default;
    long count = 0;
    visit( triangle =>
    {
      count++;
      if ( count <= budget )
        originals.Add( triangle );
      min = Vector3.Min( min, Vector3.Min( triangle.A.Position, Vector3.Min( triangle.B.Position, triangle.C.Position ) ) );
      var weight = Normal( triangle ).Length();
      area += weight;
      if ( weight > largest )
      {
        largest = weight;
        fallback = triangle;
      }
      return true;
    } );
    if ( count <= budget )
    {
      foreach ( var triangle in originals )
      {
        cancellation.ThrowIfCancellationRequested();
        output( triangle );
      }
      return;
    }
    originals.Clear();

    // Surface area estimates the starting resolution independently of the size of the enclosing sky.
    // A pass stops as soon as it exceeds the budget. Each larger grid is tested on all original faces.
    double width = Math.Sqrt( area / budget );
    Grid grid;
    do
    {
      grid = new Grid( min, width, budget );
      visit( grid.Add );
      width *= 2;
    } while ( grid.Overflow );
    if ( grid.Count < budget / 2 )
    {
      var finer = new Grid( min, width / (2 * Math.Sqrt( 2 )), budget );
      visit( finer.Add );
      if ( !finer.Overflow && finer.Count > grid.Count )
        grid = finer;
    }

    var emitted = false;
    foreach ( var triangle in grid.Triangles() )
    {
      cancellation.ThrowIfCancellationRequested();
      output( triangle );
      emitted = true;
    }
    // Very small budgets can collapse every grid cell. Retain one original surface in that case.
    if ( !emitted )
      output( fallback );
  }

  private static Vector3 Normal( MapTriangle t ) =>
    Vector3.Cross( t.B.Position - t.A.Position, t.C.Position - t.A.Position );

  private readonly record struct Cell( double X, double Y, double Z );
  private readonly record struct Face( string Shader, int A, int B, int C );
  private readonly record struct Vertex( Vector3 Position, double Distance );

  private sealed class Grid
  {
    private readonly Vector3 _origin;
    private readonly double _inverseWidth;
    private readonly int _budget;
    private readonly Dictionary<Cell, int> _ids = new();
    private readonly List<Vertex> _vertices = new();
    private readonly Dictionary<Face, MapTriangle> _faces = new();
    public int Count => _faces.Count;
    public bool Overflow => Count > _budget;

    public Grid( Vector3 origin, double width, int budget )
    {
      _origin = origin;
      _inverseWidth = 1 / width;
      _budget = budget;
    }

    public bool Add( MapTriangle triangle )
    {
      var a = GridPosition( triangle.A.Position );
      var b = GridPosition( triangle.B.Position );
      var c = GridPosition( triangle.C.Position );
      var cellA = Floor( a );
      var cellB = Floor( b );
      var cellC = Floor( c );
      if ( cellA == cellB || cellB == cellC || cellC == cellA )
        return true;
      var ia = VertexId( cellA, a, triangle.A.Position );
      var ib = VertexId( cellB, b, triangle.B.Position );
      var ic = VertexId( cellC, c, triangle.C.Position );
      // Canonical cyclic order; triangles facing the opposite direction remain independent.
      if ( ib < ia && ib < ic )
      {
        (ia, ib, ic) = (ib, ic, ia);
        triangle = new( triangle.Shader, triangle.B, triangle.C, triangle.A );
      }
      else if ( ic < ia && ic < ib )
      {
        (ia, ib, ic) = (ic, ia, ib);
        triangle = new( triangle.Shader, triangle.C, triangle.A, triangle.B );
      }
      var face = new Face( triangle.Shader, ia, ib, ic );
      if ( !_faces.TryGetValue( face, out var previous ) ||
           Normal( triangle ).LengthSquared() > Normal( previous ).LengthSquared() )
        _faces[face] = triangle;
      return !Overflow;
    }

    public IEnumerable<MapTriangle> Triangles()
    {
      foreach ( var (face, source) in _faces )
      {
        var triangle = new MapTriangle( face.Shader, source.A with { Position = _vertices[face.A].Position },
          source.B with { Position = _vertices[face.B].Position }, source.C with { Position = _vertices[face.C].Position } );
        var normal = Normal( triangle );
        if ( float.IsFinite( normal.LengthSquared() ) && Vector3.Dot( normal, Normal( source ) ) > 0 )
          yield return triangle;
      }
    }

    private Cell GridPosition( Vector3 point ) => new(
      ((double)point.X - _origin.X) * _inverseWidth,
      ((double)point.Y - _origin.Y) * _inverseWidth,
      ((double)point.Z - _origin.Z) * _inverseWidth );

    private static Cell Floor( Cell p ) => new( Math.Floor( p.X ), Math.Floor( p.Y ), Math.Floor( p.Z ) );

    private int VertexId( Cell cell, Cell local, Vector3 point )
    {
      // An original vertex near the centre preserves planes better than snapping to the cell centre.
      double x = local.X - cell.X - 0.5, y = local.Y - cell.Y - 0.5, z = local.Z - cell.Z - 0.5;
      var distance = x * x + y * y + z * z;
      if ( _ids.TryGetValue( cell, out var id ) )
      {
        if ( distance < _vertices[id].Distance )
          _vertices[id] = new( point, distance );
        return id;
      }
      id = _vertices.Count;
      _vertices.Add( new( point, distance ) );
      _ids.Add( cell, id );
      return id;
    }
  }
}
