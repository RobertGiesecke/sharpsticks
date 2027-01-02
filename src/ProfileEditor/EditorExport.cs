using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Microsoft.JSInterop;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A profile that is ready to become a file for another PC, but for what the user has to choose or to know.</summary>
public sealed record ExportQuestion
{
	public required string Name { get; init; }

	/// <summary>What the file is called.</summary>
	public required string File { get; init; }

	/// <summary>The profile, see <see cref="ProfileExport.ForAnotherPc"/>.</summary>
	public required string Text { get; init; }

	/// <summary>The files of the pictures that are on this PC.</summary>
	public ImmutableArray<string> Pictures { get; init; } = [];

	/// <summary>How much they add to the file.</summary>
	public long PicturesSize { get; init; }

	/// <summary>The sounds of its steps that are on this PC. They always go along: without them, the steps would do nothing.</summary>
	public ImmutableArray<string> Sounds { get; init; } = [];

	/// <summary>How much those add to the file.</summary>
	public long SoundsSize { get; init; }

	/// <summary>The packages that only this PC has.</summary>
	public ImmutableArray<ExportPackage> Packages { get; init; } = [];

	/// <summary>The size of the file with them: each has its name there too.</summary>
	public long FileSize => PicturesSize + SizeWithoutPictures;

	private long SizeWithoutPictures => SoundsSize + Encoding.UTF8.GetByteCount(Text) + 100L * (Pictures.Length + Sounds.Length + 1);

	/// <summary>The import would refuse the file with them.</summary>
	public bool IsTooLarge => FileSize > ProfileExport.MaxBytes;

	/// <summary>Not even the sounds have room in it, so they stay here.</summary>
	public bool HasNoRoomForSounds => SizeWithoutPictures > ProfileExport.MaxBytes;
}

/// <param name="Version">Null for own code that was never built.</param>
public sealed record ExportPackage(string Id, string? Version)
{
	public string Sentence => Version is null
		? $"{Id} is your own code and not in the file. It was never built, so there is no package to pass on yet."
		: $"{Id} {Version} is only on this PC and not in the file. Pass on its package too.";
}

// A profile as one file for another PC, and what the page says about one that came from there.
public partial class Editor
{
	/// <summary>The dialog about the file. Null without a question.</summary>
	private ExportQuestion? _Export;

	private bool _IsExporting;
	private IJSObjectReference? _PictureScript;

	private Task ExportProfileAsync(ProfileDocument document) => Try(async () =>
	{
		// The app can wait for nuget.org, and nothing shows that. A second click is for the same file.
		if (_IsExporting)
		{
			return;
		}

		_IsExporting = true;
		try
		{
			// The devices come from the library's file, which has to have the last change of them.
			await SaveDraftAsync();
			var reply = await _Host!.AskAsync("profile.export", json =>
			{
				json.WritePropertyName("document");
				// The programs that start it belong to the profile. A version has those of its time.
				json.WriteRawValue(SharedDevices.Text(document with { Activation = _Work!.Document.Activation }));
			});
			var pictures = reply.GetProperty("pictures").EnumerateArray().ToList();
			var sounds = reply.TryGetProperty("sounds", out var given) ? given.EnumerateArray().ToList() : [];
			var question = new ExportQuestion
			{
				Name = document.Name is { Length: > 0 } name ? name : "Without a name",
				File = reply.GetProperty("file").GetString()!,
				Text = reply.GetProperty("text").GetString()!,
				Pictures = [..pictures.Select(static picture => picture.GetProperty("file").GetString()!)],
				PicturesSize = pictures.Sum(static picture => ProfileExport.SizeInFile(picture.GetProperty("size").GetInt64())),
				Sounds = [..sounds.Select(static sound => sound.GetProperty("file").GetString()!)],
				SoundsSize = sounds.Sum(static sound => ProfileExport.SizeInFile(sound.GetProperty("size").GetInt64())),
				Packages = [..reply.GetProperty("packages").EnumerateArray().Select(static package => new ExportPackage(package.GetProperty("package").GetString()!, package.GetProperty("version").GetString()))],
			};
			if (question.Pictures.IsEmpty && question.Packages.IsEmpty)
			{
				await DownloadAsync(question, withPictures: false);
			}
			else
			{
				_Export = question;
			}
		}
		finally
		{
			_IsExporting = false;
		}
	});

	private Task CloseExport()
	{
		(_Export, _FocusNext) = (null, FocusList);
		return Task.CompletedTask;
	}

	private async Task AnswerExportAsync(bool withPictures)
	{
		if (_Export is { } question)
		{
			await CloseExport();
			await Try(() => DownloadAsync(question, withPictures));
		}
	}

	private async Task DownloadAsync(ExportQuestion question, bool withPictures)
	{
		_PictureScript ??= await Js.InvokeAsync<IJSObjectReference>("import", "./pictures.js");
		var pictures = new Dictionary<string, byte[]>();
		foreach (var file in withPictures ? question.Pictures : [])
		{
			if (await _PictureScript.InvokeAsync<byte[]?>("bytes", file) is { } bytes)
			{
				pictures.Add(file, bytes);
			}
		}

		var sounds = new Dictionary<string, byte[]>();
		foreach (var file in question.HasNoRoomForSounds ? [] : question.Sounds)
		{
			if (await SoundSender.ReadAsync(Js, file) is { } bytes)
			{
				sounds.Add(file, bytes);
			}
		}

		await _PictureScript.InvokeVoidAsync("download", question.File, ProfileExport.Write(question.Text, pictures, sounds));
		const string about = "export";
		if (sounds.Count < question.Sounds.Length)
		{
			_Notices.Show(NoticeKind.Ask, question.HasNoRoomForSounds
				? $"{question.File} is in your downloads, but without its sounds: they are too large. Pass them on too, they are in the folder “{ProfileSounds.Folder}” beside your profiles."
				: $"{question.File} is in your downloads, but {(question.Sounds.Length - sounds.Count is 1 ? "one of its sounds" : $"{question.Sounds.Length - sounds.Count} of its sounds")} couldn’t be read and {(question.Sounds.Length - sounds.Count is 1 ? "is" : "are")} not in it.", about);
		}
		else if (withPictures && question.Pictures.Length - pictures.Count is > 0 and var lost)
		{
			_Notices.Show(NoticeKind.Ask, $"{question.File} is in your downloads, but {(lost == 1 ? "one picture" : $"{lost} pictures")} couldn’t be read and {(lost == 1 ? "is" : "are")} not in it.", about);
		}
		else
		{
			_Notices.Show(NoticeKind.Done, $"{question.File} is in your downloads.", about);
		}
	}

	/// <summary>"“Combat” imported. 2 devices follow the library, 1 is only in this profile."</summary>
	internal static string ImportedText(string? name, int following, int own)
	{
		var devices = (following, own) switch
		{
			(0, 0) => null,
			(1, 0) => " 1 device follows the library.",
			(_, 0) => $" {following} devices follow the library.",
			(0, 1) => " 1 device is only in this profile.",
			(0, _) => $" {own} devices are only in this profile.",
			_ => $" {following} {(following == 1 ? "device follows" : "devices follow")} the library, {own} {(own == 1 ? "is" : "are")} only in this profile.",
		};
		return $"“{(name is { Length: > 0 } ? name : "Without a name")}” imported.{devices}";
	}
}
