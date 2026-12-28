using System.Text.Json;

namespace SharpSticks.Profiles;

// Live values: telemetry.subscribe (library design, section 7).
public sealed partial class EditorSession
{
	private const int DefaultTelemetryHz = 60;

	private bool _Subscribed;

	private string? Telemetry(string type, JsonElement root, long? id)
	{
		if (type != "telemetry.subscribe")
		{
			return null;
		}

		if (Services.Telemetry is not { } telemetry || Push is not { } push)
		{
			return Error(id, "telemetry.unavailable", "Live values need a profile started from the SharpSticks icon.");
		}

		var profileId = ProfileId(root);
		if (!root.TryGetProperty("routes", out var element) || element.ValueKind != JsonValueKind.Array
		    || element.EnumerateArray().Any(static route => route.ValueKind != JsonValueKind.String))
		{
			return Error(id, "request.invalid", "telemetry.subscribe needs the ids of the routes, as a list.");
		}

		ImmutableArray<string> routes = [..element.EnumerateArray().Select(static route => route.GetString()!).Distinct()];
		var maxHz = root.TryGetProperty("maxHz", out var hz) && hz.TryGetInt32(out var asked)
			? Math.Clamp(asked, 1, TelemetryWatch.MaxHzLimit)
			: DefaultTelemetryHz;
		var controls = root.TryGetProperty("controls", out var wanted) && wanted.ValueKind == JsonValueKind.True;

		if (!_Subscribed)
		{
			_Subscribed = true;
			OnClose(() => telemetry.Unsubscribe(this));
		}

		telemetry.Subscribe(this, profileId, routes, maxHz, push, controls);
		return Reply(id, static _ => { });
	}
}
