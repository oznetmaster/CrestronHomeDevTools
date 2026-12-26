// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CrestronHomeDevTools;

/// <summary>Named credentials in the current user's macOS Keychain. The directory holds only a store identifier.</summary>
[SupportedOSPlatform ("macos")]
public sealed class MacKeychainCredentialStore : INamedCredentialStore
	{
	private sealed record Settings (int SchemaVersion, string Provider, Guid StoreId);
	private sealed record Entry (int SchemaVersion, string Name, DevToolsStoredCredential Credential);
	private static readonly JsonSerializerOptions Json = new () { Converters = { new JsonStringEnumConverter () } };
	private const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
	private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
	private const string Provider = "macos-keychain";
	private readonly string _service;
	public string DirectoryPath { get; }
	public static string DefaultDirectory => NamedCredentialStore.DefaultDirectory;

	private MacKeychainCredentialStore (string directory, Guid storeId)
		{
		DirectoryPath = directory;
		_service = "CrestronHomeDevTools.PrivateStore." + storeId.ToString ("N");
		}

	public static MacKeychainCredentialStore Create (string directory)
		{
		directory = AbsoluteDirectory (directory);
		if (Directory.Exists (directory) || File.Exists (directory))
			throw new IOException ("The private-store directory already exists; open it instead.");
		using (var keychain = new MacKeychainAccess ()) { }
		Directory.CreateDirectory (directory, PrivateDirectory);
		ValidatePrivatePath (directory, PrivateDirectory);
		var settings = new Settings (1, Provider, Guid.NewGuid ());
		using (var file = new FileStream (Path.Combine (directory, "store.json"), new FileStreamOptions
			{ Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, UnixCreateMode = PrivateFile }))
			{
			JsonSerializer.Serialize (file, settings, Json);
			file.Flush (true);
			}
		return new (directory, settings.StoreId);
		}

	public static MacKeychainCredentialStore Open (string? directory = null)
		{
		directory = AbsoluteDirectory (directory ?? DefaultDirectory);
		ValidatePrivatePath (directory, PrivateDirectory);
		string metadata = Path.Combine (directory, "store.json");
		ValidatePrivatePath (metadata, PrivateFile);
		using var file = File.OpenRead (metadata);
		if (file.Length > 4096) throw new InvalidDataException ("Private-store metadata exceeds its size limit.");
		var settings = JsonSerializer.Deserialize<Settings> (file, Json) ?? throw new InvalidDataException ("Private-store metadata is empty.");
		if (settings.SchemaVersion != 1 || settings.Provider != Provider || settings.StoreId == Guid.Empty)
			throw new InvalidDataException ("Unsupported macOS private-store metadata.");
		return new (directory, settings.StoreId);
		}

	public IReadOnlyList<string> ListNames ()
		{
		using var keychain = new MacKeychainAccess ();
		return keychain.List (_service);
		}

	public void VerifyReadable (string name) => _ = Load (name);

	public void SaveCredential (string name, DevToolsStoredCredential credential, bool replace = false)
		{
		NamedCredentialStore.ValidateName (name);
		NamedCredentialStore.ValidateCredential (credential);
		byte[] data = JsonSerializer.SerializeToUtf8Bytes (new Entry (1, name, credential), Json);
		try
			{
			if (data.Length > MacKeychainAccess.MaximumBytes) throw new InvalidDataException ("Private entry exceeds its size limit.");
			using var keychain = new MacKeychainAccess ();
			keychain.Save (_service, name, data, replace);
			}
		finally { CryptographicOperations.ZeroMemory (data); }
		}

	public DevToolsStoredCredential LoadCredential (string name, DevToolsCredentialPurpose purpose, string expectedHost)
		=> NamedCredentialStore.MatchCredential (Load (name), purpose, expectedHost);

	public void Remove (string name)
		{
		NamedCredentialStore.ValidateName (name);
		using var keychain = new MacKeychainAccess ();
		keychain.Remove (_service, name);
		}

	private DevToolsStoredCredential Load (string name)
		{
		NamedCredentialStore.ValidateName (name);
		using var keychain = new MacKeychainAccess ();
		byte[] data = keychain.Read (_service, name);
		try
			{
			var entry = JsonSerializer.Deserialize<Entry> (data, Json) ?? throw new InvalidDataException ("Private entry is empty.");
			if (entry.SchemaVersion != 1 || entry.Name != name || entry.Credential == null)
				throw new InvalidDataException ("Private entry identity does not match.");
			NamedCredentialStore.ValidateCredential (entry.Credential);
			return entry.Credential;
			}
		finally { CryptographicOperations.ZeroMemory (data); }
		}

	private static string AbsoluteDirectory (string directory)
		=> Path.IsPathFullyQualified (directory) ? Path.GetFullPath (directory) : throw new ArgumentException ("Use an absolute local private-store directory.");

	private static void ValidatePrivatePath (string path, UnixFileMode expected)
		{
		if ((File.GetAttributes (path) & FileAttributes.ReparsePoint) != 0 || File.GetUnixFileMode (path) != expected)
			throw new UnauthorizedAccessException ("Private-store metadata must use owner-only permissions and cannot be a symbolic link.");
		}
	}
