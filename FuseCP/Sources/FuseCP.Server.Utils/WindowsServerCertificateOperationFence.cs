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
				if (!IsEnabled(key))
					throw new InvalidOperationException("Server certificate coordination has not been enabled.");
				if (key?.GetValue(operationId.ToString("N")) != null)
					throw new InvalidOperationException("The Server certificate operation has been fenced.");

				return operation();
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
				key.SetValue(CoordinationEnabled, 1, RegistryValueKind.DWord);
				key.Flush();
			}
		}

		public void Fence(Guid operationId)
		{
			ValidateOperationId(operationId);
			lock (Sync)
			{
				using RegistryKey key = root.OpenSubKey(subKey, writable: true)
					?? throw new InvalidOperationException("Server certificate coordination has not been enabled.");
				if (!IsEnabled(key))
					throw new InvalidOperationException("Server certificate coordination has not been enabled.");
				key.SetValue(operationId.ToString("N"), 1, RegistryValueKind.DWord);
				key.Flush();
			}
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

		private static void ValidateOperationId(Guid operationId)
		{
			if (operationId == Guid.Empty)
				throw new ArgumentException("A certificate operation identifier is required.", nameof(operationId));
		}
	}
}
