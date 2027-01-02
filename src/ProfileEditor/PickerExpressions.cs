using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Asks for the parts of an expression: states, buttons, modes and axes.</summary>
internal static class PickerExpressions
{
	public const string ModesGroup = "Modes";

	/// <summary>An older version of an extension gives its numbers as axes. Says which one has them as numbers, if somebody knows a newer one.</summary>
	//TODO: remove it together with IReportsNumber.
	private static PickerRefusal NoNumbers(Workspace work, string? package) => Newer(work, package) is { } row
		? new("This version of the extension can’t compare it.") { IsSentence = true, Fix = new($"Take {row.Available}", () => ExtensionPages.Update(work, row, row.Update!)) }
		: new("This extension only gives it as an axis.") { IsSentence = true };

	/// <summary>The extension, if there is a newer version of it that it can go over to.</summary>
	public static Extension? Newer(Workspace work, string? package) => package is not null && work.Code?.Extensions.Find(package) is { Update.IsTooNew: false } row ? row : null;

	public const string CustomText = "Custom expression…";

	/// <summary>The line that makes an expression in a place that can have a button too. It stands above all others.</summary>
	/// <param name="begin">Gets what was typed, unless that was the name of this line. Returns the next question or null.</param>
	/// <param name="whyNot">Why there can't be one here. Null if there can.</param>
	public static PickerItem Custom(Func<string, PickerPage?> begin, string? whyNot = null) => new()
	{
		Text = CustomText, Sub = whyNot is null ? "states, buttons, values and axes together" : string.Empty,
		Refusal = whyNot is null ? null : new(whyNot) { IsSentence = true },
		Choose = () => begin(string.Empty),
		ChooseWith = typed => begin(ControlsFilter.Together(CustomText, typed.Trim()) is null ? typed : string.Empty),
	};

	/// <summary>Whether a line is what such a place has now, so that the list opens with it.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="control">What the place has: an input, a mode or an output. Null for nothing.</param>
	public static Func<PickerItem, bool>? InUse(ProfileDocument document, object? control)
	{
		control = PressWays.Control(control);
		if (control is LayerSourceDto mode)
		{
			return InUse(mode.Layer);
		}

		var text = new RouteText(document);
		if (control is AxisTargetDto or ButtonTargetDto)
		{
			return Is(control is AxisTargetDto axis ? text.Target(axis) : text.Target((ButtonTargetDto)control));
		}

		if (control is not (AxisSourceDto or ButtonSourceDto))
		{
			return null;
		}

		if (control is ExpressionSourceDto)
		{
			return static item => item.Text == CustomText;
		}

		if (ComputedInputs.IdIn(control) is { } id)
		{
			// A zone that isn't listed says the place of its axis, which has a line of its own.
			return DirectSources.IsDirect(id) ? item => item.Direct == id
				: item => item.Of is CardSubject.Control { End.Control: { } other } && ProfileIds.Comparer.Equals(ComputedInputs.IdIn(other), id);
		}

		return Is(text.SourceOf(control));

		static Func<PickerItem, bool> Is(Endpoint end) => item => item.Of is CardSubject.Control { End: var other } && (other.Group, other.Origin) == (end.Group, end.Origin) && ComputedInputs.IdIn(other.Control) is null;
	}

	/// <summary>The same for a place that has a mode.</summary>
	public static Func<PickerItem, bool> InUse(string mode) => item => item.Of is CardSubject.Mode other && ProfileIds.Comparer.Equals(other.Id, mode);

	/// <summary>Whether a line can stand in an expression where something else stands: something that is on or off, an axis, or a value.</summary>
	public static bool IsLike(Workspace work, PickerItem item, object there)
	{
		return Kind() is not { } kind || kind == (there is not AxisSourceDto, ComputedInputs.NumberOf(work, there) is not null);

		(bool IsState, bool IsValue)? Kind() => item.Of switch
		{
			CardSubject.Mode => (true, false),
			CardSubject.Control { End.Control: { } control } => (control is not AxisSourceDto, ComputedInputs.NumberOf(work, control) is not null),
			CardSubject.Custom type => OfType(type.Type, type.Package),
			CardSubject.Offer offer => OfType(offer.Type, offer.Package),
			_ => null,
		};

		(bool, bool)? OfType(string type, string? package) => work.Kinds.Find(type, package)?.Schema is { } schema ? (schema.Output == CustomOutputs.Button, schema.Output == CustomOutputs.Value) : null;
	}

	/// <summary>An expression for a place that needs one at once: what was typed, if that is one, or its first part. More can be added afterwards.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="typed">See <see cref="Custom"/>.</param>
	/// <param name="isOfRoute">It presses something, so nothing in it may be there only to choose.</param>
	/// <param name="done">Gets the expression, and what the profile needs for it first.</param>
	public static PickerPage? Begin(Workspace work, string typed, bool isOfRoute, Func<ButtonSourceDto, Func<ProfileDocument, ProfileDocument>?, PickerPage?> done)
	{
		if (typed.Length > 0 && Formula.Parse(typed, FormulaScope.Of(work, null, null)) is { Problem: null, Tree: { } tree } && (!isOfRoute || Expressions.Inputs(tree).All(input => WhyNotOfRoute(work, input) is null)))
		{
			return done(tree, DirectOffers.Prepare(work, tree));
		}

		PickerPage? next = null;
		return Part(work, "Choose the first part. You can add more afterwards.", self: null, (input, prepare) => next = done(ExpressionTree.Around(ExpressionTree.PartOf(input, ComputedInputs.NumberOf(work, input))), prepare), isOfRoute, () => next);
	}

	/// <summary>Asks for something that is true or false, or for an axis or a value.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="title">The question.</param>
	/// <param name="self">The state that the expression is of. Neither this one nor what reads it can be a part. Null if it is of something else.</param>
	/// <param name="done">Gets an <see cref="AxisSourceDto"/> or a <see cref="ButtonSourceDto"/>, and what the profile needs for it first.</param>
	/// <param name="isOfRoute">See <see cref="Begin"/>.</param>
	/// <param name="next">The question after this one.</param>
	/// <param name="mode">The mode that the expression is at. It can't say when it is active itself.</param>
	public static PickerPage Part(Workspace work, string title, string? self, Action<object, Func<ProfileDocument, ProfileDocument>?> done, bool isOfRoute = false, Func<PickerPage?>? next = null, string? mode = null)
	{
		var inputs = PickerControls.InputBut(work, title, control => (control is ButtonSourceDto || PickerStates.IsAxis(control)) && !Reads(work, control, self), picked =>
		{
			done(picked.Value, picked.Prepare);
			return next?.Invoke();
		}, control => WhyNot(work, control) ?? (isOfRoute ? OutsideInputs.WhyNotChoosing(work, control) : null), schema => WhyNot(work, schema) ?? (isOfRoute && schema.ChoosesOnly ? OutsideInputs.WhyNotInput(schema) : null), isDirect: true, NumberKinds.Both);
		var modes = PickerControls.Mode(work, title, picked =>
		{
			done(new LayerSourceDto { Layer = picked.Value }, picked.Prepare);
			return next?.Invoke();
		});
		// Not the main one, which is always active.
		var isState = inputs.Items.ToLookup(static item => item.Group == States.GroupName || item.Mark?.Line is { IsState: true, IsUnlisted: false });
		return inputs with
		{
			Items =
			[
				..isState[true].Select(static item => item with { Group = States.GroupName }),
				..modes.Items.Skip(1).Where(item => mode is null || item.Of is not CardSubject.Mode { Id: var id } || !ProfileIds.Comparer.Equals(id, mode)).Select(static item => item with { Group = ModesGroup, Category = "Mode" }),
				..isState[false].Select(static item => item.Group.Length > 0 ? item : item with { Group = "Inputs" }),
			],
		};
	}

	/// <summary>Asks what an axis is compared with, or a value: then only with other values.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="value">The one that is compared. Null if it isn't known.</param>
	/// <param name="isAxis">It is compared with another one now, and not with a number.</param>
	/// <param name="self">See <see cref="Part"/>.</param>
	/// <param name="done">Gets the answer. Null for a number.</param>
	/// <param name="now">What it is compared with now.</param>
	public static PickerPage Other(Workspace work, AxisSourceDto? value, bool isAxis, string? self, Action<AxisSourceDto?, Func<ProfileDocument, ProfileDocument>?> done, AxisSourceDto? now = null)
	{
		var isValue = ComputedInputs.NumberOf(work, value) is not null;
		var axes = PickerControls.InputBut(work, value is null ? "Choose an axis or a value" : $"Compare {new RouteText(work.Document).Source(value).Full} with", control => PickerStates.IsAxis(control) && !control.Equals(value) && !Reads(work, control, self), picked =>
		{
			done((AxisSourceDto)picked.Value, picked.Prepare);
			return null;
		}, control => WhyNot(work, control), schema => WhyNot(work, schema), isDirect: true, value is null ? NumberKinds.Both : isValue ? NumberKinds.Values : NumberKinds.Axes) with { InUse = InUse(work.Document, now) };
		return !isAxis ? axes : axes with
		{
			Items = axes.Items.Insert(0, new()
			{
				Text = "A number", Choose = () =>
				{
					done(null, null);
					return null;
				},
			}),
		};
	}

	internal static PickerRefusal? WhyNot(Workspace work, CustomSchema schema) => ProfileValidator.ReportsNumber(schema) ? NoNumbers(work, schema.Package) : null;

	public static PickerRefusal? WhyNot(Workspace work, object control) => control is ComputedAxisSourceDto axis && ComputedInputs.Schema(work.Kinds, ComputedInputs.Find(work.Document, axis.Source)) is { } schema ? WhyNot(work, schema) : null;

	// One that is only offered isn't in the profile yet.
	private static PickerRefusal? WhyNotOfRoute(Workspace work, object input) =>
		ComputedInputs.IdIn(input) is { } id && DirectOffers.All(work).TryGetValue(id, out var offer) ? offer.Schema.ChoosesOnly ? OutsideInputs.WhyNotInput(offer.Schema) : null : OutsideInputs.WhyNotChoosing(work, input);

	/// <summary>Whether it is the state itself or reads it, also through others. An expression with it would be true because it is true.</summary>
	public static bool Reads(Workspace work, object control, string? self)
	{
		return self is not null && ComputedInputs.IdIn(PressWays.Control(control)) is { } id && From(id, [with(ProfileIds.Comparer)]);

		bool From(string id, HashSet<string> seen) => ProfileIds.Comparer.Equals(id, self) || seen.Add(id) && ComputedInputs.Find(work.Document, id) is { } source
			&& ComputedInputs.Read(work.Kinds, source.Type, source.Package, source.Settings).Any(read => ComputedInputs.IdIn(PressWays.Control(read.Source)) is { } inner && From(inner, seen));
	}
}
