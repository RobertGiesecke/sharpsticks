using System.Buffers;
using System.Collections.Immutable;
using System.Text;
using SharpSticks.InputAbstractions;
using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.OutputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>The binary messages with live values: what is written is read again, and what doesn't fit is refused as a whole.</summary>
public sealed class LiveMessageTests
{
	private static readonly LiveLayout _Layout = new()
	{
		Number = 0x89ABCDEF,
		Profile = "f18",
		Branch = "night",
		Revision = 7,
		IsWatch = true,
		Modes = ["main", "Landung ü"],
		Outputs = ["vjoy", "pad"],
		Routes = [new("roll", false, []), new("zoom", false, ["coarse", "fine"]), new("macro", true, []), ..Enumerable.Range(0, 8).Select(static number => new LiveRoute($"r{number}", false, []))],
		Devices = [new("stick", [Axis.X, Axis.Slider1], [1, 2, 128], [1]), new("throttle", [], [3], []), new("bare", [Axis.Rz], [], [])],
		MouseAxes = [MouseAxis.X, MouseAxis.Wheel],
		MouseButtons = [1, 7],
		Keys = [Key.FromKeyboard(4), Key.FromKeyboard(0xEE), Key.FromConsumer(0xE9)],
		Computed = [new("lever", true), new("armed", false)],
		Programs = [new("Game.exe", ProcessConditionKind.Running), new("Other.exe", ProcessConditionKind.Focused)],
	};

	private static LiveLayout? Parse(ReadOnlySpan<byte> message)
	{
		Assert.True(LiveMessage.TryReadHeader(message, out var kind, out var number));
		Assert.Equal(LiveMessageKind.Layout, kind);
		return LiveLayout.Parse(number, message[LiveMessage.HeaderSize..].ToArray());
	}

	private static string Json(LiveLayout layout)
	{
		var buffer = new ArrayBufferWriter<byte>();
		layout.Write(buffer);
		return Encoding.UTF8.GetString(buffer.WrittenSpan);
	}

	[Fact]
	public void Layout_IsReadAsItWasWritten()
	{
		var writer = new LiveMessageWriter();
		writer.WriteLayout(_Layout);

		var read = Parse(writer.Written)!;

		Assert.Equal(_Layout.Number, read.Number);
		Assert.Equal((_Layout.Profile, _Layout.Branch, _Layout.Revision, _Layout.IsWatch), (read.Profile, read.Branch, read.Revision, read.IsWatch));
		Assert.Equal<string>(_Layout.Modes, read.Modes);
		Assert.Equal<string>(_Layout.Outputs, read.Outputs);
		Assert.Equal(_Layout.Routes.Select(static route => (route.Id, route.IsMacro, string.Join(' ', route.Parts))), read.Routes.Select(static route => (route.Id, route.IsMacro, string.Join(' ', route.Parts))));
		Assert.Equal<Key>(_Layout.Keys, read.Keys);
		Assert.Equal<LiveComputed>(_Layout.Computed, read.Computed);
		Assert.Equal<LiveProgram>(_Layout.Programs, read.Programs);
		Assert.Equal<LiveEntry>(_Layout.Entries, read.Entries);
		Assert.Equal(_Layout.GroupCount, read.GroupCount);
		Assert.Equal(Json(_Layout), Json(read));
	}

	[Fact]
	public void LayoutWithNothing_IsReadAsItWasWritten()
	{
		var writer = new LiveMessageWriter();
		writer.WriteLayout(new() { Number = 1, Profile = "f18" });

		var read = Parse(writer.Written)!;

		Assert.Equal("""{"profile":"f18","revision":0}""", Json(read));
		Assert.Empty(read.Entries);
		Assert.Equal((0, -1, -1), (read.GroupCount, read.MouseGroup, read.KeyboardGroup));
	}

	/// <summary>Both ends count the controls by themselves, so the order is part of the format.</summary>
	[Fact]
	public void Controls_ComeListByList() => Assert.Equal<LiveEntry>(
	[
		new(RuntimeControlKind.Axis, 0, (int)Axis.X), new(RuntimeControlKind.Axis, 0, (int)Axis.Slider1),
		new(RuntimeControlKind.Button, 0, 1), new(RuntimeControlKind.Button, 0, 2), new(RuntimeControlKind.Button, 0, 128), new(RuntimeControlKind.Hat, 0, 1),
		new(RuntimeControlKind.Button, 1, 3), new(RuntimeControlKind.Axis, 2, (int)Axis.Rz),
		new(RuntimeControlKind.MouseAxis, 3, (int)MouseAxis.X), new(RuntimeControlKind.MouseAxis, 3, (int)MouseAxis.Wheel),
		new(RuntimeControlKind.MouseButton, 3, 1), new(RuntimeControlKind.MouseButton, 3, 7),
		new(RuntimeControlKind.Key, 4, 0), new(RuntimeControlKind.Key, 4, 1), new(RuntimeControlKind.Key, 4, 2),
		new(RuntimeControlKind.ComputedAxis, -1, 0), new(RuntimeControlKind.ComputedButton, -1, 1),
		new(RuntimeControlKind.Condition, -1, 0), new(RuntimeControlKind.Condition, -1, 1),
	], _Layout.Entries);

	[Theory]
	[InlineData("")]
	[InlineData("[]")]
	[InlineData("""{"profile":"f18"}""")]
	[InlineData("""{"profile":null,"revision":1}""")]
	[InlineData("""{"profile":"f18","revision":1,"routes":[{}]}""")]
	[InlineData("""{"profile":"f18","revision":1,"devices":[{"device":"stick","axes":["none"]}]}""")]
	[InlineData("""{"profile":"f18","revision":1,"keyboard":{"keys":["none"]}}""")]
	public void SomethingElse_IsNoLayout(string text) => Assert.Null(LiveLayout.Parse(1, Encoding.UTF8.GetBytes(text)));

	private static readonly RouteSample _Everything = new()
	{
		Active = true, Available = true, Raw = -32768, RawMin = int.MinValue, RawMax = int.MaxValue, Normalized = 0.12345, Scaled = -7.5, Modified = 1e-5, Output = -1.0, Blend = 0.5,
	};

	private static byte[] Routes(bool isFull = false)
	{
		var writer = new LiveMessageWriter();
		writer.BeginRoutes(_Layout, isFull, 1234.5678, 1);
		writer.AddRoute(0, _Everything);
		writer.AddRoute(1, new() { Available = true, Raw = 0 });
		writer.AddPart(new() { Active = true, Scaled = 0.25, Output = 0.0 });
		writer.AddPart(new() { Modified = -0.5 });
		writer.AddRoute(2, new() { Active = true, Normalized = 0.0 });
		writer.BeginHeld();
		writer.AddHeld(new(HeldControlKind.OutputButton, 1, 128));
		writer.AddHeld(new(HeldControlKind.Key, 0, Key.FromConsumer(0xE9).Code));
		writer.AddRoute(10, default);
		return writer.Written.ToArray();
	}

	private static List<(int Index, bool Active, double? Scaled, double? Modified, double? Output)> PartsOf(LiveRoutesReader routes)
	{
		List<(int, bool, double?, double?, double?)> parts = [];
		foreach (var part in routes.Parts)
		{
			parts.Add((part.Index, part.Active, part.Scaled, part.Modified, part.Output));
		}

		Assert.Equal(parts.Count, routes.Parts.Count);
		return parts;
	}

	private static List<LiveHeldControl> HeldBy(LiveRoutesReader routes)
	{
		List<LiveHeldControl> all = [];
		foreach (var held in routes.Held)
		{
			all.Add(held);
		}

		Assert.Equal(all.Count, routes.Held.Count);
		return all;
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void Routes_AreReadAsTheyWereWritten(bool isFull)
	{
		var message = Routes(isFull);

		Assert.True(LiveMessage.TryReadHeader(message, out var kind, out var number));
		Assert.Equal((LiveMessageKind.Routes, _Layout.Number), (kind, number));
		Assert.True(LiveRoutesReader.TryRead(_Layout, message, out var routes));
		Assert.Equal((isFull, 1234.5678, 1), (routes.IsFull, routes.Milliseconds, routes.Mode));
		Assert.True(routes.MoveNext());
		Assert.Equal((0, _Everything, 0), (routes.Index, routes.Sample, routes.Held.Count));
		Assert.True(routes.MoveNext());
		Assert.Equal((1, new() { Available = true, Raw = 0 }), (routes.Index, routes.Sample));
		Assert.Equal([(0, true, 0.25, null, 0.0), (1, false, null, -0.5, null)], PartsOf(routes));
		Assert.True(routes.MoveNext());
		Assert.Equal((2, new() { Active = true, Normalized = 0.0 }, 2), (routes.Index, routes.Sample, routes.Held.Count));
		Assert.Empty(PartsOf(routes));
		Assert.Equal([new(HeldControlKind.OutputButton, 1, 128), new(HeldControlKind.Key, 0, Key.FromConsumer(0xE9).Code)], HeldBy(routes));
		Assert.True(routes.MoveNext());
		Assert.Equal((10, default), (routes.Index, routes.Sample));
		Assert.False(routes.MoveNext());
	}

	private static ControlSample SampleOf(LiveEntry entry, int round) => entry.Kind switch
	{
		_ when (entry.Number + round) % 5 == 4 => default,
		RuntimeControlKind.Axis => new(true, -5 * round, -32768, 65535),
		RuntimeControlKind.MouseAxis => new(true, (1L << 40) * round),
		RuntimeControlKind.ComputedAxis => new(true, 0, Position: -0.12345 * round),
		RuntimeControlKind.Hat => new(true, round % 9),
		_ => new(true, round % 2),
	};

	/// <summary>The same writer for all of them, with other controls each time.</summary>
	[Fact]
	public void Controls_AreReadAsTheyWereWritten()
	{
		var writer = new LiveMessageWriter();
		for (var round = 0; round < 40; round++)
		{
			var sent = Enumerable.Range(0, _Layout.Entries.Length).Where(entry => round == 0 || (entry + round) % 3 == 0).ToArray();
			writer.BeginControls(_Layout, round == 0, round);
			foreach (var group in Enumerable.Range(0, _Layout.GroupCount).Where(group => (group + round) % 2 == 0))
			{
				writer.AddGroup(group);
			}

			foreach (var entry in sent)
			{
				writer.AddControl(_Layout, entry, SampleOf(_Layout.Entries[entry], round));
			}

			Assert.True(LiveMessage.TryReadHeader(writer.Written, out var kind, out _));
			Assert.Equal(LiveMessageKind.Controls, kind);
			Assert.True(LiveControlsReader.TryRead(_Layout, writer.Written, out var controls));
			Assert.Equal((round == 0, (double)round), (controls.IsFull, controls.Milliseconds));
			for (var group = 0; group < _Layout.GroupCount; group++)
			{
				Assert.Equal((group + round) % 2 == 0, controls.IsAvailable(group));
			}

			foreach (var entry in sent)
			{
				Assert.True(controls.MoveNext());
				Assert.Equal((entry, SampleOf(_Layout.Entries[entry], round)), (controls.Index, controls.Sample));
			}

			Assert.False(controls.MoveNext());
		}
	}

	/// <summary>Each send costs the app the same, so what changes at the same moment goes out at once.</summary>
	[Fact]
	public void ControlsAfterRoutes_AreInTheSameMessage()
	{
		var writer = new LiveMessageWriter();
		writer.BeginRoutes(_Layout, false, 5.0, 1);
		writer.AddRoute(0, _Everything);
		var length = writer.Written.Length;
		writer.BeginControls(_Layout, false, 6.0, follows: true);
		writer.AddGroup(1);
		writer.AddControl(_Layout, 1, SampleOf(_Layout.Entries[1], 1));
		var message = writer.Written.ToArray();

		Assert.True(LiveRoutesReader.TryRead(_Layout, message, out var routes));
		Assert.True(routes.MoveNext());
		Assert.Equal((0, _Everything), (routes.Index, routes.Sample));
		Assert.False(routes.MoveNext());
		Assert.True(LiveControlsReader.TryRead(_Layout, routes.Rest, out var controls));
		Assert.Equal((6.0, false, true), (controls.Milliseconds, controls.IsAvailable(0), controls.IsAvailable(1)));
		Assert.True(controls.MoveNext());
		Assert.Equal((1, SampleOf(_Layout.Entries[1], 1)), (controls.Index, controls.Sample));
		Assert.False(controls.MoveNext());

		Assert.True(LiveRoutesReader.TryRead(_Layout, message.AsSpan(0, length), out routes));
		Assert.True(routes.Rest.IsEmpty);
		// Only controls, and only of the same layout.
		message[length + 1]++;
		Assert.False(LiveRoutesReader.TryRead(_Layout, message, out _));
		Assert.False(LiveRoutesReader.TryRead(_Layout, [..Routes(), ..Routes()], out _));
	}

	[Fact]
	public void Mode_IsReadAsItWasWritten()
	{
		var writer = new LiveMessageWriter();
		writer.WriteMode(_Layout, new(1, 0, LayerChangeCause.Macro));

		Assert.True(LiveMessage.TryReadMode(_Layout, writer.Written, out var change));
		Assert.Equal(new(1, 0, LayerChangeCause.Macro), change);
		Assert.False(LiveMessage.TryReadMode(_Layout, writer.Written[..^1], out _));

		writer.WriteMode(_Layout, new(2, 0, LayerChangeCause.Hold));
		Assert.False(LiveMessage.TryReadMode(_Layout, writer.Written, out _));
	}

	[Fact]
	public void Problems_AreReadAsTheyWereWritten()
	{
		(SetupPartKind Kind, string Key, string Text, bool IsFault)[] all =
		[
			(SetupPartKind.Source, "gear", "The game isn’t running.", false), (SetupPartKind.Output, """{"type":"light"}""", "No device.", true), (SetupPartKind.ValueOutput, "gear light", "No light.", true), (SetupPartKind.Test, "gear light", "Not now.", true),
			(SetupPartKind.Connection, "test.server\n", "", true), (SetupPartKind.Source, "x", new string('ä', 400), true),
		];
		var writer = new LiveMessageWriter();
		writer.BeginProblems(_Layout);
		Assert.Empty(ProblemsIn(writer.Written));
		foreach (var (kind, key, text, isFault) in all)
		{
			writer.AddProblem(kind, key, text, isFault);
		}

		var message = writer.Written.ToArray();
		Assert.Equal(all, ProblemsIn(message));
		for (var length = 0; length < message.Length; length++)
		{
			Assert.False(LiveProblemsReader.TryRead(message.AsSpan(0, length), out _), $"{length} of {message.Length}");
		}

		Assert.False(LiveProblemsReader.TryRead([..message, 0], out _));
		// Another kind of part, from a newer app.
		message[LiveMessage.HeaderSize + sizeof(ushort)] = (byte)SetupPartKind.Companion + 1;
		Assert.False(LiveProblemsReader.TryRead(message, out _));

		writer.BeginProblems(_Layout);
		writer.AddProblem(SetupPartKind.Source, "gear", new string('x', 100_000));
		Assert.Equal(LiveProblemsReader.MaxTextLength, Assert.Single(ProblemsIn(writer.Written)).Text.Length);

		static List<(SetupPartKind, string, string Text, bool)> ProblemsIn(ReadOnlySpan<byte> message)
		{
			Assert.True(LiveMessage.TryReadHeader(message, out var kind, out var number));
			Assert.Equal((LiveMessageKind.Problems, _Layout.Number), (kind, number));
			Assert.True(LiveProblemsReader.TryRead(message, out var reader));
			var found = new List<(SetupPartKind, string, string, bool)>();
			while (reader.MoveNext())
			{
				found.Add((reader.Kind, reader.Key, reader.Text, reader.IsFault));
			}

			return found;
		}
	}

	/// <summary>A page must not take over half a message, and must not read beyond one.</summary>
	[Fact]
	public void ValuesOfAnotherLength_AreRefused()
	{
		var routes = Routes();
		var writer = new LiveMessageWriter();
		writer.BeginControls(_Layout, false, 0.0);
		foreach (var entry in Enumerable.Range(0, _Layout.Entries.Length))
		{
			writer.AddControl(_Layout, entry, SampleOf(_Layout.Entries[entry], 1));
		}

		var controls = writer.Written.ToArray();
		for (var length = 0; length < routes.Length; length++)
		{
			Assert.False(LiveRoutesReader.TryRead(_Layout, routes.AsSpan(0, length), out _), $"{length} of {routes.Length}");
		}

		for (var length = 0; length < controls.Length; length++)
		{
			Assert.False(LiveControlsReader.TryRead(_Layout, controls.AsSpan(0, length), out _), $"{length} of {controls.Length}");
		}

		Assert.False(LiveRoutesReader.TryRead(_Layout, [..routes, 0], out _));
		Assert.False(LiveControlsReader.TryRead(_Layout, [..controls, 0], out _));
	}

	/// <summary>Of any bytes, whether they come from a mistake or from somebody else, nothing is read that isn't there.</summary>
	[Fact]
	public void OtherBytes_AreReadSafely()
	{
		var random = new Random(1);
		var routes = Routes();
		for (var round = 0; round < 20_000; round++)
		{
			byte[] bytes = [..routes];
			for (var change = random.Next(1, 6); change > 0; change--)
			{
				bytes[random.Next(LiveMessage.HeaderSize, bytes.Length)] = (byte)random.Next(256);
			}

			if (LiveRoutesReader.TryRead(_Layout, bytes, out var reader))
			{
				while (reader.MoveNext())
				{
					_ = reader.Sample;
					Assert.Equal(_Layout.Routes[reader.Index].Parts.Length, PartsOf(reader).Count);
					foreach (var held in HeldBy(reader))
					{
						Assert.True(held.Output < _Layout.Outputs.Length || held.Kind != HeldControlKind.OutputButton);
					}
				}
			}

			if (LiveControlsReader.TryRead(_Layout, bytes, out var controls))
			{
				while (controls.MoveNext())
				{
					_ = controls.Sample;
				}
			}
		}
	}

	[Theory]
	[InlineData(0)]
	[InlineData(7)]
	[InlineData(200)]
	public void AnotherKind_IsNone(int kind)
	{
		Assert.False(LiveMessage.TryReadHeader([(byte)kind, 0, 0, 0, 0], out _, out _));
		Assert.False(LiveMessage.TryReadHeader([1, 0, 0, 0], out _, out _));
	}

	/// <summary>A macro can't hold more than the count has room for.</summary>
	[Fact]
	public void TooManyHeldControls_AreLeftOut()
	{
		var writer = new LiveMessageWriter();
		writer.BeginRoutes(_Layout, false, 0.0, 0);
		writer.AddRoute(2, default);
		writer.BeginHeld();
		for (var number = 0; number < 300; number++)
		{
			writer.AddHeld(new(HeldControlKind.Key, 0, number));
		}

		Assert.True(LiveRoutesReader.TryRead(_Layout, writer.Written, out var routes));
		Assert.True(routes.MoveNext());
		Assert.Equal(Enumerable.Range(0, 255), HeldBy(routes).Select(static held => held.Number));
	}
}
