// BL0006: reading Blazor's tree is what this is for. A new version of Blazor can need changes here.
#pragma warning disable BL0006, BL0016

using System.Globalization;
using System.Runtime.ExceptionServices;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging.Abstractions;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Renders components without a browser, keeps nothing but Blazor's own tree, and hands events to it.</summary>
internal sealed class PageRenderer : Renderer
{
	private const string StopPrefix = "__internal_stopPropagation_";

	private readonly FakeBrowser _Browser;
	// The ids of the elements that a component has a reference to, by their path.
	private readonly Dictionary<ElementPath, string> _References = [];
	private readonly Dictionary<int, ElementPath> _Components = [];
	// The last ids by the component and the line of its source, for one that was rendered again before anybody could read them.
	private readonly Dictionary<(int Component, int Sequence), string> _Captured = [];
	private PageElement? _Page;
	private int _Root;

	public PageRenderer(IServiceProvider services, FakeBrowser browser) : base(services, NullLoggerFactory.Instance)
	{
		_Browser = browser;
		ElementReferenceContext = new WebElementReferenceContext(browser);
	}

	public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();

	/// <summary>What a component has thrown and the page would show in the console.</summary>
	public ExceptionDispatchInfo? Failure { get; private set; }

	/// <summary>The body of the page as it is now.</summary>
	public PageElement Page => _Page ??= Read();

	/// <summary>The element as it is now. Null if it is gone.</summary>
	/// <param name="path">See <see cref="PageElement.Path"/>.</param>
	public PageElement? At(ElementPath path)
	{
		var page = Page;
		if (!ReferenceEquals(_Indexed, page))
		{
			_ByPath.Clear();
			foreach (var element in page.Descendants)
			{
				_ByPath.TryAdd(element.Path, element);
			}

			_Indexed = page;
		}

		return _ByPath.GetValueOrDefault(path);
	}

	private readonly Dictionary<ElementPath, PageElement> _ByPath = [];
	private PageElement? _Indexed;

	/// <summary>The page is read again, because something but Blazor has changed it.</summary>
	public void Forget() => _Page = null;

	/// <returns>Done when nothing that began with it goes on. That can be never.</returns>
	public Task ShowAsync<T>(Dictionary<string, object?> parameters) where T : IComponent
	{
		_Root = AssignRootComponentId(InstantiateComponent(typeof(T)));
		return RenderRootComponentAsync(_Root, ParameterView.FromDictionary(parameters));
	}

	/// <summary>The components that were rendered since a test has emptied it, see <see cref="PageElement.ComponentId"/>.</summary>
	public HashSet<int> Rendered { get; } = [];

	public Task RaiseAsync(PageElement element, ulong handler, EventArgs args) => DispatchEventAsync(handler,
		args is ChangeEventArgs { Value: { } value } ? new EventFieldInfo { ComponentId = element.ComponentId, FieldValue = value } : null, args);

	protected override Task UpdateDisplayAsync(in RenderBatch renderBatch)
	{
		_Page = null;
		var hasNew = false;
		foreach (var component in renderBatch.UpdatedComponents.Array.AsSpan(0, renderBatch.UpdatedComponents.Count))
		{
			Rendered.Add(component.ComponentId);
			foreach (var edit in component.Edits)
			{
				if (edit.Type != RenderTreeEditType.PrependFrame)
				{
					continue;
				}

				var frames = renderBatch.ReferenceFrames.Array;
				var length = frames[edit.ReferenceFrameIndex] switch
				{
					{ FrameType: RenderTreeFrameType.Element, ElementSubtreeLength: var count } => count,
					{ FrameType: RenderTreeFrameType.Region, RegionSubtreeLength: var count } => count,
					_ => 1,
				};
				foreach (ref readonly var frame in frames.AsSpan(edit.ReferenceFrameIndex, length))
				{
					if (frame is { FrameType: RenderTreeFrameType.ElementReferenceCapture, ElementReferenceCaptureId: { } id })
					{
						_Captured[(component.ComponentId, frame.Sequence)] = id;
						hasNew = true;
					}
				}
			}
		}

		if (hasNew)
		{
			// Blazor forgets the ids when it renders the component the next time.
			_Page = Read();
		}

		return Task.CompletedTask;
	}

	protected override void HandleException(Exception exception) => Failure ??= ExceptionDispatchInfo.Capture(exception);

	private readonly ElementPath _Body = new();

	private PageElement Read()
	{
		var body = new PageElement("body", null, _Body, _Root);
		ReadComponent(_Root, body);
		_Browser.Complete(body);
		return body;
	}

	private void ReadComponent(int componentId, PageElement parent)
	{
		var frames = GetCurrentRenderTreeFrames(componentId);
		if (!_Components.TryGetValue(componentId, out var path))
		{
			_Components[componentId] = path = new();
		}

		ReadFrames(frames.Array.AsSpan(0, frames.Count), parent, path, componentId);
	}

	private void ReadFrames(ReadOnlySpan<RenderTreeFrame> frames, PageElement parent, ElementPath path, int componentId)
	{
		Dictionary<int, int>? times = null;
		for (var at = 0; at < frames.Length;)
		{
			ref readonly var frame = ref frames[at];
			var length = 1;
			switch (frame.FrameType)
			{
				case RenderTreeFrameType.Element:
					length = frame.ElementSubtreeLength;
					var child = new PageElement(frame.ElementName, parent, Below(frame.Sequence, frame.ElementKey), componentId);
					parent.Add(child);
					var inner = frames.Slice(at + 1, length - 1);
					ReadFrames(inner[ReadAttributes(inner, child)..], child, child.Path, componentId);
					break;
				case RenderTreeFrameType.Region:
					length = frame.RegionSubtreeLength;
					ReadFrames(frames.Slice(at + 1, length - 1), parent, Below(frame.Sequence, null), componentId);
					break;
				case RenderTreeFrameType.Component:
					length = frame.ComponentSubtreeLength;
					// One that was never made, because the component around it has thrown, still has the id of the root.
					if (frame.ComponentId != _Root)
					{
						ReadComponent(frame.ComponentId, parent);
					}

					break;
				case RenderTreeFrameType.Text:
					parent.Add(frame.TextContent);
					break;
				case RenderTreeFrameType.Markup:
					parent.AddMarkup(frame.MarkupContent);
					break;
			}

			at += length;
		}

		ElementPath Below(int sequence, object? key)
		{
			if (key is not null)
			{
				return path.Below(sequence, 0, key);
			}

			times ??= [];
			times[sequence] = times.GetValueOrDefault(sequence) + 1;
			return path.Below(sequence, times[sequence]);
		}
	}

	/// <returns>How many frames they are.</returns>
	private int ReadAttributes(ReadOnlySpan<RenderTreeFrame> frames, PageElement element)
	{
		for (var at = 0; at < frames.Length; at++)
		{
			ref readonly var frame = ref frames[at];
			switch (frame.FrameType)
			{
				case RenderTreeFrameType.Attribute when frame.AttributeEventHandlerId > 0:
					element.Handle(frame.AttributeName, frame.AttributeEventHandlerId);
					break;
				case RenderTreeFrameType.Attribute when frame.AttributeName.StartsWith(StopPrefix, StringComparison.Ordinal):
					element.Stop(frame.AttributeName[StopPrefix.Length..]);
					break;
				case RenderTreeFrameType.Attribute:
					if (frame.AttributeValue is not (null or false))
					{
						element.Add(frame.AttributeName, frame.AttributeValue is true ? string.Empty : Convert.ToString(frame.AttributeValue, CultureInfo.InvariantCulture)!);
					}

					break;
				case RenderTreeFrameType.ElementReferenceCapture:
					if (frame.ElementReferenceCaptureId is { } id)
					{
						_References[element.Path] = id;
					}
					else if (!_References.ContainsKey(element.Path) && _Captured.TryGetValue((element.ComponentId, frame.Sequence), out var captured))
					{
						_References[element.Path] = captured;
					}

					element.ReferenceId = _References.GetValueOrDefault(element.Path);
					break;
				default:
					return at;
			}
		}

		return frames.Length;
	}
}
