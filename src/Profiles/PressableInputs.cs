namespace SharpSticks.Profiles;

/// <summary>
/// Every key and mouse button a profile can press. When a profile's process had to be killed,
/// whoever started it releases these, because nobody knows which ones were down.
/// </summary>
public sealed record PressableInputs(ImmutableHashSet<Key> Keys, ImmutableHashSet<OutputMouseButton> MouseButtons)
{
	public static PressableInputs Of(ProfileDocument document)
	{
		var keys = ImmutableHashSet.CreateBuilder<Key>();
		var mouseButtons = ImmutableHashSet.CreateBuilder<OutputMouseButton>();

		foreach (var layer in document.Layers.OrEmpty())
		{
			AddActions(layer.OnActivated);
			AddActions(layer.OnDeactivated);
		}

		foreach (var route in document.Routes.OrEmpty())
		{
			switch (route)
			{
				case ButtonRouteDto button:
					AddTarget(button.Target);
					break;
				case ZonesRouteDto zones:
					foreach (var zone in zones.Zones.OrEmpty())
					{
						AddTarget(zone.Target);
					}

					break;
				case MacroRouteDto macro:
					AddActions(macro.OnPress);
					AddActions(macro.OnRelease);
					break;
			}
		}

		return new(keys.ToImmutable(), mouseButtons.ToImmutable());

		void AddTarget(ButtonTargetDto target)
		{
			switch (target)
			{
				case KeyTargetDto key:
					keys.Add(key.Key);
					break;
				case MouseButtonTargetDto mouse:
					mouseButtons.Add(mouse.Button);
					break;
			}
		}

		void AddActions(ImmutableArray<MacroActionDto>? actions)
		{
			foreach (var action in actions.OrEmpty())
			{
				switch (action)
				{
					case PressKeyDto key:
						keys.Add(key.Key);
						break;
					case PressMouseButtonDto mouse:
						mouseButtons.Add(mouse.Button);
						break;
				}
			}
		}
	}

	public void Release(IInputSynthesizer synthesizer)
	{
		if (Keys.IsEmpty && MouseButtons.IsEmpty)
		{
			return;
		}

		foreach (var key in Keys)
		{
			synthesizer.KeyUp(key);
		}

		foreach (var button in MouseButtons)
		{
			synthesizer.MouseButtonUp(button);
		}

		synthesizer.Flush();
	}
}
