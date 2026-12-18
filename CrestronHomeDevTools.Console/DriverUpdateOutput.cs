// Copyright (c) 2026 Neil Colvin.
// Licensed under the MIT License. See LICENSE in the repository root.

namespace CrestronHomeDevTools;

internal static class DriverUpdateOutput
	{
	internal static async Task<object> CompleteAsync (ConfigurationClient client, OperationResult operation,
		DriverUpdateEligibility eligibility, List<DriverRollback.Pending>? pendingRollback, TimeSpan timeout, CancellationToken token)
		{
		// Leave failed and unknown operations on the existing nonzero exit-code path.
		if (!operation.CanVerifyDriverUpdate)
			return operation;
		var instances = await client.WaitForDriverVersionAsync (eligibility.EligibleDeviceIds!, eligibility.AvailableDriverVersion!, timeout, token);
		if (pendingRollback is { Count: > 0 })
			await client.Rollback!.CompleteAsync (client, pendingRollback, token);
		// The top level reports the command outcome. Keep the original processor event for existing readers.
		return new
			{
			Succeeded = true,
			Verified = true,
			Operation = operation,
			Instances = instances
			};
		}
	}
