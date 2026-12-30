namespace SharpSticks.Tests;

/// <summary>How long a test waits for something that happens on another thread or in another process.</summary>
internal static class Patience
{
	/// <summary>
	/// Only reached when the thing never happens, so it costs nothing to be generous. The thread for live values has a low
	/// priority: while builds keep every core busy, Windows can take several seconds each time until it runs.
	/// </summary>
	public static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

	/// <summary>For tests in which everything is played, without the thread for live values. Here a failure is to show at once.</summary>
	public static readonly TimeSpan Short = TimeSpan.FromSeconds(10);
}
