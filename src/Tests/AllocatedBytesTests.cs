namespace SharpSticks.Tests;

public sealed class AllocatedBytesTests
{
	/// <summary>
	/// What made the tests that allow no allocation fail once in a while: the thread allocates while a background
	/// collection marks, then nothing, and the collection ends. The count of the runtime alone moves then.
	/// </summary>
	[Fact]
	public void ABackgroundCollectionThatEnds_CountsNothing()
	{
		// Enough for the collection to mark for a while.
		var keep = new object[1_000_000];
		for (var index = 0; index < keep.Length; index++)
		{
			keep[index] = new object();
		}

		for (var attempt = 0; attempt < 10; attempt++)
		{
			const int started = 1;
			const int over = 2;
			var state = 0;
			var collections = GC.GetGCMemoryInfo(GCKind.Background).Index;
			var other = new Thread(() =>
			{
				GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false);
				Volatile.Write(ref state, started);
				while (GC.GetGCMemoryInfo(GCKind.Background).Index == collections)
				{
					Thread.Sleep(1);
				}

				Volatile.Write(ref state, over);
			}) { IsBackground = true };
			other.Start();
			SpinWait.SpinUntil(() => Volatile.Read(ref state) != 0);

			// A new piece for this thread, with most of it unused.
			GC.KeepAlive(new byte[100]);
			var wasMarking = Volatile.Read(ref state) == started;
			var before = AllocatedBytes.Start();
			while (Volatile.Read(ref state) != over)
			{
				Thread.SpinWait(10);
			}

			var allocated = AllocatedBytes.Since(before);
			other.Join();
			Assert.Equal(0, allocated);
			if (wasMarking)
			{
				GC.KeepAlive(keep);
				return;
			}
		}

		Assert.Skip("No background collection was still running when the thread allocated.");
	}
}
