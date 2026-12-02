// SPDX-License-Identifier: GPL-3.0-or-later
namespace Kitbar.Core.Packages;

/// <summary>One row of a winget table (list, upgrade or search).</summary>
/// <param name="Available">The newer version winget offers; null when the table has no such column or the cell is empty.</param>
/// <param name="Source">"winget", "msstore"…; null for apps winget only sees in Add/Remove Programs.</param>
public sealed record WingetPackage(string Name, string Id, string Version, string? Available, string? Source)
{
    /// <summary>
    /// The row came from a later table of the same output, e.g. "The following packages have an upgrade available,
    /// but require explicit targeting for upgrade:" (pinned in winget, or the package asks for it).
    /// </summary>
    public bool ExplicitOnly { get; init; }

    /// <summary>winget shortened the Id to fit the console ("Microsoft.VisualStudio…").</summary>
    public bool IdTruncated => Id.EndsWith(WingetParser.Ellipsis);

    /// <summary>Stable key for "have we told the user about this update yet".</summary>
    public string UpdateKey => $"{Id}@{Available}";
}

/// <summary>An entry of a <c>winget export</c> file.</summary>
public sealed record WingetExportEntry(string Id, string? Version, string? Source);
