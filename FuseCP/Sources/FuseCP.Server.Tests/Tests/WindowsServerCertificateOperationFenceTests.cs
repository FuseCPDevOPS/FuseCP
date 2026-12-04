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
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using FuseCP.Providers.OS;
using FuseCP.Server;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace FuseCP.Server.Tests;

[TestClass]
public class WindowsServerCertificateOperationFenceTests
{
	[TestMethod]
	public void ActivatorAcceptsExistingAndNewEcdsaKeysOnly()
	{
		if (!System.OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The Windows certificate activator is required for this test.");
			return;
		}
		var method = typeof(WindowsServerCertificateActivator).GetMethod(
			"IsSupportedServerKeyAlgorithm", BindingFlags.Static | BindingFlags.NonPublic)!;
		Assert.IsTrue((bool)method.Invoke(null, new object[] { CngAlgorithm.ECDsaP256 })!);
		Assert.IsTrue((bool)method.Invoke(null, new object[] { CngAlgorithm.ECDsaP384 })!);
		Assert.IsFalse((bool)method.Invoke(null, new object[] { CngAlgorithm.ECDsaP521 })!);
	}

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
	public void IdentifiedAcknowledgementRejectsOldOrMismatchedResponses()
	{
		Guid identity = Guid.NewGuid();
		Guid operationId = Guid.NewGuid();
		var request = new ServerCertificateActivationPipeRequest
		{
			Operation = "fence-identified",
			OperationId = operationId,
			HelperIdentity = identity
		};
		var roundTrip = JsonSerializer.Deserialize<ServerCertificateActivationPipeRequest>(JsonSerializer.Serialize(request))!;
		Assert.AreEqual(identity, roundTrip.HelperIdentity);
		Assert.AreEqual(operationId, roundTrip.OperationId);

		var response = new ServerCertificateActivationPipeResponse
		{
			AcknowledgedOperation = request.Operation,
			AcknowledgedOperationId = operationId
		};
		Assert.ThrowsExactly<InvalidDataException>(() =>
			response.EnsureAcknowledgedHelper(request.Operation, operationId, identity));
		response.HelperIdentity = Guid.NewGuid();
		Assert.ThrowsExactly<InvalidDataException>(() =>
			response.EnsureAcknowledgedHelper(request.Operation, operationId, identity));
		response.HelperIdentity = identity;
		Assert.ThrowsExactly<InvalidDataException>(() =>
			response.EnsureAcknowledgedHelper(request.Operation, Guid.NewGuid(), identity));
		Assert.ThrowsExactly<InvalidDataException>(() =>
			response.EnsureAcknowledgedHelper("activate-identified", operationId, identity));
		Assert.ThrowsExactly<InvalidDataException>(() =>
			response.EnsureAcknowledgedHelper(request.Operation, operationId, Guid.Empty));
		response.EnsureAcknowledgedHelper(request.Operation, operationId, identity);
	}

	[TestMethod]
	public void IdentifiedClientRejectsEmptyIdentifiersBeforeConnecting()
	{
		Guid identity = Guid.NewGuid();
		Guid operationId = Guid.NewGuid();
		const string url = "https://server.example.test";
		Assert.ThrowsExactly<ArgumentException>(() => ServerCertificateActivationClient.PrepareHelperIdentity(Guid.Empty, url));
		Assert.ThrowsExactly<ArgumentException>(() => ServerCertificateActivationClient.EnableIdentifiedCoordination(Guid.Empty, operationId, url));
		Assert.ThrowsExactly<ArgumentException>(() => ServerCertificateActivationClient.EnableIdentifiedCoordination(identity, Guid.Empty, url));
		Assert.ThrowsExactly<ArgumentException>(() => ServerCertificateActivationClient.FenceIdentified(Guid.Empty, operationId, url));
		Assert.ThrowsExactly<ArgumentException>(() => ServerCertificateActivationClient.FenceIdentified(identity, Guid.Empty, url));
		Assert.ThrowsExactly<ArgumentException>(() => ServerCertificateActivationClient.GetIdentifiedStatus(Guid.Empty, operationId, url));
		Assert.ThrowsExactly<ArgumentException>(() => ServerCertificateActivationClient.RollbackIdentified(identity, Guid.Empty, url, "fingerprint"));
		Assert.ThrowsExactly<ArgumentException>(() =>
			ServerCertificateActivationClient.ActivateIdentified(Guid.Empty, operationId, new ServerCertificateActivationRequest()));
	}

	[TestMethod]
	public void HelperDispatchBindsFenceToIdentityAndRejectsLegacyBypass()
	{
		if (!System.OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The Windows registry is required.");
			return;
		}
		VerifyIdentifiedHelperDispatch();
	}

	[SupportedOSPlatform("windows")]
	private static void VerifyIdentifiedHelperDispatch()
	{
		string path = $@"Software\FuseCP-Fence-Test-{Guid.NewGuid():N}";
		Guid operationId = Guid.NewGuid();
		var request = new ServerCertificateActivationPipeRequest
		{
			Operation = "prepare-helper-identity",
			ServerUrl = "https://server.example.test",
			OperationId = operationId
		};
		try
		{
			var store = new WindowsServerCertificateOperationFence(Registry.CurrentUser, path);
			request.OperationId = Guid.Empty;
			Assert.ThrowsExactly<InvalidDataException>(() => WindowsServerCertificateActivator.HandleRequest(request, store));
			request.OperationId = operationId;
			ServerCertificateActivationPipeResponse prepared = WindowsServerCertificateActivator.HandleRequest(request, store);
			prepared.EnsureAcknowledgedHelper(request.Operation, operationId, prepared.HelperIdentity);
			Assert.AreNotEqual(Guid.Empty, prepared.HelperIdentity);
			Assert.IsTrue(store.ExecuteLegacy(() => true));

			request.Operation = "enable-coordination-identified";
			request.HelperIdentity = Guid.NewGuid();
			Assert.ThrowsExactly<InvalidOperationException>(() => WindowsServerCertificateActivator.HandleRequest(request, store));
			Assert.IsTrue(store.ExecuteLegacy(() => true));
			request.HelperIdentity = prepared.HelperIdentity;
			ServerCertificateActivationPipeResponse enabled = WindowsServerCertificateActivator.HandleRequest(request, store);
			enabled.EnsureAcknowledgedHelper(request.Operation, operationId, prepared.HelperIdentity);
			Assert.ThrowsExactly<InvalidOperationException>(() => store.ExecuteLegacy(() => true));

			request.Operation = "fence-identified";
			request.HelperIdentity = Guid.NewGuid();
			Assert.ThrowsExactly<InvalidOperationException>(() => WindowsServerCertificateActivator.HandleRequest(request, store));
			request.Operation = "status-identified";
			Assert.ThrowsExactly<InvalidOperationException>(() => WindowsServerCertificateActivator.HandleRequest(request, store));
			request.HelperIdentity = enabled.HelperIdentity;
			request.OperationId = Guid.Empty;
			Assert.ThrowsExactly<InvalidDataException>(() => WindowsServerCertificateActivator.HandleRequest(request, store));

			request.OperationId = operationId;
			request.Operation = "fence";
			Assert.ThrowsExactly<InvalidOperationException>(() => WindowsServerCertificateActivator.HandleRequest(request, store));
			request.Operation = "activate-fenced";
			Assert.ThrowsExactly<InvalidOperationException>(() => WindowsServerCertificateActivator.HandleRequest(request, store));
			request.Operation = "fence-identified";
			ServerCertificateActivationPipeResponse fenced = WindowsServerCertificateActivator.HandleRequest(request, store);
			fenced.EnsureAcknowledgedHelper(request.Operation, operationId, enabled.HelperIdentity);
			request.Operation = "activate-identified";
			Assert.ThrowsExactly<InvalidOperationException>(() => WindowsServerCertificateActivator.HandleRequest(request, store));
			request.Operation = "rollback-identified";
			Assert.ThrowsExactly<InvalidOperationException>(() => WindowsServerCertificateActivator.HandleRequest(request, store));
		}
		finally
		{
			Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
		}
	}

	[TestMethod]
	public void HelperIdentityPersistsAndRejectsOtherHelpers()
	{
		if (!System.OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The Windows registry is required.");
			return;
		}
		VerifyHelperIdentity();
	}

	[SupportedOSPlatform("windows")]
	private static void VerifyHelperIdentity()
	{
		string path = $@"Software\FuseCP-Fence-Test-{Guid.NewGuid():N}";
		Guid operationId = Guid.NewGuid();
		try
		{
			var store = new WindowsServerCertificateOperationFence(Registry.CurrentUser, path);
			Assert.ThrowsExactly<InvalidOperationException>(() => store.EnableWithIdentity(Guid.NewGuid()));
			Guid identity = store.PrepareIdentity();
			Assert.AreNotEqual(Guid.Empty, identity);
			var reopened = new WindowsServerCertificateOperationFence(Registry.CurrentUser, path);
			Assert.AreEqual(identity, reopened.PrepareIdentity());
			Assert.ThrowsExactly<InvalidOperationException>(() => reopened.EnableWithIdentity(Guid.NewGuid()));
			Assert.IsTrue(reopened.ExecuteLegacy(() => true));
			reopened.EnableWithIdentity(identity);
			reopened.EnableWithIdentity(identity);
			bool invoked = false;
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				reopened.ExecuteForHelper(Guid.NewGuid(), operationId, () => { invoked = true; return true; }));
			Assert.ThrowsExactly<InvalidOperationException>(() => reopened.FenceForHelper(Guid.NewGuid(), operationId));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				reopened.ReadForHelper(Guid.NewGuid(), () => { invoked = true; return true; }));
			Assert.IsFalse(invoked);
			Assert.ThrowsExactly<ArgumentException>(() => reopened.FenceForHelper(Guid.Empty, operationId));
			Assert.ThrowsExactly<InvalidOperationException>(() => reopened.Enable());
			Assert.ThrowsExactly<InvalidOperationException>(() => reopened.Execute(operationId, () => true));
			Assert.ThrowsExactly<InvalidOperationException>(() => reopened.Fence(operationId));
			Assert.IsTrue(reopened.ExecuteForHelper(identity, operationId, () => true));
			reopened.FenceForHelper(identity, operationId);
			Assert.ThrowsExactly<InvalidOperationException>(() => store.ExecuteForHelper(identity, operationId, () => true));
			Assert.IsTrue(store.ReadForHelper(identity, () => true));
		}
		finally
		{
			Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
		}
	}

	[TestMethod]
	public async Task IdentifiedEnableWaitsForLegacyOperationAfterPreparation()
	{
		if (!System.OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The Windows registry is required.");
			return;
		}
		await VerifyIdentifiedEnableWaitsForLegacyOperation();
	}

	[SupportedOSPlatform("windows")]
	private static async Task VerifyIdentifiedEnableWaitsForLegacyOperation()
	{
		string path = $@"Software\FuseCP-Fence-Test-{Guid.NewGuid():N}";
		using var entered = new ManualResetEventSlim();
		using var release = new ManualResetEventSlim();
		using var enabling = new ManualResetEventSlim();
		Task<bool>? operation = null;
		Task? enable = null;
		try
		{
			var store = new WindowsServerCertificateOperationFence(Registry.CurrentUser, path);
			Guid identity = store.PrepareIdentity();
			operation = Task.Run(() => store.ExecuteLegacy(() =>
			{
				entered.Set();
				if (!release.Wait(TimeSpan.FromSeconds(30)))
					throw new TimeoutException("The test operation was not released.");
				return true;
			}));
			Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(30)));
			enable = Task.Run(() =>
			{
				enabling.Set();
				new WindowsServerCertificateOperationFence(Registry.CurrentUser, path).EnableWithIdentity(identity);
			});
			Assert.IsTrue(enabling.Wait(TimeSpan.FromSeconds(30)));
			Assert.IsFalse(enable.Wait(TimeSpan.FromMilliseconds(200)));
			release.Set();
			Assert.IsTrue(await operation);
			await enable;
			Assert.ThrowsExactly<InvalidOperationException>(() => store.ExecuteLegacy(() => true));
			Assert.AreEqual(identity, store.PrepareIdentity());
		}
		finally
		{
			release.Set();
			try
			{
				await Task.WhenAll(operation is null ? Task.CompletedTask : operation, enable ?? Task.CompletedTask);
			}
			finally
			{
				Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
			}
		}
	}

	[TestMethod]
	public void HelperIdentityRejectsLegacyAndCorruptStateAndResumesPartialInitialization()
	{
		if (!System.OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The Windows registry is required.");
			return;
		}
		VerifyHelperIdentityFailureHandling();
	}

	[SupportedOSPlatform("windows")]
	private static void VerifyHelperIdentityFailureHandling()
	{
		string path = $@"Software\FuseCP-Fence-Test-{Guid.NewGuid():N}";
		string legacyPath = $@"Software\FuseCP-Fence-Test-{Guid.NewGuid():N}";
		try
		{
			var legacy = new WindowsServerCertificateOperationFence(Registry.CurrentUser, legacyPath);
			legacy.Enable();
			Assert.ThrowsExactly<InvalidDataException>(() => legacy.PrepareIdentity());
			Assert.ThrowsExactly<InvalidDataException>(() => legacy.FenceForHelper(Guid.NewGuid(), Guid.NewGuid()));

			Guid identity = Guid.NewGuid();
			using (RegistryKey key = Registry.CurrentUser.CreateSubKey(path, writable: true)!)
				key.SetValue("HelperIdentity", identity.ToString("N"), RegistryValueKind.String);
			var store = new WindowsServerCertificateOperationFence(Registry.CurrentUser, path);
			Assert.AreEqual(identity, store.PrepareIdentity());
			store.EnableWithIdentity(identity);
			using (RegistryKey key = Registry.CurrentUser.OpenSubKey(path, writable: true)!)
				key.SetValue("HelperIdentity", "invalid", RegistryValueKind.String);
			Assert.ThrowsExactly<InvalidDataException>(() => store.PrepareIdentity());
			Assert.ThrowsExactly<InvalidDataException>(() => store.EnableWithIdentity(identity));
			Assert.ThrowsExactly<InvalidDataException>(() => store.ExecuteForHelper(identity, Guid.NewGuid(), () => true));
			Assert.ThrowsExactly<InvalidDataException>(() => store.FenceForHelper(identity, Guid.NewGuid()));
			Assert.ThrowsExactly<InvalidDataException>(() => store.ReadForHelper(identity, () => true));
			Assert.ThrowsExactly<InvalidOperationException>(() => store.Execute(Guid.NewGuid(), () => true));
		}
		finally
		{
			Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
			Registry.CurrentUser.DeleteSubKeyTree(legacyPath, throwOnMissingSubKey: false);
		}
	}

	[TestMethod]
	public async Task IdentityCheckedFenceWaitsForInFlightOperation()
	{
		if (!System.OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The Windows registry is required.");
			return;
		}
		await VerifyIdentityCheckedFenceWaits();
	}

	[SupportedOSPlatform("windows")]
	private static async Task VerifyIdentityCheckedFenceWaits()
	{
		string path = $@"Software\FuseCP-Fence-Test-{Guid.NewGuid():N}";
		using var entered = new ManualResetEventSlim();
		using var release = new ManualResetEventSlim();
		using var fencing = new ManualResetEventSlim();
		Task<bool>? operation = null;
		Task? fence = null;
		try
		{
			var store = new WindowsServerCertificateOperationFence(Registry.CurrentUser, path);
			Guid identity = store.PrepareIdentity();
			store.EnableWithIdentity(identity);
			Guid operationId = Guid.NewGuid();
			operation = Task.Run(() => store.ExecuteForHelper(identity, operationId, () =>
			{
				entered.Set();
				if (!release.Wait(TimeSpan.FromSeconds(30)))
					throw new TimeoutException("The test operation was not released.");
				return true;
			}));
			Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(30)));
			var reopened = new WindowsServerCertificateOperationFence(Registry.CurrentUser, path);
			fence = Task.Run(() =>
			{
				fencing.Set();
				reopened.FenceForHelper(identity, operationId);
			});
			Assert.IsTrue(fencing.Wait(TimeSpan.FromSeconds(30)));
			Assert.IsFalse(fence.Wait(TimeSpan.FromMilliseconds(200)));
			release.Set();
			Assert.IsTrue(await operation);
			await fence;
			Assert.ThrowsExactly<InvalidOperationException>(() => store.ExecuteForHelper(identity, operationId, () => true));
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
	public void FenceRejectsDelayedRequestsAfterReopeningTheStore()
	{
		if (!System.OperatingSystem.IsWindows())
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
		if (!System.OperatingSystem.IsWindows())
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
		if (!System.OperatingSystem.IsWindows())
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
