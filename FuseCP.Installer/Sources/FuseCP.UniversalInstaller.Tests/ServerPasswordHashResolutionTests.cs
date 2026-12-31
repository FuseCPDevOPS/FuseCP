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
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class ServerPasswordHashResolutionTests
{
	[TestMethod]
	public void PlaintextIsHashedExactlyOnce()
	{
		var resolved = Installer.ResolveServerPasswordHash("KnownPass123", null);

		Assert.IsTrue(CryptoUtils.IsSHA256(resolved));
		Assert.AreEqual(CryptoUtils.ComputeSHAServerPassword("KnownPass123"), resolved);
		Assert.IsFalse(CryptoUtils.IsSHA256(resolved.Substring(7)));
	}

	[TestMethod]
	public void AlreadyHashedValueIsUsedAsIsWithoutDoubleHashing()
	{
		var existing = CryptoUtils.ComputeSHAServerPassword("KnownPass123");

		var resolved = Installer.ResolveServerPasswordHash(existing, null);

		Assert.AreEqual(existing, resolved);
		Assert.AreNotEqual(CryptoUtils.ComputeSHAServerPassword(resolved), resolved);
	}

	[TestMethod]
	public void StoredShaIsUsedWhenNoPlaintextWasProvided()
	{
		var stored = CryptoUtils.ComputeSHAServerPassword("ExistingSecret");

		Assert.AreEqual(stored, Installer.ResolveServerPasswordHash(null, stored));
		Assert.AreEqual(stored, Installer.ResolveServerPasswordHash("", stored));
	}

	[TestMethod]
	public void MissingValuesResolveToNull()
	{
		Assert.IsNull(Installer.ResolveServerPasswordHash(null, null));
		Assert.IsNull(Installer.ResolveServerPasswordHash("", null));
	}
}