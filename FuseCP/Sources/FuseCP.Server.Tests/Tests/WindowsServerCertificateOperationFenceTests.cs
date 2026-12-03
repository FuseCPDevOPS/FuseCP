// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using System.Runtime.Versioning;
using FuseCP.Providers.OS;
using FuseCP.Server;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace FuseCP.Server.Tests;

[TestClass]
public class WindowsServerCertificateOperationFenceTests
{
	[TestMethod]
	public void CoordinatedAcknowledgementMustMatchOperationAndIdentifier()
	{
		Guid operationId = Guid.NewGuid();
		var response = new ServerCertificateActivationPipeResponse();
		Assert.ThrowsExactly<InvalidDataException>(() => response.EnsureAcknowledged("fence", operationId));
		response.AcknowledgedOperation = "activate-fenced";
		response.AcknowledgedOperationId = operationId;
		Assert.ThrowsExactly<InvalidDataException>(() => response.EnsureAcknowledged("fence", operationId));
		response.AcknowledgedOperation = "fence";
		Assert.ThrowsExactly<InvalidDataException>(() => response.EnsureAcknowledged("fence", Guid.NewGuid()));
		response.EnsureAcknowledged("fence", operationId);
	}

	[TestMethod]
	public void FenceRejectsDelayedRequestsAfterReopeningTheStore()
	{
		if (!OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The Windows registry is required.");
			return;
		}

		VerifyDelayedRequestsAreRejected();
	}

	[SupportedOSPlatform("windows")]
	private static void VerifyDelayedRequestsAreRejected()
	{
		string path = $@"Software\FuseCP-Fence-Test-{Guid.NewGuid():N}";
		Guid operationId = Guid.NewGuid();
		try
		{
			var first = new WindowsServerCertificateOperationFence(Registry.CurrentUser, path);
			Assert.IsTrue(first.ExecuteLegacy(() => true));
			Assert.ThrowsExactly<InvalidOperationException>(() => first.Fence(operationId));
			Assert.ThrowsExactly<InvalidOperationException>(() => first.Execute(operationId, () => true));
			first.Enable();
			first.Enable();
			first.Fence(operationId);
			first.Fence(operationId);

			var afterRestart = new WindowsServerCertificateOperationFence(Registry.CurrentUser, path);
			Assert.ThrowsExactly<InvalidOperationException>(() => afterRestart.ExecuteLegacy(() => true));
			bool invoked = false;
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				afterRestart.Execute(operationId, () => { invoked = true; return true; }));
			Assert.IsFalse(invoked);
			Assert.IsTrue(afterRestart.Execute(Guid.NewGuid(), () => true));
			Assert.ThrowsExactly<ArgumentException>(() => afterRestart.Fence(Guid.Empty));
			Assert.ThrowsExactly<ArgumentException>(() => afterRestart.Execute(Guid.Empty, () => true));
		}
		finally
		{
			Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
		}
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public async Task TransitionWaitsForInFlightOperationAndBlocksLateRequests(bool enableCoordination)
	{
		if (!OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The Windows registry is required.");
			return;
		}

		await VerifyTransitionWaitsForOperation(enableCoordination);
	}

	[SupportedOSPlatform("windows")]
	private static async Task VerifyTransitionWaitsForOperation(bool enableCoordination)
	{
		string path = $@"Software\FuseCP-Fence-Test-{Guid.NewGuid():N}";
		Guid operationId = Guid.NewGuid();
		using var entered = new ManualResetEventSlim();
		using var release = new ManualResetEventSlim();
		using var fencing = new ManualResetEventSlim();
		Task<bool>? operation = null;
		Task? fence = null;
		try
		{
			var store = new WindowsServerCertificateOperationFence(Registry.CurrentUser, path);
			if (!enableCoordination)
				store.Enable();
			bool DoOperation()
			{
				entered.Set();
				if (!release.Wait(TimeSpan.FromSeconds(30)))
					throw new TimeoutException("The test operation was not released.");
				return true;
			}
			operation = Task.Run(() => enableCoordination
				? store.ExecuteLegacy(DoOperation)
				: store.Execute(operationId, DoOperation));
			Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(30)));
			var secondInstance = new WindowsServerCertificateOperationFence(Registry.CurrentUser, path);
			fence = Task.Run(() =>
			{
				fencing.Set();
				if (enableCoordination)
					secondInstance.Enable();
				else
					secondInstance.Fence(operationId);
			});
			Assert.IsTrue(fencing.Wait(TimeSpan.FromSeconds(30)));
			Assert.IsFalse(fence.Wait(TimeSpan.FromMilliseconds(200)));
			release.Set();
			Assert.IsTrue(await operation);
			await fence;

			if (enableCoordination)
				Assert.ThrowsExactly<InvalidOperationException>(() => store.ExecuteLegacy(() => true));
			else
				Assert.ThrowsExactly<InvalidOperationException>(() => store.Execute(operationId, () => true));
		}
		finally
		{
			release.Set();
			try
			{
				await Task.WhenAll(operation is null ? Task.CompletedTask : operation, fence ?? Task.CompletedTask);
			}
			finally
			{
				Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
			}
		}
	}

	[TestMethod]
	public void FailedOperationCanBeFencedAndStorageErrorsFailClosed()
	{
		if (!OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The Windows registry is required.");
			return;
		}

		VerifyFailureHandling();
	}

	[SupportedOSPlatform("windows")]
	private static void VerifyFailureHandling()
	{
		string path = $@"Software\FuseCP-Fence-Test-{Guid.NewGuid():N}";
		Guid operationId = Guid.NewGuid();
		try
		{
			var store = new WindowsServerCertificateOperationFence(Registry.CurrentUser, path);
			store.Enable();
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				store.Execute<bool>(operationId, () => throw new InvalidOperationException("Simulated operation failure.")));
			store.Fence(operationId);
			Assert.ThrowsExactly<InvalidOperationException>(() => store.Execute(operationId, () => true));

			using RegistryKey readOnly = Registry.CurrentUser.OpenSubKey("Software", writable: false)!;
			var unavailable = new WindowsServerCertificateOperationFence(readOnly, $"FuseCP-Fence-Test-{Guid.NewGuid():N}");
			Assert.ThrowsExactly<UnauthorizedAccessException>(() => unavailable.Enable());

			using (RegistryKey key = Registry.CurrentUser.OpenSubKey(path, writable: true)!)
				key.SetValue("CoordinationEnabled", "invalid");
			Assert.ThrowsExactly<InvalidDataException>(() => store.ExecuteLegacy(() => true));
			Assert.ThrowsExactly<InvalidDataException>(() => store.Execute(operationId, () => true));
			Assert.ThrowsExactly<InvalidDataException>(() => store.Enable());

			RegistryKey closed = Registry.CurrentUser.OpenSubKey("Software", writable: false)!;
			var unreadable = new WindowsServerCertificateOperationFence(closed, path);
			closed.Dispose();
			bool invoked = false;
			Assert.ThrowsExactly<ObjectDisposedException>(() =>
				unreadable.ExecuteLegacy(() => { invoked = true; return true; }));
			Assert.IsFalse(invoked);
		}
		finally
		{
			Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
		}
	}
}
