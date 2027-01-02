using System.Text;

namespace SharpSticks.Generators;

/// <summary>
/// The hat switches of a device class: <c>Stick.Hats.Hat1.Up</c>. Knows nothing of the devices of this PC, so that it can
/// be tested without them.
/// </summary>
internal static class TypedHats
{
	private static readonly string[] Directions = ["Up", "UpRight", "Right", "DownRight", "Down", "DownLeft", "Left", "UpLeft"];

	/// <summary>The property of the device class.</summary>
	public static void AppendProperty(StringBuilder builder, string indent) =>
		builder.Append(indent).AppendLine("public TypedHatBindings Hats { get; } = new();");

	/// <summary>The types behind it, inside the device class, whose <c>DeviceId</c> they use.</summary>
	/// <param name="builder">Gets the code.</param>
	/// <param name="hatCount">How many hats the device has. Without one, the list of hats is there and empty.</param>
	/// <param name="indent">Before a member of the device class.</param>
	/// <param name="isOutput">A class of an output device, so its hats are targets.</param>
	public static void AppendTypes(StringBuilder builder, uint hatCount, string indent, bool isOutput = false)
	{
		var binding = isOutput ? "OutputHatBinding" : "HatBinding";
		var inner = indent + "\t";
		builder.AppendLine();
		builder.Append(indent).AppendLine("/// <summary>One hat switch. Each of its directions is a button.</summary>");
		builder.Append(indent).AppendLine("public sealed record TypedHat(int Number)");
		builder.Append(indent).AppendLine("{");
		foreach (var direction in Directions)
		{
			builder.Append(inner).Append("/// <summary>").Append(Summary(direction, isOutput)).AppendLine("</summary>");
			builder.Append(inner).Append("public ").Append(binding).Append(' ').Append(direction).Append(" { get; } = new(DeviceId, Number, HatDirection.")
				.Append(direction).AppendLine(");");
		}

		builder.AppendLine();
		builder.Append(inner).AppendLine("/// <summary>The eight directions, from up and then clockwise.</summary>");
		builder.Append(inner).Append("public ImmutableArray<").Append(binding).Append("> All => [").Append(string.Join(", ", Directions)).AppendLine("];");
		builder.AppendLine();
		builder.Append(inner).Append("public ").Append(binding).AppendLine(" this[HatDirection direction] => All[(int)direction];");
		builder.Append(indent).AppendLine("}");

		builder.AppendLine();
		builder.Append(indent).AppendLine("public sealed record TypedHatBindings");
		builder.Append(indent).AppendLine("{");
		for (var hat = 1; hat <= hatCount; hat++)
		{
			builder.Append(inner).Append("public TypedHat Hat").Append(hat).Append(" { get; } = new(").Append(hat).AppendLine(");");
		}

		builder.Append(inner).Append("public ImmutableArray<TypedHat> All => [")
			.Append(string.Join(", ", Enumerable.Range(1, (int)hatCount).Select(static hat => $"Hat{hat}"))).AppendLine("];");
		builder.Append(indent).AppendLine("}");
	}

	/// <summary>What a class of an input device says about itself, so that the whole device can be routed at once.</summary>
	/// <param name="builder">Gets the code.</param>
	/// <param name="axes">The names of its axes.</param>
	/// <param name="buttonCount">How many buttons it has.</param>
	/// <param name="hatCount">How many hats it has.</param>
	/// <param name="indent">Before a member of the device class.</param>
	public static void AppendControls(StringBuilder builder, IEnumerable<string> axes, uint buttonCount, uint hatCount, string indent)
	{
		builder.Append(indent).Append("ImmutableArray<Axis> IInputDeviceControls.AxesOfDevice => [")
			.Append(string.Join(", ", axes.Select(static axis => "Axis." + axis))).AppendLine("];");
		builder.Append(indent).Append("int IInputDeviceControls.ButtonCount => ").Append(buttonCount).AppendLine(";");
		builder.Append(indent).Append("int IInputDeviceControls.HatCount => ").Append(hatCount).AppendLine(";");
	}

	private static string Summary(string direction, bool isOutput) => isOutput ? "Pushes the hat there. With another direction that is held too, it goes between them."
		: direction is "Up" or "Right" or "Down" or "Left"
		? $"Pressed while the hat is pushed {direction.ToLowerInvariant()}, and on the two diagonals beside that."
		: "Pressed only while the hat is pushed to this diagonal.";
}
