// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace CrestronHomeDevTools;

/// <summary>A device advertised by Home's built-in Crestron Ethernet gateway.</summary>
public sealed record NativeEthernetDevice (string Id, string IpAddress, string? Model, string? CannotAddReason, bool RequiresManualCommunicationId);

/// <summary>The observed result of commissioning a native Ethernet device.</summary>
public sealed record NativeEthernetCommissioningResult (NativeEthernetDevice Device, int? DeviceId, string Status, bool Created);

public sealed partial class ConfigurationClient
	{
	private const int EthernetGatewayId = -5;
	private const string RefreshEthernet = "cp.platform:refreshDevices";
	private const string AddSearchAddress = "cp.platformEthernetDiscovery:addSearchAddress";
	private const string RemoveSearchAddress = "cp.platformEthernetDiscovery:removeSearchAddress";
	private const string CommissionEthernet = "cp.platformController:commissionManagedDevice";
	private const string EthernetDescriptors = "cp.platformController:managedDevicesExtended";
	private static readonly JsonSerializerOptions DiscoveryJson = new () { PropertyNameCaseInsensitive = true };

	/// <summary>Asks Home to discover a Crestron Ethernet device at the specified IPv4 address.</summary>
	/// <remarks>Hold the shared processor lease. A temporary single-address search entry is removed before returning.</remarks>
	public Task<NativeEthernetDevice?> DiscoverNativeEthernetDeviceAsync (IPAddress address, TimeSpan timeout, CancellationToken cancellationToken = default)
		=> WithNativeEthernetDeviceAsync (address, timeout, (device, _) => Task.FromResult (device), cancellationToken);

	/// <summary>Commissions a matching Crestron Ethernet device into an existing room and verifies the resulting device record.</summary>
	/// <remarks>Hold the shared processor lease. The initial commissioning option never authorizes transfer from another controller.</remarks>
	public Task<NativeEthernetCommissioningResult> CommissionNativeEthernetDeviceAsync (IPAddress address, string expectedModel,
		string name, int locationId, TimeSpan timeout, NetworkCredential? deviceCredential = null, CancellationToken cancellationToken = default)
		{
		ArgumentException.ThrowIfNullOrWhiteSpace (expectedModel);
		ArgumentException.ThrowIfNullOrWhiteSpace (name);
		name = name.Trim ();
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero (locationId);
		return WithNativeEthernetDeviceAsync<NativeEthernetCommissioningResult> (address, timeout, async (device, token) =>
			{
			if (device == null) throw new InvalidOperationException ("Home did not discover a device at the requested address.");
			if (!string.Equals (device.Model, expectedModel, StringComparison.OrdinalIgnoreCase))
				throw new InvalidOperationException ("The discovered device does not match the expected model.");
			var gateway = await ReadEthernetGatewayAsync (CommissionEthernet, token).ConfigureAwait (false);
			if (FindEthernetDevice (gateway, address) != device)
				throw new InvalidOperationException ("The Ethernet gateway descriptor changed during discovery.");
			var before = await GetDevicesAsync (token).ConfigureAwait (false);
			var existing = before.SingleOrDefault (d => d.ParentDeviceId == EthernetGatewayId && d.ManagedDeviceId == device.Id);
			bool IsMatch (DeviceInfo d) => d.ParentDeviceId == EthernetGatewayId && d.ManagedDeviceId == device.Id
				&& d.LocationId == locationId && d.Name == name && string.Equals (d.Model, expectedModel, StringComparison.OrdinalIgnoreCase);
			if (existing != null)
				{
				if (IsMatch (existing)) return new NativeEthernetCommissioningResult (device, existing.Id, "Success", false);
				throw new InvalidOperationException ("This Ethernet device is already assigned under a different name or room.");
				}
			if (!string.IsNullOrWhiteSpace (device.CannotAddReason) || device.RequiresManualCommunicationId)
				throw new InvalidOperationException ("The gateway reports that this device cannot be added automatically.");
			var rooms = await GetLocationsAsync (token).ConfigureAwait (false);
			if (!rooms.Any (room => room.Id == locationId && room.Category == "Room"))
				throw new InvalidOperationException ("The selected room was not found.");
			if (before.Any (d => d.LocationId == locationId && string.Equals (d.Name, name, StringComparison.OrdinalIgnoreCase)))
				throw new InvalidOperationException ("The selected room already contains a device with this name.");
			var receipt = await _connection.ExecuteAsync<EthernetCommissionReceipt> (EthernetGatewayId, CommissionEthernet, new
				{
				managedDeviceId = device.Id,
				name,
				parameters = new
					{
					Username = deviceCredential?.UserName, Password = deviceCredential?.Password, Port = (string?)null,
					Option = "None", LocationId = locationId, LightGroupId = -1
					}
				}, token).ConfigureAwait (false);
			if (receipt?.CommissioningResult is "CommonDeviceCredentialsNotSet" or "RequiresCredentials" or "InvalidCredentials"
				or "NonShareableDeviceOptionRequired" or "ShareableDevicePasswordNotMatchingOptionRequired" or "ShareableDeviceMaximumAddOptionRequired"
				or "ShareableDeviceMaximumRepairOptionRequired" or "ShareableDeviceOptionRequired" or "ShareableDeviceRepairOptionRequired")
				return new (device, null, receipt.CommissioningResult, false);
			if (receipt?.CommissioningResult != "Success" || receipt.Id is not int id || id <= 0 || before.Any (d => d.Id == id))
				throw new ProcessorApiException ("Native Ethernet commissioning did not confirm a new device. Inspect the device inventory before retrying.");
			while (true)
				{
				var observed = await GetDeviceAsync (id, token).ConfigureAwait (false);
				if (observed != null && observed.LocationId != null)
					{
					if (observed.Id != id || !IsMatch (observed))
						throw new ProcessorApiException ("The commissioned device record does not match the requested identity and room.");
					return new (device, id, "Success", true);
					}
				await Task.Delay (200, token).ConfigureAwait (false);
				}
			}, cancellationToken);
		}

	private async Task<T> WithNativeEthernetDeviceAsync<T> (IPAddress address, TimeSpan timeout,
		Func<NativeEthernetDevice?, CancellationToken, Task<T>> useDevice, CancellationToken cancellationToken)
		{
		ArgumentNullException.ThrowIfNull (address);
		if (address.AddressFamily != AddressFamily.InterNetwork || address.GetAddressBytes ()[0] is 0 or >= 224)
			throw new ArgumentException ("A unicast IPv4 address is required.", nameof (address));
		ValidateProvisioningTimeout (timeout);
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource (cancellationToken);
		deadline.CancelAfter (timeout);
		var token = deadline.Token;
		var gateway = await ReadEthernetGatewayAsync (RefreshEthernet, token).ConfigureAwait (false);
		bool temporarySearch = FindEthernetDevice (gateway, address) == null && !HasSearchAddress (gateway, address, includeRanges: true);
		if (temporarySearch && (!gateway.Commands.Contains (AddSearchAddress) || !gateway.Commands.Contains (RemoveSearchAddress)))
			throw new NotSupportedException ("The Ethernet gateway does not support adding and removing a directed search address.");
		try
			{
			if (temporarySearch)
				{
				await _connection.ExecuteAsync<JsonElement> (EthernetGatewayId, AddSearchAddress, new { host = address.ToString () }, token).ConfigureAwait (false);
				while (!HasSearchAddress (await ReadEthernetGatewayAsync (RefreshEthernet, token).ConfigureAwait (false), address, includeRanges: false))
					await Task.Delay (200, token).ConfigureAwait (false);
				}
			await _connection.ExecuteAsync<JsonElement> (EthernetGatewayId, RefreshEthernet, new { discoveryTypes = new[] { "crestronEthernet" } }, token).ConfigureAwait (false);
			NativeEthernetDevice? device = null;
			try
				{
				while (device == null)
					{
					gateway = await ReadEthernetGatewayAsync (RefreshEthernet, token).ConfigureAwait (false);
					device = FindEthernetDevice (gateway, address);
					if (device == null) await Task.Delay (250, token).ConfigureAwait (false);
					}
				}
			catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && deadline.IsCancellationRequested) { }
			return await useDevice (device, token).ConfigureAwait (false);
			}
		finally
			{
			if (temporarySearch) await RestoreSearchAddressAsync (address).ConfigureAwait (false);
			}
		}

	private async Task<DeviceInfo> ReadEthernetGatewayAsync (string requiredCommand, CancellationToken token)
		{
		var gateway = await GetDeviceAsync (EthernetGatewayId, token).ConfigureAwait (false);
		if (gateway?.Id != EthernetGatewayId || !gateway.Commands.Contains (requiredCommand))
			throw new NotSupportedException ("The processor did not advertise the Crestron Ethernet gateway command.");
		return gateway;
		}

	private async Task RestoreSearchAddressAsync (IPAddress address)
		{
		using var deadline = new CancellationTokenSource (TimeSpan.FromSeconds (10));
		var gateway = await ReadEthernetGatewayAsync (RemoveSearchAddress, deadline.Token).ConfigureAwait (false);
		if (!HasSearchAddress (gateway, address, includeRanges: false)) return;
		await _connection.ExecuteAsync<JsonElement> (EthernetGatewayId, RemoveSearchAddress, new { host = address.ToString () }, deadline.Token).ConfigureAwait (false);
		while (HasSearchAddress (await ReadEthernetGatewayAsync (RemoveSearchAddress, deadline.Token).ConfigureAwait (false), address, includeRanges: false))
			await Task.Delay (200, deadline.Token).ConfigureAwait (false);
		}

	private static NativeEthernetDevice? FindEthernetDevice (DeviceInfo gateway, IPAddress address)
		{
		if (!gateway.PropertyValues.TryGetValue (EthernetDescriptors, out var value) || value.ValueKind == JsonValueKind.Null)
			return null;
		var devices = value.Deserialize<NativeEthernetDevice[]> (DiscoveryJson) ?? [];
		var match = devices.SingleOrDefault (d => IPAddress.TryParse (d.IpAddress, out var discovered) && discovered.Equals (address));
		if (match != null && (string.IsNullOrWhiteSpace (match.Id) || devices.Count (d => d.Id == match.Id) != 1))
			throw new InvalidDataException ("The advertised native Ethernet device identity is ambiguous.");
		return match;
		}

	private static bool HasSearchAddress (DeviceInfo gateway, IPAddress address, bool includeRanges)
		{
		if (!gateway.PropertyValues.TryGetValue ("cp.platformEthernetDiscovery:searchAddresses", out var value))
			throw new NotSupportedException ("The gateway did not expose its existing Ethernet search addresses.");
		if (value.ValueKind == JsonValueKind.Null) return false;
		var entries = value.Deserialize<EthernetSearchEntry[]> (DiscoveryJson) ?? [];
		var target = address.GetAddressBytes ();
		foreach (var entry in entries)
			{
			if (!IPAddress.TryParse (entry.IpAddress, out var start) || start.AddressFamily != AddressFamily.InterNetwork)
				throw new InvalidDataException ("The gateway returned an invalid Ethernet search address.");
			if (entry.EndSegment == 0 && start.Equals (address)) return true;
			var first = start.GetAddressBytes ();
			if (includeRanges && entry.EndSegment != 0 && first.AsSpan (0, 3).SequenceEqual (target.AsSpan (0, 3))
				&& target[3] >= first[3] && target[3] <= entry.EndSegment) return true;
			}
		return false;
		}

	private sealed record EthernetSearchEntry (string IpAddress, byte EndSegment);
	private sealed record EthernetCommissionReceipt (int? Id, string? CommissioningResult);
	}
