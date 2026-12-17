using System;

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

		IsMounted = true;
		return Task.CompletedTask;
	}

	protected override void Shutdown()
	{
		base.Shutdown();
	}

	/// <summary>Opens a file of the installation as a random access source (used for .starpak streams).</summary>
	internal StreamRandomAccess OpenRandomAccess( string path ) => FileSystem.FileExists( path ) ? new StreamRandomAccess( FileSystem.OpenRead( path ) ) : null;
}
