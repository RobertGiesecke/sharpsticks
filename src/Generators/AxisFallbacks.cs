using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using SharpSticks.InputAbstractions;

namespace SharpSticks.Generators;

/// <summary>
/// Where axes rest, as [AxisFallback] and the properties of [RenameAxis] say. Knows nothing of the devices of this PC,
/// so that it can be tested without them.
/// </summary>
internal static class AxisFallbacks
{
	private const string FallbackAttribute = "AxisFallbackAttribute";
	private const string RenameAxisAttribute = "RenameAxis";
	private const string RenameDeviceAttribute = "RenameDeviceAttribute";
	private const string FallbackTo = "FallbackTo";
	private const string FallbackPosition = "FallbackPosition";

	private static readonly DiagnosticDescriptor Differs = new(
		"STICKS008",
		"An axis has two neutral positions",
		"Axis {0} of '{1}' already rests at {2}, and this says {3}",
		"SharpSticks.Generators",
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	private static readonly DiagnosticDescriptor OutOfRange = new(
		"STICKS009",
		"A neutral position is out of range",
		"Axis {0} of '{1}' can't rest at {3}, because a position is from -1 (start of the travel) to 1 (end)",
		"SharpSticks.Generators",
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	/// <param name="attributes">Of the class with the device infos, or of the assembly.</param>
	/// <param name="compilation">Where they are.</param>
	public static (ImmutableArray<AxisFallback> Fallbacks, ImmutableArray<FallbackProblem> Problems) Read(
		ImmutableArray<AttributeData> attributes, Compilation compilation)
	{
		var devices = attributes.Where(static attribute => IsNamed(attribute, RenameDeviceAttribute))
			.Select(static attribute => Arguments(attribute))
			.Where(static arguments => arguments.Length >= 2)
			.Select(static arguments => (From: Name(arguments[0].Expression), To: Name(arguments[1].Expression)))
			.Where(static rename => rename is { From: not null, To: not null })
			.ToArray();
		var fallbacks = ImmutableArray.CreateBuilder<AxisFallback>();
		var problems = ImmutableArray.CreateBuilder<FallbackProblem>();
		foreach (var attribute in attributes)
		{
			var isRename = IsNamed(attribute, RenameAxisAttribute);
			var arguments = Arguments(attribute);
			if ((!isRename && !IsNamed(attribute, FallbackAttribute))
			    || arguments.Length < 3 || Name(arguments[0].Expression) is not { } device || AxisOf(arguments[1].Expression) is not { } axis)
			{
				continue;
			}

			// A property that isn't written says nothing. Its value alone would not tell.
			foreach (var argument in arguments.Where((argument, index) => isRename
				         ? argument.NameEquals?.Name.Identifier.ValueText is FallbackTo or FallbackPosition
				         : index == 2))
			{
				if (Position(argument.Expression) is not { } position)
				{
					continue;
				}

				// The same device can be named as it is and by its new name.
				var name = NewName(device);
				var known = fallbacks.Where(fallback => fallback.Axis == axis && NewName(fallback.DeviceName) == name)
					.Select(static fallback => (double?)fallback.Position).FirstOrDefault();
				if (position is not (>= -1.0 and <= 1.0))
				{
					problems.Add(new(true, axis, name, 0, position, argument.SyntaxTree.FilePath, argument.Span,
						argument.SyntaxTree.GetLineSpan(argument.Span).Span));
				}
				else if (known is null)
				{
					fallbacks.Add(new(device, axis, position));
				}
				else if (known != position)
				{
					problems.Add(new(false, axis, name, known.Value, position, argument.SyntaxTree.FilePath, argument.Span,
						argument.SyntaxTree.GetLineSpan(argument.Span).Span));
				}
			}
		}

		return (fallbacks.ToImmutable(), problems.ToImmutable());

		string NewName(string device) => devices.FirstOrDefault(rename => Same(rename.From!, device)).To ?? device;

		Axis? AxisOf(ExpressionSyntax expression) => Constant(expression).Value is int value ? (Axis)value : null;

		double? Position(ExpressionSyntax expression)
		{
			var (value, type) = Constant(expression);
			return value switch
			{
				null or string or bool or char => null,
				int number when type == nameof(AxisDefault) => (AxisDefault)number switch
				{
					AxisDefault.Min => -1.0,
					AxisDefault.Max => 1.0,
					_ => 0.0,
				},
				IConvertible number => number.ToDouble(CultureInfo.InvariantCulture),
				_ => null,
			};
		}

		// The name of a device is a constant that is only generated from this, so the attribute as a whole often can't
		// be bound yet. Its other arguments can.
		(object? Value, string? Type) Constant(ExpressionSyntax expression)
		{
			var model = compilation.GetSemanticModel(expression.SyntaxTree);
			return (model.GetConstantValue(expression) is { HasValue: true } value ? value.Value : null, model.GetTypeInfo(expression).Type?.Name);
		}
	}

	/// <summary>The position of an axis, or null if no attribute says it.</summary>
	/// <param name="names">All names of the device.</param>
	public static double? Of(ImmutableArray<AxisFallback> fallbacks, Axis axis, params ReadOnlySpan<string> names)
	{
		foreach (var fallback in fallbacks)
		{
			if (fallback.Axis == axis && names.Contains(fallback.DeviceName))
			{
				return fallback.Position;
			}
		}

		return null;
	}

	/// <summary>What the generated property of an axis has after its constructor.</summary>
	public static string Initializer(double? position) =>
		position is { } value ? $" {{ {nameof(AxisBinding.Neutral)} = {Text(value)} }}" : string.Empty;

	private static string Text(double value) => value.ToString("R", CultureInfo.InvariantCulture);

	private static bool IsNamed(AttributeData attribute, string name) => attribute.AttributeClass?.ToDisplayString() == name;

	private static SeparatedSyntaxList<AttributeArgumentSyntax> ArgumentsOf(AttributeData attribute) =>
		attribute.ApplicationSyntaxReference?.GetSyntax() is AttributeSyntax { ArgumentList: { } list } ? list.Arguments : default;

	private static AttributeArgumentSyntax[] Arguments(AttributeData attribute) => [..ArgumentsOf(attribute)];

	/// <summary>As written: two devices of one kind have the same name, and only their constants tell them apart.</summary>
	private static string? Name(ExpressionSyntax expression) => expression switch
	{
		LiteralExpressionSyntax { Token.Value: string text } => text,
		MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
		IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
		_ => null,
	};

	/// <summary>"Left Stick" is also the device of the constant LeftStick.</summary>
	private static bool Same(string one, string other) => one == other || Letters(one).SequenceEqual(Letters(other));

	private static IEnumerable<char> Letters(string name) => name.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant);

	/// <summary>One of the attributes that can't be right. Without a syntax tree, which would keep the generator from reusing its results.</summary>
	internal readonly record struct FallbackProblem(
		bool IsOutOfRange, Axis Axis, string Device, double First, double Second, string File, TextSpan Span, LinePositionSpan Lines)
	{
		public Diagnostic ToDiagnostic() => Diagnostic.Create(IsOutOfRange ? OutOfRange : Differs, Location.Create(File, Span, Lines),
			Axis, Device, Text(First), Text(Second));
	}
}

internal readonly record struct AxisFallback(string DeviceName, Axis Axis, double Position);
