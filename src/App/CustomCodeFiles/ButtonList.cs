using System.Collections.Immutable;
using System.Text;
using SharpSticks.Profiles;

namespace Globals.Extensions;

/// <summary>Reads a list with a line for each button, such as "3 = 10": button 3 of the stick presses button 10 of the virtual stick.</summary>
[DeriveConfig("globals.buttonList")]
[System.ComponentModel.DisplayName("Button list")]
[ImportsFiles("Button list", ".buttons", Folders = [@"%USERPROFILE%\Button lists", "~/button-lists"])]
public sealed record ButtonList : IProfileImporter
{
	private const string Stick = "stick";
	private const string Output = "virtualStick";

	public ProfileImportResult Import(ProfileImportRequest request)
	{
		var routes = ImmutableArray.CreateBuilder<RouteDto>();
		var lines = Encoding.UTF8.GetString(request.Content.Span).Split('\n', StringSplitOptions.TrimEntries);
		foreach (var line in lines.Where(static line => line.Length > 0))
		{
			if (line.Split('=', StringSplitOptions.TrimEntries) is not [var from, var to]
			    || !int.TryParse(from, out var button) || !int.TryParse(to, out var target) || button < 1 || target < 1)
			{
				return ProfileImportResult.Refused($"“{line}” isn’t a line of a button list.");
			}

			routes.Add(new ButtonRouteDto
			{
				Id = $"button{routes.Count + 1}", Layer = "main",
				Source = new DeviceButtonSourceDto { Device = Stick, Button = button },
				Target = new OutputButtonTargetDto { Output = Output, Button = target },
			});
		}

		if (routes.Count == 0)
		{
			return ProfileImportResult.Refused("The list is empty.");
		}

		var profile = new ProfileDocument
		{
			FormatVersion = ProfileDocument.CurrentFormatVersion,
			Id = Guid.NewGuid().ToString(),
			Name = Path.GetFileNameWithoutExtension(request.FileName),
			Devices = ImmutableSortedDictionary<string, DeviceDto>.Empty.Add(Stick, new() { Name = "Stick" }),
			Outputs = ImmutableSortedDictionary<string, OutputDto>.Empty.Add(Output, new() { DeviceId = 1 }),
			Layers = [new() { Id = "main" }],
			Routes = routes.ToImmutable(),
			Origin = new() { Differences = [new() { Text = "A button stays pressed as long as you hold it. The other program only taps it.", Output = Output }] },
		};

		// The list doesn't say which stick it is for. If there is only one, it is most likely that.
		return ProfileImportResult.Of(Encoding.UTF8.GetBytes(ProfileJson.Write(profile)),
			new AskedDevice { Alias = Stick, Suggested = request.Devices is [var only] ? only.InstanceGuid : null });
	}
}
