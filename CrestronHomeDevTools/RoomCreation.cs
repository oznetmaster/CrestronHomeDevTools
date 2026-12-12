// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

namespace CrestronHomeDevTools;

/// <summary>The observed room and whether this operation created it.</summary>
public sealed record RoomCreationResult (ProcessorLocation Room, bool Created);

public sealed partial class ConfigurationClient
	{
	/// <summary>Creates a room and verifies its identity in the location inventory.</summary>
	/// <remarks>
	/// The caller holds the shared processor lease. A matching room is reused. If a POST
	/// has an uncertain result, inspect the location inventory before retrying.
	/// </remarks>
	public async Task<RoomCreationResult> CreateRoomAsync (string name, TimeSpan timeout, CancellationToken cancellationToken = default)
		{
		ArgumentException.ThrowIfNullOrWhiteSpace (name);
		name = name.Trim ();
		if (name.Equals ("Whole House", StringComparison.OrdinalIgnoreCase)
			 || name.Equals ("Whole System", StringComparison.OrdinalIgnoreCase))
			throw new ArgumentException ("Choose a name other than the whole-system location.", nameof (name));
		ValidateProvisioningTimeout (timeout);
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource (cancellationToken);
		deadline.CancelAfter (timeout);
		var token = deadline.Token;
		var before = await GetLocationsAsync (token).ConfigureAwait (false);
		var matches = before.Where (location => string.Equals (location.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray ();
		if (matches.Length > 0)
			{
			if (matches.Length == 1 && matches[0].Id > 0 && matches[0].Category == "Room")
				return new (matches[0], false);
			throw new InvalidOperationException ("The name already identifies a room group or an ambiguous location.");
			}

		var receipt = await _connection.PostRoomAsync (name, token).ConfigureAwait (false);
		if (receipt == null || receipt.Id <= 0 || before.Any (location => location.Id == receipt.Id))
			throw new ProcessorApiException ("Room creation did not return a new location ID. Inspect the locations before retrying.");
		try
			{
			while (true)
				{
				var locations = await GetLocationsAsync (token).ConfigureAwait (false);
				var room = locations.SingleOrDefault (location => location.Id == receipt.Id);
				if (room != null)
					{
					if (room.Category != "Room" || !string.Equals (room.Name, name, StringComparison.OrdinalIgnoreCase))
						throw new ProcessorApiException ("The returned location ID does not match the requested room.");
					return new (room, true);
					}
				await Task.Delay (200, token).ConfigureAwait (false);
				}
			}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
			{
			throw new TimeoutException ("The room did not appear before the deadline. Inspect the locations before retrying.");
			}
		}

	private static void ValidateProvisioningTimeout (TimeSpan timeout)
		{
		if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromHours (1))
			throw new ArgumentOutOfRangeException (nameof (timeout));
		}
	}
