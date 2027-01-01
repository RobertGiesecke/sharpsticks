using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A change in the editor of an expression.</summary>
/// <param name="Tree">All of it.</param>
/// <param name="Prepare">What the profile needs for it first, such as a new input from an extension.</param>
/// <param name="Key">Changes with the same one in a row are one step for undo.</param>
public sealed record ExpressionEdit(ButtonSourceDto Tree, Func<ProfileDocument, ProfileDocument>? Prepare, string? Key);
