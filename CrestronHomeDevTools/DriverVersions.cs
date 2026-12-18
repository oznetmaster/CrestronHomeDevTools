// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

namespace CrestronHomeDevTools;

internal static class DriverVersions
	{
	// Preserve every component, including the Debug build number. Only padding is ignored.
	internal static bool Equal (string? left, string? right) => Version.TryParse (left, out var first)
		 && Version.TryParse (right, out var second) && first == second;

	internal static bool CheckDirection (string? installed, string? available, bool allowDowngrade)
		{
		if (!Version.TryParse (installed, out var current) || !Version.TryParse (available, out var target))
			throw new InvalidOperationException ("The installed and target driver versions must both be valid.");
		if (target < current && !allowDowngrade)
			throw new InvalidOperationException ("The target driver is older. Use --allow-downgrade to request this change explicitly.");
		return target < current;
		}
	}
