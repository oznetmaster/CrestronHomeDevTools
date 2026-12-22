// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text.Json;
using NUnit.Framework;

namespace CrestronHomeDevTools.Tests;

[TestFixture]
public sealed class HomeDeviceStatusTests
	{
	[Test]
	public void ReadsKnownFeedbackAndPanelStatusWithoutOtherConfiguration ()
		{
		var device = new DeviceInfo
			{
			Id = 12, ParentDeviceId = 10, Name = "Panel", Model = "Touchpanel Direct", LocationId = 1,
			PropertyValues = new ()
				{
				["onlineIndicator:isOnline"] = JsonSerializer.SerializeToElement (true),
				["readyIndicator:isReady"] = JsonSerializer.SerializeToElement (false),
				["cp.driverInformation:version"] = JsonSerializer.SerializeToElement ("1.0.0"),
				["cp.driverConfiguration:driverLoadingStatus"] = JsonSerializer.SerializeToElement ("Loaded"),
				["devicePower:state"] = JsonSerializer.SerializeToElement ("on"),
				["panelStatus"] = JsonSerializer.SerializeToElement (new { connected = true, room = "Example" }),
				["privatePassword"] = JsonSerializer.SerializeToElement ("SYNTHETIC-SECRET")
				}
			};
		var report = HomeDeviceStatus.Read (device);
		Assert.That (report.DeviceId, Is.EqualTo (12));
		Assert.That (report.IsOnline, Is.True);
		Assert.That (report.IsReady, Is.False);
		Assert.That (report.IsConfigured, Is.Null);
		Assert.That (report.DriverVersion, Is.EqualTo ("1.0.0"));
		Assert.That (report.DriverLoadingStatus, Is.EqualTo ("Loaded"));
		Assert.That (report.PowerState, Is.EqualTo ("on"));
		Assert.That (report.PanelStatusAdvertised, Is.True);
		Assert.That (report.PanelStatus!.Value.GetProperty ("connected").GetBoolean (), Is.True);
		Assert.That (JsonSerializer.Serialize (report), Does.Not.Contain ("SYNTHETIC-SECRET"));
		}

	[Test]
	public void MissingAndExplicitNullPanelStatusAreDistinguished ()
		{
		var missing = HomeDeviceStatus.Read (new DeviceInfo { Id = 1 });
		var explicitNull = HomeDeviceStatus.Read (new DeviceInfo { Id = 2, PropertyValues = new () { ["panelStatus"] = JsonSerializer.SerializeToElement<string?> (null), ["onlineIndicator:isOnline"] = JsonSerializer.SerializeToElement (false) } });
		Assert.That (missing.PanelStatusAdvertised, Is.False);
		Assert.That (missing.PanelStatus, Is.Null);
		Assert.That (missing.IsOnline, Is.Null);
		Assert.That (explicitNull.PanelStatusAdvertised, Is.True);
		Assert.That (explicitNull.PanelStatus, Is.Null);
		Assert.That (explicitNull.IsOnline, Is.False);
		}

	[Test]
	public async Task HomeStatusRejectsArbitraryPropertyOrCommandOptions ()
		{
		using var output = new StringWriter ();
		using var error = new StringWriter ();
		Assert.That (await DeviceStatusCommand.RunAsync (["home", "--processor", "192.0.2.10", "--device", "5", "--command", "remove"], output, error, default), Is.EqualTo (2));
		Assert.That (output.ToString (), Is.Empty);
		}
	}
