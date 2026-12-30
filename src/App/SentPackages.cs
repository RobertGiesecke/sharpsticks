using System.Security.Cryptography;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// The package files that the page has sent, because a browser doesn't say where a chosen file is. They wait here under a name
/// that the app has made up, until the user has answered the questions about them. Nothing of them runs here.
/// </summary>
internal sealed class SentPackages(string folder, TimeProvider? clock = null) : ISentPackages
{
	/// <summary>Somebody can think about the questions for a while.</summary>
	private static readonly TimeSpan _Patience = TimeSpan.FromHours(1);

	private readonly TimeProvider _Clock = clock ?? TimeProvider.System;

	/// <summary>In the folder of the builds, which SHARPSTICKS_CACHE can move.</summary>
	public static string DefaultFolder => Path.Combine(CustomBuilds.DefaultCache, "sent");

	/// <returns>What the page calls it from now on.</returns>
	/// <exception cref="IOException">It can't be stored, or is shorter than its length says.</exception>
	public async Task<string> SaveAsync(Stream content, long length)
	{
		Directory.CreateDirectory(folder);
		RemoveOld();
		var name = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
		var path = PathOf(name);
		try
		{
			var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
			await using var closing = file.ConfigureAwait(false);
			var buffer = new byte[81920];
			for (var left = length; left > 0;)
			{
				var count = await content.ReadAsync(buffer.AsMemory(0, (int)Math.Min(left, buffer.Length))).ConfigureAwait(false);
				if (count == 0)
				{
					throw new EndOfStreamException("The file ended too early.");
				}

				await file.WriteAsync(buffer.AsMemory(0, count)).ConfigureAwait(false);
				left -= count;
			}
		}
		catch
		{
			Remove(name);
			throw;
		}

		return name;
	}

	public string? Find(string name) => IsName(name) && PathOf(name) is var path && File.Exists(path) ? path : null;

	public void Remove(string name)
	{
		if (IsName(name))
		{
			TryDelete(PathOf(name));
		}
	}

	// The name comes back from the page and becomes part of a path.
	private static bool IsName(string name) => name.Length == 32 && name.All(char.IsAsciiHexDigitLower);

	private string PathOf(string name) => Path.Combine(folder, name + ".nupkg");

	/// <summary>Removes those that nobody has wanted for a while.</summary>
	public void RemoveOld()
	{
		if (!Directory.Exists(folder))
		{
			return;
		}

		var before = _Clock.GetUtcNow() - _Patience;
		try
		{
			foreach (var file in Directory.EnumerateFiles(folder, "*.nupkg"))
			{
				if (File.GetLastWriteTimeUtc(file) < before.UtcDateTime)
				{
					TryDelete(file);
				}
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// Next time. Nothing else depends on it.
		}
	}

	private static void TryDelete(string file)
	{
		try
		{
			File.Delete(file);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// Next time.
		}
	}
}