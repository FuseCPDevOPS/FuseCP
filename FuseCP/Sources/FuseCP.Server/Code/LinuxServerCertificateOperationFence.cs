// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using System.Runtime.Versioning;
using System.Text;
using static FuseCP.Server.LinuxServerFileSecurity;

namespace FuseCP.Server
{
	[SupportedOSPlatform("linux")]
	internal sealed class LinuxServerCertificateOperationFence
	{
		private static readonly object Sync = new();
		private const string IdentityFile = "server-certificate-helper-id";
		private const string EnabledFile = "server-certificate-coordination";
		private const string LockFile = "server-certificate-coordination.lock";
		private readonly string directory;

		internal LinuxServerCertificateOperationFence(string directory)
		{
			this.directory = directory ?? throw new ArgumentNullException(nameof(directory));
		}

		internal void ValidatePersistedState(Action<Guid?, bool> validateJournal)
		{
			ArgumentNullException.ThrowIfNull(validateJournal);
			WithLock(() =>
			{
				string identityPath = Path.Combine(directory, IdentityFile);
				string enabledPath = Path.Combine(directory, EnabledFile);
				Guid? identity = Exists(identityPath) ? ReadIdentity(identityPath) : null;
				bool enabled = Exists(enabledPath);
				if (enabled)
				{
					if (!identity.HasValue)
						throw new InvalidDataException("Enabled Server certificate coordination has no helper identity.");
					VerifyEnabled(enabledPath, identity.Value);
				}
				validateJournal(identity, enabled);
				return true;
			});
		}

		internal Guid PrepareIdentity() => WithLock(() =>
		{
			string identityPath = Path.Combine(directory, IdentityFile);
			string enabledPath = Path.Combine(directory, EnabledFile);
			if (!Exists(identityPath))
			{
				if (Exists(enabledPath))
					throw new InvalidDataException("The enabled Server certificate helper has no verified identity.");
				Guid created = Guid.NewGuid();
				WriteNew(identityPath, created.ToString("N"));
				return created;
			}

			Guid identity = ReadIdentity(identityPath);
			if (Exists(enabledPath))
				VerifyEnabled(enabledPath, identity);
			FlushExisting(identityPath);
			return identity;
		});

		internal void EnableWithIdentity(Guid identity)
		{
			ValidateIdentity(identity);
			WithLock(() =>
			{
				VerifyIdentity(identity);
				string enabledPath = Path.Combine(directory, EnabledFile);
				if (Exists(enabledPath))
				{
					VerifyEnabled(enabledPath, identity);
					FlushExisting(enabledPath);
				}
				else
					WriteNew(enabledPath, identity.ToString("N"));
				return true;
			});
		}

		internal T ExecuteForHelper<T>(Guid identity, Guid operationId, Func<T> operation)
		{
			ValidateIdentity(identity);
			ValidateOperationId(operationId);
			ArgumentNullException.ThrowIfNull(operation);
			return WithLock(() =>
			{
				VerifyEnabledIdentity(identity);
				string path = FencePath(operationId);
				if (Exists(path))
				{
					ReadMarker(path);
					throw new InvalidOperationException("The Server certificate operation has been fenced.");
				}
				return operation();
			});
		}

		internal T ExecuteAfterFencedActivationForHelper<T>(Guid identity, Guid operationId, Func<Action<Guid>, T> operation)
		{
			ArgumentNullException.ThrowIfNull(operation);
			return ExecuteForHelper(identity, operationId, () => operation(
				activationOperationId => RequireFencedActivation(activationOperationId, operationId)));
		}

		internal T ExecuteRollbackForHelper<T>(Guid identity, Guid operationId, Func<bool, Action<Guid>, T> operation)
		{
			ValidateIdentity(identity);
			ValidateOperationId(operationId);
			ArgumentNullException.ThrowIfNull(operation);
			return WithLock(() =>
			{
				VerifyEnabledIdentity(identity);
				string path = FencePath(operationId);
				bool fenced = Exists(path);
				if (fenced)
					ReadMarker(path);
				return operation(fenced, activationOperationId => RequireFencedActivation(activationOperationId, operationId));
			});
		}

		private void RequireFencedActivation(Guid activationOperationId, Guid operationId)
		{
			if (activationOperationId == Guid.Empty)
				throw new InvalidOperationException("The retained activation has no operation identity; coordinated certificate changes are unavailable.");
			if (activationOperationId == operationId)
				throw new InvalidOperationException("A subsequent certificate change requires a different operation identifier.");
			string path = FencePath(activationOperationId);
			if (!Exists(path))
				throw new InvalidOperationException("The retained activation must be fenced before another certificate change.");
			ReadMarker(path);
		}

		internal T ReadForHelper<T>(Guid identity, Func<T> read)
		{
			ValidateIdentity(identity);
			ArgumentNullException.ThrowIfNull(read);
			return WithLock(() =>
			{
				VerifyEnabledIdentity(identity);
				return read();
			});
		}

		internal void FenceForHelper(Guid identity, Guid operationId)
		{
			ValidateIdentity(identity);
			ValidateOperationId(operationId);
			WithLock(() =>
			{
				VerifyEnabledIdentity(identity);
				string path = FencePath(operationId);
				if (Exists(path))
				{
					ReadMarker(path);
					FlushExisting(path);
				}
				else
					WriteNew(path, "1");
				return true;
			});
		}

		private T WithLock<T>(Func<T> operation)
		{
			lock (Sync)
			{
				ValidateConfigurationDirectory(directory);
				string lockPath = Path.Combine(directory, LockFile);
				if (Exists(lockPath))
					ValidatePrivateFile(lockPath);
				using var file = new FileStream(lockPath, new FileStreamOptions
				{
					Mode = FileMode.OpenOrCreate,
					Access = FileAccess.ReadWrite,
					Share = FileShare.ReadWrite,
					UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
				});
				ValidatePrivateFile(lockPath);
				file.Lock(0, 1);
				try { return operation(); }
				finally { file.Unlock(0, 1); }
			}
		}

		private void VerifyEnabledIdentity(Guid identity)
		{
			VerifyIdentity(identity);
			string path = Path.Combine(directory, EnabledFile);
			if (!Exists(path))
				throw new InvalidOperationException("Server certificate coordination has not been enabled.");
			VerifyEnabled(path, identity);
		}

		private void VerifyIdentity(Guid expected)
		{
			string path = Path.Combine(directory, IdentityFile);
			if (!Exists(path))
				throw new InvalidOperationException("The Server certificate helper identity has not been prepared.");
			if (ReadIdentity(path) != expected)
				throw new InvalidOperationException("The Server certificate helper identity does not match the operation.");
		}

		private static void VerifyEnabled(string path, Guid identity)
		{
			if (ReadIdentity(path) != identity)
				throw new InvalidDataException("The Server certificate coordination identity is invalid.");
		}

		private static Guid ReadIdentity(string path)
		{
			string value = ReadPrivate(path);
			if (!Guid.TryParseExact(value, "N", out Guid identity) || identity == Guid.Empty)
				throw new InvalidDataException("The Server certificate helper identity is invalid.");
			return identity;
		}

		private static void ReadMarker(string path)
		{
			if (ReadPrivate(path) != "1")
				throw new InvalidDataException("The Server certificate operation fence is invalid.");
		}

		private static string ReadPrivate(string path)
		{
			ValidatePrivateFile(path);
			using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
			if (file.Length < 1 || file.Length > 64)
				throw new InvalidDataException("The Server certificate coordination file has an invalid size.");
			using var reader = new StreamReader(file, Encoding.ASCII, detectEncodingFromByteOrderMarks: false);
			return reader.ReadToEnd();
		}

		private void WriteNew(string path, string value)
		{
			using (var file = new FileStream(path, new FileStreamOptions
			{
				Mode = FileMode.CreateNew,
				Access = FileAccess.Write,
				Share = FileShare.None,
				UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
			}))
			{
				byte[] bytes = Encoding.ASCII.GetBytes(value);
				file.Write(bytes);
				file.Flush(flushToDisk: true);
			}
			FlushDirectory(directory);
		}

		private void FlushExisting(string path)
		{
			ValidatePrivateFile(path);
			using (var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
				file.Flush(flushToDisk: true);
			FlushDirectory(directory);
		}

		private string FencePath(Guid operationId) =>
			Path.Combine(directory, $"server-certificate-fence-{operationId:N}");

		private static void ValidateIdentity(Guid identity)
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
