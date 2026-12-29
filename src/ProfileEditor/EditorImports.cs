using Microsoft.JSInterop;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// A profile as a C# script, and the script of a profile that was imported again.
public partial class Editor
{
	/// <summary>The browser saves the script like any download. Nothing is written beside the profile.</summary>
	private Task ExportScriptAsync(ProfileDocument document) => Try(async () =>
	{
		var reply = await _Host!.AskAsync("profile.script", json =>
		{
			json.WriteString("profile", _Work!.ProfileId);
			json.WritePropertyName("document");
			json.WriteRawValue(ProfileJson.Write(document));
		});
		var file = reply.GetProperty("file").GetString()!;
		FileDownload.Start((IJSInProcessRuntime)Js, file, reply.GetProperty("text").GetString()!);

		string[] notes = [..reply.GetProperty("notes").EnumerateArray().Select(static note => note.GetString()!)];
		const string about = "script";
		if (notes.Length == 0)
		{
			_Notices.Show(NoticeKind.Done, $"{file} is in your downloads.", about);
		}
		else
		{
			_Notices.Show(NoticeKind.Ask, $"{file} is in your downloads. Look at {(notes.Length == 1 ? "this" : $"these {notes.Length} things")} before you run it, they are in it as comments too: {string.Join(" ", notes)}", about);
		}
	});

	/// <summary>What the script has now is beside the list of versions, like the changes of any other branch.</summary>
	private async Task ShowImportAsync(string branch)
	{
		if (_Work!.Branch == branch)
		{
			await LoadAsync(_Work.ProfileId, OpenProfile!.Open);
		}

		_VersionStamp++;
		ShowMerge(branch);
	}
}
