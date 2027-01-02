using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Gives a route a second curve and a lever that moves between the two.</summary>
public static class PickerBlend
{
	/// <param name="work">The profile.</param>
	/// <param name="home">Where the one curve is that becomes the normal side.</param>
	/// <param name="normal">That curve.</param>
	public static PickerPage Add(Workspace work, ModifierHome home, CurveDto normal) =>
		Lever(work, lever =>
			PickerControls.Curve(work, "Curve for when the lever is fully pulled", Precision(normal), "half as strong as the normal one", precision =>
			{
				work.Edit(document =>
				{
					document = precision.Apply(lever.Apply(document));
					return home.Put(document, new BlendedCurveDto { Normal = home.GetAsPart(document) ?? new CurveDto(), Precision = precision.Value, Factors = [lever.Value] });
				});
				return null;
			}));

	/// <summary>Another lever for a blend. A shared one changes for every route that uses it.</summary>
	public static PickerPage ChangeLever(Workspace work, ModifierHome home, DetailsShape shape) =>
		Lever(work, lever =>
		{
			work.Edit(document => home.WithBlend(lever.Apply(document), shape, shape.Blend! with { Factors = [lever.Value] }));
			return null;
		}) with { InUse = PickerExpressions.InUse(work.Document, RouteReading.Lever(work.Document, shape.Blend!)) };

	private static CurveDto Precision(CurveDto normal) => normal with { Max = Math.Round((normal.Max ?? 1.0) * 0.5, 3) };

	public static PickerPage Lever(Workspace work, Func<Picked<ModifierDto>, PickerPage?> done) =>
		PickerControls.Input(work, "Which lever moves between the two curves?", PickerControls.IsPosition, picked =>
		{
			// The share of the second curve goes from 0 to 1, so the lever is read like that too.
			var source = picked.Value is DeviceAxisSourceDto axis ? RouteReading.Lever(work.Document, axis) : (AxisSourceDto)picked.Value;
			return done(new(new AxisValueDto { Source = source }, picked.Prepare));
		});
}
