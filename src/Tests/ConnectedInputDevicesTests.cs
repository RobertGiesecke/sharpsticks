using System.Collections.Immutable;
using Collections.Pooled;
using SharpSticks.InputAbstractions;

namespace SharpSticks.Tests;

/// <summary>What extensions are told about the devices that are connected.</summary>
public sealed class ConnectedInputDevicesTests
{
	private static readonly Guid _Product = new("71000113-0000-0000-0000-504944564944");
	private static readonly InputDeviceIdentity _Stick = new() { ProductName = "Listed stick", ProductGuid = _Product, InstanceGuid = new("71000113-0000-0000-0000-000000000001") };

	private readonly Lister _Lister = new();
	private int _Heard;

	private KnownInputDevices Open(TimeSpan settle = default) => new(_Lister, () => _Heard++) { Settle = settle };

	private static string? Path(KnownInputDevices devices) => ConnectedInputDevices.FindPath(_Stick, [], devices.Connected());

	[Fact]
	public void TheListIsKept_UntilSomethingChanges()
	{
		using var devices = Open();
		Assert.Null(Path(devices));
		Assert.Null(Path(devices));
		Assert.Equal(1, _Lister.Lists);

		_Lister.Plug("there");
		Assert.Equal(1, _Heard);
		Assert.Equal("there", Path(devices));
		Assert.Equal("there", Path(devices));
		Assert.Equal(2, _Lister.Lists);

		_Lister.Plug(null);
		Assert.Null(Path(devices));
	}

	/// <summary>The system says that something came before it is in the list.</summary>
	[Fact]
	public void RightAfterAChange_NothingIsKept()
	{
		using var devices = Open(TimeSpan.FromHours(1));
		Assert.Null(Path(devices));
		_Lister.Path = "late";
		Assert.Equal("late", Path(devices));
	}

	[Fact]
	public void WhoCantTellWhenSomethingChanges_IsAskedEachTime()
	{
		_Lister.Watches = false;
		using var devices = Open();
		Assert.Null(Path(devices));
		_Lister.Path = "there";
		Assert.Equal("there", Path(devices));
	}

	[Fact]
	public void ItWatchesOnce_AndStopsAtItsEnd()
	{
		var devices = Open();
		Assert.Equal(0, _Lister.Watchers);
		devices.Watch();
		devices.Connected();
		Assert.Equal(1, _Lister.Watchers);
		devices.Dispose();
		devices.Connected();
		Assert.Equal(0, _Lister.Watchers);
	}

	/// <summary>Only reads what Windows has stored: each part of a device leads to all of them, and to none of another device.</summary>
	[Fact]
	public void OnWindows_APartLeadsToTheWholeDevice()
	{
		Assert.SkipUnless(OperatingSystem.IsWindows(), "Devices of Windows");
		const string nowhere = @"\\?\hid#vid_0000&pid_0000&col01#1&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";
		Assert.Empty(SharpSticks.DirectInput.WindowsDeviceParts.Find(nowhere, ConnectedInputDevices.HidInterface));
		var all = SharpSticks.DirectInput.WindowsDeviceParts.All(ConnectedInputDevices.HidInterface);
		Assert.SkipWhen(all.IsEmpty, "This PC has no HID device.");

		foreach (var path in all)
		{
			var parts = SharpSticks.DirectInput.WindowsDeviceParts.Find(path, ConnectedInputDevices.HidInterface);
			Assert.Contains(path, parts, StringComparer.OrdinalIgnoreCase);
			Assert.All(parts, part => Assert.Equal(parts.Order(), SharpSticks.DirectInput.WindowsDeviceParts.Find(part, ConnectedInputDevices.HidInterface).Order()));
		}
	}

	private sealed class Lister : IJoystickDeviceFactory
	{
		private readonly List<Watcher> _Watchers = [];

		public string? Path { get; set; }
		public bool Watches { get; set; } = true;
		public int Lists { get; private set; }
		public int Watchers => _Watchers.Count;

		public void Plug(string? path)
		{
			Path = path;
			_Watchers.ForEach(static watcher => watcher.Raise());
		}

		public PooledList<JoystickDevice> EnumerateConnectedInputDevices() => [];

		public ImmutableArray<AvailableInputDevice> EnumerateAvailableInputs()
		{
			Lists++;
			return Path is null ? [] : [new(0, _Stick.ProductName, _Product, [], 0) { InstanceGuid = _Stick.InstanceGuid, Path = Path }];
		}

		public IDeviceWatcher? WatchDevices()
		{
			if (!Watches)
			{
				return null;
			}

			var watcher = new Watcher(_Watchers);
			_Watchers.Add(watcher);
			return watcher;
		}

		private sealed class Watcher(List<Watcher> all) : IDeviceWatcher
		{
			public event Action? DevicesMayHaveChanged;
			public void Raise() => DevicesMayHaveChanged?.Invoke();
			public void Dispose() => all.Remove(this);
		}
	}
}
