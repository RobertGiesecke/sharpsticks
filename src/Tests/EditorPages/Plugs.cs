using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What is connected, and it changes while the page is open. The app hears of it at once.</summary>
internal sealed class Plugs : IDeviceSource
{
	public static ConnectedDevice Left { get; } = Of("Left");
	public static ConnectedDevice Right { get; } = Of("Right");
	public static ConnectedDevice Pedals { get; } = Of("Pedals");
	public static ConnectedDevice Rudder { get; } = Device("Rudder", 4);
	public static ConnectedDevice Pad { get; } = Device("Desk pad", 5);

	public event Action? Changed;
	private DeviceList? _List;

	public Plugs(params ReadOnlySpan<ConnectedDevice> devices) => _List = List(devices);

	public Task<DeviceList> ReadAsync() => _List is { } list ? Task.FromResult(list) : Task.FromException<DeviceList>(new IOException("Nonsense"));

	/// <summary>These are connected now, in this order.</summary>
	public void Set(params ReadOnlySpan<ConnectedDevice> devices) => Set(List(devices));

	/// <param name="list">Null if it can't be read.</param>
	public void Set(DeviceList? list)
	{
		_List = list;
		Changed?.Invoke();
	}

	/// <summary>Another one of the same model.</summary>
	public static ConnectedDevice Twin(ConnectedDevice device, int number) => device with { InstanceGuid = new($"0000000{number}-0000-0000-0000-00000000000{number}") };

	public static DeviceList List(ReadOnlySpan<ConnectedDevice> devices)
	{
		var numbered = ImmutableArray.CreateBuilder<ConnectedDevice>(devices.Length);
		foreach (var device in devices)
		{
			numbered.Add(device with { Number = numbered.Count });
		}

		return EditorProfiles.Connected with { Devices = numbered.DrainToImmutable() };
	}

	private static ConnectedDevice Of(string product) => EditorProfiles.Connected.Devices!.Value.Single(device => device.ProductName == product);

	private static ConnectedDevice Device(string product, int number) => new()
	{
		ProductName = product, ProductGuid = new($"0000000{number}-0000-0000-0000-504944564944"), InstanceGuid = new($"0000000{number}-0000-0000-0000-000000000001"),
		Axes = [Axis.X, Axis.Y, Axis.Z], ButtonCount = 4, Number = number,
	};
}