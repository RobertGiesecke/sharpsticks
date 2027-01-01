namespace SharpSticks.Profiles;

/// <summary>
/// What each axis and button of the profile's devices reports, whether a route uses it or not. Of mouse, keyboard and
/// programs only what the profile names, and of computed sources only those that the runtime has. Only for the reporter's
/// thread, and it allocates nothing after the first message.
/// </summary>
internal sealed class TelemetryControls
{
	private sealed class Device
	{
		/// <summary>Its id in the profile. Null for mouse and keyboard.</summary>
		public string? Name { get; init; }

		public required ImmutableArray<RuntimeControl> Controls { get; init; }

		/// <summary>The place of the first control in a frame. They follow each other there.</summary>
		public int Start { get; init; }

		/// <summary>Null for what the runtime reads itself.</summary>
		public JoystickReader? Reader { get; init; }

		public required ControlSample[] Now { get; init; }
		public required ControlSample[] Sent { get; init; }

		/// <summary>How often each button had gone down at the last message. See <see cref="RuntimeTraceFrame.ControlPresses"/>.</summary>
		public required int[] Presses { get; init; }

		/// <summary>
		/// If it can be read. Its controls don't all have to agree: the one that is there now can lack some of those that
		/// the one before it had.
		/// </summary>
		public bool IsAvailable
		{
			get
			{
				foreach (ref readonly var sample in Now.AsSpan())
				{
					if (sample.IsAvailable)
					{
						return true;
					}
				}

				return false;
			}
		}

		public ImmutableArray<int> NumbersOf(RuntimeControlKind kind) =>
			[..Controls.Where(control => control.Kind == kind).Select(static control => control.Number)];
	}

	private readonly ImmutableArray<Device> _Joysticks;
	private readonly Device? _Mouse;
	private readonly Device? _Keyboard;
	private readonly Device? _Computed;
	private readonly Device? _Programs;

	/// <summary>The devices that are there or not as a whole, by <see cref="LiveEntry.Group"/>.</summary>
	private readonly ImmutableArray<Device> _Groups;

	/// <summary>Where each control has its value, by its place in <see cref="LiveLayout.Entries"/>.</summary>
	private readonly ImmutableArray<(Device Device, int Index, int Group)> _Entries;

	private bool _IsFull = true;

	/// <param name="controls">The controls that the runtime reads.</param>
	/// <param name="aliases">The profile's devices by device id.</param>
	/// <param name="unusedDevices">The devices that the runtime doesn't read.</param>
	/// <param name="computed">The profile's ids of computed sources, and which controls have their values.</param>
	/// <param name="conditions">See <see cref="ITraceableRuntime.Conditions"/>.</param>
	public TelemetryControls(ImmutableArray<RuntimeControl> controls, ImmutableDictionary<int, string> aliases,
		ImmutableArray<JoystickDevice> unusedDevices, ImmutableArray<(string Id, RuntimeControl Control)> computed,
		ImmutableArray<IConditionSource> conditions)
	{
		_Computed = computed.Any(static source => IsComputed(source.Control.Kind)) ? Create(controls, static control => IsComputed(control.Kind)) : null;
		_Programs = Create(controls, control => control.Kind == RuntimeControlKind.Condition && conditions[control.Number] is ProcessCondition);
		_Joysticks =
		[
			..controls.Where(static control => IsJoystick(control.Kind))
				.Select(static control => control.DeviceId).Distinct()
				.Where(aliases.ContainsKey)
				.Select(id => Create(controls, control => IsJoystick(control.Kind) && control.DeviceId == id, aliases[id])!),
			..unusedDevices.Select(static device => new JoystickReader(device))
				.Where(static reader => !reader.Controls.IsEmpty)
				.Select(reader => Create(reader.Controls, static _ => true, aliases[reader.Controls[0].DeviceId], reader)!),
		];
		_Mouse = Create(controls, static control => control.Kind is RuntimeControlKind.MouseAxis or RuntimeControlKind.MouseButton);
		_Keyboard = Create(controls, static control => control.Kind == RuntimeControlKind.Key);
		HasReaders = _Joysticks.Any(static device => device.Reader is not null);
		var devices = Devices.ToArray();
		// With the control that has the value: in _Computed, or the button or program that a state stands for. Two ids can share one.
		var values =
			(from source in computed
			from device in devices
			let index = device.Controls.IndexOf(source.Control)
			where index >= 0
			select (Live: new LiveComputed(source.Id, source.Control.Kind == RuntimeControlKind.ComputedAxis, source.Control.Kind == RuntimeControlKind.ComputedValue), Device: device, Index: index)).ToArray();
		Joysticks =
		[
			.._Joysticks.Select(static device => new LiveDevice(device.Name!, [..device.NumbersOf(RuntimeControlKind.Axis).Select(static axis => (Axis)axis)],
				device.NumbersOf(RuntimeControlKind.Button), device.NumbersOf(RuntimeControlKind.Hat))),
		];
		MouseAxes = [..(_Mouse?.NumbersOf(RuntimeControlKind.MouseAxis) ?? []).Select(static axis => (MouseAxis)axis)];
		MouseButtons = _Mouse?.NumbersOf(RuntimeControlKind.MouseButton) ?? [];
		Keys = [..(_Keyboard?.NumbersOf(RuntimeControlKind.Key) ?? []).Select(Key.FromKeyboard)];
		Computed = [..values.Select(static value => value.Live)];
		Programs =
		[
			..(_Programs?.Controls ?? []).Select(control => (ProcessCondition)conditions[control.Number])
				.Select(static program => new LiveProgram(program.ProcessName, program.Kind)),
		];
		_Groups = [.._Joysticks, ..new[] { _Mouse, _Keyboard }.OfType<Device>()];
		_Entries =
		[
			.._Groups.SelectMany(static (device, group) => new[]
			{
				RuntimeControlKind.Axis, RuntimeControlKind.Button, RuntimeControlKind.Hat, RuntimeControlKind.MouseAxis, RuntimeControlKind.MouseButton, RuntimeControlKind.Key,
			}.SelectMany(kind => PlacesOf(device, kind).Select(index => (device, index, group)))),
			..values.Select(static value => (value.Device, value.Index, -1)),
			..Enumerable.Range(0, Programs.Length).Select(index => (_Programs!, index, -1)),
		];
	}

	private static IEnumerable<int> PlacesOf(Device device, RuntimeControlKind kind) =>
		Enumerable.Range(0, device.Controls.Length).Where(index => device.Controls[index].Kind == kind);

	/// <summary>For the layout.</summary>
	public ImmutableArray<LiveDevice> Joysticks { get; }

	/// <inheritdoc cref="Joysticks"/>
	public ImmutableArray<MouseAxis> MouseAxes { get; }

	/// <inheritdoc cref="Joysticks"/>
	public ImmutableArray<int> MouseButtons { get; }

	/// <inheritdoc cref="Joysticks"/>
	public ImmutableArray<Key> Keys { get; }

	/// <inheritdoc cref="Joysticks"/>
	public ImmutableArray<LiveComputed> Computed { get; }

	/// <inheritdoc cref="Joysticks"/>
	public ImmutableArray<LiveProgram> Programs { get; }

	/// <summary>Writes what has changed since the last <see cref="Keep()"/>.</summary>
	/// <inheritdoc cref="LiveMessageWriter.BeginControls"/>
	public void Write(LiveMessageWriter writer, LiveLayout layout, double milliseconds, bool follows = false)
	{
		writer.BeginControls(layout, _IsFull, milliseconds, follows);
		for (var group = 0; group < _Groups.Length; group++)
		{
			if (_Groups[group].IsAvailable)
			{
				writer.AddGroup(group);
			}
		}

		var (lastGroup, isAvailable) = (-1, true);
		for (var entry = 0; entry < _Entries.Length; entry++)
		{
			var (device, index, group) = _Entries[entry];
			if (group != lastGroup)
			{
				(lastGroup, isAvailable) = (group, group < 0 || device.IsAvailable);
			}

			ref readonly var sample = ref device.Now[index];
			// One that isn't there is only named once, to take its value back. What is computed says it each time.
			if (isAvailable && (_IsFull ? sample.IsAvailable || group < 0 : sample != device.Sent[index]))
			{
				writer.AddControl(layout, entry, sample);
			}
		}
	}

	/// <summary>The values were sent.</summary>
	public void Keep()
	{
		foreach (var device in _Joysticks)
		{
			Keep(device);
		}

		Keep(_Mouse);
		Keep(_Keyboard);
		Keep(_Computed);
		Keep(_Programs);
		_IsFull = false;
	}

	private IEnumerable<Device> Devices => _Joysticks.Concat(new[] { _Mouse, _Keyboard, _Computed, _Programs }.OfType<Device>());

	public bool IsEmpty => !Devices.Any();

	/// <summary>Whether there are devices that have to be asked, because the runtime doesn't read them.</summary>
	public bool HasReaders { get; }

	/// <summary>
	/// The last <see cref="Read(RuntimeTraceFrame)"/> gave a button as pressed that is up again, because it was down in
	/// between, or a hat as pushed. Reading once more, even the same frame, takes it back.
	/// </summary>
	public bool HasTaps { get; private set; }

	/// <summary>The next message has every control again.</summary>
	public void Restart() => _IsFull = true;

	/// <summary>Takes over a frame and asks the other devices.</summary>
	/// <returns>Whether there is something to send.</returns>
	public bool Read(RuntimeTraceFrame frame)
	{
		HasTaps = false;
		var hasChanged = _IsFull;
		foreach (var device in _Joysticks)
		{
			hasChanged |= Read(device, frame);
		}

		hasChanged |= _Mouse is not null && Read(_Mouse, frame);
		hasChanged |= _Keyboard is not null && Read(_Keyboard, frame);
		hasChanged |= _Computed is not null && Read(_Computed, frame);
		hasChanged |= _Programs is not null && Read(_Programs, frame);
		return hasChanged;
	}

	private static bool IsJoystick(RuntimeControlKind kind) =>
		kind is RuntimeControlKind.Axis or RuntimeControlKind.Button or RuntimeControlKind.Hat;
	private static bool IsComputed(RuntimeControlKind kind) => kind is RuntimeControlKind.ComputedAxis or RuntimeControlKind.ComputedValue or RuntimeControlKind.ComputedButton;

	private static Device? Create(ImmutableArray<RuntimeControl> all, Func<RuntimeControl, bool> belongs, string? alias = null,
		JoystickReader? reader = null)
	{
		ImmutableArray<RuntimeControl> controls = [..all.Where(belongs)];
		return controls.IsEmpty
			? null
			: new()
			{
				Name = alias,
				Controls = controls,
				Start = all.IndexOf(controls[0]),
				Reader = reader,
				Now = new ControlSample[controls.Length],
				Sent = new ControlSample[controls.Length],
				Presses = new int[controls.Length],
			};
	}

	private bool Read(Device device, RuntimeTraceFrame frame)
	{
		if (device.Reader is { } reader)
		{
			reader.Read(device.Now);
		}
		else
		{
			frame.Controls.AsSpan(device.Start, device.Now.Length).CopyTo(device.Now);
			var presses = frame.ControlPresses.Slice(device.Start, device.Now.Length);
			for (var index = 0; index < presses.Length; index++)
			{
				if (device.Now[index] is { Position: not 0 } moved)
				{
					// What isn't written isn't a change either.
					device.Now[index] = moved with { Position = Math.Round(moved.Position, TelemetryReporter.Decimals) };
				}

				// The first message only says how things are.
				if (presses[index] != device.Presses[index] && !_IsFull && device.Now[index] is { IsAvailable: true, Value: 0 })
				{
					device.Now[index] = new(true, device.Controls[index].Kind == RuntimeControlKind.Hat ? RuntimeTraceFrame.LastPushOf(presses[index]) : 1);
					HasTaps = true;
				}
			}

			presses.CopyTo(device.Presses);
		}

		return _IsFull || !device.Now.AsSpan().SequenceEqual(device.Sent);
	}

	private static void Keep(Device? device) => device?.Now.CopyTo(device.Sent, 0);
}
