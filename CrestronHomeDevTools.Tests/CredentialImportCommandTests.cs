// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

using NUnit.Framework;

namespace CrestronHomeDevTools.Tests;

[TestFixture]
public sealed class CredentialImportCommandTests
	{
	[TestCase (false, DevToolsCredentialPurpose.Windows)]
	[TestCase (true, DevToolsCredentialPurpose.Windows)]
	[TestCase (false, DevToolsCredentialPurpose.Processor)]
	[TestCase (true, DevToolsCredentialPurpose.Processor)]
	[TestCase (false, DevToolsCredentialPurpose.CrestronDevice)]
	[TestCase (true, DevToolsCredentialPurpose.CrestronDevice)]
	public async Task ActualCliImportsRedirectedUtf8WithOrWithoutWindowsPowerShellPreamble (bool emitPreamble, DevToolsCredentialPurpose purpose)
		{
		if (!OperatingSystem.IsWindows () && !OperatingSystem.IsMacOS ())
			{
			Assert.Ignore ("This test requires Windows DPAPI or macOS Keychain.");
			return;
			}
		string path = Path.Combine (Path.GetTempPath (), "devtools-stdin-import-" + Guid.NewGuid ().ToString ("N"));
		var credential = new DevToolsStoredCredential (purpose, "example.invalid", "synthetic", "SYNTHETIC-IMPORT-SECRET-\u00e9",
			purpose == DevToolsCredentialPurpose.Processor ? 443 : 22,
			CertificateSha256: purpose == DevToolsCredentialPurpose.Processor ? new string ('A', 64) : null,
			SshFingerprint: purpose == DevToolsCredentialPurpose.Windows ? null : "SHA256:synthetic-import");
		INamedCredentialStore? store = null;
		try
			{
			await RunAsync (["create", "--store", path]);
			store = NamedCredentialStore.Open (path);
			await RunAsync (["import", "--name", "monitor", "--store", path], JsonSerializer.Serialize (credential,
				new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new JsonStringEnumConverter () } }));
			await RunAsync (["verify", "--name", "monitor", "--store", path]);
			Assert.That (await RunAsync (["list", "--store", path]), Does.Contain ("monitor"));
			Assert.That (store.LoadCredential ("monitor", purpose, credential.Host), Is.EqualTo (credential));
			if (OperatingSystem.IsWindows ())
				Assert.That (Encoding.UTF8.GetString (File.ReadAllBytes (Path.Combine (path, "monitor.private"))), Does.Not.Contain ("SYNTHETIC-IMPORT-SECRET"));
			else
				{
				Assert.That (Directory.GetFiles (path).Select (Path.GetFileName), Is.EqualTo (new[] { "store.json" }));
				Assert.That (File.ReadAllText (Path.Combine (path, "store.json")), Does.Not.Contain (credential.Password).And.Not.Contain (credential.Host));
				}
			await RunAsync (["remove", "--name", "monitor", "--store", path]);
			Assert.That (store.ListNames (), Is.Empty);
			}
		finally
			{
			store?.Remove ("monitor");
			if (Directory.Exists (path)) Directory.Delete (path, recursive: true);
			}

		async Task<string> RunAsync (string[] arguments, string? input = null)
			{
			var start = new ProcessStartInfo (Environment.GetEnvironmentVariable ("DOTNET_HOST_PATH") ?? "dotnet")
				{
				UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
				RedirectStandardOutput = true, RedirectStandardError = true,
				StandardInputEncoding = new UTF8Encoding (emitPreamble)
				};
			start.ArgumentList.Add (Path.Combine (AppContext.BaseDirectory, "CrestronHomeDevTools.Console.dll"));
			start.ArgumentList.Add ("credentials");
			foreach (string argument in arguments) start.ArgumentList.Add (argument);
			using var process = Process.Start (start)!;
			if (input != null) await process.StandardInput.WriteAsync (input);
			process.StandardInput.Close ();
			var output = process.StandardOutput.ReadToEndAsync ();
			var error = process.StandardError.ReadToEndAsync ();
			using var deadline = new CancellationTokenSource (TimeSpan.FromSeconds (20));
			try { await process.WaitForExitAsync (deadline.Token); }
			finally { if (!process.HasExited) { process.Kill (true); await process.WaitForExitAsync (); } }
			Assert.That (process.ExitCode, Is.Zero, await error);
			Assert.That (await output + await error, Does.Not.Contain ("SYNTHETIC-IMPORT-SECRET"));
			return await output;
			}
		}
	}
