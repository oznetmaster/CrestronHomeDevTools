// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace CrestronHomeDevTools;

// Security.framework keeps credential data in the selected user keychain. No shell command receives secrets.
[SupportedOSPlatform ("macos")]
internal sealed class MacKeychainAccess : IDisposable
	{
	internal const int MaximumBytes = 65536;
	private const int ItemNotFound = -25300, DuplicateItem = -25299, InteractionNotAllowed = -25308;
	private const uint Utf8 = 0x08000100;
	private const string Security = "/System/Library/Frameworks/Security.framework/Security";
	private const string Core = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
	private static readonly nint SecurityLibrary = NativeLibrary.Load (Security);
	private static readonly nint CoreLibrary = NativeLibrary.Load (Core);
	private static readonly nint ArrayCallbacks = NativeLibrary.GetExport (CoreLibrary, "kCFTypeArrayCallBacks"),
		DictionaryKeyCallbacks = NativeLibrary.GetExport (CoreLibrary, "kCFTypeDictionaryKeyCallBacks"),
		DictionaryValueCallbacks = NativeLibrary.GetExport (CoreLibrary, "kCFTypeDictionaryValueCallBacks");
	private static readonly nint Class = Constant (SecurityLibrary, "kSecClass"), GenericPassword = Constant (SecurityLibrary, "kSecClassGenericPassword"),
		Service = Constant (SecurityLibrary, "kSecAttrService"), Account = Constant (SecurityLibrary, "kSecAttrAccount"),
		SearchList = Constant (SecurityLibrary, "kSecMatchSearchList"), UseKeychain = Constant (SecurityLibrary, "kSecUseKeychain"),
		MatchLimit = Constant (SecurityLibrary, "kSecMatchLimit"), All = Constant (SecurityLibrary, "kSecMatchLimitAll"),
		ReturnData = Constant (SecurityLibrary, "kSecReturnData"), ReturnAttributes = Constant (SecurityLibrary, "kSecReturnAttributes"),
		ValueData = Constant (SecurityLibrary, "kSecValueData"), True = Constant (CoreLibrary, "kCFBooleanTrue");
	private readonly Owned _keychain;
	private readonly Owned _searchList;

	internal MacKeychainAccess ()
		{
		Check (SecKeychainCopyDefault (out nint keychain));
		_keychain = new (keychain);
		try
			{
			// A custom default keychain is acceptable only within this account's own Keychains folder.
			byte[] path = new byte[4096];
			uint length = (uint)path.Length;
			Check (SecKeychainGetPath (keychain, ref length, path));
			if (length == 0 || length > path.Length) throw new InvalidDataException ("The default Keychain path is invalid.");
			string keychainPath = Encoding.UTF8.GetString (path, 0, (int)length).TrimEnd ('\0');
			string userKeychains = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "Library", "Keychains");
			if (!Path.GetFullPath (keychainPath).StartsWith (userKeychains + Path.DirectorySeparatorChar, StringComparison.Ordinal))
				throw new UnauthorizedAccessException ("Select a default Keychain within the current user's Keychains folder.");
			_searchList = new (CFArrayCreate (0, [keychain], 1, ArrayCallbacks));
			}
		catch { _keychain.Dispose (); throw; }
		}

	internal IReadOnlyList<string> List (string service)
		{
		using var serviceValue = StringValue (service);
		using var query = Dictionary ((Class, GenericPassword), (Service, serviceValue.Handle), (SearchList, _searchList.Handle),
			(MatchLimit, All), (ReturnAttributes, True));
		int status = SecItemCopyMatching (query.Handle, out nint result);
		if (status == ItemNotFound) return [];
		Check (status);
		using var returned = new Owned (result);
		if (CFGetTypeID (result) != CFArrayGetTypeID ()) throw new InvalidDataException ("Unexpected Keychain list result.");
		var names = new SortedSet<string> (StringComparer.Ordinal);
		for (nint i = 0; i < CFArrayGetCount (result); ++i)
			{
			nint attributes = CFArrayGetValueAtIndex (result, i);
			if (CFGetTypeID (attributes) != CFDictionaryGetTypeID ()) throw new InvalidDataException ("Unexpected Keychain item attributes.");
			nint account = CFDictionaryGetValue (attributes, Account);
			byte[] buffer = new byte[65];
			if (account == 0 || CFGetTypeID (account) != CFStringGetTypeID () || !CFStringGetCString (account, buffer, buffer.Length, Utf8))
				throw new InvalidDataException ("Invalid Keychain entry name.");
			int end = Array.IndexOf (buffer, (byte)0);
			if (end < 0) throw new InvalidDataException ("Invalid Keychain entry name.");
			string name = Encoding.UTF8.GetString (buffer, 0, end);
			NamedCredentialStore.ValidateName (name);
			if (!names.Add (name)) throw new InvalidDataException ("Duplicate Keychain entry name.");
			}
		return names.ToArray ();
		}

	internal byte[] Read (string service, string name)
		{
		using var serviceValue = StringValue (service);
		using var nameValue = StringValue (name);
		using var query = Dictionary ((Class, GenericPassword), (Service, serviceValue.Handle), (Account, nameValue.Handle),
			(SearchList, _searchList.Handle), (ReturnData, True));
		Check (SecItemCopyMatching (query.Handle, out nint result));
		using var returned = new Owned (result);
		if (CFGetTypeID (result) != CFDataGetTypeID ()) throw new InvalidDataException ("Unexpected Keychain data result.");
		nint length = CFDataGetLength (result);
		if (length <= 0 || length > MaximumBytes) throw new InvalidDataException ("Private entry exceeds its size limit or is empty.");
		byte[] data = new byte[(int)length];
		Marshal.Copy (CFDataGetBytePtr (result), data, 0, data.Length);
		return data;
		}

	internal void Save (string service, string name, byte[] data, bool replace)
		{
		using var serviceValue = StringValue (service);
		using var nameValue = StringValue (name);
		using var secret = new Owned (CFDataCreate (0, data, data.Length));
		if (replace)
			{
			using var query = Dictionary ((Class, GenericPassword), (Service, serviceValue.Handle), (Account, nameValue.Handle), (SearchList, _searchList.Handle));
			using var update = Dictionary ((ValueData, secret.Handle));
			int status = SecItemUpdate (query.Handle, update.Handle);
			if (status != ItemNotFound) { Check (status); return; }
			}
		using var add = Dictionary ((Class, GenericPassword), (Service, serviceValue.Handle), (Account, nameValue.Handle),
			(UseKeychain, _keychain.Handle), (ValueData, secret.Handle));
		// A concurrent insert is reported, never silently overwritten.
		Check (SecItemAdd (add.Handle, 0));
		}

	internal void Remove (string service, string name)
		{
		using var serviceValue = StringValue (service);
		using var nameValue = StringValue (name);
		using var query = Dictionary ((Class, GenericPassword), (Service, serviceValue.Handle), (Account, nameValue.Handle), (SearchList, _searchList.Handle));
		int status = SecItemDelete (query.Handle);
		if (status != ItemNotFound) Check (status);
		}

	public void Dispose () { _searchList.Dispose (); _keychain.Dispose (); }

	private static nint Constant (nint library, string name) => Marshal.ReadIntPtr (NativeLibrary.GetExport (library, name));
	private static Owned StringValue (string value) => new (CFStringCreateWithCString (0, value, Utf8));
	private static Owned Dictionary (params (nint Key, nint Value)[] items)
		=> new (CFDictionaryCreate (0, items.Select (i => i.Key).ToArray (), items.Select (i => i.Value).ToArray (), items.Length,
			DictionaryKeyCallbacks, DictionaryValueCallbacks));
	private static void Check (int status)
		{
		if (status == 0) return;
		if (status == ItemNotFound) throw new FileNotFoundException ("The named Keychain entry was not found.");
		if (status == DuplicateItem) throw new IOException ("The entry exists. Explicit replacement is required.");
		if (status == InteractionNotAllowed) throw new UnauthorizedAccessException ("The current user's Keychain requires interaction (OSStatus -25308). Use an interactive session with an accessible Keychain.");
		throw new UnauthorizedAccessException ($"The current user's Keychain operation failed (OSStatus {status}).");
		}

	private sealed class Owned (nint value) : IDisposable
		{
		internal nint Handle { get; } = value != 0 ? value : throw new IOException ("Keychain allocation or result was unavailable.");
		public void Dispose () => CFRelease (Handle);
		}

	[DllImport (Security)] private static extern int SecKeychainCopyDefault (out nint keychain);
	[DllImport (Security)] private static extern int SecKeychainGetPath (nint keychain, ref uint pathLength, [Out] byte[] pathName);
	[DllImport (Security)] private static extern int SecItemCopyMatching (nint query, out nint result);
	[DllImport (Security)] private static extern int SecItemAdd (nint attributes, nint result);
	[DllImport (Security)] private static extern int SecItemUpdate (nint query, nint attributes);
	[DllImport (Security)] private static extern int SecItemDelete (nint query);
	[DllImport (Core)] private static extern void CFRelease (nint value);
	[DllImport (Core)] private static extern nuint CFGetTypeID (nint value);
	[DllImport (Core)] private static extern nuint CFArrayGetTypeID ();
	[DllImport (Core)] private static extern nuint CFDictionaryGetTypeID ();
	[DllImport (Core)] private static extern nuint CFStringGetTypeID ();
	[DllImport (Core)] private static extern nuint CFDataGetTypeID ();
	[DllImport (Core)] private static extern nint CFArrayCreate (nint allocator, nint[] values, nint count, nint callbacks);
	[DllImport (Core)] private static extern nint CFArrayGetCount (nint array);
	[DllImport (Core)] private static extern nint CFArrayGetValueAtIndex (nint array, nint index);
	[DllImport (Core)] private static extern nint CFDictionaryCreate (nint allocator, nint[] keys, nint[] values, nint count, nint keyCallbacks, nint valueCallbacks);
	[DllImport (Core)] private static extern nint CFDictionaryGetValue (nint dictionary, nint key);
	[DllImport (Core)] private static extern nint CFStringCreateWithCString (nint allocator, [MarshalAs (UnmanagedType.LPUTF8Str)] string value, uint encoding);
	[DllImport (Core)] [return: MarshalAs (UnmanagedType.I1)] private static extern bool CFStringGetCString (nint value, [Out] byte[] buffer, nint capacity, uint encoding);
	[DllImport (Core)] private static extern nint CFDataCreate (nint allocator, byte[] data, nint length);
	[DllImport (Core)] private static extern nint CFDataGetLength (nint data);
	[DllImport (Core)] private static extern nint CFDataGetBytePtr (nint data);
	}
