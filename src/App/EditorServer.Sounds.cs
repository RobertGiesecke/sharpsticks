using System.Net;
using SharpSticks.Profiles;

namespace SharpSticks.App;

// The sounds of macros, for the page that lets the user choose and hear them.
internal sealed partial class EditorServer
{
	/// <summary>Where the page gets sounds from, and sends new ones to. The name is the rest of the path in both cases.</summary>
	private const string SoundsPath = "/sounds/";

	/// <summary>Without them, the page has none.</summary>
	public SoundFiles? Sounds { get; init; }

	private async Task HandleSoundAsync(PageConnection request)
	{
		if (Sounds is null || !IsFromPage(request))
		{
			await request.RefuseAsync().ConfigureAwait(false);
			return;
		}

		request.Answer["X-Content-Type-Options"] = "nosniff";
		var name = Uri.UnescapeDataString(request.Path[SoundsPath.Length..]);
		switch (request.Method)
		{
			case "GET" when Sounds.Find(name) is { } path:
				request.Answer["Content-Type"] = SoundFiles.ContentType(name);
				request.Answer["Cache-Control"] = "no-store";
				await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
				{
					await request.AnswerAsync(HttpStatusCode.OK, stream).ConfigureAwait(false);
				}

				break;
			case "GET":
				await request.AnswerAsync(HttpStatusCode.NotFound).ConfigureAwait(false);
				break;
			case "POST":
				var (stored, refusal) = request.ContentLength is > 0 and <= ProfileSounds.MaxBytes
					? Sounds.Save(name, await ReadBodyAsync(request).ConfigureAwait(false))
					: Sounds.Save(name, new byte[request.ContentLength > 0 ? ProfileSounds.MaxBytes + 1 : 0]);
				await AnswerAsync(request, stored, refusal).ConfigureAwait(false);
				break;
			default:
				await request.AnswerAsync(HttpStatusCode.MethodNotAllowed).ConfigureAwait(false);
				break;
		}
	}
}
