// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text.Json;
using NUnit.Framework;

namespace CrestronHomeDevTools.Tests;

[TestFixture]
public sealed class NamedCredentialStoreTests
	{
	[Test]
	public async Task NamedProcessorAndDeviceCredentialsRemainPrivateAndEndpointBound ()
		{
		if (!OperatingSystem.IsWindows () && !OperatingSystem.IsMacOS ())
			{
			Assert.Ignore ("This integration test requires Windows DPAPI or a macOS user Keychain.");
			return;
			}
		string root = Path.Combine (Path.GetTempPath (), "devtools-credential-tests-" + Guid.NewGuid ().ToString ("N"));
		string path = Path.Combine (root, "store"), otherPath = Path.Combine (root, "other");
		var processor = new DevToolsStoredCredential (DevToolsCredentialPurpose.Processor, "192.0.2.10", "synthetic-user", "SYNTHETIC-PROCESSOR", 443,
			CertificateSha256: new string ('A', 64), SshFingerprint: "SHA256:synthetic-processor");
		var device = new DevToolsStoredCredential (DevToolsCredentialPurpose.CrestronDevice, "192.0.2.11", "synthetic-device", "SYNTHETIC-DEVICE", 22,
			SshFingerprint: "SHA256:synthetic-device");
		INamedCredentialStore? store = null, other = null;
		try
			{
			using var output = new StringWriter ();
			using var error = new StringWriter ();
			Assert.That (await CredentialSetupCommand.RunAsync (["create", "--store", path], output, error), Is.Zero, error.ToString ());
			store = NamedCredentialStore.Open (path);
			other = NamedCredentialStore.Create (otherPath, null);
			store.SaveCredential ("processor", processor);
			store.SaveCredential ("panel", device);
			other.SaveCredential ("processor", processor with { Password = "SYNTHETIC-OTHER" });
			Assert.That (store.ListNames (), Is.EqualTo (new[] { "panel", "processor" }));
			Assert.That (other.ListNames (), Is.EqualTo (new[] { "processor" }));
			Assert.Throws<IOException> (() => store.SaveCredential ("processor", processor));
			Assert.Throws<ArgumentException> (() => store.SaveCredential ("panel", device with { SshFingerprint = null }, replace: true));
			Assert.Throws<ArgumentException> (() => store.Remove ("../invalid"));
			store.SaveCredential ("processor", processor with { Password = "SYNTHETIC-REPLACED" }, replace: true);
			Assert.That (other.LoadCredential ("processor", processor.Purpose, processor.Host).Password, Is.EqualTo ("SYNTHETIC-OTHER"));
			processor = processor with { Password = "SYNTHETIC-REPLACED" };
			string bindings = Path.Combine (root, "bindings.json");
			File.WriteAllText (bindings, JsonSerializer.Serialize (new DevToolsCredentialBindings (path, Processor: "processor") { CrestronDevice = "panel" }));
			var resolved = DevToolsCredentialBindings.Read (bindings);
			Assert.That (resolved.Resolve (processor.Purpose, processor.Host, 443), Is.EqualTo (processor));
			Assert.That (resolved.Resolve (device.Purpose, device.Host, 22), Is.EqualTo (device));
			Assert.Throws<InvalidOperationException> (() => resolved.Resolve (device.Purpose, processor.Host, 22));
			Assert.Throws<InvalidOperationException> (() => resolved.Resolve (device.Purpose, device.Host, 23));
			Assert.Throws<InvalidOperationException> (() => store.LoadCredential ("panel", processor.Purpose, device.Host));
			var settings = ProcessorCredentialSettings.Resolve (bindings, processor.Host, new ());
			Assert.That (settings.CertificateSha256, Is.EqualTo (processor.CertificateSha256));
			Assert.That (settings.SshFingerprint, Is.EqualTo (processor.SshFingerprint));
			Assert.That (await CredentialSetupCommand.RunAsync (["verify", "--store", path, "--name", "panel"], output, error), Is.Zero);
			Assert.That (await CredentialSetupCommand.RunAsync (["list", "--store", path], output, error), Is.Zero);
			Assert.That (output.ToString (), Does.Not.Contain ("SYNTHETIC-").And.Not.Contain ("synthetic-user").And.Not.Contain (device.Host));
			if (OperatingSystem.IsMacOS ())
				{
				Assert.That (Directory.GetFiles (path).Select (Path.GetFileName), Is.EqualTo (new[] { "store.json" }));
				Assert.That (File.ReadAllText (Path.Combine (path, "store.json")), Does.Not.Contain (device.Password).And.Not.Contain (device.Host));
				Assert.That (File.GetUnixFileMode (path), Is.EqualTo (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
				Assert.That (await CredentialSetupCommand.RunAsync (["create", "--store", Path.Combine (root, "service"), "--service-reader", "S-1-5-19"], output, error), Is.EqualTo (2));
				}
			Assert.That (await CredentialSetupCommand.RunAsync (["remove", "--store", path, "--name", "panel"], output, error), Is.Zero);
			Assert.That (store.ListNames (), Is.EqualTo (new[] { "processor" }));
			Assert.Throws<FileNotFoundException> (() => store.LoadCredential ("panel", device.Purpose, device.Host));
			}
		finally
			{
			if (store != null) { store.Remove ("panel"); store.Remove ("processor"); }
			other?.Remove ("processor");
			if (Directory.Exists (root)) Directory.Delete (root, recursive: true);
			}
		}
	}
