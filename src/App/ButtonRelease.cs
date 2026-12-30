using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using SharpSticks.VJoy;

namespace SharpSticks.App;

/// <summary>
/// <c>sharpsticks release-buttons 1,3</c>: releases every button of these vJoy devices, as far as nobody has them, and ends. A profile
/// that was killed may have left one down. A process of its own, as for <c>DeviceCommand</c>. Hats stay: no profile writes them.
/// </summary>
internal static class ButtonRelease
{
	public const string Verb = "release-buttons";

	private static readonly TimeSpan _Timeout = TimeSpan.FromSeconds(3);

	/// <summary>How long the system may take to end it after that.</summary>
	private static readonly TimeSpan _KillTimeout = TimeSpan.FromMilliseconds(500);

	private const string ReleasedWord = "released";
	private const string TakenWord = "taken";

	/// <summary>One that hangs in the driver and can't be ended. While it is there, another one would only hang too.</summary>
	private static Process? _Hanging;

	public static int Run(ImmutableHashSet<uint> ids)
	{
		var exitCode = 0;
		foreach (var id in ids.Order())
		{
			try
			{
				Console.WriteLine(LineOf(id, VJoyDeviceFactory.ReleaseButtons(id)));
			}
			// Everything ends up here on purpose: the other devices don't depend on it. Without a line, the app knows that it has failed.
			catch (Exception exception)
			{
				Console.Error.WriteLine(exception.Message);
				exitCode = 1;
			}
		}

		return exitCode;
	}

	internal static string LineOf(uint id, bool isReleased) => $"{id.ToString(CultureInfo.InvariantCulture)} {(isReleased ? ReleasedWord : TakenWord)}";

	/// <param name="lines">What the child has written until now.</param>
	internal static ButtonsReleased Read(IEnumerable<string> lines)
	{
		var said = lines.Select(static line => line.Split(' ')).Where(static words => words.Length == 2)
			.Select(static words => (Id: uint.TryParse(words[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0, Word: words[1]))
			.Where(static line => line.Id != 0).ToArray();
		return new([..said.Where(static line => line.Word == ReleasedWord).Select(static line => line.Id)], [..said.Where(static line => line.Word == TakenWord).Select(static line => line.Id)]);
	}

	/// <param name="executable">This program.</param>
	/// <param name="ids">The devices.</param>
	public static async Task<ButtonsReleased> InChildAsync(string executable, ImmutableHashSet<uint> ids)
	{
		if (Volatile.Read(ref _Hanging) is { } before)
		{
			// Not HasExited, which is already true for a process that is only on its way out.
			if (!before.WaitForExit(0))
			{
				return Read([]);
			}

			if (Interlocked.CompareExchange(ref _Hanging, null, before) == before)
			{
				before.Dispose();
			}
		}

		var lines = new ConcurrentQueue<string>();
		try
		{
			var process = Process.Start(new ProcessStartInfo(executable, [Verb, string.Join(',', ids.Order().Select(static id => id.ToString(CultureInfo.InvariantCulture)))])
			{
				CreateNoWindow = true, RedirectStandardOutput = true,
			})!;
			process.OutputDataReceived += (_, args) =>
			{
				if (args.Data is { } line)
				{
					lines.Enqueue(line);
				}
			};
			process.BeginOutputReadLine();
			if (!await HasEndedAsync(process, _Timeout).ConfigureAwait(false))
			{
				try
				{
					process.Kill();
				}
				catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
				{
					// It has just ended, or can't be ended.
				}

				if (!await HasEndedAsync(process, _KillTimeout).ConfigureAwait(false))
				{
					Volatile.Write(ref _Hanging, process);
					return Read(lines);
				}
			}

			process.Dispose();
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
		{
			// It can't be started. That is tried again.
		}

		return Read(lines);
	}

	private static async Task<bool> HasEndedAsync(Process process, TimeSpan patience)
	{
		using var timeout = new CancellationTokenSource(patience);
		try
		{
			await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
			return true;
		}
		catch (OperationCanceledException)
		{
			return false;
		}
	}
}
