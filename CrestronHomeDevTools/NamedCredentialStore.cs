// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

namespace CrestronHomeDevTools;

internal interface INamedCredentialStore
	{
	IReadOnlyList<string> ListNames ();
	void VerifyReadable (string name);
	void SaveCredential (string name, DevToolsStoredCredential credential, bool replace = false);
	DevToolsStoredCredential LoadCredential (string name, DevToolsCredentialPurpose purpose, string expectedHost);
	void Remove (string name);
	}

internal static class NamedCredentialStore
	{
	internal static string DefaultDirectory => Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.LocalApplicationData), "CrestronHomeDevTools", "PrivateStore");

	internal static INamedCredentialStore Create (string directory, string? serviceReaderSid)
		{
		if (OperatingSystem.IsWindows ()) return DevToolsPrivateStore.Create (directory, serviceReaderSid);
		if (OperatingSystem.IsMacOS () && serviceReaderSid == null) return MacKeychainCredentialStore.Create (directory);
		throw new PlatformNotSupportedException ("Named credentials require Windows DPAPI or a macOS current-user Keychain. Service stores require Windows.");
		}

	internal static INamedCredentialStore Open (string directory)
		{
		if (OperatingSystem.IsWindows ()) return DevToolsPrivateStore.Open (directory);
		if (OperatingSystem.IsMacOS ()) return MacKeychainCredentialStore.Open (directory);
		throw new PlatformNotSupportedException ("Named credentials require Windows or macOS.");
		}

	internal static void ValidateName (string name)
		{
		if (string.IsNullOrEmpty (name) || name.Length > 64 || !name.All (c => char.IsAsciiLetterOrDigit (c) || c is '-' or '_'))
			throw new ArgumentException ("Entry names must contain 1-64 letters, digits, hyphens or underscores.");
		}

	internal static void ValidateCredential (DevToolsStoredCredential credential)
		{
		ArgumentNullException.ThrowIfNull (credential);
		if (!Enum.IsDefined (credential.Purpose) || string.IsNullOrWhiteSpace (credential.Host) || string.IsNullOrWhiteSpace (credential.UserName) || string.IsNullOrEmpty (credential.Password))
			throw new ArgumentException ("A credential needs a purpose, endpoint, username and password.");
		if (credential.Port is < 1 or > 65535)
			throw new ArgumentException ("Invalid endpoint port.");
		if (credential.Purpose == DevToolsCredentialPurpose.HomeApi)
			{
			HomeApiClient.ValidateToken (credential.Password);
			if (Uri.CheckHostName (credential.Host) == UriHostNameType.Unknown || credential.Port == null ||
				ProcessorConnection.NormalizePin (credential.CertificateSha256) == null)
				throw new ArgumentException ("Home Web API credentials need a valid hostname, HTTPS port and verified certificate pin.");
			}
		if (credential.Purpose == DevToolsCredentialPurpose.CrestronDevice &&
			(Uri.CheckHostName (credential.Host) == UriHostNameType.Unknown || credential.Port == null || string.IsNullOrWhiteSpace (credential.SshFingerprint)))
			throw new ArgumentException ("Crestron device credentials need a valid host, SSH port and verified SSH host key fingerprint.");
		}

	internal static DevToolsStoredCredential MatchCredential (DevToolsStoredCredential? credential, DevToolsCredentialPurpose purpose, string expectedHost)
		{
		if (credential == null || credential.Purpose != purpose || !string.Equals (credential.Host, expectedHost, StringComparison.OrdinalIgnoreCase))
			throw new InvalidOperationException ("The saved credential does not match the requested purpose and endpoint.");
		return credential;
		}
	}
