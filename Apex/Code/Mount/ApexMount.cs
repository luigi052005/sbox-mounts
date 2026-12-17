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

		// weapons and their skins live in the shared paks (most under techart/mshop/weapons/class/<class>/<gun>/<gun>_base_w)
		AddSharedModels( context, "common.rpak" );
		AddSharedModels( context, "common_mp.rpak" );

		IsMounted = true;
		return Task.CompletedTask;
	}

	/// <summary>Models that live in a big shared pak (weapons in common.rpak): one resource per model, found by the name stored in the asset header.</summary>
	void AddSharedModels( MountContext context, string pakFile )
	{
		try
		{
			var pak = Paks.Pin( pakFile );
			if ( pak is null ) return;
			var body = pak.Body;
			int count = 0;
			var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
			foreach ( var asset in pak.Assets )
			{
				if ( asset.Type != "mdl_" ) continue;
				var header = pak.GetHeader( asset );
				if ( header.Length < 16 ) continue;
				int at = pak.Resolve( new RPakPtr( BitConverter.ToUInt32( header.Slice( 8, 4 ) ), BitConverter.ToUInt32( header.Slice( 12, 4 ) ) ) );
				if ( at < 0 ) continue;
				int end = at;
				while ( end < body.Length && end - at < 260 && body[end] != 0 ) end++;
				var name = System.Text.Encoding.ASCII.GetString( body, at, end - at );
				if ( !IsWeaponPath( name ) ) continue;
				// like the other mounts: everything is registered, and what is not meant for the spawn list is flagged
				var file = name.Substring( name.LastIndexOf( '/' ) + 1 );
				ResourceFlags flags = default;
				if ( name.Contains( "/arms/", StringComparison.OrdinalIgnoreCase ) || file.StartsWith( "ptpov_", StringComparison.OrdinalIgnoreCase ) || file.EndsWith( "_v.rmdl", StringComparison.OrdinalIgnoreCase ) || file.Contains( "_v_prop", StringComparison.OrdinalIgnoreCase ) || file.StartsWith( "v_", StringComparison.OrdinalIgnoreCase ) )
					flags = ResourceFlags.DeveloperOnly; // first-person viewmodels carry the player's arms
				else if ( IsEffect( name ) )
					flags = ResourceFlags.Effect; // not solid, no physics: the sandbox gives these a handle
				var path = "models/" + name.Substring( 4 ).ToLowerInvariant();
				if ( !seen.Add( path ) ) continue;
				context.Add( ResourceType.Model, path, new ModelLoader( $"{PakDirectory}/{pakFile}", asset.Guid ) { Flags = flags } );
				count++;
			}
			Log.Trace( $"Apex: {count} weapon models from {pakFile}" );
		}
		catch ( Exception e ) { Log.Warning( $"Apex: could not list the weapon models of {pakFile}: {e.Message}" ); }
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
		|| name.Contains( "/fx_", StringComparison.OrdinalIgnoreCase );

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
