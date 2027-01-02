using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>
/// Cuts a profile down to one modifier, computed input or macro step, to try it without a device. See
/// <see cref="SimulatedPart"/>.
/// </summary>
public static class ModifierSimulator
{
	public const int MaxPoints = 1001;

	internal static readonly string RangeText = $"A sweep goes from -1 to 1 in 2 to {MaxPoints} points.";

	/// <summary>What a request may ask for.</summary>
	public static bool IsValid(double from, double to, int points) =>
		from is >= -1 and <= 1 && to is >= -1 and <= 1 && points is >= 2 and <= MaxPoints;

	/// <summary>
	/// The profile with one route, which has the modifier. Nothing of the other routes is left, so their
	/// problems don't matter. This is what <see cref="SimulatedModifier.Open(LoadedProfile, CustomKinds?)"/> takes, also in another process.
	/// </summary>
	/// <exception cref="ProfileException">A key of the profile can't be read.</exception>
	public static LoadedProfile Prepare(LoadedProfile profile, ModifierDto modifier) =>
		Prepare(profile, Text(modifier), (input, output) => new AxisRouteDto
		{
			Id = "r-simulated-modifier", Layer = LayerDto.MainId,
			Source = new DeviceAxisSourceDto { Device = input, Axis = Axis.X },
			Target = new() { Output = output, Axis = Axis.X },
			Modifier = modifier,
		});

	/// <summary>As <see cref="Prepare(LoadedProfile, ModifierDto)"/>, for a computed input. See <see cref="SimulatedSource"/>.</summary>
	/// <exception cref="ProfileException">A key of the profile can't be read.</exception>
	public static LoadedProfile PrepareSource(LoadedProfile profile, ComputedSourceDto source)
	{
		var id = NewKey(profile.Document.Computed?.Keys ?? [], "simulated-source");
		// It may be an axis. That is found out where its code is.
		var prepared = Prepare(profile, source.Settings.ToJsonString(), (_, output) => new ButtonRouteDto
		{
			Id = "r-simulated-source", Layer = LayerDto.MainId,
			Source = new ComputedButtonSourceDto { Source = id },
			Target = new OutputButtonTargetDto { Output = output, Button = 1 },
		});
		return LoadedProfile.FromDocument(prepared.Document with
		{
			Devices = prepared.Devices,
			Computed = (prepared.Document.Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty).Add(id, source),
		});
	}

	/// <summary>As <see cref="Prepare(LoadedProfile, ModifierDto)"/>, for a step of a macro. See <see cref="SimulatedAction"/>.</summary>
	/// <exception cref="ProfileException">A key of the profile can't be read.</exception>
	public static LoadedProfile PrepareAction(LoadedProfile profile, MacroActionDto action) =>
		Prepare(profile, JsonSerializer.Serialize(action, ProfileJsonContext.Default.MacroActionDto), (input, _) => new MacroRouteDto
		{
			Id = "r-simulated-action", Layer = LayerDto.MainId,
			Source = new DeviceButtonSourceDto { Device = input, Button = 1 },
			OnPress = [action],
			Reentry = MacroReentry.CancelAndRestart,
		});

	private static LoadedProfile Prepare(LoadedProfile profile, string part, Func<string, string, RouteDto> createRoute)
	{
		var document = profile.Document;
		var input = NewKey(profile.Devices.Keys, "simulated-input");
		var outputs = document.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty;
		var output = NewKey(outputs.Keys, "simulated-output");
		var devices = profile.Devices.Add(input, new()).ToImmutableSortedDictionary(static device => device.Key, static device => WithIdentity(device.Key, device.Value));
		var (curves, computed) = Needed(document, part);
		return LoadedProfile.FromDocument(document with
		{
			Activation = null,
			DeviceFile = null,
			Devices = devices,
			Outputs = outputs.Add(output, new()
			{
				DeviceId = outputs.Values.Select(static known => known.DeviceId).DefaultIfEmpty().Max() + 1, Axes = [Axis.X], ButtonCount = 1,
			}),
			Curves = curves,
			Computed = computed,
			// They stay, because a setting can name a layer.
			Layers =
			[
				..document.Layers.OrEmpty().Select(static layer =>
					layer with { Blocks = null, OnActivated = null, OnDeactivated = null }),
			],
			LayerControls = null,
			ValueOutputs = null,
			ReadBack = null,
			StartsIn = null,
			PausedWhile = null,
			Routes = [createRoute(input, output)],
		});
	}

	/// <summary>The curve of a modifier while every other control is at rest.</summary>
	/// <param name="prepared">From <see cref="Prepare(LoadedProfile, ModifierDto)"/>.</param>
	/// <param name="from">The first input, -1 to 1.</param>
	/// <param name="to">The last input.</param>
	/// <param name="points">How many, with both ends.</param>
	/// <param name="customTypes">The custom types this program contains.</param>
	/// <returns>The output for each input.</returns>
	/// <exception cref="ProfileException">The modifier has errors.</exception>
	public static ImmutableArray<double> Run(LoadedProfile prepared, double from, double to, int points, CustomKinds? customTypes = null)
	{
		using var modifier = SimulatedModifier.Open(prepared, customTypes);
		// Settled at rest first: a stateful modifier may take its first frame for the start of something.
		// One that changes over time would then follow the input so slowly that its curve is flat.
		if (!modifier.IsContinuous)
		{
			modifier.Step(new(), 0);
		}

		return modifier.Sweep(from, to, points);
	}

	/// <summary>As <see cref="Run"/>, but with a modifier that is closed afterwards.</summary>
	/// <exception cref="ProfileException">Its code throws, hangs or crashes.</exception>
	public static async Task<ImmutableArray<double>> RunAsync(IOpenModifier modifier, double from, double to, int points, CancellationToken cancellation)
	{
		try
		{
			if (modifier.Failure is { } failure)
			{
				throw failure.ToException();
			}

			if (!modifier.IsContinuous)
			{
				await modifier.StepAsync(new(), 0, cancellation).ConfigureAwait(false);
			}

			return await modifier.SweepAsync(from, to, points, cancellation).ConfigureAwait(false);
		}
		finally
		{
			modifier.Close();
		}
	}

	/// <summary>Keeps a part of a profile in this program, which has the built-in types only.</summary>
	/// <param name="prepared">From one of the methods that prepare a part.</param>
	/// <exception cref="ProfileException">The part has errors.</exception>
	public static IOpenModifier OpenHere(LoadedProfile prepared) => new LocalModifier(prepared);

	private static string NewKey(IEnumerable<string> known, string name)
	{
		var taken = known.ToHashSet(ProfileIds.Comparer);
		while (taken.Contains(name))
		{
			name += "-";
		}

		return name;
	}

	// The device doesn't have to exist, but the compiler refuses one that isn't assigned.
	private static DeviceDto WithIdentity(string alias, DeviceDto device) =>
		DeviceMatching.FindIdentity(device, DeviceMatching.CurrentPlatform) is null
			? device with
			{
				Identities = (device.Identities ?? ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty)
					.SetItem(DeviceMatching.CurrentPlatform ?? DeviceMatching.Windows, new() { ProductName = alias }),
			}
			: device;

	/// <summary>
	/// The shared curves and computed sources that the part can lead to. A broken one elsewhere mustn't
	/// stop this one.
	/// </summary>
	private static (ImmutableSortedDictionary<string, ModifierDto>?, ImmutableSortedDictionary<string, ComputedSourceDto>?) Needed(
		ProfileDocument document, string part)
	{
		// Looks for the names in the text: the settings of a custom type can have a reference anywhere. One too many is harmless.
		var texts = new Queue<string>([part]);
		var curves = ImmutableSortedDictionary.CreateBuilder<string, ModifierDto>();
		var computed = ImmutableSortedDictionary.CreateBuilder<string, ComputedSourceDto>();
		while (texts.TryDequeue(out var text))
		{
			Add(document.Curves, curves, Text);
			Add(document.Computed, computed, static source => source.Settings.ToJsonString());

			void Add<T>(ImmutableSortedDictionary<string, T>? all, ImmutableSortedDictionary<string, T>.Builder needed, Func<T, string> write)
			{
				foreach (var (id, entry) in all ?? ImmutableSortedDictionary<string, T>.Empty)
				{
					if (!needed.ContainsKey(id) && text.Contains($"\"{id}\"", StringComparison.OrdinalIgnoreCase))
					{
						needed.Add(id, entry);
						texts.Enqueue(write(entry));
					}
				}
			}
		}

		return (document.Curves is null ? null : curves.ToImmutable(), document.Computed is null ? null : computed.ToImmutable());
	}

	private static string Text(ModifierDto modifier) => JsonSerializer.Serialize(modifier, ProfileJsonContext.Default.ModifierDto);
}
