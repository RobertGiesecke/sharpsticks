using System.Globalization;

namespace SharpSticks.ProfileEditor;

/// <summary>Moments, as the page writes them.</summary>
public static class TimeText
{
	/// <summary>"Today, 14:20", "20 Dec, 21:40", and the year only if it is another one.</summary>
	public static string When(DateTime local, DateTime now) =>
		local.Date == now.Date
			? local.ToString("'Today', HH:mm", CultureInfo.InvariantCulture)
			: local.ToString(local.Year == now.Year ? "d MMM, HH:mm" : "d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
}
