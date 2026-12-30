// BL0016: this is the browser, it doesn't call one.
#pragma warning disable BL0016

using System.Globalization;
using System.Text.Json;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Something in the browser that the page can call. What a test page doesn't know throws, so that nothing is left out silently.</summary>
internal abstract class BrowserObject : IJSInProcessObjectReference
{
	protected abstract object? Call(string name, object?[] args);
	protected virtual object? Get(string name) => throw Unknown(name);
	protected virtual void Set(string name, object? value) => throw Unknown(name);
	protected virtual object? Wrap(object? result) => result;

	protected NotSupportedException Unknown(string name) => new($"The fake browser has no “{name}” in {GetType().Name}.");

	public TValue Invoke<TValue>(string identifier, params object?[]? args) => To<TValue>(Call(identifier, args ?? []));
	public TValue GetValue<TValue>(string identifier) => To<TValue>(Get(identifier));
	public void SetValue<TValue>(string identifier, TValue value) => Set(identifier, value);
	public IJSInProcessObjectReference InvokeConstructor(string identifier, params object?[]? args) => To<IJSInProcessObjectReference>(Call($"new {identifier}", args ?? []));

	public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
	{
		var result = Call(identifier, args ?? []);
		if (result is Task waiting)
		{
			await waiting;
			return default!;
		}

		return To<TValue>(result);
	}

	public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<TValue>(identifier, args);

	private TValue To<TValue>(object? result) => Wrap(result) switch
	{
		_ when typeof(TValue) == typeof(IJSVoidResult) => default!,
		null => default!,
		TValue fits => fits,
		IConvertible value and not string => (TValue)Convert.ChangeType(value, Nullable.GetUnderlyingType(typeof(TValue)) ?? typeof(TValue), CultureInfo.InvariantCulture),
		// Such as a rectangle, whose sides the page asks for one by one.
		{ } value when typeof(TValue) == typeof(IJSInProcessObjectReference) =>
			(TValue)(object)new SilentObject { Results = value.GetType().GetProperties().ToDictionary(static property => property.Name, property => property.GetValue(value)!) },
		{ } value => JsonSerializer.SerializeToElement(value).Deserialize<TValue>(JsonSerializerOptions.Web)!,
	};

	public void Dispose()
	{
	}

	public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Takes every call and does nothing: the page's own scripts, and styles.</summary>
internal sealed class SilentObject : BrowserObject
{
	/// <summary>What some calls give. The others give nothing.</summary>
	public Dictionary<string, object> Results { get; init; } = [];

	protected override object? Call(string name, object?[] args) => Results.GetValueOrDefault(name);
	protected override object? Get(string name) => Results.GetValueOrDefault(name);

	protected override void Set(string name, object? value)
	{
	}
}
