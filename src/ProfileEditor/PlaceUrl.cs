using System.Text;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// A place as the part of the address behind the #, such as "profile=p-1&amp;tab=inputs&amp;group=device/leftStick&amp;origin=Button 5".
/// The browser sends that part to no server. What is as usual is left out: the branch that runs, the
/// Routes tab and the mode Main. A link from the app has its token there too.
/// </summary>
public static class PlaceUrl
{
	private const string Token = "token";

	public static string Of(Place place)
	{
		var text = new StringBuilder();
		Add("profile", place.Profile);
		Add("branch", place.Branch);
		Add("tab", place.Tab == EditorTab.Routes ? null : place.Tab.ToString().ToLowerInvariant());
		Add("mode", ProfileIds.IsMain(place.Mode) ? null : place.Mode);

		// Only what the tab shows. The rest is what was selected elsewhere, which is not part of where a link leads.
		switch (place.Tab)
		{
			case EditorTab.Routes:
				Add("route", place.Route);
				Add("stage", place.Route is null ? null : place.Stage);
				break;
			case EditorTab.Inputs or EditorTab.Outputs:
				Add("group", place.Group);
				Add("origin", place.Origin);
				Add("zone", place.Origin is null ? null : place.Zone);
				break;
			case EditorTab.Modifiers:
				Add("modifier", place.Modifier);
				Add("stage", place.Modifier is null ? null : place.Stage);
				break;
			case EditorTab.Devices:
				Add("device", place.Device);
				break;
			case EditorTab.Profile:
				Add("version", place.Version);
				Add("extension", place.Extension);
				break;
		}

		return text.ToString();

		void Add(string name, string? value)
		{
			if (value is not null)
			{
				text.Append(text.Length > 0 ? "&" : null).Append(name).Append('=').Append(Escape(value));
			}
		}
	}

	// These two are fine there, and an address that people can read is the better one.
	private static string Escape(string value) => Uri.EscapeDataString(value).Replace("%2F", "/", StringComparison.Ordinal).Replace("%20", "+", StringComparison.Ordinal);

	/// <summary>The place in an address, and the token of a link from the app. Null for what isn't there.</summary>
	/// <param name="fragment">With or without the #.</param>
	public static (Place? Place, string? Token) Read(string fragment)
	{
		var values = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var part in fragment.TrimStart('#').Split('&', StringSplitOptions.RemoveEmptyEntries))
		{
			var at = part.IndexOf('=');
			if (at > 0)
			{
				values[part[..at]] = Uri.UnescapeDataString(part[(at + 1)..].Replace('+', ' '));
			}
		}

		var token = values.GetValueOrDefault(Token);
		if (values.GetValueOrDefault("profile") is not { Length: > 0 } profile)
		{
			return (null, token);
		}

		return (new()
		{
			Profile = profile,
			Branch = values.GetValueOrDefault("branch"),
			Tab = Enum.TryParse<EditorTab>(values.GetValueOrDefault("tab"), ignoreCase: true, out var tab) && Enum.IsDefined(tab) ? tab : EditorTab.Routes,
			Mode = values.GetValueOrDefault("mode") ?? LayerDto.MainId,
			Route = values.GetValueOrDefault("route"),
			Stage = values.GetValueOrDefault("stage"),
			Group = values.GetValueOrDefault("group"),
			Origin = values.GetValueOrDefault("origin"),
			Zone = values.GetValueOrDefault("zone"),
			Modifier = values.GetValueOrDefault("modifier"),
			Device = values.GetValueOrDefault("device"),
			Version = values.GetValueOrDefault("version"),
			Extension = values.GetValueOrDefault("extension"),
		}, token);
	}
}
