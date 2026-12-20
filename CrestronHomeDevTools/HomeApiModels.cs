// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace CrestronHomeDevTools;

/// <summary>Connection settings for the documented Home Web API.</summary>
public sealed record HomeApiConnectionOptions
	{
	public required string Host { get; init; }
	public int HttpsPort { get; init; } = 443;
	public required string CertificateSha256 { get; init; }
	public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds (30);
	}

/// <summary>A room in the Home Web API inventory.</summary>
public sealed record HomeApiRoom (int Id, string Name);

/// <summary>A source advertised for a particular media zone.</summary>
public sealed record HomeApiMediaSource (int Id, string SourceName);

/// <summary>State and available controls reported by the Home Web API for a media zone.</summary>
public sealed record HomeApiMediaRoom
	{
	public required int Id { get; init; }
	public required int RoomId { get; init; }
	public required string Name { get; init; }
	public int? CurrentSourceId { get; init; }
	public int? CurrentProviderId { get; init; }
	/// <summary>The firmware-reported volume value, without assuming a percentage scale.</summary>
	public int? CurrentVolumeLevel { get; init; }
	public string? CurrentPowerState { get; init; }
	public string? CurrentMuteState { get; init; }
	public IReadOnlyList<HomeApiMediaSource>? AvailableSources { get; init; }
	public IReadOnlyList<string>? AvailableProviders { get; init; }
	[JsonConverter (typeof (HomeApiCapabilityListConverter))]
	public IReadOnlyList<string>? AvailablePowerStates { get; init; }
	[JsonConverter (typeof (HomeApiCapabilityListConverter))]
	public IReadOnlyList<string>? AvailableVolumeControls { get; init; }
	[JsonConverter (typeof (HomeApiCapabilityListConverter))]
	public IReadOnlyList<string>? AvailableMuteControls { get; init; }
	}

/// <summary>The discrete media-zone power command.</summary>
public enum HomeApiPowerState { On, Off }

/// <summary>Acceptance of a media control request. Confirm physical or room state separately.</summary>
public sealed record HomeApiCommandResult
	{
	public required string Status { get; init; }
	public string? Version { get; init; }
	public bool Succeeded => string.Equals (Status, "success", StringComparison.OrdinalIgnoreCase);
	}


// Older firmware may report a lone capability rather than an array. Preserve the advertised value.
internal sealed class HomeApiCapabilityListConverter : JsonConverter<IReadOnlyList<string>>
	{
	public override IReadOnlyList<string> Read (ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
		=> reader.TokenType == JsonTokenType.String ? [reader.GetString ()!] :
			JsonSerializer.Deserialize<string[]> (ref reader, options) ?? throw new JsonException ("Invalid capability list.");

	public override void Write (Utf8JsonWriter writer, IReadOnlyList<string> value, JsonSerializerOptions options)
		=> JsonSerializer.Serialize (writer, value.ToArray (), options);
	}
