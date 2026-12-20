// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Net;
using System.Text;
using System.Text.Json;
using System.Runtime.Versioning;
using NUnit.Framework;

namespace CrestronHomeDevTools.Tests;

[TestFixture]
[SupportedOSPlatform ("windows")]
public sealed class HomeApiCommandTests
	{
	private const string Host = "processor.example";
	private const string Secret = "synthetic-home-token";
	private static readonly string Pin = new ('A', 64);

	[Test]
	public async Task NamedTokenBindingChecksEndpointAndReturnsMediaReadback ()
		{
		if (!OperatingSystem.IsWindows ()) { Assert.Ignore ("Windows private-store fixture."); return; }
		string root = Path.Combine (TestContext.CurrentContext.WorkDirectory, "home-api-" + Guid.NewGuid ().ToString ("N"));
		Directory.CreateDirectory (root);
		try
			{
			string directory = Path.Combine (root, "store");
			var store = DevToolsPrivateStore.Create (directory);
			store.SaveCredential ("home", new (DevToolsCredentialPurpose.HomeApi, Host, "token", Secret, 443, CertificateSha256: Pin));
			store.SaveCredential ("processor", new (DevToolsCredentialPurpose.Processor, Host, "example-user", "synthetic-processor-password", 443, CertificateSha256: Pin));
			string binding = Path.Combine (root, "bindings.json");
			File.WriteAllText (binding, JsonSerializer.Serialize (new DevToolsCredentialBindings (directory, Processor: "processor") { HomeApi = "home" }));
			int connections = 0;
			var wire = new Handler ();
			Task<HomeApiClient> Connect (HomeApiConnectionOptions settings, string token, CancellationToken cancellation)
				{
				connections++;
				Assert.That (settings.Host, Is.EqualTo (Host));
				Assert.That (settings.HttpsPort, Is.EqualTo (443));
				Assert.That (settings.CertificateSha256, Is.EqualTo (Pin));
				Assert.That (token, Is.EqualTo (Secret));
				return System.Threading.Tasks.Task.FromResult (new HomeApiClient (new HttpClient (wire) { BaseAddress = new Uri ("https://processor.example/cws/api/") }, token));
				}
			var output = new StringWriter ();
			var error = new StringWriter ();
			var args = new[] { "media-room", "--id", "101", "--processor", Host, "--credentials", binding, "--auth", "web-token" };
			Assert.That (await HomeApiCommand.RunAsync (args, output, error, default, Connect), Is.Zero);
			Assert.That (connections, Is.EqualTo (1));
			Assert.That (wire.Paths, Is.EqualTo (new[] { "login", "mediarooms/101", "logout" }));
			Assert.That (output.ToString (), Does.Contain ("Example Room").And.Not.Contain (Secret));
			Assert.That (error.ToString (), Is.Empty);
			Assert.That (await HomeApiCommand.RunAsync ([..args, "--https-port", "444"], new StringWriter (), error, default, Connect), Is.EqualTo (2));
			Assert.That (await HomeApiCommand.RunAsync (["media-rooms", "--processor", "other.example", "--credentials", binding, "--auth", "web-token"], new StringWriter (), error, default, Connect), Is.EqualTo (2));
			File.WriteAllText (binding, JsonSerializer.Serialize (new DevToolsCredentialBindings (directory) { HomeApi = "processor" }));
			Assert.That (await HomeApiCommand.RunAsync (args, new StringWriter (), error, default, Connect), Is.EqualTo (2));
			Assert.That (connections, Is.EqualTo (1));
			Assert.That (error.ToString (), Does.Not.Contain (Secret).And.Not.Contain ("synthetic-processor-password"));
			}
		finally { Directory.Delete (root, true); }
		}

	[Test]
	public void HomeApiCredentialRequiresTokenEndpointAndPin ()
		{
		if (!OperatingSystem.IsWindows ()) { Assert.Ignore ("Windows private-store fixture."); return; }
		string directory = Path.Combine (TestContext.CurrentContext.WorkDirectory, "home-api-credential-" + Guid.NewGuid ().ToString ("N"));
		try
			{
			var store = DevToolsPrivateStore.Create (directory);
			Assert.Throws<ArgumentException> (() => store.SaveCredential ("missing-port", new (DevToolsCredentialPurpose.HomeApi, Host, "token", Secret, CertificateSha256: Pin)));
			Assert.Throws<ArgumentException> (() => store.SaveCredential ("missing-pin", new (DevToolsCredentialPurpose.HomeApi, Host, "token", Secret, 443)));
			Assert.Throws<ArgumentException> (() => store.SaveCredential ("bad-token", new (DevToolsCredentialPurpose.HomeApi, Host, "token", "bad\r\ntoken", 443, CertificateSha256: Pin)));
			Assert.That (store.ListNames (), Is.Empty);
			}
		finally { Directory.Delete (directory, true); }
		}

	[TestCase ("duplicate")]
	[TestCase ("invalid-power")]
	[TestCase ("irrelevant")]
	[TestCase ("invalid-volume")]
	[TestCase ("token-on-command-line")]
	public async Task InvalidCliArgumentsNeverOpenAConnection (string fault)
		{
		string binding = Path.Combine (TestContext.CurrentContext.WorkDirectory, "nonexistent.json");
		string[] common = ["--processor", Host, "--credentials", binding];
		string[] args = fault switch
			{
			"duplicate" => ["rooms", ..common, "--processor", Host],
			"invalid-power" => ["power", "--id", "1", "--state", "toggle", ..common],
			"irrelevant" => ["rooms", "--id", "1", ..common],
			"invalid-volume" => ["volume", "--id", "1", "--level", "101", ..common],
			"token-on-command-line" => ["rooms", ..common, "--token", Secret],
			_ => throw new ArgumentException ()
			};
		var output = new StringWriter ();
		var error = new StringWriter ();
		int calls = 0;
		Assert.That (await HomeApiCommand.RunAsync (args, output, error, default, (_, _, _) =>
			{
			calls++;
			throw new InvalidOperationException ();
			}), Is.EqualTo (2));
		Assert.That (calls, Is.Zero);
		Assert.That (error.ToString (), Does.Not.Contain (Secret));
		}

	private sealed class Handler : HttpMessageHandler
		{
		internal List<string> Paths { get; } = [];
		protected override Task<HttpResponseMessage> SendAsync (HttpRequestMessage request, CancellationToken cancellationToken)
			{
			string path = request.RequestUri!.AbsolutePath["/cws/api/".Length..];
			Paths.Add (path);
			string json = path switch
				{
				"login" => """{"AuthKey":"synthetic-key"}""",
				"mediarooms/101" => """{"mediaRooms":[{"id":101,"roomId":22,"name":"Example Room"}]}""",
				"logout" => """{"status":true}""",
				_ => throw new InvalidOperationException ("Unexpected synthetic request.")
				};
			return System.Threading.Tasks.Task.FromResult (new HttpResponseMessage (HttpStatusCode.OK)
				{
				Content = new StringContent (json, Encoding.UTF8, "application/json")
				});
			}
		}
	}
