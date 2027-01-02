using System.Collections.Frozen;

namespace SharpSticks.Testing;

public static class FakesRuntime
{
	public static IFakesOutputRuntimeContext Build(
		RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> options)
	{
		var timeSource = options.TimeSource switch
		{
			FakeTimeSource t => t,
			null => new(),
			var wrongTimeSource => throw new ArgumentException(
				$"{nameof(options)}.{nameof(options.TimeSource)} must be null or a {nameof(FakeTimeSource)}, found {wrongTimeSource.GetType().FullName}",
				nameof(options)),
		};

		var runtimeContext = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(options with
		{
			TimeSource = timeSource,
		});
		return new FakesOutputRuntimeContext(runtimeContext, timeSource);
	}

	private sealed class FakesOutputRuntimeContext : IFakesOutputRuntimeContext
	{
		private readonly IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> _Implementation;
		public FakeTimeSource TimeSource { get; }


		public FakesOutputRuntimeContext(IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> implementation,
			FakeTimeSource fakeTimeSource)
		{
			_Implementation = implementation;
			TimeSource = fakeTimeSource;
		}


		FrozenDictionary<int, int> IRuntimeContext.DeviceIndexesById => _Implementation.DeviceIndexesById;

		OutputButtonStateIndex? IRuntimeContext.TryGetOutputStateIndex(OutputButtonBinding binding) =>
			_Implementation.TryGetOutputStateIndex(binding);

		ITimeSource IRuntimeContext.TimeSource => _Implementation.TimeSource;

		AxisSourceSlot IRuntimeContext.RegisterAxisSource(IAxisSource source) =>
			_Implementation.RegisterAxisSource(source);

		ValueSourceSlot IRuntimeContext.RegisterValueSource(IComputedValueSource source) =>
			_Implementation.RegisterValueSource(source);

		ButtonSourceSlot IRuntimeContext.RegisterButtonSource(IButtonSource source) =>
			_Implementation.RegisterButtonSource(source);

		IInputSynthesizer? IRuntimeContext.InputSynthesizer => _Implementation.InputSynthesizer;

		int IRuntimeContext.ResolveLayer(LayerReference layer) =>
			((IRuntimeContext)_Implementation).ResolveLayer(layer);

		void IRuntimeContext.ActivateLayer(int layerId) =>
			((IRuntimeContext)_Implementation).ActivateLayer(layerId);

		void IRuntimeContext.DeactivateLayer(int layerId) =>
			((IRuntimeContext)_Implementation).DeactivateLayer(layerId);

		void IRuntimeContext.CycleLayers(ReadOnlySpan<int> layerIds) =>
			((IRuntimeContext)_Implementation).CycleLayers(layerIds);

		void IRuntimeContext.BackToPreviousLayer() => ((IRuntimeContext)_Implementation).BackToPreviousLayer();


		FrozenDictionary<int, FakeJoystickDevice> IRuntimeContext<FakeJoystickDevice>.DevicesById =>
			_Implementation.DevicesById;

		ImmutableArray<FakeJoystickDevice> IRuntimeContext<FakeJoystickDevice>.Devices => _Implementation.Devices;

		void IDisposable.Dispose() => _Implementation.Dispose();

		IDisposable IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>.DisposeAllButExtensions() => _Implementation.DisposeAllButExtensions();

		string IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>.Name => _Implementation.Name;

		ImmutableArray<FakeOutputDevice> IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>.OutputDevices =>
			_Implementation.OutputDevices;

		void IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>.Run(CancellationToken cancellationToken,
			DebugLogger? debugLogger) =>
			_Implementation.Run(cancellationToken, debugLogger);

		void IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>.ProcessFrame(DebugLogger? debugLogger) =>
			_Implementation.ProcessFrame(debugLogger);

		int IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>.ComputeWaitTimeoutMs() =>
			_Implementation.ComputeWaitTimeoutMs();

		bool IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>.IsPaused => _Implementation.IsPaused;

		void IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>.Pause() => _Implementation.Pause();

		void IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>.Resume(DebugLogger? debugLogger) =>
			_Implementation.Resume(debugLogger);

		ImmutableArray<int> IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>.DeviceSlotIds => _Implementation.DeviceSlotIds;

		bool IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>.HasDevice(int slotId) => _Implementation.HasDevice(slotId);

		void IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>.SetDevice(int slotId, FakeJoystickDevice? device) =>
			_Implementation.SetDevice(slotId, device);

		event Action<bool>? IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>.PauseButtonChanged
		{
			add => _Implementation.PauseButtonChanged += value;
			remove => _Implementation.PauseButtonChanged -= value;
		}

		event Action<int, InputDeviceStatus>? IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>.DeviceStatusChanged
		{
			add => _Implementation.DeviceStatusChanged += value;
			remove => _Implementation.DeviceStatusChanged -= value;
		}
	}
}