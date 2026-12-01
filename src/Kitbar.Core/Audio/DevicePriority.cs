// SPDX-License-Identifier: GPL-3.0-or-later
namespace Kitbar.Core.Audio;

public static class DevicePriority
{
    /// <summary>The first device in <paramref name="priority"/> that is currently present, or null.</summary>
    public static string? Choose(IReadOnlyList<string> priority, IReadOnlyCollection<string> present) =>
        priority.FirstOrDefault(present.Contains);
}
