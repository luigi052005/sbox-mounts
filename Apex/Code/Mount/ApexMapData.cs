using System;
using System.Buffers.Binary;
using System.Text;
using Apex.Formats;

namespace Apex;

/// <summary>
/// What a map's BSP says about its static props: the model names and where each one stands. Apex maps carry hundreds of thousands of them (the world
/// itself is mostly props), so they are kept as flat arrays with a grid over them, and <see cref="ApexMapProps"/> streams them in around the camera.
/// </summary>
public sealed class ApexMapData
{
	public const float CellSize = 4096f;

	public string MapName { get; init; }
	/// <summary>The registered model path of each name in the game lump ("models/levels_terrain/...rmdl"), or null for models that are not drawn.</summary>
	public string[] ModelPaths { get; init; }
	public Vector3[] Origins { get; init; }
	public Rotation[] Rotations { get; init; }
	public float[] Scales { get; init; }
	public ushort[] Models { get; init; }
	/// <summary>Props per grid cell (x, y of the cell), indices into the arrays above.</summary>
	public Dictionary<(int X, int Y), int[]> Cells { get; init; }
	public int Count => Models.Length;
	/// <summary>A good place to start: above the busiest cell.</summary>
	public Vector3 SpawnPosition { get; init; }
	/// <summary>Size of each prop (model size times scale); each cell's list is sorted by it, biggest first.</summary>
	public float[] PropSizes { get; init; }

	public static (int X, int Y) CellOf( Vector3 position ) => ((int)MathF.Floor( position.x / CellSize ), (int)MathF.Floor( position.y / CellSize ));

	/// <summary>Opens a map's client paks and starpaks, runs <paramref name="use"/> on its BSP and closes everything again.</summary>
	internal static T WithBsp<T>( ApexMount host, string mapName, Func<ApexBsp, Func<string, StarpakFile>, T> use )
	{
		var perm = host.OpenPak( $"{mapName}_client_perm.rpak" ) ?? throw new InvalidOperationException( $"{mapName}: client_perm.rpak is missing." );
		var temp = host.OpenPak( $"{mapName}_client_temp.rpak" ) ?? throw new InvalidOperationException( $"{mapName}: client_temp.rpak is missing." );
		var opened = new Dictionary<string, StarpakFile>();
		var access = new List<IDisposable>();
		StarpakFile Open( string reference )
		{
			if ( opened.TryGetValue( reference, out var cached ) ) return cached;
			var file = host.OpenRandomAccess( reference.Replace( '\\', '/' ) );
			StarpakFile result = null;
			if ( file is not null ) { access.Add( file ); result = new StarpakFile( file ); }
			opened[reference] = result;
			return result;
		}

		try
		{
			var bsp = new ApexBsp( new[] { perm, temp }, ApexBsp.FindName( perm ) ?? mapName, Open );
			return use( bsp, Open );
		}
		finally
		{
			foreach ( var file in access ) file.Dispose();
			perm.Dispose();
			temp.Dispose();
		}
	}

	internal static ApexMapData Load( ApexMount host, string mapName )
	{
		var timer = System.Diagnostics.Stopwatch.StartNew();
		return WithBsp( host, mapName, ( bsp, _ ) =>
		{
			var lump = bsp.Lump( 0x23 );
			var result = ReadStaticProps( mapName, lump, host.ModelSize );
			Log.Trace( $"Apex: {mapName} read {result.Count} static props in {timer.ElapsedMilliseconds} ms (rBSP {bsp.Version & 0xFFFF}, revision {bsp.Revision})" );
			return result;
		} );
	}

	/// <summary>
	/// The "sprp" game lump (version 54): a directory of sections, then for static props the model names (128 bytes each), three counts and 64 byte props:
	/// origin, angles (pitch, yaw, roll), scale, model index (u16), skin (i16)...
	/// </summary>
	static ApexMapData ReadStaticProps( string mapName, byte[] lump, Func<string, float> modelSize )
	{
		if ( lump.Length < 24 ) throw new InvalidOperationException( $"{mapName}: no game lump." );
		int sections = BinaryPrimitives.ReadInt32LittleEndian( lump );
		int at = -1;
		for ( int i = 0; i < sections; i++ )
		{
			var entry = lump.AsSpan( 4 + i * 16, 16 );
			if ( BinaryPrimitives.ReadUInt32LittleEndian( entry ) == 0x73707270 ) { at = 4 + sections * 16; break; } // the section data follows the directory
		}
		if ( at < 0 ) throw new InvalidOperationException( $"{mapName}: no static props in the game lump." );

		int nameCount = BinaryPrimitives.ReadInt32LittleEndian( lump.AsSpan( at ) );
		var paths = new string[nameCount];
		for ( int n = 0; n < nameCount; n++ )
		{
			var raw = lump.AsSpan( at + 4 + n * 128, 128 );
			int end = raw.IndexOf( (byte)0 );
			var name = Encoding.UTF8.GetString( end < 0 ? raw : raw[..end] ).Replace( '\\', '/' );
			// registered like the spawn list: "models/" + the path after "mdl/", lower case
			paths[n] = name.StartsWith( "mdl/", StringComparison.OrdinalIgnoreCase ) ? "models/" + name.Substring( 4 ).ToLowerInvariant() : null;
		}

		int props = at + 4 + nameCount * 128;
		int count = BinaryPrimitives.ReadInt32LittleEndian( lump.AsSpan( props ) );
		int first = props + 12;
		if ( count < 0 || first + (long)count * 64 > lump.Length ) throw new InvalidOperationException( $"{mapName}: the static prop list is cut off." );

		var origins = new List<Vector3>( count );
		var rotations = new List<Rotation>( count );
		var scales = new List<float>( count );
		var models = new List<ushort>( count );
		var sizes = new List<float>( count );
		var sizeOf = new float[nameCount];
		for ( int n = 0; n < nameCount; n++ ) sizeOf[n] = paths[n] is null ? 0f : modelSize( paths[n] );
		for ( int p = 0; p < count; p++ )
		{
			var record = lump.AsSpan( first + p * 64, 64 );
			ushort model = BinaryPrimitives.ReadUInt16LittleEndian( record[28..] );
			if ( model >= nameCount || paths[model] is null ) continue;
			var origin = new Vector3( BinaryPrimitives.ReadSingleLittleEndian( record ), BinaryPrimitives.ReadSingleLittleEndian( record[4..] ), BinaryPrimitives.ReadSingleLittleEndian( record[8..] ) );
			// stand-ins sit at the world origin
			if ( origin.LengthSquared < 1f ) continue;
			var angles = new Angles( BinaryPrimitives.ReadSingleLittleEndian( record[12..] ), BinaryPrimitives.ReadSingleLittleEndian( record[16..] ), BinaryPrimitives.ReadSingleLittleEndian( record[20..] ) );
			float scale = BinaryPrimitives.ReadSingleLittleEndian( record[24..] );
			origins.Add( origin );
			rotations.Add( angles.ToRotation() );
			scales.Add( scale > 0 ? scale : 1 );
			models.Add( model );
			sizes.Add( sizeOf[model] * (scale > 0 ? scale : 1) );
		}

		var cells = new Dictionary<(int, int), List<int>>();
		for ( int i = 0; i < origins.Count; i++ )
		{
			var cell = CellOf( origins[i] );
			if ( !cells.TryGetValue( cell, out var list ) ) cells[cell] = list = new List<int>();
			list.Add( i );
		}

		foreach ( var list in cells.Values ) list.Sort( ( x, y ) => sizes[y].CompareTo( sizes[x] ) );

		var busiest = cells.MaxBy( c => c.Value.Count );
		float top = busiest.Value.Max( i => origins[i].z );
		var spawn = new Vector3( (busiest.Key.Item1 + 0.5f) * CellSize, (busiest.Key.Item2 + 0.5f) * CellSize, top + 256f );

		return new ApexMapData
		{
			MapName = mapName,
			ModelPaths = paths,
			Origins = origins.ToArray(),
			Rotations = rotations.ToArray(),
			Scales = scales.ToArray(),
			Models = models.ToArray(),
			PropSizes = sizes.ToArray(),
			Cells = cells.ToDictionary( c => c.Key, c => c.Value.ToArray() ),
			SpawnPosition = spawn
		};
	}
}
