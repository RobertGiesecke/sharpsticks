using System.Globalization;

namespace SharpSticks.Profiles;

// What is in AxisMore.cs without the curves. An axis that stays where it is has its place in BuiltInSources.MovedAxis.cs.
public static partial class ProfileExporter
{
	private sealed partial class Exporter
	{
		/// <summary>The measured ends of the axes, as far as the bindings that were written say them.</summary>
		public Dictionary<(int DeviceId, Axis Axis), AxisEnds> Ends { get; } = [];

		/// <returns>Null for everything else.</returns>
		private ModifierDto? ToAxisModifier(IAxisModifier modifier)
		{
			switch (modifier)
			{
				case RoundDeadzone deadzone:
					var usual = new RoundDeadzone { OtherAxis = deadzone.OtherAxis };
					return new RoundDeadzoneDto { Other = Source(deadzone.OtherAxis), Inner = Unless(deadzone.Inner, usual.Inner), Outer = Unless(deadzone.Outer, usual.Outer) };
				case Trim trim:
					var plain = new Trim();
					return new TrimDto
					{
						Hold = Button(trim.Hold), More = Button(trim.More), Less = Button(trim.Less), Reset = Button(trim.BackToZero),
						PerPress = Unless(trim.Step, plain.Step), PerSecond = Unless(trim.PerSecond, plain.PerSecond), ChangeMs = Unless(trim.Over, plain.Over),
					};
				default:
					return null;
			}

			ButtonSourceDto? Button(IButtonSource? source) => source is null ? null : Source(source);
		}

		/// <inheritdoc cref="ToAxisModifier"/>
		private StepsRouteDto? ToSteps(IRoute route, string id, string layer) => route is not AxisStepsRoute { Options: var options } steps ? null : new()
		{
			Id = id, Layer = layer, Source = Source(steps.Source),
			More = options.More is { } more ? Target(more) : null, Less = options.Less is { } less ? Target(less) : null,
			Every = Unless(options.Every, new AxisStepsOptions().Every), Margin = options.Margin ?? KeptMargin(steps.Source, options.Settings, layer), PulseMs = options.PulseDuration?.TotalMilliseconds, Settings = ChosenSettings(options.Settings),
		};

		private static ZoneDto WithEntry(ZoneDto zone, AxisZoneRoute route) => zone with { From = route.Entry.ToComesFrom() };

		private OutputDto WithAtStart(OutputDto output) => output with
		{
			AtStart = source.AtStart.OrEmpty().Where(start => start.Output.OutputDeviceId == output.DeviceId).DistinctBy(static start => start.Output.Axis)
				.ToImmutableSortedDictionary(static start => AxisKey(start.Output.Axis), static start => start.Position) is { IsEmpty: false } all ? all : null,
		};

		private void NoteEnds(AxisBinding axis)
		{
			var key = (axis.DeviceId, axis.Axis);
			if (axis.Ends is { } measured && !Ends.TryAdd(key, measured) && Ends[key] != measured)
			{
				// In a profile the axis has only one pair.
				var note = new OriginNoteDto
				{
					Code = "ends.differs",
					Text = string.Create(CultureInfo.InvariantCulture, $"the ends {measured.Lowest} and {measured.Highest} of '{Label(axis)}', because another route says {Ends[key].Lowest} and {Ends[key].Highest}"),
				};
				if (!_OwnNotes.Contains(note))
				{
					_OwnNotes.Add(note);
				}
			}
		}
	}
}
