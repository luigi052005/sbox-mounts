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
	readonly Queue<int> loadOrder = new();
	string[] names = Array.Empty<string>();
	readonly object gate = new();

	bool built;
	readonly HashSet<int> pinned = new();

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

	/// <summary>The index lives in the engine's cache store, like the other mounts' indexes: <c>FileSystem.Data</c> belongs to whichever game is running, which at mount time is the menu's.</summary>
	const string CacheKey = "apex:rpak-index";
	const int CacheVersion = 2;

	/// <summary>Drops every loaded pak and its file handle (the mount calls this on shutdown).</summary>
	public void Dispose()
	{
		lock ( gate )
		{
			foreach ( var pak in loaded.Values ) pak.Dispose();
			loaded.Clear();
			loadOrder.Clear();
			pinned.Clear();
			index.Clear();
			built = false;
		}
	}

	void EnsureNames()
	{
		if ( names.Length > 0 ) return;
		var list = new List<string>();
		foreach ( var file in mount.FileSystem.FindFile( ApexMount.PakDirectory, "*.rpak", false ) )
			if ( !file.Contains( '(' ) ) list.Add( file );
		list.Sort( StringComparer.Ordinal );
		names = list.ToArray();
	}

	/// <summary>A big shared pak (common.rpak) that stays loaded for the whole session instead of being evicted like the pak cache's entries.</summary>
	public RPakFile Pin( string fileName )
	{
		lock ( gate )
		{
			EnsureNames();
			int at = Array.BinarySearch( names, fileName, StringComparer.Ordinal );
			if ( at < 0 ) return null;
			pinned.Add( at );
			return Load( at );
		}
	}

	/// <summary>A pak from the cache (opened at its newest patch level), or null. Unlike <see cref="Pin"/> it can be evicted when the cache is full.</summary>
	public RPakFile Get( string fileName )
	{
		lock ( gate )
		{
			EnsureNames();
			int at = Array.BinarySearch( names, fileName, StringComparer.Ordinal );
			return at < 0 ? null : Load( at );
		}
	}

	void BuildIndex()
	{
		EnsureNames();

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
			if ( !FileSystem.Cache.TryGet( CacheKey, out var bytes ) ) return false;
			using var reader = new BinaryReader( new MemoryStream( bytes ) );
			if ( reader.ReadInt32() != CacheVersion || reader.ReadInt32() != names.Length ) return false;
			foreach ( var name in names ) if ( reader.ReadString() != name || reader.ReadInt64() != mount.PakSignature( name ) ) return false;
			int count = reader.ReadInt32();
			for ( int i = 0; i < count; i++ ) index[reader.ReadUInt64()] = reader.ReadInt32();
			Log.Trace( $"Apex: loaded the texture index from cache ({index.Count} entries)" );
			return true;
		}
		catch ( Exception ) { index.Clear(); return false; }
	}

	void WriteCache()
	{
		try
		{
			using var stream = new MemoryStream();
			using var writer = new BinaryWriter( stream );
			writer.Write( CacheVersion );
			writer.Write( names.Length );
			foreach ( var name in names ) { writer.Write( name ); writer.Write( mount.PakSignature( name ) ); }
			writer.Write( index.Count );
			foreach ( var pair in index ) { writer.Write( pair.Key ); writer.Write( pair.Value ); }
			writer.Flush();
			FileSystem.Cache.Set( CacheKey, stream.ToArray() );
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

	const long ResidentBudget = 512L << 20;

	long ResidentBytes()
	{
		long total = 0;
		foreach ( var at in loadOrder ) if ( loaded.TryGetValue( at, out var pak ) ) total += pak.ResidentBytes;
		return total;
	}

	RPakFile Load( int at )
	{
		lock ( gate )
		{
			if ( loaded.TryGetValue( at, out var cached ) ) return cached;
			try
			{
				var pak = mount.OpenPak( names[at] );
				if ( pak is null ) return null;
				loaded[at] = pak;
				if ( !pinned.Contains( at ) ) loadOrder.Enqueue( at );
				// like the Respawn code in SourceEngine, a pak is only kept for as long as it is needed: oldest first, once the decoded bytes of the paks
				// that are not pinned pass the budget (or there are more than a handful of them)
				while ( loadOrder.Count > 1 && (loadOrder.Count > 6 || ResidentBytes() > ResidentBudget) )
				{
					int old = loadOrder.Dequeue();
					if ( pinned.Contains( old ) ) continue;
					loaded.Remove( old ); // not disposed: a loader on another thread may still be reading from it, its files close with the object
				}
				return pak;
			}
			catch ( Exception e ) { Log.Warning( $"Apex: could not load {names[at]}: {e.Message}" ); return null; }
		}
	}
}
