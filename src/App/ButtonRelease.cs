using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using SharpSticks.VJoy;

namespace SharpSticks.App;

/// <summary>
/// <c>sharpsticks release-buttons 1,3</c>: releases every button of these vJoy devices, as far as nobody has them, and ends. A profile
/// that was killed may have left one down. A process of its own, as for <see cref="DeviceCommand"/>. Hats stay: no profile writes them.
/// </summary>
internal static class ButtonRelease
{
	public const string Verb = "release-buttons";

	private static readonly TimeSpan _Timeout = TimeSpan.FromSeconds(3);

	public static int Run(ImmutableHashSet<uint> ids)
	{
		var exitCode = 0;
		foreach (var id in ids.Order())
		{
			try
			{
				VJoyDeviceFactory.ReleaseButtons(id);
			}
			// Everything ends up here on purpose: it is tried once, and the other devices don't depend on it.
			catch (Exception exception)
			{
				Console.Error.WriteLine(exception.Message);
				exitCode = 1;
			}
		}

		return exitCode;
	}

	/// <param name="executable">This program.</param>
	/// <param name="ids">The devices.</param>
	public static async Task InChildAsync(string executable, ImmutableHashSet<uint> ids)
	{
		try
		{
			using var process = Process.Start(new ProcessStartInfo(executable, [Verb, string.Join(',', ids.Order().Select(static id => id.ToString(CultureInfo.InvariantCulture)))]) { CreateNoWindow = true })!;
			using var timeout = new CancellationTokenSource(_Timeout);
			try
			{
				await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				process.Kill();
			}
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
		{
			// It is only tried. A profile that takes the device later writes all of it.
		}
	}
}
