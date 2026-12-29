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
	public static void AppendTypes(StringBuilder builder, uint hatCount, string indent)
	{
		var inner = indent + "\t";
		builder.AppendLine();
		builder.Append(indent).AppendLine("/// <summary>One hat switch. Each of its directions is a button.</summary>");
		builder.Append(indent).AppendLine("public sealed record TypedHat(int Number)");
		builder.Append(indent).AppendLine("{");
		foreach (var direction in Directions)
		{
			builder.Append(inner).Append("/// <summary>").Append(Summary(direction)).AppendLine("</summary>");
			builder.Append(inner).Append("public HatBinding ").Append(direction).Append(" { get; } = new(DeviceId, Number, HatDirection.")
				.Append(direction).AppendLine(");");
		}

		builder.AppendLine();
		builder.Append(inner).AppendLine("/// <summary>The eight directions, from up and then clockwise.</summary>");
		builder.Append(inner).Append("public ImmutableArray<HatBinding> All => [").Append(string.Join(", ", Directions)).AppendLine("];");
		builder.AppendLine();
		builder.Append(inner).AppendLine("public HatBinding this[HatDirection direction] => All[(int)direction];");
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

	private static string Summary(string direction) => direction is "Up" or "Right" or "Down" or "Left"
		? $"Pressed while the hat is pushed {direction.ToLowerInvariant()}, and on the two diagonals beside that."
		: "Pressed only while the hat is pushed to this diagonal.";
}
