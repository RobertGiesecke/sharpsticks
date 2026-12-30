using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Sends the package file that the user has chosen or dropped to the app: a browser doesn't say where it is.</summary>
public static class PackageSender
{
	public const string Extension = ".nupkg";

	/// <summary>Said of a script instead of taking it.</summary>
	public const string NoScripts = "The browser doesn’t tell where a script is, and it may need the files next to it. Type or paste its path instead.";

	public static bool IsPackage(string name) => name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

	/// <returns>The file as the app finds it, see <see cref="ISentPackages"/>, or why it isn't sent.</returns>
	public static async Task<(ChosenPackage? Sent, string? Problem)> SendAsync(IJSRuntime js, InputFileChangeEventArgs args)
	{
		if (args.FileCount > 1)
		{
			return (null, "Choose one file at a time.");
		}

		var file = args.File;
		if (file.Name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
		{
			return (null, NoScripts);
		}

		if (!IsPackage(file.Name))
		{
			return (null, $"“{file.Name}” isn’t a .nupkg file.");
		}

		if (file.Size > ISentPackages.MaxBytes)
		{
			return (null, $"“{file.Name}” is too large to send. Type or paste its path instead.");
		}

		try
		{
			var bytes = new byte[file.Size];
			await using (var stream = file.OpenReadStream(ISentPackages.MaxBytes))
			{
				await stream.ReadExactlyAsync(bytes);
			}

			await using var script = await js.InvokeAsync<IJSObjectReference>("import", "./packages.js");
			var reply = await script.InvokeAsync<SentReply>("send", bytes);
			return reply.File is { } sent ? (new ChosenPackage(sent, IsSent: true) { Name = file.Name }, null) : (null, reply.Message);
		}
		catch (Exception exception) when (exception is IOException or JSException)
		{
			return (null, $"“{file.Name}” can’t be read: {exception.Message}");
		}
	}

	/// <param name="File">What the app calls it. Null if it hasn't taken it.</param>
	public sealed record SentReply(string? File, string? Message);
}