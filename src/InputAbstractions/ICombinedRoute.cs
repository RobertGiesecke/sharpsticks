namespace SharpSticks.InputAbstractions;

public interface ICombinedRoute : IRoute
{
	IEnumerable<IRoute> GetRoutes();
}

public static class CombinedRouteExtensions
{
	/// <summary>The routes that a combined one stands for. One of them can be a combined route again.</summary>
	public static IEnumerable<IRoute> Expand(this IRoute route) =>
		route is ICombinedRoute combined ? combined.GetRoutes().SelectMany(Expand) : [route];
}
