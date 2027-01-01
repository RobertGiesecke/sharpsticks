using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>What the entries of an extension say now, without a profile that uses them.</summary>
public sealed class OfferedReaderTests : IDisposable
{
	/// <summary>The way to a made-up game. An entry has the default one, whatever the code says.</summary>
	[DeriveConfig("test.offeredServer")]
	internal sealed record Game : Connection<FakeServer.Client>
	{
		public string Address { get; init; } = Offered.Address;
		public override FakeServer.Client CreateRuntimeClient(IConnectionContext context) => new(new() { Address = Address });
	}

	/// <summary>Something that this game reports.</summary>
	[DeriveConfig("test.offered")]
	internal sealed record Offered : IComputedButtonSource
	{
		/// <summary>Where the entries go: they can't depend on a test.</summary>
		public const string Address = "offered";

		[OfferedEntries]
		public static IReadOnlyList<OfferedEntry<Offered>> Known { get; } =
		[
			new() { Name = "Gear: down", Group = "Flight", Subject = "Gear", ValueName = "down", Settings = new() { Field = "on" } },
			new() { Name = "Gear: up", Group = "Flight", Subject = "Gear", ValueName = "up", Settings = new() { Field = "off" } },
			new() { Name = "Shields", Settings = new() { Field = "none" } },
			new() { Name = "Broken", Settings = new() { Field = "fails" } },
		];

		public Game Connection { get; init; } = new();
		public required string Field { get; init; }

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context) where TInputDevice : JoystickDevice =>
			Field == "fails" ? throw new InvalidOperationException("There is no such field.") : new Runtime(Field, context.Open(Connection));

		private sealed class Runtime(string about, FakeServer.Client? client) : IRuntimeButtonSource, IOutsideRuntimeSource
		{
			private bool IsConnected => client is { Problem: null };
			public bool IsAvailable => IsConnected && about != "none";
			public string? Problem => IsConnected && about == "none" ? "Not at a ship's controls." : null;
			public bool IsFault => false;
			public bool IsPressed(InputFrame frame) => about == "on";

			public void Dispose()
			{
			}
		}
	}

	internal enum Function
	{
		Shift,
		Zoom,
	}

	/// <summary>Something that a device of one maker reports.</summary>
	[DeriveConfig("test.offeredOfDevice")]
	internal sealed record OfDevice : IComputedButtonSource
	{
		[InputDevice(Vendor = 1)] public required string Device { get; init; }
		[OfferEachValue] public required Function Function { get; init; }

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context) where TInputDevice : JoystickDevice => new Runtime(this);

		private sealed class Runtime(OfDevice settings) : IRuntimeButtonSource
		{
			public bool IsPressed(InputFrame frame) => settings is { Device: "Stick", Function: Function.Zoom };
		}
	}

	private sealed record Number(double? Real) : IComputedAxisSource
	{
		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeAxisSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context) where TInputDevice : JoystickDevice => Real is { } real ? new Reported(real) : new Plain();

		private sealed class Plain : IRuntimeAxisSource
		{
			public double GetValue(InputFrame frame) => 0.25;
		}

		private sealed class Reported(double real) : IRuntimeAxisSource, IReportsNumber
		{
			public double GetValue(InputFrame frame) => 1.0;
			double? IReportsNumber.Number => real;
		}
	}

	private readonly FakeDeviceManager _Fakes = new();
	private readonly LiveMessageWriter _Writer = new();

	public void Dispose()
	{
		FakeServer.Say(Offered.Address, null);
		_Fakes.Dispose();
	}

	private static LiveLayout Layout(OfferedReader reader) => new() { Number = 1, Profile = "p", Revision = 1, Modes = ["main"], Offers = reader.Layout };

	private static List<(OfferedState State, double Number, string? Text, bool IsFault)> Read(LiveLayout layout, ReadOnlySpan<byte> message)
	{
		Assert.True(LiveMessage.TryReadHeader(message, out var kind, out _));
		Assert.Equal(LiveMessageKind.Offers, kind);
		Assert.True(LiveOffersReader.TryRead(layout, message, out var reader));
		var all = new List<(OfferedState, double, string?, bool)>();
		while (reader.MoveNext())
		{
			var (text, isFault) = reader.Text < 0 ? default : reader.Texts[reader.Text];
			all.Add((reader.State, reader.Number, text, isFault));
		}

		return all;
	}

	private List<(OfferedState State, double Number, string? Text, bool IsFault)> Read(OfferedReader reader)
	{
		var layout = Layout(reader);
		reader.Write(_Writer, layout);
		return Read(layout, _Writer.Written);
	}

	/// <summary>As the process of a profile makes it: from the entries of the type, whatever the profile uses.</summary>
	private OfferedReader Open()
	{
		var kinds = CustomKinds.Create([..new[] { "test.offered", "test.offeredServer" }.Select(static type => CustomTypes.All.Find(type)!).Select(static kind => kind with { Schema = kind.Schema with { Package = "Demo.Game" } })]);
		var types = ProfileCompiler.CompileOffers(ProfileTestData.Load(ProfileTestData.Json()), new Dictionary<string, int>(), kinds, ["demo.game", "Not.There"]);
		return new(types, _Fakes.TimeSource);
	}

	[Fact]
	public void EachEntry_SaysWhatItIs_OverOneConnection()
	{
		var before = FakeServer.Log(Offered.Address).Length;
		using (var reader = Open())
		{
			Assert.Equal([new LiveOffers("test.offered", "demo.game", 4)], reader.Layout);
			Assert.Equal(
			[
				(OfferedState.On, 0.0, null, false), (OfferedState.Off, 0.0, null, false),
				(OfferedState.NoData, 0.0, "Not at a ship's controls.", false),
				// Somebody else's mistake doesn't take the others with it.
				(OfferedState.NoData, 0.0, "There is no such field.", true),
			], Read(reader));
			Assert.Equal(["open 80"], FakeServer.Log(Offered.Address)[before..]);
		}

		Assert.Equal(["open 80", "close 80"], FakeServer.Log(Offered.Address)[before..]);
	}

	[Fact]
	public void WhatADeviceSays_IsThereForEachOfItsMaker()
	{
		var kind = CustomTypes.All.Find("test.offeredOfDevice")!;
		Assert.Equal(1, kind.Schema.Find("device")!.Vendor);
		var profile = ProfileJson.Parse(ProfileTestData.Json());
		var stick = profile.Devices!["stick"];
		DeviceDto From(ushort maker, string name) => stick with { Identities = stick.Identities!.ToImmutableSortedDictionary(static identity => identity.Key,
			identity => identity.Value with { ProductName = name, ProductGuid = ProductGuidEncoder.Encode(maker, 5) }) };
		profile = profile with { Devices = profile.Devices.Add("other", From(2, "Other")).Add("pedals", From(1, "Pedals")).Add("unused", From(1, "Unused") with { Ignored = true }) };

		var types = ProfileCompiler.CompileOffers(LoadedProfile.FromDocument(profile), new Dictionary<string, int> { ["stick"] = 0, ["other"] = 1, ["pedals"] = 2 },
			CustomKinds.Create([kind with { Schema = kind.Schema with { Package = "Maker" } }]), ["Maker"]);
		using var reader = new OfferedReader(types, _Fakes.TimeSource);

		Assert.Equal([new LiveOffers("test.offeredOfDevice", "Maker", 2, "pedals"), new("test.offeredOfDevice", "Maker", 2, "stick")], reader.Layout);
		Assert.Equal([OfferedState.Off, OfferedState.Off, OfferedState.Off, OfferedState.On], Read(reader).Select(static entry => entry.State));
		_Writer.WriteLayout(Layout(reader));
		Assert.Equal(reader.Layout, LiveLayout.Parse(1, _Writer.Written[LiveMessage.HeaderSize..].ToArray())!.Offers);
	}

	/// <summary>The profile then only has the alias, and the maker of the device is in the library.</summary>
	[Fact]
	public void WhatADeviceSays_IsAlsoThere_WithADeviceFile()
	{
		var kind = CustomTypes.All.Find("test.offeredOfDevice")!;
		var whole = ProfileJson.Parse(ProfileTestData.Json());
		var stick = whole.Devices!["stick"];
		var library = new DeviceFileDocument
		{
			FormatVersion = ProfileDocument.CurrentFormatVersion, FileKind = DeviceFileDocument.DevicesFileKind,
			Devices = whole.Devices.SetItem("stick", stick with { Identities = stick.Identities!.ToImmutableSortedDictionary(static identity => identity.Key, static identity => identity.Value with { ProductGuid = ProductGuidEncoder.Encode(1, 5) }) }),
		};
		var profile = LoadedProfile.FromDocument(whole with { DeviceFile = "desk.devices.json", Devices = whole.Devices.SetItem("stick", new()) }, _ => library);

		var types = ProfileCompiler.CompileOffers(profile, new Dictionary<string, int> { ["stick"] = 0 }, CustomKinds.Create([kind with { Schema = kind.Schema with { Package = "Maker" } }]), ["Maker"]);

		Assert.Equal("stick", Assert.Single(types).Device);
		Assert.All(types[0].Sources, static source => Assert.Null(source.WhyNot));
	}

	[Fact]
	public void WithoutTheGame_AllSayWhatTheConnectionSays()
	{
		using var reader = Open();
		FakeServer.Say(Offered.Address, "The game isn't running.", isFault: false);
		Assert.All(Read(reader)[..3], static entry => Assert.Equal((OfferedState.NoData, 0.0, "The game isn't running.", false), entry));

		FakeServer.Say(Offered.Address, null);
		Assert.Equal(OfferedState.On, Read(reader)[0].State);
	}

	[Fact]
	public void ANumber_IsTheRealOne_IfTheExtensionKnowsIt()
	{
		using var reader = new OfferedReader([new("t", "P", [new(new Number(142.5), null), new(new Number(null), null), new(new Number(double.NaN), null)])], _Fakes.TimeSource);
		Assert.Equal([(OfferedState.Number, 142.5, null, false), (OfferedState.Share, 0.25, null, false), (OfferedState.NoData, 0.0, null, false)], Read(reader));
	}

	[Fact]
	public void PartOfAMessage_IsRefused()
	{
		using var reader = Open();
		var layout = Layout(reader);
		reader.Write(_Writer, layout);
		var message = _Writer.Written.ToArray();
		for (var length = LiveMessage.HeaderSize; length < message.Length; length++)
		{
			Assert.False(LiveOffersReader.TryRead(layout, message.AsSpan(0, length), out _), $"{length} of {message.Length}");
		}

		Assert.False(LiveOffersReader.TryRead(layout, [..message, 0], out _));
		Assert.False(LiveOffersReader.TryRead(new() { Number = 1, Profile = "p", Revision = 1, Modes = ["main"], Offers = [new("t", "P", 5)] }, message, out _));
	}

	/// <summary>It is written five times a second, on the thread that also sends the live values.</summary>
	[Fact]
	public void Writing_MakesNoGarbage()
	{
		using var reader = Open();
		var layout = Layout(reader);
		for (var round = 0; round < 50; round++)
		{
			reader.Write(_Writer, layout);
		}

		var before = GC.GetAllocatedBytesForCurrentThread();
		for (var round = 0; round < 100; round++)
		{
			reader.Write(_Writer, layout);
		}

		Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
	}
}
