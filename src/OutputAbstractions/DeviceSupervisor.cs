namespace SharpSticks.OutputAbstractions;

/// <summary>How a device that came back was told from others.</summary>
public enum DeviceRebind
{
	/// <summary>The very device: same product, same instance.</summary>
	Exact,

	/// <summary>The same product, and the only one that could be meant: one id waited for it and one device of it was free.</summary>
	Product,

	/// <summary>The user said which one it is.</summary>
	Chosen,
}

public enum DeviceEventKind
{
	/// <summary>A device is gone or can't be read. Its inputs count as let go, the other devices keep working.</summary>
	Lost,

	/// <summary>A device is back and the first frame with it has begun, so its routes work again.</summary>
	Reconnected,

	/// <summary>Devices are there that could be the missing ones, but nothing says which is which. Nothing is bound.</summary>
	NeedsChoice,
}

/// <summary>What a <see cref="DeviceSupervisor{TInputDevice,TOutputDevice}"/> has to say.</summary>
public sealed record DeviceEvent
{
	public required DeviceEventKind Kind { get; init; }

	/// <summary>The id that routes use for the device. For <see cref="DeviceEventKind.NeedsChoice"/>, every id that waits for a device of the product.</summary>
	public required ImmutableArray<int> Slots { get; init; }

	/// <summary>Only for <see cref="DeviceEventKind.Reconnected"/>.</summary>
	public DeviceRebind? Match { get; init; }

	/// <summary>Only for <see cref="DeviceEventKind.NeedsChoice"/>: the devices that could be meant.</summary>
	public ImmutableArray<InputDeviceIdentity> Candidates { get; init; } = [];

	/// <summary>The name of the product, to say something to a person.</summary>
	public string? ProductName { get; init; }
}

public sealed record DeviceSupervisorOptions
{
	/// <summary>
	/// How long to wait after a hint before looking: devices appear in several steps, and Linux sets the permissions
	/// of a new one a moment later.
	/// </summary>
	public TimeSpan Settle { get; init; } = TimeSpan.FromMilliseconds(300);

	/// <summary>How often to look again, <see cref="Settle"/> apart, when a device that is there can't be opened yet.</summary>
	public int OpenAttempts { get; init; } = 4;

	/// <summary>
	/// The device that each id stands for, where the caller knows better than <see cref="DeclaredInputDevices"/>. A
	/// device that is connected when the supervisor starts is remembered as it is, whatever was declared.
	/// </summary>
	public IReadOnlyDictionary<int, InputDeviceIdentity>? Identities { get; init; }

	/// <summary>Devices that are never bound. Null: the input side of virtual output devices, which also come and go.</summary>
	public Func<InputDeviceIdentity, bool>? IsIgnored { get; init; }

	public TimeProvider Time { get; init; } = TimeProvider.System;
}

/// <summary>
/// Keeps the devices of a running runtime in step with what is plugged in (library design, section 6b). A device
/// that is gone is taken away, so that its inputs count as let go. A device that appears is given to the id that
/// waits for it: by product and instance, or by product alone if exactly one id waits for that product and exactly
/// one free device of it is there. An id that only knows a name gets the device with that name, if exactly one is
/// connected. Otherwise nothing is bound and <see cref="DeviceEventKind.NeedsChoice"/> asks,
/// because while flying a missing stick is better than two swapped ones. A device that is connected is never
/// moved to another id.
/// </summary>
public sealed class DeviceSupervisor<TInputDevice, TOutputDevice> : IDisposable
	where TInputDevice : JoystickDevice
	where TOutputDevice : OutputDevice
{
	private sealed class Slot
	{
		public required int Id { get; init; }

		/// <summary>What the id stands for. Null if nobody ever knew: then only the user can say.</summary>
		public InputDeviceIdentity? Wanted;

		/// <summary>What the runtime has for it.</summary>
		public InputDeviceIdentity? Bound;

		/// <summary>The runtime can't read what it has.</summary>
		public bool HasFailed;

		/// <summary><see cref="DeviceEventKind.Lost"/> was said and <see cref="DeviceEventKind.Reconnected"/> not yet.</summary>
		public bool IsLost;

		/// <summary>The runtime has read it since it was last given one.</summary>
		public bool HasBeenRead;

		public DeviceRebind Match;
		public Guid? Chosen;
	}

	private readonly IOutputRuntimeContext<TInputDevice, TOutputDevice> _Runtime;
	private readonly IJoystickDeviceFactory<TInputDevice> _Factory;
	private readonly IDeviceWatcher? _Watcher;
	private readonly DeviceSupervisorOptions _Options;
	private readonly Func<InputDeviceIdentity, bool> _IsIgnored;
	private readonly Lock _Gate = new();
	private readonly Slot[] _Slots;
	private readonly SemaphoreSlim _Asked = new(0);
	private readonly CancellationTokenSource _Stop = new();
	private readonly Task _Loop;

	// From the frame loop, which must not wait: which ids have been read for the first time since they came back.
	private int _HasNews;
	private int _IsDisposed;
	private string? _LastQuestion;

	/// <summary>Raised on a thread of the supervisor, never on the frame loop.</summary>
	public event Action<DeviceEvent>? Changed;

	/// <param name="runtime">Built, and not necessarily running yet. It stays the caller's.</param>
	/// <param name="factory">Finds and opens devices.</param>
	/// <param name="watcher">Says when to look. Null: only a failed read and <see cref="Rescan"/> do. The supervisor disposes it.</param>
	/// <param name="options">See <see cref="DeviceSupervisorOptions"/>.</param>
	public DeviceSupervisor(IOutputRuntimeContext<TInputDevice, TOutputDevice> runtime, IJoystickDeviceFactory<TInputDevice> factory,
		IDeviceWatcher? watcher = null, DeviceSupervisorOptions? options = null)
	{
		_Runtime = runtime;
		_Factory = factory;
		_Watcher = watcher;
		_Options = options ?? new();
		// Whoever reads the virtual stick of another program has asked for just that.
		_IsIgnored = _Options.IsIgnored ?? (device => VirtualOutputProducts.IsVirtualOutput(device.ProductGuid) && !_Slots!.Any(slot => slot.Wanted?.ProductGuid == device.ProductGuid));
		_Slots =
		[
			..runtime.DeviceSlotIds.Select(id =>
			{
				InputDeviceIdentity? bound = runtime.DevicesById.TryGetValue(id, out var device) ? IdentityOf(device) : null;
				return new Slot
				{
					Id = id,
					Bound = bound,
					HasBeenRead = bound is not null,
					Wanted = bound
						?? (_Options.Identities is { } known && known.TryGetValue(id, out var identity) ? identity
							: DeclaredInputDevices.TryGet(id, out var declared) ? declared.Identity : null),
					// A device that is missing from the start was never said to be lost, but it comes back like one.
					IsLost = bound is null,
				};
			}),
		];
		runtime.DeviceStatusChanged += OnStatus;
		if (watcher is not null)
		{
			watcher.DevicesMayHaveChanged += Rescan;
		}

		_Loop = Task.Run(RunAsync);
		if (_Slots.Any(static slot => slot.Bound is null))
		{
			// It may have been plugged in since the devices were listed for the runtime.
			Rescan();
		}
	}

	/// <summary>The ids that have no device now.</summary>
	public ImmutableArray<int> Missing
	{
		get
		{
			lock (_Gate)
			{
				return [.._Slots.Where(static slot => slot.Bound is null || slot.HasFailed).Select(static slot => slot.Id)];
			}
		}
	}

	/// <summary>Looks at what is connected, after the usual wait. Returns at once.</summary>
	public void Rescan()
	{
		try
		{
			_Asked.Release();
		}
		catch (ObjectDisposedException)
		{
			// A watcher's last word after the end.
		}
	}

	/// <summary>
	/// The user's answer to <see cref="DeviceEventKind.NeedsChoice"/>: this device is the one that the id stands for. It
	/// is bound right away if it is connected and no other id has it, and it is what the id waits for from now on.
	/// </summary>
	/// <param name="slotId">An id of the runtime.</param>
	/// <param name="instanceGuid">The instance of one of the candidates.</param>
	public void Assign(int slotId, Guid instanceGuid)
	{
		lock (_Gate)
		{
			var slot = _Slots.FirstOrDefault(slot => slot.Id == slotId)
				?? throw new ArgumentOutOfRangeException(nameof(slotId), slotId, "The runtime reads no device with this id.");
			slot.Chosen = instanceGuid;
			_LastQuestion = null;
		}

		Rescan();
	}

	private void OnStatus(int slotId, InputDeviceStatus status)
	{
		// On the frame loop: note it and go.
		foreach (var slot in _Slots)
		{
			if (slot.Id != slotId)
			{
				continue;
			}

			switch (status)
			{
				case InputDeviceStatus.ReadFailed:
					Volatile.Write(ref slot.HasFailed, true);
					break;
				case InputDeviceStatus.Connected:
					Volatile.Write(ref slot.HasFailed, false);
					Volatile.Write(ref slot.HasBeenRead, true);
					break;
			}
		}

		if (status != InputDeviceStatus.Missing)
		{
			Interlocked.Exchange(ref _HasNews, 1);
			Rescan();
		}
	}

	private async Task RunAsync()
	{
		var stop = _Stop.Token;
		try
		{
			while (true)
			{
				await _Asked.WaitAsync(stop).ConfigureAwait(false);
				// What the frame loop has seen is said at once. Looking at the devices waits until they have settled.
				if (Interlocked.Exchange(ref _HasNews, 0) == 1)
				{
					SayWhatIsBack();
				}

				for (var attempt = 0; attempt < Math.Max(1, _Options.OpenAttempts); attempt++)
				{
					await Task.Delay(_Options.Settle, _Options.Time, stop).ConfigureAwait(false);
					while (_Asked.Wait(0))
					{
						// One look answers every hint that came in the meantime.
					}

					if (Interlocked.Exchange(ref _HasNews, 0) == 1)
					{
						SayWhatIsBack();
					}

					if (Scan())
					{
						break;
					}
				}
			}
		}
		catch (OperationCanceledException)
		{
		}
	}

	private void SayWhatIsBack()
	{
		List<DeviceEvent> events = [];
		lock (_Gate)
		{
			foreach (var slot in _Slots)
			{
				if (slot is { IsLost: true, Bound: { } bound } && Volatile.Read(ref slot.HasBeenRead) && !Volatile.Read(ref slot.HasFailed))
				{
					slot.IsLost = false;
					events.Add(new() { Kind = DeviceEventKind.Reconnected, Slots = [slot.Id], Match = slot.Match, ProductName = bound.ProductName });
				}
			}
		}

		Raise(events);
	}

	/// <returns>False if a device that should be bound could not be opened, so that another look is worth it.</returns>
	private bool Scan()
	{
		ImmutableArray<AvailableInputDevice> listed;
		try
		{
			listed = _Factory.EnumerateAvailableInputs();
		}
		catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
		{
			return false;
		}

		InputDeviceIdentity[] present = [..listed.Select(IdentityOf).Where(device => !_IsIgnored(device))];
		var claimed = new bool[present.Length];
		List<DeviceEvent> events = [];
		List<(Slot Slot, int Device, DeviceRebind Match)> plans = [];
		var isComplete = true;
		lock (_Gate)
		{
			// Whatever is connected keeps its id.
			foreach (var slot in _Slots)
			{
				if (slot.Bound is not { } bound)
				{
					continue;
				}

				var own = Find(present, claimed, device => IsSameProduct(device, bound) && device.InstanceGuid == bound.InstanceGuid);
				var hasFailed = Volatile.Read(ref slot.HasFailed);
				if (own >= 0 && !hasFailed)
				{
					claimed[own] = true;
					continue;
				}

				if (!slot.IsLost)
				{
					slot.IsLost = true;
					events.Add(new() { Kind = DeviceEventKind.Lost, Slots = [slot.Id], ProductName = bound.ProductName });
				}

				if (own >= 0)
				{
					// It is there, but what the runtime holds is dead: the same device, opened again.
					claimed[own] = true;
					plans.Add((slot, own, DeviceRebind.Exact));
				}
				else
				{
					slot.Bound = null;
					_Runtime.SetDevice(slot.Id, null);
				}
			}

			foreach (var slot in _Slots)
			{
				if (slot.Chosen is not { } chosen)
				{
					continue;
				}

				if (slot.Bound is not null || _Slots.Any(other => other.Bound is { } taken && taken.InstanceGuid == chosen))
				{
					// The id has a device again, or the device belongs to another id that uses it: the answer is void.
					slot.Chosen = null;
				}
				else if (Find(present, claimed, device => device.InstanceGuid == chosen) is >= 0 and var found)
				{
					claimed[found] = true;
					slot.Chosen = null;
					plans.Add((slot, found, DeviceRebind.Chosen));
				}
			}

			foreach (var slot in _Slots)
			{
				if (slot is { Bound: null, Wanted: { } wanted } && wanted.InstanceGuid != Guid.Empty && !plans.Exists(plan => plan.Slot == slot))
				{
					var exact = Enumerable.Range(0, present.Length)
						.Where(index => !claimed[index] && IsSameProduct(present[index], wanted) && present[index].InstanceGuid == wanted.InstanceGuid).ToArray();
					if (exact.Length == 0)
					{
						// Saved before the backend made its instance ids as it does now.
						exact = Enumerable.Range(0, present.Length)
							.Where(index => !claimed[index] && IsSameProduct(present[index], wanted) && present[index].FormerInstanceGuid == wanted.InstanceGuid).ToArray();
					}

					// Two devices that claim to be the same one are no better than two of a product.
					if (exact.Length == 1)
					{
						claimed[exact[0]] = true;
						plans.Add((slot, exact[0], DeviceRebind.Exact));
					}
				}
			}

			// Those that only know a name come last, so that they take nothing from one that says more.
			var waiting = _Slots.Where(slot => slot is { Bound: null, Wanted: not null } && !plans.Exists(plan => plan.Slot == slot))
				.OrderBy(static slot => slot.Wanted!.Value.ProductGuid == Guid.Empty).ToArray();
			List<DeviceEvent> questions = [];
			foreach (var slot in waiting)
			{
				var wanted = slot.Wanted!.Value;
				var sameProduct = waiting.Where(other => IsSameProduct(other.Wanted!.Value, wanted)).ToArray();
				if (sameProduct[0] != slot)
				{
					continue;
				}

				var free = Enumerable.Range(0, present.Length).Where(index => !claimed[index] && IsSameProduct(present[index], wanted)).ToArray();
				if (free.Length == 0 && DeclaredInputDevices.FindByName(present, wanted).Count > 0)
				{
					// All with the name count, also one that another id has: which of them is meant, the name doesn't say.
					var named = Enumerable.Range(0, present.Length).Where(index => string.Equals(present[index].ProductName, wanted.ProductName, StringComparison.Ordinal)).ToArray();
					free = named.All(index => claimed[index]) ? [] : named;
				}

				if (sameProduct.Length == 1 && free.Length == 1)
				{
					claimed[free[0]] = true;
					plans.Add((slot, free[0], DeviceRebind.Product));
				}
				else if (free.Length > 0)
				{
					questions.Add(new()
					{
						Kind = DeviceEventKind.NeedsChoice,
						Slots = [..sameProduct.Select(static other => other.Id)],
						Candidates = [..free.Select(index => present[index])],
						ProductName = wanted.ProductName,
					});
				}
			}

			// A question is asked once, not with every hint while it is open.
			var asked = string.Join('|', questions.Select(static question =>
				$"{string.Join(',', question.Slots)}:{string.Join(',', question.Candidates.Select(static device => device.InstanceGuid))}"));
			if (asked != _LastQuestion)
			{
				_LastQuestion = asked;
				events.AddRange(questions);
			}

			if (plans.Count > 0)
			{
				isComplete = Open(plans, present);
			}
		}

		Raise(events);
		return isComplete;
	}

	// Under the gate: opening takes a moment, and nothing else may decide about a slot in the meantime.
	private bool Open(List<(Slot Slot, int Device, DeviceRebind Match)> plans, InputDeviceIdentity[] present)
	{
		PooledList<TInputDevice> opened;
		try
		{
			opened = _Factory.OpenInputDevices(device => plans.Exists(plan => IsSame(present[plan.Device], device)));
		}
		catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
		{
			return false;
		}

		using (opened)
		{
			var isComplete = true;
			foreach (var (slot, index, match) in plans)
			{
				var device = opened.FirstOrDefault(device => IsSame(present[index], IdentityOf(device)));
				if (device is null)
				{
					isComplete = false;
					continue;
				}

				opened.Remove(device);
				slot.Bound = slot.Wanted = present[index];
				slot.Match = match;
				Volatile.Write(ref slot.HasFailed, false);
				Volatile.Write(ref slot.HasBeenRead, false);
				_Runtime.SetDevice(slot.Id, device);
			}

			foreach (var device in opened)
			{
				device.Dispose();
			}

			return isComplete;
		}
	}

	private void Raise(List<DeviceEvent> events)
	{
		foreach (var change in events)
		{
			Changed?.Invoke(change);
		}
	}

	private static int Find(InputDeviceIdentity[] present, bool[] claimed, Func<InputDeviceIdentity, bool> isIt)
	{
		for (var index = 0; index < present.Length; index++)
		{
			if (!claimed[index] && isIt(present[index]))
			{
				return index;
			}
		}

		return -1;
	}

	private static InputDeviceIdentity IdentityOf(AvailableInputDevice device) =>
		new() { ProductName = device.ProductName, ProductGuid = device.ProductGuid, InstanceGuid = device.InstanceGuid, FormerInstanceGuid = device.FormerInstanceGuid };

	private static InputDeviceIdentity IdentityOf(JoystickDevice device) =>
		new() { ProductName = device.Name, ProductGuid = device.ProductGuid, InstanceGuid = device.InstanceGuid, FormerInstanceGuid = device.FormerInstanceGuid };

	private static bool IsSame(in InputDeviceIdentity a, in InputDeviceIdentity b) => IsSameProduct(a, b) && a.InstanceGuid == b.InstanceGuid;

	// As DeclaredInputDevices compares them: a backend that can't derive a product guid leaves it empty, and the name decides.
	private static bool IsSameProduct(in InputDeviceIdentity a, in InputDeviceIdentity b) =>
		a.ProductGuid == b.ProductGuid && (a.ProductGuid != Guid.Empty || string.Equals(a.ProductName, b.ProductName, StringComparison.Ordinal));

	public void Dispose()
	{
		if (Interlocked.Exchange(ref _IsDisposed, 1) == 1)
		{
			return;
		}

		_Runtime.DeviceStatusChanged -= OnStatus;
		if (_Watcher is not null)
		{
			_Watcher.DevicesMayHaveChanged -= Rescan;
			_Watcher.Dispose();
		}

		_Stop.Cancel();
		_Loop.Wait(TimeSpan.FromSeconds(5));
		_Stop.Dispose();
		_Asked.Dispose();
	}
}
