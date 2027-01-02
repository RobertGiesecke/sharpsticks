using System.Reflection;
using System.Text.Json;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>A profile that has no errors can be built and runs, or the editor would call something fine that then doesn't start.</summary>
public sealed class FaultlessDocumentsTests(ITestOutputHelper log)
{
	private const int Frames = 25;

	/// <summary>Builds it the way a process of a profile does, with made up devices, and moves everything they have.</summary>
	private static void Run(ProfileDocument document, int seed)
	{
		var profile = LoadedProfile.FromDocument(document);
		using var fakes = new FakeDeviceManager();
		using var outputs = new FakeOutputDeviceFactory(new FakeInputSynthesizer());
		ImmutableArray<FakeJoystickDevice> sticks =
		[
			..DeviceMatching.AssignIds(profile.Devices, DeviceMatching.CurrentPlatform)
				.Select(device => fakes.AddInputDevice(device.Key, device.Value).AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(32).AddHats(2).Build()),
		];
		foreach (var output in (document.Outputs?.Values ?? []).DistinctBy(static output => output.DeviceId))
		{
			// It throws for anything it doesn't have.
			outputs.Register(new(output.DeviceId, output.Axes is { } axes ? [..axes] : null, output.ButtonCount));
		}

		using var runtime = ProfileRuntime.Build(profile, fakes.InputDeviceFactory, outputs, CustomTypes.All);
		var random = new Random(seed);
		for (var frame = 0; frame < Frames; frame++)
		{
			foreach (var stick in sticks)
			{
				stick.SetAxisValue((Axis)random.Next(3), random.NextDouble() * 2 - 1);
				stick.SetButtonState(random.Next(1, 9), random.Next(2) == 0);
				stick.SetHat(1, random.Next(2) == 0 ? null : (HatDirection)random.Next(8));
			}

			fakes.HostInput.Mouse.Move(random.Next(-50, 51), random.Next(-50, 51));
			fakes.HostInput.Mouse.SetButton(NamedMouseButton.Left, random.Next(2) == 0);
			fakes.HostInput.Keyboard.SetKey(NamedKey.A, random.Next(2) == 0);
			fakes.HostInput.SetProcess("game.exe", running: random.Next(2) == 0);
			runtime.ProcessFrame();
		}
	}

	private static string? WhyNot(ProfileDocument document, int seed)
	{
		try
		{
			Run(document, seed);
			return null;
		}
		catch (Exception exception)
		{
			return $"{exception}\n{ProfileJson.Write(document)}";
		}
	}

	[Fact]
	public void MadeUpOnes_CanBeBuiltAndRun()
	{
		// The more kinds there are, the more profiles it takes until each of them was in one.
		const int count = 400;
		var kinds = new HashSet<string>();
		var refused = new Dictionary<string, int>();
		var routes = 0;
		var failures = new List<string>();
		var lastNew = 0;
		// Each has only its seed, so several are made at once.
		foreach (var (seed, random, document, failure) in Enumerable.Range(0, count).AsParallel().AsOrdered().WithDegreeOfParallelism(8).Select(Made))
		{
			var before = kinds.Count;
			kinds.UnionWith(random.Kinds);
			lastNew = kinds.Count > before ? seed : lastNew;
			routes += document?.Routes!.Value.Length ?? 0;
			foreach (var (code, times) in random.Refused)
			{
				refused[code] = refused.GetValueOrDefault(code) + times;
			}

			if (failure is not null)
			{
				failures.Add($"Document {seed}: {failure}");
			}
		}

		log.WriteLine($"{count} profiles with {routes} routes, the last new kind in {lastNew}. Made up again: {string.Join(", ", refused.OrderByDescending(static pair => pair.Value).Select(static pair => $"{pair.Key} {pair.Value}"))}");
		log.WriteLine(string.Join(", ", kinds.Order()));
		Assert.True(failures.Count == 0, $"{failures.Count} of {count}:\n{string.Join("\n\n", failures.Take(5))}");
		// Without a kind, nothing here says anything about it.
		Assert.Empty(EveryKind().Except(kinds));

		static (int Seed, RandomDocument Random, ProfileDocument? Document, string? Failure) Made(int seed)
		{
			var random = new RandomDocument(seed);
			try
			{
				var document = random.Make();
				return (seed, random, document, WhyNot(document, seed));
			}
			catch (Exception exception)
			{
				return (seed, random, null, $"It can't be made up. {exception}");
			}
		}
	}

	private static IEnumerable<string> EveryKind() => BuiltInSources.All.Select(static kind => $"computed.{kind.Schema.Type}").Concat(
		from type in (Type[])[typeof(RouteDto), typeof(AxisSourceDto), typeof(ButtonSourceDto), typeof(ButtonTargetDto), typeof(ModifierDto), typeof(MacroActionDto), typeof(LayerControlDto), typeof(ReadBackDto)]
		from kind in ProfileJsonContext.Default.Options.GetTypeInfo(type).PolymorphismOptions!.DerivedTypes
		where (string)kind.TypeDiscriminator! != UnsupportedKind.Discriminator
		select $"{type.Name}.{kind.TypeDiscriminator}");

	/// <summary>The profiles that the other tests have, and those among the examples.</summary>
	[Fact]
	public void Samples_CanBeBuiltAndRun()
	{
		var samples = Samples().ToArray();
		var faultless = samples.Where(static sample => IsFaultless(sample.Document)).ToArray();
		log.WriteLine($"{faultless.Length} of {samples.Length} have no errors: {string.Join(", ", faultless.Select(static sample => sample.Name))}");

		Assert.Contains(faultless, static sample => sample.Name.EndsWith("keys-to-scroll-wheel.json"));
		Assert.Contains(faultless, static sample => sample.Name == "EditorProfiles.Flight");
		var failures = faultless.Select(static sample => WhyNot(sample.Document, 1) is { } failure ? $"{sample.Name}: {failure}" : null).OfType<string>().ToArray();
		Assert.True(failures.Length == 0, string.Join("\n\n", failures));
	}

	private static bool IsFaultless(ProfileDocument document)
	{
		try
		{
			return ProfileValidator.Validate(LoadedProfile.FromDocument(document), CustomTypes.All).All(static problem => problem.Severity != ProblemSeverity.Error);
		}
		catch (ProfileException)
		{
			// Its device file is nowhere.
			return false;
		}
	}

	private static IEnumerable<(string Name, ProfileDocument Document)> Samples()
	{
		foreach (var file in Directory.GetFiles(Path.Combine(RepositoryFolder.Path, "examples", "profiles"), "*.json"))
		{
			yield return (Path.GetFileName(file), ProfileJson.Parse(File.ReadAllText(file)));
		}

		const BindingFlags all = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
		foreach (var type in typeof(FaultlessDocumentsTests).Assembly.GetTypes().Where(static type => !type.ContainsGenericParameters))
		{
			foreach (var field in type.GetFields(all).Where(static field => field.IsLiteral && field.FieldType == typeof(string)))
			{
				if (Read((string)field.GetRawConstantValue()!) is { } document)
				{
					yield return ($"{type.Name}.{field.Name}", document);
				}
			}

			foreach (var method in type.GetMethods(all).Where(static method => method.ReturnType == typeof(ProfileDocument) || method.ReturnType == typeof(LoadedProfile)))
			{
				if (!method.ContainsGenericParameters && method.GetParameters().All(static parameter => parameter.IsOptional))
				{
					var made = method.Invoke(null, [..method.GetParameters().Select(static parameter => parameter.DefaultValue)]);
					if (((made as LoadedProfile)?.Document ?? made as ProfileDocument) is { } document)
					{
						yield return ($"{type.Name}.{method.Name.Replace("get_", "")}", document);
					}
				}
			}
		}

		// Many have only the routes, and put them into the profile that all share.
		static ProfileDocument? Read(string text)
		{
			if (!text.TrimStart().StartsWith('{'))
			{
				return null;
			}

			foreach (var json in (string[])[text, Json(text)])
			{
				try
				{
					return ProfileJson.Parse(json);
				}
				catch (ProfileException)
				{
				}
			}

			return null;
		}
	}
}