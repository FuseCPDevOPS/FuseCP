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

using System;
using System.IO;
using System.Runtime.Versioning;
using Microsoft.Win32;

#nullable enable

namespace FuseCP.Server
{
	[SupportedOSPlatform("windows")]
	public sealed class WindowsServerCertificateOperationFence
	{
		// Cross-process exclusion relies on the helper's single-instance pipe, not this lock.
		private static readonly object Sync = new object();
		private const string CoordinationEnabled = "CoordinationEnabled";
		private const string HelperIdentity = "HelperIdentity";
		private readonly RegistryKey root;
		private readonly string subKey;

		public WindowsServerCertificateOperationFence(RegistryKey root, string subKey)
		{
			this.root = root ?? throw new ArgumentNullException(nameof(root));
			ArgumentException.ThrowIfNullOrWhiteSpace(subKey);
			this.subKey = subKey;
		}

		public T Execute<T>(Guid operationId, Func<T> operation)
		{
			ValidateOperationId(operationId);
			ArgumentNullException.ThrowIfNull(operation);

			lock (Sync)
			{
				using var key = root.OpenSubKey(subKey, writable: false);
				EnsureLegacyCoordination(key);
				return ExecuteCore(key!, operationId, operation);
			}
		}

		public T ExecuteLegacy<T>(Func<T> operation)
		{
			ArgumentNullException.ThrowIfNull(operation);
			lock (Sync)
			{
				using var key = root.OpenSubKey(subKey, writable: false);
				if (IsEnabled(key))
					throw new InvalidOperationException("Uncoordinated Server certificate operations are disabled.");
				return operation();
			}
		}

		public void Enable()
		{
			lock (Sync)
			{
				using RegistryKey key = root.CreateSubKey(subKey, writable: true)
					?? throw new InvalidOperationException("The Server certificate operation fence key could not be created.");
				IsEnabled(key);
				RejectUnidentifiedRequests(key);
				key.SetValue(CoordinationEnabled, 1, RegistryValueKind.DWord);
				key.Flush();
			}
		}

		public Guid PrepareIdentity()
		{
			lock (Sync)
			{
				using RegistryKey key = root.CreateSubKey(subKey, writable: true)
					?? throw new InvalidOperationException("The Server certificate operation fence key could not be created.");
				bool enabled = IsEnabled(key);
				object? value = key.GetValue(HelperIdentity);
				if (value == null && enabled)
					throw new InvalidDataException("The enabled Server certificate helper has no verified identity.");

				Guid identity;
				if (value == null)
				{
					identity = Guid.NewGuid();
					key.SetValue(HelperIdentity, identity.ToString("N"), RegistryValueKind.String);
				}
				else
					identity = ParseIdentity(value);

				// A prior write may have succeeded even if its flush failed.
				key.Flush();
				return identity;
			}
		}

		public void EnableWithIdentity(Guid expected)
		{
			ValidateHelperIdentity(expected);
			lock (Sync)
			{
				using RegistryKey key = root.OpenSubKey(subKey, writable: true)
					?? throw new InvalidOperationException("The Server certificate helper identity has not been prepared.");
				bool enabled = IsEnabled(key);
				object? value = key.GetValue(HelperIdentity);
				if (value == null)
					throw new InvalidDataException("The Server certificate helper has no verified identity.");
				if (ParseIdentity(value) != expected)
					throw new InvalidOperationException("The Server certificate helper identity does not match the operation.");
				if (!enabled)
					key.SetValue(CoordinationEnabled, 1, RegistryValueKind.DWord);
				key.Flush();
			}
		}

		public T ExecuteForHelper<T>(Guid helperIdentity, Guid operationId, Func<T> operation)
		{
			ValidateHelperIdentity(helperIdentity);
			ValidateOperationId(operationId);
			ArgumentNullException.ThrowIfNull(operation);
			lock (Sync)
			{
				using RegistryKey key = OpenVerifiedHelper(helperIdentity);
				return ExecuteCore(key, operationId, operation);
			}
		}

		public T ReadForHelper<T>(Guid helperIdentity, Func<T> read)
		{
			ValidateHelperIdentity(helperIdentity);
			ArgumentNullException.ThrowIfNull(read);
			lock (Sync)
			{
				using RegistryKey key = OpenVerifiedHelper(helperIdentity);
				return read();
			}
		}

		public void FenceForHelper(Guid helperIdentity, Guid operationId)
		{
			ValidateHelperIdentity(helperIdentity);
			ValidateOperationId(operationId);
			lock (Sync)
			{
				using RegistryKey key = OpenVerifiedHelper(helperIdentity, writable: true);
				WriteFence(key, operationId);
			}
		}

		public void Fence(Guid operationId)
		{
			ValidateOperationId(operationId);
			lock (Sync)
			{
				using RegistryKey key = root.OpenSubKey(subKey, writable: true)
					?? throw new InvalidOperationException("Server certificate coordination has not been enabled.");
				EnsureLegacyCoordination(key);
				WriteFence(key, operationId);
			}
		}

		private static T ExecuteCore<T>(RegistryKey key, Guid operationId, Func<T> operation)
		{
			if (key.GetValue(operationId.ToString("N")) != null)
				throw new InvalidOperationException("The Server certificate operation has been fenced.");
			return operation();
		}

		private static void WriteFence(RegistryKey key, Guid operationId)
		{
			key.SetValue(operationId.ToString("N"), 1, RegistryValueKind.DWord);
			key.Flush();
		}

		private static void EnsureLegacyCoordination(RegistryKey? key)
		{
			if (!IsEnabled(key))
				throw new InvalidOperationException("Server certificate coordination has not been enabled.");
			RejectUnidentifiedRequests(key!);
		}

		private static void RejectUnidentifiedRequests(RegistryKey key)
		{
			if (key.GetValue(HelperIdentity) != null)
				throw new InvalidOperationException("The Server certificate helper requires identity-checked requests.");
		}

		private static bool IsEnabled(RegistryKey? key)
		{
			object? value = key?.GetValue(CoordinationEnabled);
			if (value == null)
				return false;
			if (value is int enabled && enabled == 1)
				return true;
			throw new InvalidDataException("The Server certificate coordination setting is invalid.");
		}

		private RegistryKey OpenVerifiedHelper(Guid expected, bool writable = false)
		{
			RegistryKey key = root.OpenSubKey(subKey, writable)
				?? throw new InvalidOperationException("Server certificate coordination has not been enabled.");
			bool verified = false;
			try
			{
				if (!IsEnabled(key))
					throw new InvalidOperationException("Server certificate coordination has not been enabled.");
				object? value = key.GetValue(HelperIdentity);
				if (value == null)
					throw new InvalidDataException("The enabled Server certificate helper has no verified identity.");
				if (ParseIdentity(value) != expected)
					throw new InvalidOperationException("The Server certificate helper identity does not match the operation.");
				verified = true;
				return key;
			}
			finally
			{
				if (!verified)
					key.Dispose();
			}
		}

		private static Guid ParseIdentity(object value)
		{
			if (value is not string text || !Guid.TryParseExact(text, "N", out Guid identity) || identity == Guid.Empty)
				throw new InvalidDataException("The Server certificate helper identity is invalid.");
			return identity;
		}

		private static void ValidateHelperIdentity(Guid identity)
		{
			if (identity == Guid.Empty)
				throw new ArgumentException("A Server certificate helper identity is required.", nameof(identity));
		}

		private static void ValidateOperationId(Guid operationId)
		{
			if (operationId == Guid.Empty)
				throw new ArgumentException("A certificate operation identifier is required.", nameof(operationId));
		}
	}
}
