using System.Collections.Immutable;
using System.Net.WebSockets;
using System.Text.Json;

namespace SharpSticks.ProfileEditor;

/// <summary>A change of a profile that belongs to one of all profiles: two device libraries became one, or that was taken back.</summary>
/// <param name="Number">See <see cref="JoinedLibraries.Number"/>.</param>
public sealed record JoinStep(int Number, bool IsUndone);

/// <summary>A profile that follows the library only in its edits. The profile itself goes on with the devices that it had.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Runs">Its edits wait until they are applied or it stops.</param>
/// <param name="Choices">How many of its routes need somebody who says how they read their axis.</param>
/// <param name="HasErrors">Something in it has to be fixed first, which can also be the choices.</param>
public sealed record WaitingProfile(string Id, string Name, bool Runs, int Choices, bool HasErrors);

/// <summary>The profiles follow one library now, or do when nothing is in their way anymore.</summary>
public sealed record JoinedLibraries
{
	/// <summary>For taking it back.</summary>
	public required int Number { get; init; }

	/// <summary>The library.</summary>
	public required string File { get; init; }

	/// <summary>The names of the profiles that could not be changed.</summary>
	public required ImmutableArray<string> Failed { get; init; }

	/// <summary>The names of the profiles that follow it.</summary>
	public required ImmutableArray<string> Following { get; init; }

	public required ImmutableArray<WaitingProfile> Waiting { get; init; }

	/// <param name="file">The library that was asked for.</param>
	/// <param name="reply">The answer to library.join.</param>
	public static JoinedLibraries Read(string file, JsonElement reply) => new()
	{
		Number = reply.GetProperty("join").GetInt32(),
		File = file,
		Failed = Names(reply.GetProperty("failed")),
		Following = Names(reply.GetProperty("following")),
		Waiting =
		[
			..reply.GetProperty("waiting").EnumerateArray().Select(static profile => new WaitingProfile(profile.GetProperty("profile").GetString()!, profile.GetProperty("name").GetString()!,
				profile.GetProperty("runs").GetBoolean(), profile.GetProperty("choices").GetInt32(), profile.GetProperty("hasErrors").GetBoolean())),
		],
	};

	private static ImmutableArray<string> Names(JsonElement names) => [..names.EnumerateArray().Select(static name => name.GetString()!)];

	/// <summary>What has become of the profiles.</summary>
	public string Text
	{
		get
		{
			var library = LibraryText.FileLabel(File);
			var sentences = new List<string>();
			if (!Failed.IsEmpty)
			{
				sentences.Add($"{LibraryText.Names(Failed)} could not be changed.");
			}

			if (Waiting.IsEmpty)
			{
				sentences.Add($"{(Failed.IsEmpty ? "All" : "The other")} profiles follow {library} now.");
			}
			else if (!Following.IsEmpty)
			{
				sentences.Add($"{LibraryText.Names(Following)} {(Following.Length == 1 ? "follows" : "follow")} {library} now.");
			}

			foreach (var profile in Waiting)
			{
				sentences.Add($"{profile.Name} {(Following.IsEmpty && profile == Waiting[0] ? $"follows {library}" : "does")} {When(profile)}.");
			}

			return string.Join(' ', sentences);
		}
	}

	private static string When(WaitingProfile profile)
	{
		const string stop = "after Apply or a stop, because it runs";
		var first = profile switch
		{
			{ Choices: 1 } => "once you have chosen how 1 route reads its axis",
			{ Choices: > 1 } => $"once you have chosen how {profile.Choices} routes read their axis",
			{ HasErrors: true } => "once its problems are fixed",
			{ Runs: true } => null,
			// Only its own code can still say something about it.
			_ => "once its code is built",
		};
		return first is null ? stop : profile.Runs ? $"{first}, and {stop}" : first;
	}

	/// <param name="number">See <see cref="Number"/>.</param>
	/// <returns>Why it wasn't taken back, and whether it can't be anymore. Null if it was.</returns>
	public static async Task<(string Failure, bool IsRefused)?> TakeBackAsync(HostConnection host, int number)
	{
		try
		{
			await host.AskAsync("library.unjoin", json => json.WriteNumber("join", number));
			return null;
		}
		catch (HostException exception) when (exception.Code != HostConnection.ClosedCode)
		{
			return (LibraryEdits.NotUndone(exception), LibraryEdits.IsChangedSince(exception));
		}
		catch (Exception exception) when (exception is HostException or WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			return (LibraryEdits.NotReached, false);
		}
	}
}

/// <summary>What becomes of the profiles if they follow one library, in the words of the question.</summary>
internal sealed record LibraryJoinPlan
{
	/// <summary>The file that stays.</summary>
	public required string Keep { get; init; }

	/// <summary>Those that can stay, the library of this PC first.</summary>
	public required ImmutableArray<(string Name, int Profiles)> Files { get; init; }

	public required ImmutableArray<string> Lines { get; init; }

	/// <param name="reply">The answer to library.join with a preview.</param>
	public static LibraryJoinPlan Read(JsonElement reply)
	{
		var keep = reply.GetProperty("keep").GetString()!;
		var profiles = reply.GetProperty("profiles").EnumerateArray()
			.Select(static profile => (Name: profile.GetProperty("name").GetString()!, Gains: LibraryText.Amounts(profile.GetProperty("gains").EnumerateArray().Select(static thing => thing.GetString()!))?.Text,
				Differs: profile.GetProperty("differs").GetInt32(), Routes: profile.GetProperty("routes").GetInt32(), Choices: profile.GetProperty("choices").GetInt32())).ToList();
		var lines = ImmutableArray.CreateBuilder<string>();

		// Several profiles often get the same.
		foreach (var same in profiles.Where(static profile => profile.Gains is not null).GroupBy(static profile => profile.Gains!))
		{
			ImmutableArray<string> names = [..same.Select(static profile => profile.Name)];
			lines.Add($"{LibraryText.Names(names)} {(names.Length == 1 ? "gets" : "get")} {same.Key}.");
		}

		foreach (var (name, _, _, routes, _) in profiles.Where(static profile => profile.Routes > 0))
		{
			lines.Add(routes == 1 ? $"1 route of {name} then behaves differently." : $"{routes} routes of {name} then behave differently.");
		}

		foreach (var (name, _, _, _, choices) in profiles.Where(static profile => profile.Choices > 0))
		{
			lines.Add(choices == 1 ? $"1 route of {name} has settings of its own. You then choose how it reads its axis." : $"{choices} routes of {name} have settings of their own. You then choose how they read their axis.");
		}

		var added = reply.GetProperty("added").GetInt32();
		if (added > 0)
		{
			lines.Add($"{(added == 1 ? "1 device is" : $"{added} devices are")} added to {LibraryText.FileLabel(keep)}.");
		}

		foreach (var same in profiles.Where(static profile => profile.Differs > 0).GroupBy(static profile => profile.Differs))
		{
			ImmutableArray<string> names = [..same.Select(static profile => profile.Name)];
			lines.Add($"{(same.Key == 1 ? "1 thing differs. It stays" : $"{same.Key} things differ. They stay")} in {LibraryText.Names(names)} as {(names.Length == 1 ? "its" : "their")} own.");
		}

		foreach (var file in reply.GetProperty("unreadable").EnumerateArray())
		{
			lines.Add($"{LibraryText.FileLabel(file.GetString()!)} can’t be read, so it stays as it is, and so do the profiles that follow it.");
		}

		return new()
		{
			Keep = keep,
			Files = [..reply.GetProperty("files").EnumerateArray().Select(static file => (file.GetProperty("name").GetString()!, file.GetProperty("profiles").GetInt32()))],
			Lines = lines.Count == 0 ? ["The devices of the profiles stay as they are."] : lines.ToImmutable(),
		};
	}
}
