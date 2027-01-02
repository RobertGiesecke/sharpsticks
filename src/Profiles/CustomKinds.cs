using System.Collections;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>A place in a profile that uses a custom type.</summary>
internal interface ICustomDto
{
	string Type { get; }
	string? Package { get; }
	JsonObject Values { get; }

	/// <summary>What the file calls <see cref="Values"/>.</summary>
	string ValuesName => "values";
}

/// <summary>
/// A type written in C# outside the library that profiles can use, such as a modifier. This one can be
/// only the description. With the code, it is a <see cref="CustomKind{T}"/>.
/// </summary>
public record CustomKind
{
	public required CustomSchema Schema { get; init; }

	/// <summary>The exact version of <see cref="CustomSchema.Package"/>, if it is known.</summary>
	public string? PackageVersion { get; init; }

	/// <summary>The type that <see cref="Create"/> returns and <see cref="Write"/> takes.</summary>
	public Type? RuntimeType { get; init; }

	/// <summary>
	/// Makes the object from its stored settings. Null if only the description is known, as in the
	/// browser: the settings can be checked then, but the profile can't run.
	/// </summary>
	public Func<CustomReader, object>? Create { get; init; }

	/// <summary>The reverse, for an object that was made in C#.</summary>
	public Action<object, CustomWriter>? Write { get; init; }

	/// <summary>Reads one of the values that an <see cref="OutputTarget{T}"/> shows. Only for one, and only with the code.</summary>
	public Func<CustomValue, object>? ReadShown { get; init; }

	/// <summary>The reverse of <see cref="ReadShown"/>.</summary>
	public Func<object, CustomWriter, JsonNode?>? WriteShown { get; init; }

	/// <summary>For whatever has <see cref="PreviewAttribute"/>. <see cref="CustomKinds.WriteSchemas(Utf8JsonWriter)"/> asks them all.</summary>
	public ImmutableArray<CustomPreview> Previews { get; init; } = [];

	/// <summary>For whatever has <see cref="ChoiceGridAttribute"/> and shows a preview.</summary>
	public ImmutableArray<CustomGrid> Grids { get; init; } = [];

	/// <summary>For whatever has <see cref="ChooseFromAttribute"/>. Asked when the list of types is made.</summary>
	public ImmutableArray<CustomChoices> Choices { get; init; } = [];

	/// <summary>What the property with <see cref="OfferedEntriesAttribute"/> has. Asked together with <see cref="Previews"/>.</summary>
	public Func<IEnumerable<CustomEntrySource>>? Entries { get; init; }

	/// <summary>Calls the method with <see cref="OfferedForAttribute"/>. Asked for each device of a profile, see <see cref="CustomEntries.WriteFor"/>.</summary>
	public Func<DeviceDescription, IEnumerable<CustomEntrySource>>? EntriesFor { get; init; }

	/// <summary>Makes one with its defaults, to ask what its number is like. Only for an <see cref="IComputedValueSource"/> that needs no setting.</summary>
	public Func<IComputedValueSource>? Usual { get; init; }

	/// <summary>Asks one with its defaults whether its profile needs it. Only for an <see cref="IProfileCompanion"/> that needs no setting.</summary>
	public Func<bool>? IsNeeded { get; init; }

	/// <summary>Reads the property with <see cref="TestValueAttribute"/>. Asked together with <see cref="Previews"/>.</summary>
	public Func<object>? TestValue { get; init; }
}

/// <summary>
/// The custom type <typeparamref name="T"/>, with its code. The source generator makes one for each type
/// with <see cref="DeriveConfigAttribute"/>.
/// </summary>
public sealed record CustomKind<T> : CustomKind where T : class
{
	public CustomKind() => RuntimeType = typeof(T);

	/// <inheritdoc cref="CustomKind.Create"/>
	public required new Func<CustomReader, T> Create
	{
		get;
		init
		{
			field = value;
			base.Create = value;
		}
	}

	/// <inheritdoc cref="CustomKind.Write"/>
	public required new Action<T, CustomWriter> Write
	{
		get;
		init
		{
			field = value;
			base.Write = (source, writer) => value((T)source, writer);
		}
	}
}

/// <summary>
/// The custom types a program knows. The generator makes one named <c>CustomTypes.All</c> for each
/// assembly. It can include those of other assemblies, see <see cref="GenerateExtensionExportAttribute"/>.
/// </summary>
[CollectionBuilder(typeof(CustomKinds), nameof(Create))]
public sealed class CustomKinds : IReadOnlyCollection<CustomKind>, ICustomTypes
{
	private readonly ImmutableArray<CustomKind> _Own;
	private readonly Dictionary<(string Type, string? Package), CustomKind> _ByName = [];
	private readonly Dictionary<Type, CustomKind> _ByType = [];

	private CustomKinds(ReadOnlySpan<CustomKind> own, ImmutableArray<CustomKinds> exports)
	{
		Exports = exports;
		var kinds = ImmutableArray.CreateBuilder<CustomKind>(own.Length);
		foreach (var listed in own)
		{
			var kind = CustomChoices.Fill(listed);
			if (!_ByName.TryAdd(Key(kind), kind))
			{
				ThrowIfDifferent(_ByName[Key(kind)], kind);
				continue;
			}

			kinds.Add(kind);
			if (kind.RuntimeType is { } type)
			{
				_ByType.TryAdd(type, kind);
			}
		}

		_Own = kinds.ToImmutable();
		Count = Distinct().Count;
	}

	public static CustomKinds Empty { get; } = new([], []);

	/// <summary>The other lists that this one passes on. Everything here also finds what they have.</summary>
	public ImmutableArray<CustomKinds> Exports { get; }

	/// <exception cref="ArgumentException">Two different types have the same name and package.</exception>
	public static CustomKinds Create(ReadOnlySpan<CustomKind> kinds) => new(kinds, []);

	/// <param name="own">The types that are only in this list.</param>
	/// <param name="exports">Lists to pass on. Several of them can have the same type.</param>
	/// <exception cref="ArgumentException">Two different types have the same name and package.</exception>
	public static CustomKinds Create(ReadOnlySpan<CustomKind> own, ReadOnlySpan<CustomKinds> exports) => new(own, [..exports]);

	/// <summary>For a program without the code, which got the descriptions from one that has it.</summary>
	/// <exception cref="ArgumentException">Two of them have the same name and package.</exception>
	public static CustomKinds FromSchemas(IEnumerable<CustomSchema> schemas) =>
		Create([..schemas.Select(static schema => new CustomKind { Schema = schema })]);

	/// <summary>Reads what <see cref="WriteSchemas(Utf8JsonWriter)"/> has written.</summary>
	/// <exception cref="JsonException">It is something else.</exception>
	public static CustomKinds ReadSchemas(JsonElement json) =>
		json.ValueKind == JsonValueKind.Array
			? FromSchemas(json.EnumerateArray().Select(CustomSchema.Read))
			: throw new JsonException("The descriptions of custom types are an array.");

	/// <summary>Writes an array with the description of each. Whoever has the code also works out the previews and entries.</summary>
	public void WriteSchemas(Utf8JsonWriter writer) => WriteSchemas(writer, static (_, _) => { });

	/// <param name="writer">Gets the array.</param>
	/// <param name="failed">Gets a type whose preview or entries go wrong. It is described without them.</param>
	public void WriteSchemas(Utf8JsonWriter writer, Action<CustomKind, Exception> failed)
	{
		writer.WriteStartArray();
		foreach (var known in this)
		{
			// What failed when the list was made is asked again, so that somebody hears of it.
			var kind = CustomChoices.Fill(known, exception => failed(known, exception));
			var schema = PreviewKeys.Describe(kind, Failed);
			schema = CustomEntries.Describe(kind, schema, Failed);
			CustomEntries.DescribeTest(kind, schema, Failed).Write(writer);

			void Failed(Exception exception) => failed(kind, exception);
		}

		writer.WriteEndArray();
	}

	/// <summary>
	/// The same types as parts of a NuGet package. For a program that was made from a list of packages
	/// and so knows where each assembly came from. <see cref="Exports"/> stay as they are, because they
	/// come from other assemblies.
	/// </summary>
	public CustomKinds InPackage(string id, string? version = null) => new(
	[
		.._Own.Select(kind => kind with { Schema = kind.Schema with { Package = id }, PackageVersion = version }),
	], Exports);

	public int Count { get; }

	/// <param name="key">The name from <see cref="DeriveConfigAttribute"/>, as profiles store it.</param>
	/// <param name="kind">The type with that name.</param>
	/// <param name="package">Two packages can use the same name, so it only finds the one of this package.</param>
	/// <remarks>Also finds those of <see cref="BuiltInSources"/> and <see cref="BuiltInSharedSettings"/>, which every program knows. They aren't among the entries.</remarks>
	public bool TryGet(string key, [NotNullWhen(true)] out CustomKind? kind, string? package = null)
	{
		kind = BuiltInSources.Find(key, package) ?? BuiltInSharedSettings.Find(key, package);
		if (kind is not null ||_ByName.TryGetValue(Key(key, package), out kind))
		{
			return true;
		}

		foreach (var export in Exports)
		{
			if (export.TryGet(key, out kind, package))
			{
				return true;
			}
		}

		return false;
	}

	/// <inheritdoc cref="TryGet"/>
	/// <param name="type">The name from <see cref="DeriveConfigAttribute"/>.</param>
	/// <returns>Null if there is none.</returns>
	public CustomKind? Find(string type, string? package = null) => TryGet(type, out var kind, package) ? kind : null;

	/// <summary>The kind that this object can be stored as.</summary>
	public CustomKind? FindFor(object value) => Find(value.GetType());

	/// <summary>The kind of the type itself.</summary>
	public CustomKind<T>? Find<T>() where T : class => Find(typeof(T)) as CustomKind<T>;

	internal CustomKind? Find(Type type) =>
		_ByType.GetValueOrDefault(type) ?? BuiltInSharedSettings.Find(type) ?? Exports.Select(export => export.Find(type)).FirstOrDefault(static kind => kind is not null);

	internal CustomKind? Find(ICustomDto custom, string category) =>
		Find(custom.Type, custom.Package) is { } kind && kind.Schema.Category == category ? kind : null;

	/// <summary>The type of the connection that a setting takes. It is usually in the same package.</summary>
	internal CustomKind? FindConnection(CustomSchema schema, CustomSettingSchema setting) => setting.Connection is not { } type ? null
		: Find(type, schema.Package) ?? this.FirstOrDefault(kind => kind.Schema.Type == type && kind.Schema.Category == CustomCategories.Connection);

	/// <summary>The type of the shared settings that a setting takes: of the same package, or of the library.</summary>
	internal CustomKind? FindSharedSettings(CustomSchema schema, CustomSettingSchema setting) => setting.SharedSettings is not { } type ? null
		: new[] { Find(type, schema.Package), Find(type), this.FirstOrDefault(kind => kind.Schema.Type == type && IsShared(kind)) }.FirstOrDefault(IsShared);

	private static bool IsShared([NotNullWhen(true)] CustomKind? kind) => kind?.Schema.Category == CustomCategories.SharedSettings;

	/// <summary>The type of stored settings. Null if it is from an extension that isn't here.</summary>
	internal CustomKind? Find(SharedSettingsDto shared) => Find(shared.Type, shared.Package) is { } kind && IsShared(kind) ? kind : null;

	/// <summary>Those whose code is here.</summary>
	internal CustomKinds Runnable =>
		this.All(static kind => kind.Create is not null) ? this : Create([..this.Where(static kind => kind.Create is not null)]);

	/// <summary>Several ways can lead to the same type, and it is listed once.</summary>
	private Dictionary<(string, string?), CustomKind> Distinct()
	{
		var kinds = new Dictionary<(string, string?), CustomKind>();
		Add(this);
		return kinds;

		void Add(CustomKinds list)
		{
			foreach (var kind in list._Own)
			{
				if (!kinds.TryAdd(Key(kind), kind))
				{
					ThrowIfDifferent(kinds[Key(kind)], kind);
				}
			}

			foreach (var export in list.Exports)
			{
				Add(export);
			}
		}
	}

	private static void ThrowIfDifferent(CustomKind first, CustomKind second)
	{
		if (!ReferenceEquals(first, second) && (first.RuntimeType is null || first.RuntimeType != second.RuntimeType))
		{
			throw new ArgumentException(first.RuntimeType is null || second.RuntimeType is null
				? $"There are two custom types named '{first.Schema.Type}'."
				: $"'{first.RuntimeType}' and '{second.RuntimeType}' are both named '{first.Schema.Type}'.");
		}
	}

	private static (string, string?) Key(CustomKind kind) => Key(kind.Schema.Type, kind.Schema.Package);

	// NuGet ids don't differ by case.
	private static (string, string?) Key(string type, string? package) =>
		(type, package is null ? null : ProfileIds.Normalize(package));

	public IEnumerator<CustomKind> GetEnumerator() =>
		Exports.IsEmpty ? ((IEnumerable<CustomKind>)_Own).GetEnumerator() : Distinct().Values.GetEnumerator();

	IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
