using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>
/// What an output shows between the two ends of an axis, worked out from the description of its values. The program that runs the profile
/// has the code of the extension for it, and both count the steps in <see cref="AxisSteps"/>.
/// </summary>
public static class AxisValues
{
	/// <summary>Whether a rule of such an output can follow an axis.</summary>
	public static bool CanFollow(CustomSettingSchema? shown) => shown is not null && (shown.FollowsAxis || shown.Parts.OrEmpty().Any(static part => part.FollowsAxis));

	/// <summary>What it shows while the axis is somewhere between its two ends. The low end where something is wrong with the values.</summary>
	/// <param name="shown">See <see cref="CustomSchema.Shown"/>.</param>
	/// <param name="low">The value at the low end.</param>
	/// <param name="high">The value at the high end.</param>
	/// <param name="at">From 0, the low end, to 1.</param>
	public static JsonNode Between(CustomSettingSchema shown, JsonNode low, JsonNode high, double at)
	{
		if (shown.FollowsAxis)
		{
			return One(shown, low, high, at) ?? low.DeepClone();
		}

		if (low is not JsonObject)
		{
			return low.DeepClone();
		}

		var value = low.DeepClone().AsObject();
		foreach (var part in shown.Parts.OrEmpty().Where(static part => part.FollowsAxis))
		{
			if (One(part, PartOf(part, low), PartOf(part, high), at) is { } now)
			{
				value[part.Name] = now;
			}
		}

		return value;
	}

	/// <summary>The parts that are different at the two ends and can't be, because they don't follow an axis.</summary>
	public static IEnumerable<CustomSettingSchema> Stiff(CustomSettingSchema shown, JsonNode low, JsonNode high) => shown.FollowsAxis ? []
		: shown.Parts.OrEmpty().Where(part => !part.FollowsAxis && !JsonNode.DeepEquals(PartOf(part, low), PartOf(part, high)));

	/// <summary>The value at one end, with what belongs to the whole rule from the other one.</summary>
	/// <param name="shown">See <see cref="CustomSchema.Shown"/>.</param>
	/// <param name="value">What the other end has now.</param>
	/// <param name="other">Where the parts that don't follow an axis come from.</param>
	public static JsonNode WithStiffOf(CustomSettingSchema shown, JsonNode value, JsonNode other)
	{
		if (shown.FollowsAxis || value is not JsonObject || other is not JsonObject)
		{
			return value;
		}

		var made = value.DeepClone().AsObject();
		foreach (var part in shown.Parts.OrEmpty().Where(static part => !part.FollowsAxis))
		{
			made.Remove(part.Name);
			if (other[part.Name] is { } same)
			{
				made[part.Name] = same.DeepClone();
			}
		}

		return made;
	}

	/// <summary>A part that isn't there has its default.</summary>
	private static JsonNode? PartOf(CustomSettingSchema part, JsonNode value) => (value as JsonObject)?[part.Name] ?? (part.DefaultJson is { } json ? JsonNode.Parse(json) : null);

	private static JsonNode? One(CustomSettingSchema value, JsonNode? low, JsonNode? high, double at)
	{
		if (at <= 0.0 || high is null)
		{
			return low?.DeepClone();
		}

		if (at >= 1.0 || low is null)
		{
			return high.DeepClone();
		}

		if (value.Value == CustomValueKinds.Enum)
		{
			var (from, to) = (value.Options.IndexOf(Text(low)), value.Options.IndexOf(Text(high)));
			return from < 0 || to < 0 ? null : value.Options[(int)AxisSteps.Between(from, to, at, 1.0)];
		}

		if (low.GetValueKind() != JsonValueKind.Number || high.GetValueKind() != JsonValueKind.Number)
		{
			return null;
		}

		// The same as in the code that the generator writes.
		var (first, last) = (CustomValueJson.ToElement(low).GetDouble(), CustomValueJson.ToElement(high).GetDouble());
		var now = value.Choices is { IsDefaultOrEmpty: false } choices
			? AxisSteps.Nearest(first, last, at, choices.AsSpan())
			: AxisSteps.Between(first, last, at, value.Integer ? Math.Max(1.0, value.Step ?? 1.0) : value.Step ?? 0.0, value.Min ?? 0.0);
		return value.Integer ? (long)now : now;

		static string Text(JsonNode node) => node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : string.Empty;
	}
}
