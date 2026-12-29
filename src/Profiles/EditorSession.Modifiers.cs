using System.Text.Json;

namespace SharpSticks.Profiles;

// Modifiers, computed inputs and macro steps that the page keeps open, so that it can show what they remember. They end with the page.
public sealed partial class EditorSession
{
	private const int MaxModifiers = 64;
	private const int MaxOutputLines = 500;
	private static readonly TimeSpan _OutputDelay = TimeSpan.FromMilliseconds(200);

	private sealed class PageModifier
	{
		public required long Number { get; init; }
		public required SimulatedKind Kind { get; init; }
		public required string ProfileId { get; init; }
		public required string Branch { get; init; }

		/// <summary>The custom type, for messages. Null if it is only somewhere inside.</summary>
		public string? Name { get; set; }

		/// <summary>It is in the app and not in the program with the user's code.</summary>
		public bool IsHere { get; set; }

		// A computed input or a step has the same methods.
		public IOpenModifier Modifier { get; set; } = null!;
	}

	/// <summary>By number. Guarded by <see cref="_Handling"/>.</summary>
	private readonly Dictionary<long, PageModifier> _Modifiers = [];

	private long _LastModifier;
	private bool _ClosesModifiers;

	private string? Modifiers(string type, JsonElement root, long? id) => type switch
	{
		"modifier.simulate" => Simulate(root, id),
		"modifier.open" => OpenPart(root, id, SimulatedKind.Modifier),
		"modifier.step" => StepPart(root, id, SimulatedKind.Modifier),
		"modifier.sweep" => SweepModifier(root, id),
		"modifier.set" => SetPart(root, id, SimulatedKind.Modifier),
		"modifier.close" => ClosePart(root, id, SimulatedKind.Modifier),
		"source.open" => OpenPart(root, id, SimulatedKind.Source),
		"source.step" => StepPart(root, id, SimulatedKind.Source),
		"source.set" => SetPart(root, id, SimulatedKind.Source),
		"source.close" => ClosePart(root, id, SimulatedKind.Source),
		"action.open" => OpenPart(root, id, SimulatedKind.Action),
		"action.step" => StepPart(root, id, SimulatedKind.Action),
		"action.set" => SetPart(root, id, SimulatedKind.Action),
		"action.close" => ClosePart(root, id, SimulatedKind.Action),
		_ => null,
	};

	/// <summary>In requests and in the codes of errors.</summary>
	private static string WordOf(SimulatedKind kind) => kind switch
	{
		SimulatedKind.Source => "source",
		SimulatedKind.Action => "action",
		_ => "modifier",
	};

	private string Simulate(JsonElement root, long? id)
	{
		var sweep = ReadSweep(root);
		var prepared = PreparedPart(root, SimulatedKind.Modifier);
		return Later(id, async cancellation =>
		{
			var (modifier, _) = await OpenAsync(prepared, ModifierListener.None, cancellation).ConfigureAwait(false);
			return ReplySweep(id, sweep, await ModifierSimulator.RunAsync(modifier, sweep.From, sweep.To, sweep.Points, cancellation).ConfigureAwait(false));
		});
	}

	private string OpenPart(JsonElement root, long? id, SimulatedKind kind)
	{
		if (_Modifiers.Count >= MaxModifiers)
		{
			return Error(id, $"{WordOf(kind)}.many", $"At most {MaxModifiers} modifiers, computed inputs and steps can be open.");
		}

		var prepared = PreparedPart(root, kind);
		var opened = new PageModifier { Number = ++_LastModifier, Kind = kind, ProfileId = ProfileId(root), Branch = BranchOf(root, ProfileId(root)), Name = NameOf(prepared) };
		if (!_ClosesModifiers)
		{
			_ClosesModifiers = true;
			OnClose(CloseModifiers);
		}

		return Later(id, async cancellation =>
		{
			var (modifier, isHere) = await OpenAsync(prepared, ListenerFor(opened), cancellation).ConfigureAwait(false);
			(opened.Modifier, opened.IsHere) = (modifier, isHere);
			lock (_Handling)
			{
				if (cancellation.IsCancellationRequested)
				{
					modifier.Close();
					throw new OperationCanceledException(cancellation);
				}

				_Modifiers.Add(opened.Number, opened);
			}

			return Reply(id, json => WriteOpened(json, opened));
		});
	}

	private async Task<(IOpenModifier Modifier, bool IsHere)> OpenAsync(LoadedProfile prepared, ModifierListener listener, CancellationToken cancellation) =>
		Services.Builds is { } builds && CustomCodeNeed.UsesCustomTypes(prepared)
			? (await builds.OpenAsync(prepared, listener, cancellation).ConfigureAwait(false), false)
			: (ModifierSimulator.OpenHere(prepared), true);

	private static void WriteOpened(Utf8JsonWriter json, PageModifier opened)
	{
		json.WriteNumber("instance", opened.Number);
		json.WriteBoolean("continuous", opened.Modifier.IsContinuous);
		json.WriteBoolean("failed", opened.Modifier.Failure is not null);
	}

	private string StepPart(JsonElement root, long? id, SimulatedKind kind)
	{
		var modifier = Opened(root, kind).Modifier;
		var elapsedMs = 4.0;
		if (!TryNumber(root, "elapsedMs", ref elapsedMs) || elapsedMs is not (>= 0 and <= SimulatedPart.MaxElapsedMs))
		{
			throw Invalid($"A step takes 0 to {SimulatedPart.MaxElapsedMs} ms.");
		}

		var inputs = ReadInputs(root);
		if (kind == SimulatedKind.Action)
		{
			inputs = inputs with { Run = root.TryGetProperty("run", out var run) && run.ValueKind == JsonValueKind.True };
		}

		return Later(id, async cancellation =>
		{
			var step = await modifier.StepAsync(inputs, elapsedMs, cancellation).ConfigureAwait(false);
			return Reply(id, json =>
			{
				if (kind == SimulatedKind.Action)
				{
					json.WriteBoolean("running", step.IsRunning);
					json.WritePropertyName("waitMs");
					WriteFinite(json, step.WaitMs);
					json.WritePropertyName("sent");
					MacroActionJson.ToElement(step.Sent).WriteTo(json);
					return;
				}

				json.WritePropertyName("output");
				WriteFinite(json, step.Output);
				if (kind == SimulatedKind.Modifier)
				{
					json.WritePropertyName("blend");
					WriteFinite(json, step.Blend);
				}
			});
		});
	}

	private static SimulatedInputs ReadInputs(JsonElement root)
	{
		if (!root.TryGetProperty("inputs", out var inputs))
		{
			return new();
		}

		if (inputs.ValueKind != JsonValueKind.Object)
		{
			throw Invalid("The inputs are an object.");
		}

		double? value = null;
		if (inputs.TryGetProperty("value", out var element))
		{
			value = element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out var number) && number is >= -1 and <= 1
				? number
				: throw Invalid("The value of the input is a number from -1 to 1.");
		}

		var settings = ImmutableSortedDictionary.CreateBuilder<string, double>();
		if (inputs.TryGetProperty("settings", out var named))
		{
			if (named.ValueKind != JsonValueKind.Object)
			{
				throw Invalid("The settings are an object.");
			}

			foreach (var setting in named.EnumerateObject())
			{
				settings[setting.Name] = setting.Value.ValueKind switch
				{
					JsonValueKind.True => 1,
					JsonValueKind.False => 0,
					JsonValueKind.Number when setting.Value.TryGetDouble(out var number) => number,
					_ => throw Invalid($"The input '{setting.Name}' needs a number, true or false."),
				};
			}
		}

		return new() { Value = value, Settings = settings.ToImmutable() };
	}

	private string SweepModifier(JsonElement root, long? id)
	{
		var modifier = Opened(root, SimulatedKind.Modifier).Modifier;
		var sweep = ReadSweep(root);
		return Later(id, async cancellation =>
			ReplySweep(id, sweep, await modifier.SweepAsync(sweep.From, sweep.To, sweep.Points, cancellation).ConfigureAwait(false)));
	}

	private string SetPart(JsonElement root, long? id, SimulatedKind kind)
	{
		var opened = Opened(root, kind);
		var prepared = PreparedPart(root, kind);
		return Later(id, async cancellation =>
		{
			SimulatedState state;
			var isHere = Services.Builds is null || !CustomCodeNeed.UsesCustomTypes(prepared);
			if (isHere == opened.IsHere)
			{
				state = await opened.Modifier.SetAsync(prepared, cancellation).ConfigureAwait(false);
			}
			else
			{
				// It changes from the app into the user's program or back.
				var (modifier, _) = await OpenAsync(prepared, ListenerFor(opened), cancellation).ConfigureAwait(false);
				lock (_Handling)
				{
					if (!_Modifiers.ContainsKey(opened.Number))
					{
						modifier.Close();
						throw UnknownPart(opened.Number, kind);
					}

					opened.Modifier.Close();
					(opened.Modifier, opened.IsHere) = (modifier, isHere);
				}

				state = SimulatedState.Lost;
			}

			opened.Name = NameOf(prepared);
			return Reply(id, json =>
			{
				WriteOpened(json, opened);
				json.WriteString("state", state switch
				{
					SimulatedState.Kept => "kept",
					SimulatedState.Partly => "partly",
					SimulatedState.Lost => "lost",
					_ => "none",
				});
			});
		});
	}

	private string ClosePart(JsonElement root, long? id, SimulatedKind kind)
	{
		var opened = Opened(root, kind);
		_Modifiers.Remove(opened.Number);
		opened.Modifier.Close();
		return Reply(id, static _ => { });
	}

	private void CloseModifiers()
	{
		lock (_Handling)
		{
			foreach (var opened in _Modifiers.Values)
			{
				opened.Modifier.Close();
			}

			_Modifiers.Clear();
		}
	}

	/// <summary>
	/// Loads the newest build of the user's code. The versions in it become those of the branch, which all pages
	/// that show it hear of.
	/// </summary>
	private string Reload(ICustomBuilds builds, JsonElement root, long? id)
	{
		var profile = NamedProfile(root);
		var branch = BranchOf(root, profile.Document.Id);
		(PageModifier Opened, int Reloads)[] before = [.._Modifiers.Values.Select(static opened => (opened, opened.Modifier.Reloads))];
		return Later(id, async cancellation =>
		{
			var state = await builds.ReloadAsync(profile, cancellation, branch).ConfigureAwait(false);
			if (!state.Moved.IsEmpty || profile.Document.Packages.OrEmpty().Any(static package => package.Global))
			{
				ChangePackages(profile.Document.Id, branch, packages => [..Moved(packages, state.Moved).Where(static package => !package.Global)]);
			}

			return Reply(id, json =>
			{
				json.WriteString("profile", profile.Document.Id);
				WriteBuild(json, state);
				json.WriteStartArray("instances");
				foreach (var (opened, reloads) in before)
				{
					if (opened.Modifier.Reloads != reloads)
					{
						json.WriteStartObject();
						json.WriteNumber("instance", opened.Number);
						json.WriteString("state", "lost");
						json.WriteBoolean("failed", opened.Modifier.Failure is not null);
						json.WriteEndObject();
					}
				}

				json.WriteEndArray();
			});
		});
	}

	// ---- Reading requests -----------------------------------------------------------------------

	private PageModifier Opened(JsonElement root, SimulatedKind kind)
	{
		long number = 0;
		if (root.TryGetProperty("instance", out var element) && element.ValueKind == JsonValueKind.Number)
		{
			element.TryGetInt64(out number);
		}

		return _Modifiers.GetValueOrDefault(number) is { } opened && opened.Kind == kind ? opened : throw UnknownPart(number, kind);
	}

	private static ProfileException UnknownPart(long number, SimulatedKind kind) => new(new ProfileProblem
	{
		Severity = ProblemSeverity.Error, Code = $"{WordOf(kind)}.unknown", Path = string.Empty,
		Message = $"There is no open {SimulatedText.Of(kind)} {number}.",
	});

	/// <summary>
	/// The <c>modifier</c>, <c>source</c> or <c>action</c> of the request, itself or its path in the profile, cut out of
	/// the profile.
	/// </summary>
	private LoadedProfile PreparedPart(JsonElement root, SimulatedKind kind)
	{
		if (!root.TryGetProperty(WordOf(kind), out var element) || element.ValueKind is not (JsonValueKind.Object or JsonValueKind.String))
		{
			throw Invalid($"The request needs a {WordOf(kind)}.");
		}

		var profile = NamedProfile(root);
		try
		{
			if (element.ValueKind == JsonValueKind.String)
			{
				element = AtPath(profile.Document, element.GetString()!) ?? throw Invalid($"There is no {SimulatedText.Of(kind)} at '{element.GetString()}'.");
			}

			return kind switch
			{
				SimulatedKind.Source => ModifierSimulator.PrepareSource(profile, element.Deserialize(ProfileJsonContext.Default.ComputedSourceDto)!),
				SimulatedKind.Action => ModifierSimulator.PrepareAction(profile, element.Deserialize(ProfileJsonContext.Default.MacroActionDto)!),
				_ => ModifierSimulator.Prepare(profile, element.Deserialize(ProfileJsonContext.Default.ModifierDto)!),
			};
		}
		catch (Exception exception) when (exception is JsonException or NotSupportedException)
		{
			throw Invalid(exception.Message);
		}
	}

	/// <summary>Finds a place by its path as in <see cref="ProfileProblem.Path"/>.</summary>
	private static JsonElement? AtPath(ProfileDocument document, string path)
	{
		const string curves = "curves.";
		const string computed = "computed.";
		// These names can have dots.
		if (path.StartsWith(curves, StringComparison.Ordinal)
		    && document.Curves?.FirstOrDefault(curve => ProfileIds.Comparer.Equals(curve.Key, path[curves.Length..])).Value is { } shared)
		{
			return JsonSerializer.SerializeToElement(shared, ProfileJsonContext.Default.ModifierDto);
		}

		if (path.StartsWith(computed, StringComparison.Ordinal)
		    && document.Computed?.FirstOrDefault(source => ProfileIds.Comparer.Equals(source.Key, path[computed.Length..])).Value is { } input)
		{
			return JsonSerializer.SerializeToElement(input, ProfileJsonContext.Default.ComputedSourceDto);
		}

		using var json = JsonDocument.Parse(ProfileJson.Write(document));
		var at = json.RootElement;
		foreach (var part in path.Replace('[', '.').Split(['.', ']'], StringSplitOptions.RemoveEmptyEntries))
		{
			if (at.ValueKind == JsonValueKind.Array && int.TryParse(part, out var index) && index >= 0 && index < at.GetArrayLength())
			{
				at = at[index];
			}
			else if (at.ValueKind != JsonValueKind.Object || !at.TryGetProperty(part, out at))
			{
				return null;
			}
		}

		return at.ValueKind == JsonValueKind.Object ? at.Clone() : null;
	}

	private static string? NameOf(LoadedProfile prepared)
	{
		var route = prepared.Document.Routes!.Value[0];
		if (route is MacroRouteDto macro)
		{
			return (macro.OnPress!.Value[0] as CustomActionDto)?.Type;
		}

		if (route is ButtonRouteDto { Source: ComputedButtonSourceDto source })
		{
			return prepared.Document.Computed![source.Source].Type;
		}

		var modifier = ((AxisRouteDto)route).Modifier;
		// Shared ones can lead in a circle, which the validator refuses later.
		for (var depth = 0; depth < 10 && modifier is CurveReferenceDto reference; depth++)
		{
			modifier = prepared.Document.Curves?.FirstOrDefault(curve => ProfileIds.Comparer.Equals(curve.Key, reference.Curve)).Value;
		}

		return (modifier as CustomModifierDto)?.Type;
	}

	private readonly record struct SweepRange(double From, double To, int Points);

	private static SweepRange ReadSweep(JsonElement root)
	{
		double from = -1, to = 1;
		var points = 201;
		if (root.TryGetProperty("sweep", out var sweep)
		    && (sweep.ValueKind != JsonValueKind.Object
		        || !TryNumber(sweep, "from", ref from) || !TryNumber(sweep, "to", ref to)
		        || sweep.TryGetProperty("points", out var count) && (count.ValueKind != JsonValueKind.Number || !count.TryGetInt32(out points)))
		    || !ModifierSimulator.IsValid(from, to, points))
		{
			throw Invalid($"A sweep goes from -1 to 1 in 2 to {ModifierSimulator.MaxPoints} points.");
		}

		return new(from, to, points);
	}

	private static bool TryNumber(JsonElement json, string name, ref double number) =>
		!json.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out number);

	private static string ReplySweep(long? id, SweepRange sweep, ImmutableArray<double> outputs) => Reply(id, json =>
	{
		json.WriteNumber("from", sweep.From);
		json.WriteNumber("to", sweep.To);
		json.WriteStartArray("outputs");
		foreach (var output in outputs)
		{
			WriteFinite(json, output);
		}

		json.WriteEndArray();
	});

	// Code of the user can return anything, and JSON has no word for some of it.
	private static void WriteFinite(Utf8JsonWriter json, double? number)
	{
		if (number is { } value && double.IsFinite(value))
		{
			json.WriteNumberValue(value);
		}
		else
		{
			json.WriteNullValue();
		}
	}

	// ---- What the user's code does by itself ------------------------------------------------------

	private readonly record struct OutputLine(DateTimeOffset At, string ProfileId, long? Instance, string? Modifier, string Text);

	private readonly Lock _OutputGate = new();
	private readonly List<OutputLine> _Output = [];
	private int _DroppedOutput;

	private ModifierListener ListenerFor(PageModifier opened) => new()
	{
		Branch = opened.Branch,
		Failed = failure => Push?.Invoke(Message("modifier.failed", null, json =>
		{
			json.WriteNumber("instance", opened.Number);
			json.WriteString("modifier", opened.Name);
			json.WriteString("code", failure.Code);
			json.WriteString("exception", failure.Exception);
			json.WriteString("message", failure.Message);
			json.WriteString("file", failure.File);
			if (failure.Line is { } line)
			{
				json.WriteNumber("line", line);
			}
			else
			{
				json.WriteNull("line");
			}
		})),
		Wrote = text => AddOutput(new(DateTimeOffset.UtcNow, opened.ProfileId, opened.Number, opened.Name, text)),
	};

	private void OnOutput(CustomOutput output)
	{
		if (_BuildsProfile is { } profileId && output.ProfileIds.Contains(profileId, ProfileIds.Comparer))
		{
			AddOutput(new(DateTimeOffset.UtcNow, profileId, null, null, output.Text));
		}
	}

	/// <summary>Sends the lines together, because code can write one with every step.</summary>
	private void AddOutput(OutputLine line)
	{
		if (Push is null)
		{
			return;
		}

		lock (_OutputGate)
		{
			if (_Output.Count >= MaxOutputLines)
			{
				_DroppedOutput++;
				return;
			}

			_Output.Add(line);
			if (_Output.Count > 1)
			{
				return;
			}
		}

		_ = SendOutputAsync();
	}

	private async Task SendOutputAsync()
	{
		await Task.Delay(_OutputDelay).ConfigureAwait(false);
		OutputLine[] lines;
		int dropped;
		lock (_OutputGate)
		{
			(lines, dropped, _DroppedOutput) = ([.._Output], _DroppedOutput, 0);
			_Output.Clear();
		}

		if (_Closed.IsCancellationRequested)
		{
			return;
		}

		foreach (var group in lines.GroupBy(static line => line.ProfileId, ProfileIds.Comparer))
		{
			Push!(Message("custom.output", null, json =>
			{
				json.WriteString("profile", group.Key);
				json.WriteNumber("dropped", dropped);
				json.WriteStartArray("lines");
				foreach (var line in group)
				{
					json.WriteStartObject();
					json.WriteString("at", line.At);
					if (line.Instance is { } instance)
					{
						json.WriteNumber("instance", instance);
					}
					else
					{
						json.WriteNull("instance");
					}

					json.WriteString("modifier", line.Modifier);
					json.WriteString("text", line.Text);
					json.WriteEndObject();
				}

				json.WriteEndArray();
			}));
			dropped = 0;
		}
	}
}
