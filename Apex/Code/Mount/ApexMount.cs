using System;
using Apex.Formats;

namespace Apex;

/// <summary>
/// Apex Legends mount. Everything is read from the player's own installation at runtime, nothing from the game is bundled.
/// Models are registered one per .rpak file (charm_*.rpak and the legend skin paks); the geometry is only decoded when a model is loaded.
/// </summary>
public sealed class ApexMount : BaseGameMount
{
	public const long AppId = 1172470;
	public const string PakDirectory = "paks/Win64";

	public override string Ident => "apex";
	public override string Title => "Apex Legends";
	public override long? SteamAppId => AppId;

	internal BaseFileSystem FileSystem { get; private set; }
	internal PakSet Paks { get; private set; }

	protected override void Initialize( InitializeContext context )
	{
		FileSystem = context.GetFileSystem( AppId );
		IsInstalled = FileSystem is not null;
		Paks = new PakSet( this );
	}

	protected override Task Mount( MountContext context )
	{
		if ( FileSystem is null || !FileSystem.DirectoryExists( PakDirectory ) )
			return Task.CompletedTask;

		var timer = System.Diagnostics.Stopwatch.StartNew();
		foreach ( var file in FileSystem.FindFile( PakDirectory, "charm_*.rpak", false ) )
		{
			if ( file.Contains( '(' ) ) continue; // patch levels are applied to their base pak when it loads
			var stem = System.IO.Path.GetFileNameWithoutExtension( file );
			context.Add( ResourceType.Model, $"models/charms/{stem}.rmdl", new ModelLoader( $"{PakDirectory}/{file}" ) );
		}

		// legend skins: one *_w.rpak per skin holds the model and its materials; the *_w_shdrs companions only hold shaders and the (NN) ones are patches
		const string SkinPrefix = "root_lgnd_skins_";
		foreach ( var file in FileSystem.FindFile( PakDirectory, SkinPrefix + "*_w.rpak", false ) )
		{
			var stem = System.IO.Path.GetFileNameWithoutExtension( file );
			if ( stem.Contains( '(' ) ) continue;
			context.Add( ResourceType.Model, $"models/legends/{stem.Substring( SkinPrefix.Length )}.rmdl", new ModelLoader( $"{PakDirectory}/{file}" ) );
		}

		// everything else lives in the shared paks (weapons mostly under techart/mshop/weapons/class/<class>/<gun>/<gun>_base_w) and in the map paks;
		// a model that several of them hold is registered once, from the first
		var shared = new List<string> { "common.rpak", "common_mp.rpak" };
		var maps = FindFileNames( "mp_*.rpak" );
		maps.Sort( StringComparer.Ordinal );
		shared.AddRange( maps );
		var registered = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var pakFile in shared ) AddSharedModels( context, pakFile, registered );

		Log.Info( $"Apex: mounted in {timer.Elapsed.TotalSeconds:0.0}s" );
		IsMounted = true;
		return Task.CompletedTask;
	}

	const string ModelNamesVersion = "2";

	/// <summary>
	/// Every model of a big shared pak with its name: (GUID, name). Reading the names means decoding the pak's header pages (several seconds for
	/// common.rpak), so the list is cached under sbox-mounts/ and checked against the size of the pak and its patches, like the Respawn code does for its index.
	/// </summary>
	List<(ulong Guid, string Name, float Size)> ReadModelNames( string pakFile )
	{
		var cachePath = $"sbox-mounts/apex-models-{System.IO.Path.GetFileNameWithoutExtension( pakFile )}.bin";
		var signature = PakSignature( pakFile );
		try
		{
			if ( Sandbox.FileSystem.Data is { } data && data.FileExists( cachePath ) )
			{
				using var reader = new System.IO.BinaryReader( data.OpenRead( cachePath ) );
				if ( reader.ReadString() == ModelNamesVersion && reader.ReadInt64() == signature )
				{
					int count = reader.ReadInt32();
					var cached = new List<(ulong, string, float)>( count );
					for ( int i = 0; i < count; i++ ) cached.Add( (reader.ReadUInt64(), reader.ReadString(), reader.ReadSingle()) );
					return cached;
				}
			}
		}
		catch ( Exception e ) when ( e is System.IO.IOException or UnauthorizedAccessException or System.IO.EndOfStreamException ) { }

		var pak = IsPinnedPak( pakFile ) ? Paks.Pin( pakFile ) : Paks.Get( pakFile );
		if ( pak is null ) return null;
		var body = pak.Body;
		var names = new List<(ulong, string, float)>();
		foreach ( var asset in pak.Assets )
		{
			if ( asset.Type != "mdl_" ) continue;
			var header = pak.GetHeader( asset );
			if ( header.Length < 16 ) continue;
			int at = pak.Resolve( new RPakPtr( BitConverter.ToUInt32( header.Slice( 8, 4 ) ), BitConverter.ToUInt32( header.Slice( 12, 4 ) ) ) );
			if ( at < 0 ) continue;
			int end = at;
			while ( end < body.Length && end - at < 260 && body[end] != 0 ) end++;
			// the longest side of the model's bounding box (header +0x3C..+0x48), to keep map-sized backdrops out of the spawn list
			float size = 0;
			if ( header.Length >= 0x48 )
				for ( int k = 0; k < 3; k++ ) { var extent = BitConverter.ToSingle( header.Slice( 0x3C + k * 4, 4 ) ); if ( float.IsFinite( extent ) && extent > size ) size = extent; }
			names.Add( (asset.Guid, System.Text.Encoding.ASCII.GetString( body, at, end - at ), size) );
		}

		try
		{
			if ( Sandbox.FileSystem.Data is { } data )
			{
				data.CreateDirectory( "sbox-mounts" );
				using var writer = new System.IO.BinaryWriter( data.OpenWrite( cachePath ) );
				writer.Write( ModelNamesVersion );
				writer.Write( signature );
				writer.Write( names.Count );
				foreach ( var (guid, name, size) in names ) { writer.Write( guid ); writer.Write( name ); writer.Write( size ); }
			}
		}
		catch ( Exception e ) when ( e is System.IO.IOException or UnauthorizedAccessException ) { Log.Trace( $"Apex: model names of {pakFile} were not cached: {e.Message}" ); }
		return names;
	}

	List<string> FindFileNames( string pattern )
	{
		var list = new List<string>();
		foreach ( var file in FileSystem.FindFile( PakDirectory, pattern, false ) )
			if ( !file.Contains( '(' ) ) list.Add( file );
		return list;
	}

	/// <summary>Whether a pak stays loaded for the whole session: the two shared paks every model's materials and textures come from.</summary>
	internal static bool IsPinnedPak( string pakFile ) => pakFile.Equals( "common.rpak", StringComparison.OrdinalIgnoreCase ) || pakFile.Equals( "common_mp.rpak", StringComparison.OrdinalIgnoreCase );

	/// <summary>Models that live in a big shared pak or a map pak: one resource per model at the game's own path, found by the name stored in the asset header.</summary>
	void AddSharedModels( MountContext context, string pakFile, HashSet<string> registered )
	{
		try
		{
			var names = ReadModelNames( pakFile );
			if ( names is null ) return;
			int count = 0;
			foreach ( var (guid, name, size) in names )
			{
				// "mdl/..." is the game's model tree; "mdl_derived/loading_mdl/..." are the loading screens' own copies
				if ( !name.StartsWith( "mdl/", StringComparison.OrdinalIgnoreCase ) ) continue;
				var path = "models/" + name.Substring( 4 ).ToLowerInvariant();
				if ( !registered.Add( path ) ) continue;
				// like the other mounts: everything is registered, and what is not meant for the spawn list is flagged
				var file = name.Substring( name.LastIndexOf( '/' ) + 1 );
				ResourceFlags flags = default;
				if ( IsWeaponPath( name ) && (name.Contains( "/arms/", StringComparison.OrdinalIgnoreCase ) || file.StartsWith( "ptpov_", StringComparison.OrdinalIgnoreCase ) || file.EndsWith( "_v.rmdl", StringComparison.OrdinalIgnoreCase ) || file.Contains( "_v_prop", StringComparison.OrdinalIgnoreCase ) || file.StartsWith( "v_", StringComparison.OrdinalIgnoreCase )) )
					flags = ResourceFlags.DeveloperOnly; // first-person viewmodels carry the player's arms
				else if ( size > ModelLoader.MaxModelSize )
					flags = ResourceFlags.DeveloperOnly; // backdrop scale (vistas, stadium screens): they load (maps need them) but spawning one as a prop would freeze the physics engine
				else if ( IsEffect( name ) )
					flags = ResourceFlags.Effect; // not solid, no physics: the sandbox gives these a handle
				context.Add( ResourceType.Model, path, new ModelLoader( $"{PakDirectory}/{pakFile}", guid ) { Flags = flags } );
				count++;
			}
			Log.Trace( $"Apex: {count} models from {pakFile}" );
		}
		catch ( Exception e ) { Log.Warning( $"Apex: could not list the models of {pakFile}: {e.Message}" ); }
	}

	/// <summary>A "weapons", "weapons_r2" or "weapons_r5" folder anywhere in the model's path.</summary>
	static bool IsWeaponPath( string name )
	{
		foreach ( var folder in new[] { "/weapons/", "/weapons_r2/", "/weapons_r5/" } )
			if ( name.Contains( folder, StringComparison.OrdinalIgnoreCase ) ) return true;
		return false;
	}

	static bool IsEffect( string name ) =>
		name.Contains( "shelleject", StringComparison.OrdinalIgnoreCase ) || name.Contains( "/bullets/", StringComparison.OrdinalIgnoreCase ) || name.Contains( "projectile", StringComparison.OrdinalIgnoreCase )
		|| name.Contains( "exhaust", StringComparison.OrdinalIgnoreCase ) || name.Contains( "smear", StringComparison.OrdinalIgnoreCase ) || name.Contains( "swipe", StringComparison.OrdinalIgnoreCase )
		|| name.Contains( "/fx_", StringComparison.OrdinalIgnoreCase ) || name.Contains( "/fx/", StringComparison.OrdinalIgnoreCase );

	protected override void Shutdown()
	{
		Paks?.Dispose();
		MaterialBuilder.ClearCaches();
		base.Shutdown();
	}

	/// <summary>
	/// Opens a pak at its newest patch level, like the game does: "name(01).rpak" rebuilds its pages from "name.rpak". The pak owns the files it
	/// reads lazily; dispose it when it is no longer needed.
	/// </summary>
	internal RPakFile OpenPak( string fileName )
	{
		var stem = System.IO.Path.GetFileNameWithoutExtension( fileName );
		for ( int level = 9; level >= 1; level-- )
		{
			var patch = $"{PakDirectory}/{stem}({level:D2}).rpak";
			if ( !FileSystem.FileExists( patch ) ) continue;
			var access = OpenRandomAccess( patch );
			try { return RPakFile.OpenPatched( access, l => OpenRandomAccess( $"{PakDirectory}/{stem}{(l == 0 ? "" : $"({l:D2})")}.rpak" ) ); }
			catch ( Exception e ) { Log.Warning( $"Apex: {stem}({level:D2}).rpak could not be applied, using the base pak: {e.Message}" ); }
			finally { access?.Dispose(); }
			break;
		}
		var file = OpenRandomAccess( $"{PakDirectory}/{stem}.rpak" );
		if ( file is null ) return null;
		var pak = RPakFile.Open( file );
		if ( pak.IsLazy ) pak.Own( file ); else file.Dispose();
		return pak;
	}

	/// <summary>Whether a pak and its patch chain are the same files as when an index of them was made (names and sizes, as the Respawn code in SourceEngine does).</summary>
	internal long PakSignature( string fileName )
	{
		var stem = System.IO.Path.GetFileNameWithoutExtension( fileName );
		long signature = FileSystem.FileSize( $"{PakDirectory}/{stem}.rpak" );
		for ( int level = 1; level <= 9; level++ )
		{
			var patch = $"{PakDirectory}/{stem}({level:D2}).rpak";
			if ( FileSystem.FileExists( patch ) ) signature = signature * 31 + FileSystem.FileSize( patch ) + level;
		}
		return signature;
	}

	/// <summary>Opens a file of the installation as a random access source (used for .starpak streams).</summary>
	internal StreamRandomAccess OpenRandomAccess( string path ) => FileSystem.FileExists( path ) ? new StreamRandomAccess( FileSystem.OpenRead( path ) ) : null;
}
