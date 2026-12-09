using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace Index.Profiles.QuakeChampions.Assets;

// Use the game's FMOD 2.02 Core library to decode its FSB subsounds without an audio device.
internal sealed class FmodSampleDecoder : IDisposable
{
  private IntPtr _library;
  private IntPtr _system;
  private IntPtr _bank;
  private delegate int Create( out IntPtr system, uint headerVersion );
  private delegate int Output( IntPtr system, int output );
  private delegate int Init( IntPtr system, int channels, uint flags, IntPtr extra );
  private delegate int CreateSound( IntPtr system, [MarshalAs( UnmanagedType.LPUTF8Str )] string path,
    uint mode, IntPtr extra, out IntPtr sound );
  private delegate int Release( IntPtr handle );
  private delegate int Count( IntPtr sound, out int count );
  private delegate int SubSound( IntPtr sound, int index, out IntPtr child );
  private delegate int Format( IntPtr sound, out int type, out int format, out int channels, out int bits );
  private delegate int Defaults( IntPtr sound, out float frequency, out int priority );
  private delegate int Length( IntPtr sound, out uint length, uint unit );
  private delegate int Seek( IntPtr sound, uint pcmFrame );
  private delegate int Read( IntPtr sound, [Out] byte[] buffer, uint size, out uint read );

  public FmodSampleDecoder( string client )
  {
    var path = Path.GetFullPath( Path.Combine( client, "bin", "pc", "fmod.dll" ) );
    if ( !File.Exists( path ) )
      throw new FileNotFoundException( "The Quake Champions FMOD decoder was not found. Open the installed game directory.", path );
    _library = NativeLibrary.Load( path );
    try
    {
      Check( Function<Create>( "System_Create" )( out _system, 0x00020200 ), "create system" );
      Check( Function<Output>( "System_SetOutput" )( _system, 2 ), "select no-sound output" );
      Check( Function<Init>( "System_Init" )( _system, 1, 0, IntPtr.Zero ), "initialize system" );
    }
    catch
    {
      Dispose();
      throw;
    }
  }

  public void OpenSection( string path, int expectedCount )
  {
    CloseSection();
    const uint createStream = 0x80, openOnly = 0x2000;
    Check( Function<CreateSound>( "System_CreateSound" )( _system, path, createStream | openOnly,
      IntPtr.Zero, out _bank ), "open sample bank" );
    Check( Function<Count>( "Sound_GetNumSubSounds" )( _bank, out var actual ), "get sample count" );
    if ( actual != expectedCount )
      throw new InvalidDataException( $"FMOD found {actual} samples, expected {expectedCount}." );
  }

  public void CloseSection()
  {
    if ( _bank == IntPtr.Zero ) return;
    Function<Release>( "Sound_Release" )( _bank );
    _bank = IntPtr.Zero;
  }

  public void WriteWave( int index, string path, CancellationToken cancellation )
  {
    Check( Function<SubSound>( "Sound_GetSubSound" )( _bank, index, out var sound ), "select sample" );
    Check( Function<Format>( "Sound_GetFormat" )( sound, out _, out var format, out var channels, out var bits ), "read sample format" );
    Check( Function<Defaults>( "Sound_GetDefaults" )( sound, out var frequency, out _ ), "read sample rate" );
    const uint pcmBytes = 4;
    Check( Function<Length>( "Sound_GetLength" )( sound, out var length, pcmBytes ), "read sample length" );
    // Selecting a streaming subsound can prebuffer part of it. Explicitly rewind its decoder.
    Check( Function<Seek>( "Sound_SeekData" )( sound, 0 ), "rewind sample" );
    var rate = checked( (int)MathF.Round( frequency ) );
    if ( format is < 1 or > 5 || channels is < 1 or > 32 || bits is not (8 or 16 or 24 or 32) ||
         rate <= 0 || length == 0 || length % (channels * bits / 8) != 0 )
      throw new InvalidDataException( "Unsupported or empty decoded sample." );
    bool floating = format == 5;
    int outputBits = floating ? 16 : bits;
    uint dataSize = floating ? length / 2 : length;
    var block = checked( (short)(channels * outputBits / 8) );
    using var file = new FileStream( path, FileMode.CreateNew, FileAccess.Write, FileShare.None );
    using var writer = new BinaryWriter( file, Encoding.UTF8, leaveOpen: true );
    writer.Write( "RIFF"u8 );
    writer.Write( checked( dataSize + 36u + (dataSize & 1) ) );
    writer.Write( "WAVEfmt "u8 );
    writer.Write( 16 );
    writer.Write( (ushort)1 );
    writer.Write( (ushort)channels );
    writer.Write( rate );
    writer.Write( checked( rate * block ) );
    writer.Write( block );
    writer.Write( (ushort)outputBits );
    writer.Write( "data"u8 );
    writer.Write( dataSize );

    var read = Function<Read>( "Sound_ReadData" );
    var buffer = new byte[64 * 1024];
    uint remaining = length;
    while ( remaining > 0 )
    {
      cancellation.ThrowIfCancellationRequested();
      uint requested = Math.Min( remaining, (uint)buffer.Length );
      int result = read( sound, buffer, requested, out var got );
      const int fileEof = 16;
      if ( result != 0 && !(result == fileEof && got == remaining) ) Check( result, "decode sample data" );
      if ( got == 0 || got > requested || (floating && got % 4 != 0) )
        throw new InvalidDataException( "FMOD returned an incomplete sample." );
      remaining -= got;
      var bytes = (int)got;
      if ( floating )
      {
        for ( int input = 0; input < bytes; input += 4 )
        {
          float value = BinaryPrimitives.ReadSingleLittleEndian( buffer.AsSpan( input ) );
          short pcm = (short)Math.Clamp( MathF.Round( value * 32768 ), short.MinValue, short.MaxValue );
          BinaryPrimitives.WriteInt16LittleEndian( buffer.AsSpan( input / 2 ), pcm );
        }
        bytes /= 2;
      }
      writer.Write( buffer, 0, bytes );
    }
    if ( (dataSize & 1) != 0 ) writer.Write( (byte)0 );
  }

  public void Dispose()
  {
    if ( _library == IntPtr.Zero ) return;
    CloseSection();
    if ( _system != IntPtr.Zero )
      Function<Release>( "System_Release" )( _system );
    NativeLibrary.Free( _library );
    _library = IntPtr.Zero;
  }

  private T Function<T>( string symbol ) where T : Delegate =>
    Marshal.GetDelegateForFunctionPointer<T>( NativeLibrary.GetExport( _library, "FMOD_" + symbol ) );

  private static void Check( int result, string operation )
  {
    if ( result != 0 ) throw new InvalidDataException( $"FMOD could not {operation} (error {result})." );
  }
}
