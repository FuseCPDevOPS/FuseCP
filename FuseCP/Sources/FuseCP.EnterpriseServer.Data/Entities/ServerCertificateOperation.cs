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

namespace FuseCP.EnterpriseServer.Data.Entities
{
	[Table("ServerCertificateOperations")]
	public class ServerCertificateOperation
	{
		[Key]
		[Column("ServerID")]
		[DatabaseGenerated(DatabaseGeneratedOption.None)]
		public int ServerId { get; set; }

		public Guid OperationId { get; set; }

		[Required]
		[StringLength(32)]
		public string Kind { get; set; }

		public DateTime StartedUtc { get; set; }

		[StringLength(255)]
		public string TargetServerUrl { get; set; }

		[StringLength(64)]
		public string TargetServerFingerprint { get; set; }

		[StringLength(64)]
		public string TargetIssuedFingerprint { get; set; }

		public int? TargetServiceId { get; set; }

		public int? TargetProviderId { get; set; }

		[StringLength(400)]
		public string TargetProviderType { get; set; }

		public Guid? TargetHelperIdentity { get; set; }

		public Guid? TargetConfigurationIdentity { get; set; }
	}
}
