using System.Collections.Immutable;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The sound files between the browser and the app.</summary>
public static class SoundSender
{
	public static string Accept { get; } = string.Join(',', ProfileSounds.Extensions);

	/// <returns>What the app calls the sound, or why it isn't taken.</returns>
	public static async Task<(string? File, string? Problem)> SendAsync(IJSRuntime js, InputFileChangeEventArgs args)
	{
		if (args.FileCount > 1)
		{
			return (null, "Choose one file at a time.");
		}

		var file = args.File;
		if (!ProfileSounds.Extensions.Any(extension => file.Name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
		{
			return (null, $"“{file.Name}” isn’t a WAV, MP3 or FLAC file.");
		}

		if (file.Size > ProfileSounds.MaxBytes)
		{
			return (null, $"“{file.Name}” is too large. A sound can have {ProfileSounds.MaxBytes / 1_000_000} MB.");
		}

		try
		{
			var bytes = new byte[file.Size];
			await using (var stream = file.OpenReadStream(ProfileSounds.MaxBytes))
			{
				await stream.ReadExactlyAsync(bytes);
			}

			return await StoreAsync(js, file.Name, bytes);
		}
		catch (Exception exception) when (exception is IOException or JSException)
		{
			return (null, $"“{file.Name}” can’t be read: {exception.Message}");
		}
	}

	/// <summary>
	/// Stores the sounds that came with a profile. One that this PC has already under another name, or whose name is taken by another sound,
	/// is called differently here.
	/// </summary>
	/// <returns>What they are called here. One that isn't taken is missing, and its step says so.</returns>
	public static async Task<Dictionary<string, string>> KeepAsync(IJSRuntime js, ImmutableSortedDictionary<string, byte[]> sounds)
	{
		var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (var (name, bytes) in sounds)
		{
			if (await StoreAsync(js, name, bytes) is { File: { } stored })
			{
				names.Add(name, stored);
			}
		}

		return names;
	}

	/// <returns>Null if the app doesn't have it.</returns>
	public static async Task<byte[]?> ReadAsync(IJSRuntime js, string name)
	{
		await using var script = await ImportAsync(js);
		return await script.InvokeAsync<byte[]?>("bytes", name);
	}

	/// <summary>Plays it in the browser, which shows what the step will do without running the profile.</summary>
	/// <returns>Why it can't be heard. Null if it can.</returns>
	public static async Task<string?> HearAsync(IJSRuntime js, string name, double volume)
	{
		await using var script = await ImportAsync(js);
		return await script.InvokeAsync<string?>("hear", name, volume);
	}

	private static async Task<(string? File, string? Problem)> StoreAsync(IJSRuntime js, string name, byte[] bytes)
	{
		await using var script = await ImportAsync(js);
		var reply = await script.InvokeAsync<PackageSender.SentReply>("store", name, bytes);
		return (reply.File, reply.Message);
	}

	private static ValueTask<IJSObjectReference> ImportAsync(IJSRuntime js) => js.InvokeAsync<IJSObjectReference>("import", "./sounds.js");
}
