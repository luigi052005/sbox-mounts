using System;
using Apex.Formats;

namespace Apex;

/// <summary>Random access over a seekable stream, so the starpak reader can run on the mount's file system.</summary>
internal sealed class StreamRandomAccess( Stream stream ) : IRandomAccess, IDisposable
{
	public long Length => stream.Length;

	public void Read( long offset, Span<byte> destination )
	{
		stream.Seek( offset, SeekOrigin.Begin );
		int done = 0;
		while ( done < destination.Length )
		{
			int n = stream.Read( destination.Slice( done ) );
			if ( n <= 0 ) throw new InvalidOperationException( "Unexpected end of file." );
			done += n;
		}
	}

	public void Dispose() => stream.Dispose();
}
