using System.Text;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

public static class Curves
{
	public const int Points = 201;

	// The smallest exponent and saturation that are drawn. The library refuses zero and below.
	private const double Smallest = 0.001;

	/// <summary>
	/// The curve for drawing. A number the library refuses is moved into its range: the profile has
	/// to open so that the number can be fixed, and the list of problems names it.
	/// </summary>
	public static AxisCurve ToCurve(CurveDto? dto) => new()
	{
		Max = Number(dto?.Max, 1.0),
		Exponent = Math.Max(Number(dto?.Exponent, 1.0), Smallest),
		LinearShare = Math.Clamp(Number(dto?.LinearShare, 0.0), 0.0, 1.0),
		Saturation = Math.Clamp(Number(dto?.Saturation, 1.0), Smallest, 1.0),
	};

	private static double Number(double? value, double usual) => value is { } number && double.IsFinite(number) ? number : usual;

	// The built-in curves read neither the context nor the frame, so the graph can run the
	// runtime's own code without a runtime. Other modifiers need the AxisSimulator of the design.
	public static IRuntimeAxisModifier Runtime(AxisCurve curve) =>
		curve.CreateModifierRuntimeContext<JoystickDevice>(null!);

	public static string Path(IRuntimeAxisModifier modifier)
	{
		var text = new StringBuilder(Points * 14);
		for (var index = 0; index < Points; index++)
		{
			var x = -1.0 + 2.0 * index / (Points - 1);
			var y = Math.Clamp(modifier.Apply(x, null!, ApplyMode.Peek), -1.0, 1.0);
			text.Append(index == 0 ? 'M' : 'L');
			text.Append(x.ToString("0.###")).Append(' ').Append(y.ToString("0.####"));
		}

		return text.ToString();
	}
}
