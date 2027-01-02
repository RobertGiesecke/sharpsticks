using System.Text.Json;

namespace SharpSticks.Profiles;

// What is in AxisMore.cs without the curves, and an axis that stays where it is.
public static partial class ProfileScript
{
	private sealed partial class Writer
	{
		private string RoundDeadzone(RoundDeadzoneDto deadzone) => Create("RoundDeadzone",
			Setting("OtherAxis", ModifierAxis(deadzone.Other)),
			Setting("Inner", deadzone.Inner),
			Setting("Outer", deadzone.Outer));

		private string Trim(TrimDto trim) => Create("Trim",
			Setting("Hold", Optional(trim.Hold)),
			Setting("More", Optional(trim.More)),
			Setting("Less", Optional(trim.Less)),
			Setting("BackToZero", Optional(trim.Reset)),
			Setting("Step", trim.PerPress),
			Setting("PerSecond", trim.PerSecond),
			Duration("Over", trim.ChangeMs));

		private string? Optional(ButtonSourceDto? button) => button is null ? null : Source(button);

		private string Steps(StepsRouteDto steps) => Source(steps.Source, hasRouteSettings: false) + ".RouteSteps(new()" + Braces(
			Setting("More", steps.More is { } more ? Target(more) : null),
			Setting("Less", steps.Less is { } less ? Target(less) : null),
			Setting("Every", steps.Every),
			Setting("Margin", steps.Margin),
			Duration("PulseDuration", steps.PulseMs),
			Setting("Settings", ChosenSettings(steps.Settings))) + ")";

		private string MovedAxis(ComputedSourceDto source)
		{
			return Create("MovedAxis",
				Setting("MovedBy", Read(BuiltInSources.Settings.Axis, json => ModifierAxis(CustomValueJson.Read(json, ProfileJsonContext.Default.AxisSourceDto)))),
				Setting("More", Button(BuiltInSources.Settings.More)),
				Setting("Less", Button(BuiltInSources.Settings.Less)),
				Setting("BackToStart", Button(BuiltInSources.Settings.Reset)),
				Setting("PerSecond", Number(BuiltInSources.Settings.PerSecond)),
				Setting("Start", Number(BuiltInSources.Settings.Start) ?? (BuiltInSources.StartOf(source) is not 0.0 and var start ? ScriptNames.Number(start) : null)),
				Setting("Lowest", Number(BuiltInSources.Settings.Min)),
				Setting("Highest", Number(BuiltInSources.Settings.Max)));

			string? Button(string name) => Read(name, json => Source(CustomValueJson.Read(json, ProfileJsonContext.Default.ButtonSourceDto)));
			string? Number(string name) => Read(name, static json => ScriptNames.Number(json.GetDouble()));

			string? Read(string name, Func<JsonElement, string> write)
			{
				if (source.Settings[name] is not { } json)
				{
					return null;
				}

				try
				{
					return write(CustomValueJson.ToElement(json));
				}
				catch (Exception exception) when (IsWrongValue(exception))
				{
					throw new NotWrittenException($"“{name}” has a value that doesn’t fit.");
				}
			}
		}

		/// <summary>A setting of a zone.</summary>
		private static string? Entry(ZoneDto zone) => Option("Entry", zone.From.ToEntry());

		/// <summary>What comes behind the axis of a device that has measured ends.</summary>
		private static string? Ends(DeviceAxisDto? axis) => axis?.Ends is not { } ends ? null
			: $".WithEnds({ScriptNames.Number(ends.Min)}, {(ends.Rest is { } rest ? ScriptNames.Number(rest) : "null")}, {ScriptNames.Number(ends.Max)})";

		/// <summary>An entry of the list of axes that start somewhere.</summary>
		private string AtStart(string output, string name, double position) => !ControlNames.TryParseAxis(name, out var axis) ? throw new NotWrittenException($"There is no axis “{name}”.")
			: $"{Target(new AxisTargetDto { Output = output, Axis = axis })}.StartAt({ScriptNames.Number(position)})";

		/// <returns>Null if all axes start where their routes put them.</returns>
		private string? AtStart()
		{
			var all = Lines((_Document.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty).SelectMany(output => (output.Value.AtStart ?? ImmutableSortedDictionary<string, double>.Empty)
				.Select(start => Try(() => [AtStart(output.Key, start.Key, start.Value)], $"where “{start.Key}” is at the start"))), 1);
			return all.Length > 0 ? $"AtStart =\n[\n{all}]" : null;
		}
	}
}
