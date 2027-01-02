using System.Globalization;
using System.Text;

namespace SharpSticks.Generators.CustomTypes;

/// <summary>
/// A type as JSON, in the form of <c>CustomSchema.Write</c>. It is in the metadata of the assembly, so that the app can
/// say what a package offers without running its code.
/// </summary>
internal static class TypeDescription
{
	/// <summary>The key of the <c>AssemblyMetadata</c>. There is one for each type.</summary>
	public const string MetadataKey = "SharpSticks.CustomType";

	public static string Of(CustomTypeModel type)
	{
		var json = new StringBuilder("{");
		Text(json, "type", type.Name);
		Text(json, "category", type.Category);
		Text(json, "label", type.Label);
		Text(json, "description", type.Description);
		Text(json, "output", type.Output);
		Flag(json, "centered", type.IsCentered);
		Text(json, "code", type.Code);
		Flag(json, "choosesOnly", type.ChoosesOnly);
		Text(json, "choosesOnlyReason", type.ChoosesOnlyReason);
		Preview(json, type.Preview);
		Grid(json, type.Grid);
		if (type.Shown is { } shown)
		{
			Name(json, "shown");
			json.Append('{');
			Write(json, shown);
			json.Append('}');
		}

		Text(json, "switch", type.Switch);
		if (!type.Files.Items.IsEmpty)
		{
			Name(json, "files");
			json.Append('[');
			foreach (var files in type.Files)
			{
				json.Append(json[json.Length - 1] == '[' ? "{" : ",{");
				Text(json, "name", files.Name);
				Texts(json, "extensions", files.Extensions);
				Texts(json, "folders", files.Folders);
				json.Append('}');
			}

			json.Append(']');
		}

		Settings(json, "properties", type.Settings);
		return json.Append('}').ToString();
	}

	private static void Preview(StringBuilder json, PreviewModel? preview) =>
		Text(json, "preview", preview is null ? null : preview.IsColor ? "color" : "text");

	private static void Grid(StringBuilder json, GridModel? grid)
	{
		if (grid is null)
		{
			return;
		}

		Name(json, "grid");
		json.Append('{');
		Texts(json, "across", grid.Across);
		Texts(json, "down", grid.Down);
		Flag(json, "shows", grid.Shows);
		json.Append('}');
	}

	private static void Settings(StringBuilder json, string name, EquatableArray<SettingModel> settings)
	{
		Name(json, name);
		json.Append('[');
		var isFirst = true;
		foreach (var setting in settings)
		{
			json.Append(isFirst ? "{" : ",{");
			isFirst = false;
			Write(json, setting);
			json.Append('}');
		}

		json.Append(']');
	}

	private static void Write(StringBuilder json, SettingModel setting)
	{
		Text(json, "name", setting.Name);
		Text(json, "value", setting.Value);
		Flag(json, "required", setting.Required);
		Flag(json, "nullable", setting.Nullable);
		Flag(json, "list", setting.List);
		Flag(json, "integer", setting.Integer);
		Flag(json, "advanced", setting.Advanced);
		Flag(json, "offersEach", setting.OffersEach);
		Number(json, "vendor", setting.Vendor);
		if (setting.Products is { } products)
		{
			Name(json, "products");
			json.Append('[').Append(products).Append(']');
		}

		Flag(json, "shownWithoutRule", setting.ShownWithoutRule);
		Flag(json, "followsAxis", setting.FollowsAxis);
		Flag(json, "secret", setting.Secret);
		Text(json, "connection", setting.Connection);
		Text(json, "sharedSettings", setting.SharedSettings);
		Text(json, "settingsFrom", setting.SettingsFrom);
		Text(json, "inPlaceOf", setting.InPlaceOf);
		if (setting.DefaultJson is { } value)
		{
			Name(json, "default");
			json.Append(value);
		}

		Number(json, "min", setting.Min);
		Number(json, "minExclusive", setting.MinExclusive);
		Number(json, "max", setting.Max);
		Number(json, "step", setting.Step);
		Flag(json, "ranged", setting.Ranged);
		if (setting.Choices is not null)
		{
			// Only the running program can say which.
			Name(json, "choices");
			json.Append("[]");
		}

		Texts(json, "options", setting.Options);
		Text(json, "code", setting.Code);
		Texts(json, "optionCodes", setting.OptionCodes);
		Text(json, "propertyCode", setting.PropertyCode);
		Texts(json, "accepts", setting.Accepts);
		// The reader takes the number of an enum value too.
		Text(json, "mouseMode", setting.MouseMode?.ToString(CultureInfo.InvariantCulture));
		Text(json, "device", setting.Device);
		Text(json, "holds", setting.Holds);
		if (!setting.Parts.Items.IsEmpty)
		{
			Settings(json, "parts", setting.Parts);
			Preview(json, setting.Preview);
			Grid(json, setting.Grid);
		}

		Text(json, "label", setting.Label);
		Text(json, "description", setting.Description);
	}

	private static void Name(StringBuilder json, string name)
	{
		if (json[json.Length - 1] is not ('{' or '['))
		{
			json.Append(',');
		}

		json.Append('"').Append(name).Append("\":");
	}

	private static void Text(StringBuilder json, string name, string? value)
	{
		if (value is not null)
		{
			Name(json, name);
			Text(json, value);
		}
	}

	private static void Flag(StringBuilder json, string name, bool value)
	{
		if (value)
		{
			Name(json, name);
			json.Append("true");
		}
	}

	private static void Number(StringBuilder json, string name, double? value)
	{
		// JSON has no infinity.
		if (value is { } number && !double.IsNaN(number) && !double.IsInfinity(number))
		{
			Name(json, name);
			json.Append(number.ToString("R", CultureInfo.InvariantCulture));
		}
	}

	private static void Texts(StringBuilder json, string name, EquatableArray<string> values)
	{
		if (values.Items.IsEmpty)
		{
			return;
		}

		Name(json, name);
		json.Append('[');
		var isFirst = true;
		foreach (var value in values)
		{
			if (!isFirst)
			{
				json.Append(',');
			}

			isFirst = false;
			Text(json, value);
		}

		json.Append(']');
	}

	private static void Text(StringBuilder json, string text)
	{
		json.Append('"');
		foreach (var letter in text)
		{
			if (letter is '"' or '\\')
			{
				json.Append('\\').Append(letter);
			}
			else if (letter < ' ' || char.IsSurrogate(letter))
			{
				json.Append("\\u").Append(((int)letter).ToString("x4", CultureInfo.InvariantCulture));
			}
			else
			{
				json.Append(letter);
			}
		}

		json.Append('"');
	}
}
