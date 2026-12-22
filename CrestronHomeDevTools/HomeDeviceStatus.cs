// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text.Json;

namespace CrestronHomeDevTools;

/// <summary>Home's reported state of one installed entity. Missing feedback remains unknown.</summary>
public sealed record HomeDeviceStatusReport (int DeviceId, string? Name, string? Model, int? LocationId, int? ParentDeviceId,
	bool? IsOnline, bool? IsReady, bool? IsConfigured, string? DriverVersion, string? DriverLoadingStatus, string? PowerState,
	bool PanelStatusAdvertised, JsonElement? PanelStatus, DateTimeOffset ObservedUtc);

/// <summary>Read known device feedback properties without exposing the device's configuration or invoking commands.</summary>
public static class HomeDeviceStatus
	{
	public static async Task<HomeDeviceStatusReport> ReadAsync (ConfigurationClient client, int deviceId, CancellationToken token = default)
		{
		ArgumentNullException.ThrowIfNull (client);
		var device = await client.GetDeviceAsync (deviceId, token).ConfigureAwait (false)
			?? throw new InvalidOperationException ("The selected Home device was not found.");
		if (device.Id != deviceId) throw new InvalidDataException ("The returned Home device identity did not match the request.");
		return Read (device);
		}

	internal static HomeDeviceStatusReport Read (DeviceInfo device)
		{
		bool advertised = device.PropertyValues.TryGetValue ("panelStatus", out JsonElement status);
		return new (device.Id, device.Name, device.Model, device.LocationId, device.ParentDeviceId,
			Boolean ("onlineIndicator:isOnline"), Boolean ("readyIndicator:isReady"), Boolean ("cp.driverConfiguration:isConfigured"),
			Text ("cp.driverInformation:version"), Text ("cp.driverConfiguration:driverLoadingStatus"), Text ("devicePower:state"),
			advertised, advertised && status.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? status.Clone () : null,
			DateTimeOffset.UtcNow);

		bool? Boolean (string key) => device.PropertyValues.TryGetValue (key, out var value) &&
			value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean () : null;
		string? Text (string key) => device.PropertyValues.TryGetValue (key, out var value) && value.ValueKind == JsonValueKind.String
			? value.GetString () : null;
		}
	}
