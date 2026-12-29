namespace SharpSticks.Tests;

/// <summary>What the calling thread allocates, for the tests that allow nothing.</summary>
/// <remarks>
/// <see cref="GC.GetAllocatedBytesForCurrentThread"/> alone is wrong once in a while when other tests run beside this
/// one. A thread allocates from a piece of some kilobytes that the collector hands to it. When a background collection
/// ends its mark phase it takes away the pieces handed out since it began, and up to .NET 11.0 it does not take their
/// unused rest off the thread's count (void_allocation in the collector; newer sources do). So a thread that has
/// allocated while such a collection ran, as a test does when it builds its runtime, sees its count jump by up to 8 kB
/// a moment later without having allocated anything.
/// </remarks>
internal static class AllocatedBytes
{
	/// <summary>Call it after everything that may allocate, and allocate nothing between this and <see cref="Since"/>.</summary>
	/// <returns>The count to give to <see cref="Since"/>.</returns>
	public static long Start()
	{
		// A blocking collection waits for a background one that is running, and takes this thread's piece away with
		// the right count. A thread that allocates nothing gets no new piece, so there is nothing left to miscount.
		GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
		return GC.GetAllocatedBytesForCurrentThread();
	}

	/// <summary>The bytes that this thread has allocated since <see cref="Start"/>.</summary>
	public static long Since(long start) => GC.GetAllocatedBytesForCurrentThread() - start;
}
