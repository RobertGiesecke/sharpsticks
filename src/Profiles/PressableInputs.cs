using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>
/// Every key and mouse button a profile can press. When a profile's process had to be killed,
/// whoever started it releases these, because nobody knows which ones were down.
/// </summary>
public sealed record PressableInputs(ImmutableHashSet<Key> Keys, ImmutableHashSet<OutputMouseButton> MouseButtons)
{
	/// <param name="document">The profile.</param>
	/// <param name="customTypes">
	/// Adds what the settings of custom macro steps name. A key that is only in a step's code stays unknown.
	/// </param>
	public static PressableInputs Of(ProfileDocument document, CustomKinds? customTypes = null)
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
					foreach (var zone in zones.Bound)
					{
						AddTarget(zone.Target!);
					}

					break;
				case StepsRouteDto steps:
					AddTarget(steps.More);
					AddTarget(steps.Less);
					break;
				case MacroRouteDto macro:
					AddActions(macro.OnPress);
					AddActions(macro.OnRelease);
					break;
			}
		}

		return new(keys.ToImmutable(), mouseButtons.ToImmutable());

		void AddTarget(ButtonTargetDto? target)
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
				AddAction(action);
			}
		}

		void AddAction(MacroActionDto action)
		{
			switch (action)
			{
				case PressKeyDto key:
					keys.Add(key.Key);
					break;
				case PressMouseButtonDto mouse:
					mouseButtons.Add(mouse.Button);
					break;
				case CustomActionDto custom:
					AddSettings(custom);
					break;
			}
		}

		void AddSettings(CustomActionDto custom)
		{
			if (customTypes?.Find(custom, CustomCategories.MacroAction) is not { } kind)
			{
				return;
			}

			var values = CustomValueJson.ToElement(custom.Values);
			foreach (var setting in kind.Schema.Properties.OrEmpty())
			{
				if (!values.TryGetProperty(setting.Name, out var value)
				    && (setting.DefaultJson is not { } defaultJson || !TryParse(defaultJson, out value)))
				{
					continue;
				}

				foreach (var item in value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : [value])
				{
					if (item.ValueKind == JsonValueKind.Null)
					{
						continue;
					}

					switch (setting.Value)
					{
						case CustomValueKinds.Key:
							keys.Add(CustomValueJson.Read(item, ProfileJsonContext.Default.Key));
							break;
						case CustomValueKinds.ButtonTarget:
							AddTarget(CustomValueJson.Read(item, ProfileJsonContext.Default.ButtonTargetDto));
							break;
						case CustomValueKinds.MacroAction:
							AddAction(CustomValueJson.Read(item, ProfileJsonContext.Default.MacroActionDto));
							break;
					}
				}
			}
		}

		static bool TryParse(string json, out JsonElement value)
		{
			using var document = JsonDocument.Parse(json);
			value = document.RootElement.Clone();
			return true;
		}
	}

	public bool IsEmpty => Keys.IsEmpty && MouseButtons.IsEmpty;

	/// <summary>These and the other ones.</summary>
	public PressableInputs With(PressableInputs other) => new(Keys.Union(other.Keys), MouseButtons.Union(other.MouseButtons));

	public void Release(IInputSynthesizer synthesizer)
	{
		if (IsEmpty)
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
