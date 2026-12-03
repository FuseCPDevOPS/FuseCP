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
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
#if NetCore
using Microsoft.EntityFrameworkCore;
#endif

namespace FuseCP.EnterpriseServer.Data.Entities
{
	[Table("ServerCertificateEnrollments")]
#if NetCore
	[Index(nameof(ServerId), Name = "IX_ServerCertificateEnrollments_ServerId")]
	[Index(nameof(KeyId), Name = "IX_ServerCertificateEnrollments_KeyId", IsUnique = true)]
#endif
	public class ServerCertificateEnrollment
	{
		[Key]
		[Column("ID")]
		public int Id { get; set; }

		[Column("ServerID")]
		public int ServerId { get; set; }

		[Required]
		[StringLength(100)]
		public string ServerName { get; set; }

		[Required]
		[StringLength(255)]
		public string ServerUrl { get; set; }

		[Required]
		public Guid KeyId { get; set; }

		[Required]
		public byte[] Certificate { get; set; }

		[Required]
		public byte[] AuthorityCertificate { get; set; }

		[Required]
		[StringLength(64)]
		public string CertificateThumbprint { get; set; }

		[Required]
		[StringLength(64)]
		public string AuthorityThumbprint { get; set; }

		public DateTime IssuedUtc { get; set; }

		public DateTime NotBeforeUtc { get; set; }

		public DateTime NotAfterUtc { get; set; }

		public DateTime? RevokedUtc { get; set; }

		public int? RevokedByUserId { get; set; }
	}
}
