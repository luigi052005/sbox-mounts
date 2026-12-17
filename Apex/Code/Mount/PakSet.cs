using System;
using Apex.Formats;

namespace Apex;

/// <summary>
/// Finds assets by GUID across all paks of the installation. The index (GUID of every texture and material to its pak) is built from the pak
/// tables only, so it takes seconds instead of minutes; it is built in the background when the mount starts and cached in memory.
/// </summary>
sealed class PakSet( ApexMount mount )
{
	readonly Dictionary<ulong, int> index = new();
	readonly Dictionary<int, RPakFile> loaded = new();
	readonly Dictionary<int, StreamRandomAccess> open = new(); // file handles of lazily read paks, kept for as long as the pak is cached
	readonly Queue<int> loadOrder = new();
	string[] names = Array.Empty<string>();
	readonly object gate = new();

	bool built;

	// The index is built synchronously, on the first lookup that misses the model's own pak (a few seconds of work, once per session).
	// It is deliberately not a background task: mount tasks run on a synchronization context that expires while a map loads, and a task
	// finishing after that takes the game down.
	void EnsureIndex()
	{
		lock ( gate )
		{
			if ( built ) return;
			built = true;
			try { BuildIndex(); }
			catch ( Exception e ) { Log.Warning( $"Apex: texture index failed: {e.Message}" ); }
		}
	}

	const string CacheFile = "apex/guid-index.bin";
	const int CacheVersion = 1;

	void BuildIndex()
	{
		var list = new List<string>();
		foreach ( var file in mount.FileSystem.FindFile( ApexMount.PakDirectory, "*.rpak", false ) )
			if ( !file.Contains( '(' ) ) list.Add( file );
		list.Sort( StringComparer.Ordinal );
		names = list.ToArray();

		if ( TryReadCache() ) return;

		for ( int i = 0; i < names.Length; i++ )
		{
			try
			{
				using var access = mount.OpenRandomAccess( $"{ApexMount.PakDirectory}/{names[i]}" );
				var tables = RPakFile.ParseTables( access );
				foreach ( var a in tables.Assets )
					if ( a.Type == "txtr" || a.Type == "matl" ) index.TryAdd( a.Guid, i );
			}
			catch ( Exception ) { } // one unreadable pak must not stop the index
		}
		Log.Info( $"Apex: indexed {index.Count} textures and materials in {names.Length} paks" );
		WriteCache();
	}

	// The index only depends on which paks exist, so it is kept on disk between sessions (a fresh build takes 15+ seconds).
	bool TryReadCache()
	{
		try
		{
			if ( !FileSystem.Data.FileExists( CacheFile ) ) return false;
			using var reader = new BinaryReader( FileSystem.Data.OpenRead( CacheFile ) );
			if ( reader.ReadInt32() != CacheVersion || reader.ReadInt32() != names.Length ) return false;
			foreach ( var name in names ) if ( reader.ReadString() != name ) return false;
			int count = reader.ReadInt32();
			for ( int i = 0; i < count; i++ ) index[reader.ReadUInt64()] = reader.ReadInt32();
			Log.Info( $"Apex: loaded the texture index from cache ({index.Count} entries)" );
			return true;
		}
		catch ( Exception ) { index.Clear(); return false; }
	}

	void WriteCache()
	{
		try
		{
			FileSystem.Data.CreateDirectory( "apex" );
			using var writer = new BinaryWriter( FileSystem.Data.OpenWrite( CacheFile ) );
			writer.Write( CacheVersion );
			writer.Write( names.Length );
			foreach ( var name in names ) writer.Write( name );
			writer.Write( index.Count );
			foreach ( var pair in index ) { writer.Write( pair.Key ); writer.Write( pair.Value ); }
		}
		catch ( Exception e ) { Log.Warning( $"Apex: could not cache the texture index: {e.Message}" ); }
	}

	/// <summary>Looks the asset up in <paramref name="current"/> first, then in the other paks (waiting for the index if it is still being built).</summary>
	public bool TryFind( ulong guid, string type, RPakFile current, out RPakFile pak, out RPakAsset asset )
	{
		foreach ( var a in current.Assets )
			if ( a.Guid == guid && a.Type == type ) { pak = current; asset = a; return true; }

		pak = null; asset = default;
		EnsureIndex();
		pak = null; asset = default;
		if ( !index.TryGetValue( guid, out int at ) ) return false;
		pak = Load( at );
		if ( pak is null ) return false;
		foreach ( var a in pak.Assets )
			if ( a.Guid == guid && a.Type == type ) { asset = a; return true; }
		return false;
	}

	RPakFile Load( int at )
	{
		lock ( gate )
		{
			if ( loaded.TryGetValue( at, out var cached ) ) return cached;
			StreamRandomAccess access = null;
			try
			{
				access = mount.OpenRandomAccess( $"{ApexMount.PakDirectory}/{names[at]}" );
				var pak = RPakFile.Open( access );
				if ( pak.IsLazy ) { open[at] = access; access = null; }
				loaded[at] = pak;
				loadOrder.Enqueue( at );
				while ( loadOrder.Count > 6 )
				{
					int old = loadOrder.Dequeue();
					loaded.Remove( old );
					if ( open.Remove( old, out var handle ) ) handle.Dispose();
				}
				return pak;
			}
			catch ( Exception e ) { Log.Warning( $"Apex: could not load {names[at]}: {e.Message}" ); return null; }
			finally { access?.Dispose(); }
		}
	}
}
